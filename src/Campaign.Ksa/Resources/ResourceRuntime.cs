using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Resources;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Resources;

/// <summary>
/// ISRU in the game: where resources are (<see cref="Map"/>), ore tanks, and the drills and converters the player
/// set running, worked inside each vessel's own update so that vessels far away and time warp give what real time
/// would. Data: <c>ported/&lt;mod&gt;/isru.json</c> (tools/port_ksp_parts.py). Inert without it.
/// <para>
/// Each safe point measures, for every vessel with ISRU parts, what the rules need (where it stands, whether each
/// drill reaches the ground, the resource under it, the crew's bonus); the vessel's worker then runs the running
/// units for its step with the vessel's other machinery (<see cref="VesselWork"/>): rates solved over the step,
/// kilograms in and out of the vessel's tanks, power shared.
/// </para>
/// </summary>
internal static class ResourceRuntime
{
    private sealed record File(Dictionary<string, Material>? Materials, Dictionary<string, IsruPart>? Parts, Distribution[]? Distributions);

    /// <summary>One ISRU part as last measured: deployed, its drills' ground contact and the resource under each, each unit's crew bonus.</summary>
    internal sealed record Site(Part Part, IsruPart Does, PartKey Key, bool Deployed, bool Grounded, double[] Abundance, double[] Bonus);

    /// <summary>A vessel with ISRU parts: where it is (degrees, metres) and whether it stands still on the ground.</summary>
    internal sealed record Vessel(string Body, double Latitude, double Longitude, double Altitude, bool Landed, Site[] Parts);

    /// <summary>How a running unit did on its vessel's last step: share of full rate, or why it could not run.</summary>
    internal readonly record struct Status(double Share, string? Why);

    private sealed class Probe
    {
        internal double3 At = new(double.NaN, 0, 0);
        internal bool Grounded;
        internal double[] Abundance = [];
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
    // Published whole each safe point and never changed after: workers read it without locks.
    private static readonly IReadOnlyDictionary<Vehicle, Vessel> None = new Dictionary<Vehicle, Vessel>();
    private static readonly ConditionalWeakTable<Part, Probe> Probes = [];
    private static readonly ConcurrentDictionary<(Part Part, int Unit), Status> Statuses = new();
    private static readonly ConcurrentDictionary<string, SubstancePhase?> Phases = new();
    private static volatile IReadOnlyDictionary<Vehicle, Vessel> byVessel = None;

    internal static IsruCatalog Catalog { get; private set; } = IsruCatalog.Empty;

    /// <summary>Where resources are, on any body: the install's rules drawn with the save's seed. Any thread.</summary>
    internal static ResourceMap Map { get; private set; } = ResourceMap.Empty;

    internal static IReadOnlyDictionary<Vehicle, Vessel> ByVessel => byVessel;

    internal static Status? StatusOf(Part part, int unit) => Statuses.TryGetValue((part, unit), out var status) ? status : null;

    /// <summary>Main thread: watts the vessel's running ISRU units want on the next step, and a part on their circuit.</summary>
    internal static (double Watts, Part? Consumer) ActiveDemand(Vehicle vehicle, CampaignState state)
    {
        if (!byVessel.TryGetValue(vehicle, out var vessel)) return (0, null);
        double joulesPerEc = CampaignRuntime.Content.JoulesPerEc;
        double watts = 0;
        Part? consumer = null;
        foreach (var site in vessel.Parts)
        {
            if (!site.Deployed) continue;
            var drills = site.Does.Drills ?? [];
            for (int u = 0; u < site.Does.Units; u++)
            {
                if (!state.Isru.IsRunning(site.Key, u)) continue;
                double ec;
                if (u < drills.Length)
                {
                    var drill = drills[u];
                    double abundance = site.Abundance.Length > u ? site.Abundance[u] : 0;
                    if (!vessel.Landed || !site.Grounded || abundance <= 1e-9 || abundance < drill.Threshold) continue;
                    ec = drill.Ec;
                }
                else
                {
                    ec = site.Does.Converters![u - drills.Length].Ec;
                }
                if (Statuses.TryGetValue((site.Part, u), out var status) && status.Share <= 0
                    && status.Why is not null and not "No power") continue;
                double demand = ec * site.Bonus[u] * joulesPerEc;
                if (demand > 0) { watts += demand; consumer ??= site.Part; }
            }
        }
        return (watts, consumer);
    }

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        var materials = new Dictionary<string, Material>();
        var parts = new Dictionary<string, IsruPart>();
        var rules = new List<Distribution>();
        foreach (string path in Directory.GetFiles(ported, "isru.json", SearchOption.AllDirectories))
        {
            try
            {
                var file = JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(path), Json);
                foreach (var (name, material) in file?.Materials ?? []) materials[name] = material;
                foreach (var (id, part) in file?.Parts ?? []) parts[id] = part;
                rules.AddRange(file?.Distributions ?? []);
            }
            catch (Exception e) when (e is JsonException or IOException) { Log.Error($"{path} is not readable ({e.Message}); its ISRU parts do nothing."); }
        }
        if (parts.Count == 0 && rules.Count == 0) return;
        Catalog = new(materials, parts, rules);

