using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Contracts;

/// <summary>
/// The game side of contracts, and the only place that knows of both. It loads the packs (every .json in the mod's
/// "contracts" folder: add or delete a file to add or take away a pack), tells the rules what each vessel is
/// doing a few times a second, and notices on its own what else matters to contracts: science credited, a flag
/// planted, a vessel gone, docked into another (DockingPort.Dock) or destroyed (Universe.DestroyVehicle with the crew
/// killed). Everything it changes goes through the campaign's command queue.
/// </summary>
internal static class ContractRuntime
{
    private const double RadiansToDegrees = 180 / Math.PI;
    private const long EveryMilliseconds = 250;

    private static ContractCatalog installed = ContractCatalog.Empty;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    // What the last pass saw, to tell what changed since. Main thread only.
    private static ImmutableSortedDictionary<SubjectId, double>? credited;
    private static int flags = -1;
    private static HashSet<string> vessels = new(StringComparer.Ordinal);
    private static volatile bool recovered;
    // Each vessel as last seen, for one that is destroyed before the next look.
    private static Dictionary<string, Sighting> lastSeen = new(StringComparer.Ordinal);
    // What the game did since the last pass: vessels docked into another (gone, into), vessels destroyed.
    private static readonly ConcurrentQueue<(string Gone, string Into)> Docked = new();
    private static readonly ConcurrentDictionary<string, byte> Destroyed = new(StringComparer.Ordinal);

    /// <summary>Every vessel as the last pass saw it: what contracts about a vessel already flying choose from.</summary>
    internal static IReadOnlyList<Sighting> Fleet { get; private set; } = [];

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Dock)),
            prefix: new HarmonyMethod(typeof(ContractRuntime), nameof(BeforeDock)), postfix: new HarmonyMethod(typeof(ContractRuntime), nameof(AfterDock)));
        harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DestroyVehicle)),
            prefix: new HarmonyMethod(typeof(ContractRuntime), nameof(BeforeDestroy)));
    }

    private static void BeforeDock(Vehicle thisVehicle, out string __state) => __state = thisVehicle.Id;
    private static void AfterDock(Vehicle? __result, string __state)
    {
        if (__result is not null && __result.Id != __state) Docked.Enqueue((__state, __result.Id));
    }
    private static void BeforeDestroy(Vehicle vehicle, CrewDisposition crew)
    {
        if (crew == CrewDisposition.Kill && !vehicle.IsDisposed) Destroyed[vehicle.Id] = 0;
    }

    /// <summary>What happened to contracts lately, newest last, with the real time it happened: for whoever tells the player.</summary>
    internal static readonly List<(ContractNews News, double At)> Recent = [];
    internal static double RealSeconds => Real.Elapsed.TotalSeconds;
    private static readonly Stopwatch Real = Stopwatch.StartNew();

    /// <summary>Reads the packs. One that cannot be read is left out and said so in the log; the others still load.</summary>
    internal static void Load(string modDirectory)
    {
        string folder = Path.Combine(modDirectory, "contracts");
        IReadOnlyList<ContractPack> packs = [];
        if (Directory.Exists(folder))
            foreach (string file in Directory.GetFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                try { packs = new ContractCatalog(packs.Concat(ContractCatalog.Load([(Path.GetFileName(file), File.ReadAllText(file))]).Packs), []).Packs; }
                catch (ContentException e) { Log.Error($"[Contracts] {Path.GetFileName(file)} left out: {e.Message}"); }
            }
        installed = new(packs, []);
        Log.Info($"[Contracts] {installed.Packs.Count} pack(s): {installed.Contracts.Count} contracts, {installed.Generators.Count} generators.");
    }

    /// <summary>The rules with the packs, fitted to the star system in play when there is one.</summary>
    internal static CampaignContent Attach(CampaignContent content)
    {
        var system = Universe.CurrentSystem;
        return content.WithContracts(system is null ? installed : installed.For(WorldBodies.Snapshot(system), content.HomeBody));
    }

    internal static void Reset()
    {
        credited = null;
        flags = -1;
        vessels = new(StringComparer.Ordinal);
        recovered = false;
        lastSeen = new(StringComparer.Ordinal);
        Docked.Clear();
        Destroyed.Clear();
        Fleet = [];
        materials = null;
        Recent.Clear();
    }

    /// <summary>The next science credited came home with a recovered vessel. Called from the recovery command.</summary>
    internal static void Recovering() => recovered = true;

    internal static void Accept(string id) => CampaignRuntime.Enqueue(s => Told(s, ContractRules.Accept(s, CampaignRuntime.Content, id, Fleet), NewsKind.Accepted, id));
    internal static void Decline(string id) => CampaignRuntime.Enqueue(s => ContractRules.Decline(s, CampaignRuntime.Content, id));
    internal static void Cancel(string id) => CampaignRuntime.Enqueue(s => Told(s, ContractRules.Cancel(s, CampaignRuntime.Content, id), NewsKind.Failed, id));

    private static Outcome Told(CampaignState before, Outcome outcome, NewsKind kind, string id)
    {
        // The definition is looked up in the state before the change: a contract given up is in neither after it.
        // A contract about a vessel takes its name when taken: the title is the one it has then.
        var taken = outcome.State.Contracts.Active.FirstOrDefault(a => a.Id == id)?.Own;
        if (outcome.Ok && (taken ?? ContractRules.Definition(before, CampaignRuntime.Content, id)) is { } contract)
            Tell([new(kind, id, contract.Title, kind == NewsKind.Failed ? "Given up." : "", (kind == NewsKind.Failed ? contract.Failure : contract.Advance) ?? Payout.None)]);
        return outcome;
    }

    /// <summary>Main thread, after each simulation step and before the queued commands are applied.</summary>
    internal static void Tick()
    {
        if (CampaignRuntime.State is not { Mode: CampaignMode.Campaign } state || Universe.CurrentSystem is not { } system
            || CampaignRuntime.Content.Contracts.Packs.Count == 0 || Clock.ElapsedMilliseconds < EveryMilliseconds) return;
        Clock.Restart();
        try
        {
            var flying = new List<Vehicle>();
            foreach (var vessel in system.All.OfType<Vehicle>())
                if (vessel is { IsDisposed: false, IsDebris: false } and not KittenEva) flying.Add(vessel);
            var sightings = new List<Sighting>(flying.Count);
            foreach (var vessel in flying) sightings.Add(Sight(vessel, state, flying));
            Fleet = sightings;
            var docked = new List<(string Gone, string Into)>();
            while (Docked.TryDequeue(out var dock)) docked.Add(dock);
            var destroyed = Destroyed.Keys.ToHashSet(StringComparer.Ordinal);
            foreach (string id in destroyed) Destroyed.TryRemove(id, out _);
            CampaignRuntime.Enqueue(s => new(Pass(s, sightings, docked, destroyed), null));
        }
        catch (Exception e) { Log.Error("[Contracts] pass skipped: " + e); }
    }

    /// <summary>One pass over everything contracts care about, as one campaign command.</summary>
    private static CampaignState Pass(CampaignState state, List<Sighting> sightings, List<(string Gone, string Into)> docked, HashSet<string> destroyed)
    {
        var content = CampaignRuntime.Content;
        var news = new List<ContractNews>();
        void Take(ContractResult result)
        {
            state = result.State;
            news.AddRange(result.News);
        }

        // Vessels seen last time and no longer there docked into another, were destroyed, or were recovered.
        var now = sightings.Select(s => s.Vessel).ToHashSet(StringComparer.Ordinal);
        foreach (var (gone, into) in docked)
            if (!now.Contains(gone)) state = ContractRules.VesselMerged(state, gone, into);
        var merged = docked.Select(d => d.Gone).ToHashSet(StringComparer.Ordinal);
        foreach (string gone in vessels.Where(v => !now.Contains(v) && !merged.Contains(v)))
        {
            if (destroyed.Contains(gone) && lastSeen.TryGetValue(gone, out var last)) Take(ContractRules.VesselLost(state, content, last));
            else state = ContractRules.VesselGone(state, gone);
        }
        vessels = now;
        lastSeen = sightings.ToDictionary(s => s.Vessel, StringComparer.Ordinal);

        foreach (var sighting in sightings) Take(ContractRules.Observe(state, content, sighting));

        if (credited is { } before && !ReferenceEquals(before, state.CreditedScience))
        {
            var gained = state.CreditedScience.Where(c => c.Value > before.GetValueOrDefault(c.Key)).Select(c => c.Key).ToList();
            Take(ContractRules.ScienceReturned(state, content, gained, recovered));
            recovered = false;
        }
        credited = state.CreditedScience;

        if (flags >= 0)
            for (int i = flags; i < state.Flags.Length; i++) Take(ContractRules.FlagPlanted(state, content, state.Flags[i].Body));
        flags = state.Flags.Length;

        Take(ContractRules.Tick(state, content, sightings));
        Tell(news);
        return state;
    }

    private static void Tell(IReadOnlyList<ContractNews> news)
    {
        foreach (var item in news)
        {
            Recent.Add((item, RealSeconds));
            if (item.Kind == NewsKind.Offered) continue;
            string line = item.Kind switch
            {
                NewsKind.Completed => $"Contract complete: {item.Title}",
                NewsKind.Failed => $"Contract failed: {item.Title}",
                NewsKind.Accepted => $"Contract taken: {item.Title}",
                _ => $"{item.Title}: {item.Text}"
            };
            CampaignRuntime.Say(line);
            if (item.Kind is NewsKind.Completed or NewsKind.Failed or NewsKind.Objective) TimedAlert.CreateWarning(line);
        }
        if (Recent.Count > 50) Recent.RemoveRange(0, Recent.Count - 50);
    }

    /// <summary>A vessel as contracts see it now; <paramref name="others"/>, when given, are the vessels to measure the nearest against.</summary>
    internal static Sighting Sight(Vehicle vessel, CampaignState state, IReadOnlyList<Vehicle>? others = null)
    {
        var parent = vessel.Parent;
        var orbit = vessel.Orbit;
        double radius = parent.MeanRadius, altitude = vessel.GetPositionCce().Length() - radius;
        var situation = SituationOf(vessel, altitude);
        int seats = 0, crew = 0;
        foreach (var seat in vessel.Crew)
        {
            seats++;
            if (seat.AssignedKittenHash != KeyHash.Zero) crew++;
        }
        var where = ConditionsMonitor.Now(vessel);
        // The ground only matters near it: further up, the height above the mean radius stands for it.
        double ground = altitude;
        if (parent is Celestial surface && (altitude < TerrainBand || situation is FlightSituation.Landed or FlightSituation.Splashed or FlightSituation.Prelaunch))
        {
            var ccf = vessel.GetPositionCce().Transform(parent.GetCce2Cci()).Transform(parent.GetCci2Ccf(new UniverseTime(Universe.GetElapsedSeconds())));
            ground = altitude - surface.GetTerrainHeightFromDirCcf(ccf.Normalized());
        }
        double nearest = double.PositiveInfinity;
        if (others is not null)
        {
            var at = vessel.GetPositionEcl();
            foreach (var other in others)
                if (!ReferenceEquals(other, vessel)) nearest = Math.Min(nearest, (other.GetPositionEcl() - at).Length());
        }
        return new(vessel.Id, parent.Id, situation, altitude, vessel.GetSurfaceSpeed(), orbit.ApoapsisAltitude, orbit.PeriapsisAltitude,
            orbit.Inclination * RadiansToDegrees, orbit.Eccentricity, orbit.Period, crew, seats, ContractRules.LaunchedAt(state, vessel.Id))
        {
            Latitude = where.LatitudeDegrees,
            Longitude = where.LongitudeDegrees,
            TerrainAltitude = ground,
            BodyRadius = radius,
            MinorBody = parent is MinorBody,
            NearestVesselMeters = nearest,
            Members = state.Contracts.MembersOf(vessel.Id),
            Fitted = Fittings(vessel),
            Resources = Stocks(vessel)
        };
    }

    internal static FlightSituation SituationOf(Vehicle vessel, double altitude)
    {
        var parent = vessel.Parent;
        var orbit = vessel.Orbit;
        double air = Math.Max(0, parent.GetAtmosphereRadius() - parent.MeanRadius);
        double reach = parent is Celestial body ? body.SphereOfInfluence : double.PositiveInfinity;
        return ConditionsMonitor.ContactOf(vessel.Situation) switch
        {
            Contact.Landed => vessel.HasLaunched ? FlightSituation.Landed : FlightSituation.Prelaunch,
            Contact.Splashed => FlightSituation.Splashed,
            _ when altitude < air => FlightSituation.Flying,
            _ when orbit.Eccentricity >= 1 || orbit.Apoapsis > reach => FlightSituation.Escaping,
            _ when orbit.PeriapsisAltitude < air => FlightSituation.SubOrbital,
            _ => FlightSituation.Orbiting
        };
    }

    private const double TerrainBand = 30000;

    /// <summary>Part ids and <see cref="Fitting"/> tags, each with how many the vessel has.</summary>
    private static Dictionary<string, int> Fittings(Vehicle vessel)
    {
        var fitted = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string key, int count = 1) { if (count > 0) fitted[key] = fitted.GetValueOrDefault(key) + count; }
        foreach (var part in vessel.Parts.Parts)
        {
            Add(part.Template.Id);
            if (Tyres.IsWheel(part.Template.Id)) Add(Fitting.Wheels);
        }
        foreach (var port in vessel.Parts.Modules.Get<DockingPort>())
        {
            Add(Fitting.Ports);
            Add(port.Docked ? Fitting.DockedPorts : Fitting.FreePorts);
        }
        Add(Fitting.Power, vessel.Parts.Modules.Get<SolarPanel>().Length + vessel.Parts.Generators.Modules.Length);
        return fitted;
    }

    /// <summary>What a vessel holds of each KSP resource the mod knows (ResourceRuntime's materials), in KSP's units; electric charge in EC.</summary>
    private static Dictionary<string, Stock> Stocks(Vehicle vessel)
    {
        var stocks = new Dictionary<string, Stock>(StringComparer.Ordinal);
        foreach (var pair in vessel.Parts.Moles.ModulesAndStates)
            if (Materials.TryGetValue(pair.Module.SubstancePhase, out var material))
            {
                var held = stocks.GetValueOrDefault(material.Name);
                stocks[material.Name] = new(held.Amount + pair.State.Mass / material.Kg,
                    held.Capacity + pair.Module.GetStoredMass(pair.Module.ContainerVolume) / material.Kg);
            }
        double joules = CampaignRuntime.Content.JoulesPerEc, charge = 0, capacity = 0;
        foreach (var battery in vessel.Parts.Batteries.Modules)
        {
            capacity += battery.MaximumCapacity.Value();
            charge += vessel.Parts.Batteries.GetState(battery).Charge.Value();
        }
        if (capacity > 0 && joules > 0) stocks["ElectricCharge"] = new(charge / joules, capacity / joules);
        return stocks;
    }

    // Each phase of the game's substances that stands for a KSP resource, with that resource and its kilograms a unit.
    private static Dictionary<SubstancePhase, (string Name, double Kg)>? materials;
    private static Dictionary<SubstancePhase, (string Name, double Kg)> Materials
    {
        get
        {
            if (materials is not null) return materials;
            var found = new Dictionary<SubstancePhase, (string Name, double Kg)>(ReferenceEqualityComparer.Instance);
            foreach (var (name, material) in Resources.ResourceRuntime.Catalog.Materials)
                if (material.Kg > 0 && Resources.ResourceRuntime.Phase(name) is { } phase) found.TryAdd(phase, (name, material.Kg));
            return materials = found;
        }
    }
}