        harmony.Patch(AccessTools.Method(typeof(PartTree), nameof(PartTree.ReconfigureTanks)), postfix: new HarmonyMethod(typeof(ResourceRuntime), nameof(HoldTanks)));
        harmony.Patch(AccessTools.Method(typeof(ResourceManager), nameof(ResourceManager.RefillAllTanks)), postfix: new HarmonyMethod(typeof(ResourceRuntime), nameof(KeepOreOut)));
        VesselWork.Add(harmony, static vehicle => byVessel.ContainsKey(vehicle), Jobs);
        UI.PartLines.Add(IsruLines.Of);
        Log.Info($"ISRU: {parts.Count} part(s), {rules.Count} resource rule(s), {new ResourceMap(rules, BiomeAt, 1).ResourcesOf(CampaignRuntime.Content.HomeBody).Count} resource(s) on the home body.");
    }

    /// <summary>The game's phase standing for a KSP resource, or null when the game has none (its unit then does nothing).</summary>
    internal static SubstancePhase? Phase(string resource) => Phases.GetOrAdd(resource, static name =>
    {
        if (!Catalog.Materials.TryGetValue(name, out var material)) return null;
        try { return SubstanceLibrary.GetSubstancePhaseOrThrow(KeyHash.Make(material.Substance), material.Substance); }
        catch (Exception e) { Log.Error($"ISRU: no substance {material.Substance} for {name} ({e.Message})."); return null; }
    });

    // ---- Safe point (main thread) ---------------------------------------------------------------------------------

    /// <summary>Measures every vessel with ISRU parts for the steps to come, and forgets running parts that are gone.</summary>
    internal static void Refresh()
    {
        if (Catalog.Distributions.Count == 0 || Universe.CurrentSystem is null || CampaignRuntime.State is not { } state) return;
        // As KSP's game seed: each save draws its own map the first time it runs, and keeps it.
        if (state.Isru.Seed == 0)
        {
            int drawn = Random.Shared.Next(1, int.MaxValue);
            CampaignRuntime.Enqueue(s => new(s.Isru.Seed == 0 ? s with { Isru = s.Isru with { Seed = drawn } } : s, null));
            return;
        }
        if (Map.Seed != state.Isru.Seed) Map = new ResourceMap(Catalog.Distributions, BiomeAt, state.Isru.Seed);
        if (Catalog.Parts.Count == 0) return;
        var found = new Dictionary<Vehicle, Vessel>(ReferenceEqualityComparer.Instance);
        var live = new HashSet<PartKey>();
        foreach (var vehicle in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (vehicle.IsDisposed) continue;
            List<Site>? sites = null;
            VesselConditions? at = null;
            foreach (var part in vehicle.Parts.Parts)
            {
                if (!Catalog.Parts.TryGetValue(part.Template.Id, out var does) || does.Units == 0) continue;
                var key = PartIdentity.GetOrAssign(part);
                live.Add(key);
                at ??= ConditionsMonitor.Now(vehicle);
                (sites ??= []).Add(Measure(vehicle, part, does, key, at, state));
            }
            if (sites is not null && at is { } where)
                found[vehicle] = new(where.Body.Id, where.LatitudeDegrees, where.LongitudeDegrees, where.AltitudeMeters,
                    where.Contact == Contact.Landed && vehicle.GetSurfaceSpeed() <= 10, [.. sites]);
        }
        byVessel = found.Count == 0 ? None : found;
        if (!state.Isru.Parts.Keys.All(live.Contains))
            CampaignRuntime.Enqueue(s => new(s with { Isru = s.Isru.Keep(live) }, null));
    }

    private static Site Measure(Vehicle vehicle, Part part, IsruPart does, PartKey key, VesselConditions at, CampaignState state)
    {
        var drills = does.Drills ?? [];
        var probe = Probes.GetValue(part, static _ => new Probe());
        // A drill reaches the ground when its part stands within its reach of the terrain below it (KSP casts a ray
        // that long from the drill head). Measured again only once the part has moved.
        if (drills.Length > 0 && Where(vehicle, part) is { } ccf)
        {
            if (double.IsNaN(probe.At.X) || (ccf - probe.At).Length() > 0.5)
            {
                probe.At = ccf;
                probe.Grounded = Clearance(vehicle, part) <= drills.Max(d => d.Reach);
                probe.Abundance = [.. drills.Select(d => Map.Abundance(at.Body.Id, d.Resource, at.LatitudeDegrees, at.LongitudeDegrees, d.Kind))];
            }
        }
        var bonus = new double[does.Units];
        for (int u = 0; u < bonus.Length; u++)
            bonus[u] = Bonus(u < drills.Length ? drills[u].Specialist : does.Converters![u - drills.Length].Specialist, vehicle, state);
        bool deployed = PartAnimations.DeploymentOf(part) is null or KeyframeAnimationModule.DeploymentState.Deployed;
        return new(part, does, key, deployed, probe.Grounded, probe.Abundance, bonus);
    }

    /// <summary>Where a part is in its body's turning frame, or null off a body. Main thread.</summary>
    private static double3? Where(Vehicle vehicle, Part part) => vehicle.Parent is Celestial body
        ? (vehicle.GetPositionCci() + (part.PositionVehicleAsmb - vehicle.CenterOfMassAsmb).Transform(vehicle.GetAsmb2Cci())).Transform(body.GetCci2Ccf())
        : null;

    /// <summary>How high a part stands above the terrain under it, m. Main thread.</summary>
    internal static double Clearance(Vehicle vehicle, Part part) => vehicle.Parent is Celestial body && Where(vehicle, part) is { } ccf
        ? ccf.Length() - body.MeanRadius - body.GetTerrainHeightFromDirCcf(ccf.Normalized(), accurate: true)
        : double.PositiveInfinity;

    // KSP's specialist bonus from the crew aboard; with no crew kept (sandbox, crew off) a unit runs at its rated pace.
    private static double Bonus(Specialist? specialist, Vehicle vehicle, CampaignState state)
    {
        if (specialist is null || !Crew.CrewRuntime.Active) return 1;
        int best = -1;
        foreach (var kerbal in state.Crew.Members)
            if (kerbal.Status == Core.Crew.RosterStatus.Assigned && kerbal.Vessel == vehicle.Id && kerbal.Trait == specialist.Trait)
                best = Math.Max(best, Core.Crew.CrewRules.Level(kerbal, state, CampaignRuntime.Content));
        return specialist.Bonus(best);
    }

    // ---- Ore tanks ---------------------------------------------------------------------------------------------

    // The game gives every tank the mix of the nearest consumer; an ore tank holds ore whatever stands near, and
    // starts empty as KSP's do. Kept as the player's choice, so the game leaves it alone afterwards.
    private static void HoldTanks(PartTree __instance, ref bool __result)
    {
        List<Tank>? given = null;
        foreach (Tank tank in __instance.Modules.Get<Tank>())
        {
            if (!Catalog.Parts.TryGetValue(tank.Parent.FullPart.Template.Id, out var does) || does.Holds is not { } held || Phase(held) is not { } phase) continue;
            if (tank.IsManuallyAssigned && tank.Moles.Count == 1 && ReferenceEquals(tank.Moles[0].SubstancePhase, phase)) continue;
            tank.Assign(new ReactantMix([new Reactant { Hash = KeyHash.Make(Catalog.Materials[held].Substance), MassFraction = 1f, SubstancePhase = phase }]), isManual: true);
            foreach (var mole in tank.Moles) mole.StartsEmpty = true;
            (given ??= []).Add(tank);
            __result = true;
        }
        if (given is not null) EmptyTanks(__instance, given);  // The game filled the new contents as it made them.
    }

    // The game fills every tank of a vessel being readied (the editor's refill): ore is dug, never bought.
    private static void KeepOreOut(PartTree parts)
    {
        List<Tank>? ore = null;
        foreach (Tank tank in parts.Modules.Get<Tank>())
            if (Catalog.Parts.TryGetValue(tank.Parent.FullPart.Template.Id, out var does) && does.Holds is not null) (ore ??= []).Add(tank);
        if (ore is not null) EmptyTanks(parts, ore);
    }

    private static void EmptyTanks(PartTree parts, List<Tank> tanks)
    {
        if (!ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetFrom(parts.States, out var moles)) return;
        bool emptied = false;
        foreach (var tank in tanks)
                foreach (var mole in tank.Moles)
                    if (mole.StatesIdx >= 0)
                    {
                        mole.Deplete(ref Unsafe.AsRef(in moles.GetState(mole)));
                        emptied = true;
                    }
        if (!emptied) return;
        parts.RecomputeTotalFillFraction();
        parts.Moles.GetMutableGlobalStateForInitialization().ValuesUpdated = true;
        parts.PerformanceSequences.SetDirty();
    }

    // ---- Vessel steps (worker threads) -------------------------------------------------------------------------

    /// <summary>The running units of a vessel's ISRU parts, as jobs of its step; those that cannot run say why now.</summary>
    private static void Jobs(Vehicle vehicle, CampaignState state, List<VesselWork.Job> jobs)
    {
        if (!byVessel.TryGetValue(vehicle, out var vessel)) return;
        double joulesPerEc = CampaignRuntime.Content.JoulesPerEc;
        foreach (var site in vessel.Parts)
        {
            var drills = site.Does.Drills ?? [];
            for (int u = 0; u < site.Does.Units; u++)
            {
                if (!state.Isru.IsRunning(site.Key, u)) continue;
                double bonus = site.Bonus[u];
                string? why = !site.Deployed ? "Not deployed" : null;
                IReadOnlyDictionary<string, double> into, outOf;
                string first;
                double ec;
                if (u < drills.Length)
                {
                    var drill = drills[u];
                    double abundance = site.Abundance.Length > u ? site.Abundance[u] : 0;
                    why ??= !vessel.Landed ? "Not landed" : !site.Grounded ? "Not touching the ground"
                        : abundance <= 1e-9 ? $"No {drill.Resource} here" : abundance < drill.Threshold ? $"Too little {drill.Resource}" : null;
                    (into, outOf, first, ec) = (Empty, new Dictionary<string, double> { [drill.Resource] = abundance * drill.Efficiency }, drill.Resource, drill.Ec);
                }
                else
                {
                    var converter = site.Does.Converters![u - drills.Length];
                    (into, outOf, first, ec) = (converter.In, converter.Out, converter.In.Keys.FirstOrDefault() ?? "", converter.Ec);
                }
                if (into.Keys.Concat(outOf.Keys).Any(r => Phase(r) is null)) why ??= "Unknown resource";
                var (part, unit) = (site.Part, u);
                if (why is not null) Statuses[(part, unit)] = new(0, why);
                else jobs.Add(new(part, Kg(into, bonus), Kg(outOf, bonus), 1, ec * bonus * joulesPerEc,
                    (share, lack) => Statuses[(part, unit)] = new(share, share > 0 ? null : lack switch
                    {
                        VesselWork.Short.Full => "Storage full",
                        VesselWork.Short.Empty => $"No {first}",
                        _ => "No power"
                    })));
            }
        }
    }

    private static readonly Dictionary<string, double> Empty = [];

    /// <summary>KSP units per second at full efficiency, times the bonus, as kilograms per second of the game's substances.</summary>
    private static Dictionary<string, double> Kg(IReadOnlyDictionary<string, double> units, double bonus)
    {
        var kg = new Dictionary<string, double>();
        foreach (var (resource, rate) in units)
            if (Catalog.Materials.TryGetValue(resource, out var m)) kg[m.Substance] = kg.GetValueOrDefault(m.Substance) + rate * bonus * m.Kg;
        return kg;
    }

    private static string BiomeAt(string body, double lat, double lon) => CampaignRuntime.Content.BiomeAt(body, lat, lon);

    /// <summary>Main thread: a new or loaded game.</summary>
    internal static void Reset()
    {
        Map = ResourceMap.Empty;
        byVessel = None;
        Statuses.Clear();
    }
}
