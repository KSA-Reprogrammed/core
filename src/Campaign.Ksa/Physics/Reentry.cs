using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Xml.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Re-entry heating for ported KSP parts. The game has none: nothing gets hot coming back from orbit, and a KSP
/// heat shield has nothing to do. This is a plain model of it, kept in one piece so that it can go the day the
/// game brings its own.
/// <para>
/// The air heats what meets it: the faster and the denser, the more (the convective heating of a blunt nose, as
/// the square root of the density and the cube of the speed, eased by the width of what meets the flow). A part
/// in the wind shadow of another, or shut inside a closed bay, fairing or worn engine shroud, stays cool. A hot
/// part settles in a few seconds at the temperature where it radiates what it takes in, and fails, as the game
/// makes a part fail in a crash, above the temperature KSP gives it (<c>ported/&lt;mod&gt;/heat.json</c>, written
/// by tools/port_ksp_parts.py; unlisted stock parts take matching defaults, with finite ablator on stock heat
/// shields). A heat shield spends its ablator while its ablative face meets the flow; once spent it stops ablating
/// and heats up to its own failure limit rather than turning transparent. Remaining ablator is persisted in saves.
/// </para>
/// </summary>
internal static class Reentry
{
    internal static readonly XName SaveElement = XName.Get("Reentry", "urn:ksa-science-campaign:1");

    private sealed record Limit(double Max, double Ablator = 0);
    private readonly record struct SavedAblator(string VesselId, uint LocalInstanceId, double AblatorKg);

    /// <summary>One part's surface: how hot, how hot it may get, and the ablator it has left of what it had.</summary>
    private sealed class Skin
    {
        internal double Kelvin = Cool;
        internal required double Max;
        internal double AblatorKg, AblatorFull;
    }

    /// <summary>What the player is shown of a vehicle's heating.</summary>
    internal readonly record struct Reading(double FluxWm2, string Hottest, double Kelvin, double MaxKelvin, double AblatorLeft);

    private sealed class PublishedReading(Reading value)
    {
        internal readonly Reading Value = value;
    }

    private sealed class Watch
    {
        internal int PartCount = -1;
        internal Part[] Parts = [];
        internal Skin?[] Skins = [];
        internal int[] Mate = [];   // For the half of a fairing, where the other half is in Parts; else -1.
        internal bool[] Internal = [], Shroud = [], ShroudAttached = [], Animated = [], Open = [];
        internal double[] Along = [], Across = [];
        internal double3[] Centre = [], Half = [];
        internal double Since;
        internal bool Warm;
        internal volatile PublishedReading? Reading;
    }

    // Convective heating at the nose of a blunt body in air (Sutton and Graves): W/m2 = this * sqrt(density / nose
    // radius in m) * speed^3, SI units.
    private const double SuttonGraves = 1.7415e-4;
    private const double Sigma = 5.670374e-8, Emissivity = 0.85;
    // Air brought to rest warms by speed^2 / (2 * this), J/(kg K): no surface gets hotter than that. The nose law
    // above is a hypersonic one and, alone, would burn fins off a rocket climbing through Mach 1.
    private const double HeatCapacity = 1005;
    // Seconds a surface takes to follow the heating; the model looks at a vehicle this often.
    private const double Lag = 5, Beat = 0.1;
    // Below this (W/m2, a surface that would settle near 450 K) a cool vehicle is not looked at.
    private const double Faint = 2000;
    // What reaches a part in the wake of another, as a share of the full heating.
    private const double Wake = 0.02;
    private const double Cool = 290;
    // An ablator chars from this temperature on (each kilogram carries the physics profile's heat of ablation away).
    // While any is left the shield keeps under this share of the temperature it fails at.
    private const double Chars = 800, Shielded = 0.9;

    // Minimum cosine between a heat shield's ablative face (-X in part frame) and travel direction to ablate.
    private const double AblatorFacing = 0.25;

    private static readonly Dictionary<string, Limit> Limits = [];
    private static readonly ConditionalWeakTable<Part, Skin> Skins = [];
    private static readonly ConditionalWeakTable<PartTree, Watch> Watches = [];
    private static readonly ConditionalWeakTable<UniverseData, SavedAblator[]> Saved = [];

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        foreach (string file in Directory.GetFiles(ported, "heat.json", SearchOption.AllDirectories))
            foreach (var (part, limit) in JsonSerializer.Deserialize<Dictionary<string, Limit>>(File.ReadAllText(file)) ?? [])
                if (limit.Max > 0) Limits[part] = limit;
        if (Limits.Count == 0) return;
        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)),
            postfix: new HarmonyMethod(typeof(Reentry), nameof(AfterModules)));
        Log.Info($"re-entry heating: {Limits.Count} ported part(s) can overheat, {Limits.Values.Count(limit => limit.Ablator > 0)} of them heat shields.");
    }

    /// <summary>The heating of a vehicle as last worked out; false for one that has not been warm.</summary>
    internal static bool TryRead(Vehicle vehicle, out Reading reading)
    {
        bool known = Watches.TryGetValue(vehicle.Parts, out var watch);
        reading = known && watch!.Reading is { } published ? published.Value : default;
        return known;
    }

    // Worker thread, once per step of a vehicle's modules.
    private static void AfterModules(VehicleUpdateState __instance, SimStep step)
    {
        if (__instance.IsKitten || step.DeltaTime <= 0 || __instance.ReadOnlyVehicle.Parts is not { Root: not null } tree) return;
        var states = __instance.GetReadOnlyStates();
        var wind = states.ComputeAirVelocityBody();
        var flow = new double3(wind.X, wind.Y, wind.Z);
        double speed = flow.Length(), density = states.Environment.AtmosphericDensity;
        var heating = Physics.PhysicsRuntime.Active.Reentry;
        double flux = SuttonGraves * heating.HeatingMultiplier * Math.Sqrt(density) * speed * speed * speed;  // At a nose one metre in radius.
        bool known = Watches.TryGetValue(tree, out var watch);
        if (flux < Faint && !(known && watch!.Warm))
        {
            if (known) watch!.Reading = null;
            return;
        }
        watch ??= Watches.GetValue(tree, static _ => new Watch());
        watch.Since += step.DeltaTime;
        if (watch.Since < Beat) return;
        double seconds = watch.Since;
        watch.Since = 0;
        if (watch.PartCount != tree.Count) Survey(watch, tree);

        // Where every part stands in the flow: how far ahead its middle is, and how wide it is across.
        var ahead = speed > 1 ? flow / speed : double3.UnitX;
        var parts = watch.Parts;
        for (int i = 0; i < parts.Length; i++)
        {
            watch.Open[i] = watch.Animated[i] && PartAnimations.DeploymentOf(parts[i]) != KeyframeAnimationModule.DeploymentState.Retracted;
            var (low, high) = parts[i].BoundingBoxVehicleAsmb;
            Stand(i, low, high);
        }
        for (int i = 0; i < parts.Length; i++)
        {
            int mate = watch.Mate[i];
            if (mate <= i) continue;
            var low = double3.Min(watch.Centre[i] - watch.Half[i], watch.Centre[mate] - watch.Half[mate]);
            var high = double3.Max(watch.Centre[i] + watch.Half[i], watch.Centre[mate] + watch.Half[mate]);
            Stand(i, low, high);
            Stand(mate, low, high);
        }

        void Stand(int i, double3 low, double3 high)
        {
            var half = watch.Half[i] = (high - low) / 2;
            watch.Centre[i] = (high + low) / 2;
            watch.Along[i] = double3.Dot(watch.Centre[i], ahead);
            watch.Across[i] = Math.Sqrt((half.X * half.X * (1 - ahead.X * ahead.X) + half.Y * half.Y * (1 - ahead.Y * ahead.Y) + half.Z * half.Z * (1 - ahead.Z * ahead.Z)) / 2);
        }

        double sink = Math.Max(states.Environment.AtmosphericTemperature, 200);
        double sunk = sink * sink * sink * sink, stagnation = sink + speed * speed / (2 * HeatCapacity);
        double share = 1 - Math.Exp(-seconds / Lag);
        List<Part>? failed = null;
        bool warm = false;
        double worst = 0, ablator = 0, ablatorFull = 0;
        var reading = new Reading(flux, "", Cool, 0, -1);
        for (int i = 0; i < parts.Length; i++)
        {
            if (watch.Skins[i] is not { } skin) continue;
            bool bare = Bare(watch, i, ahead);
            double nose = Math.Max(watch.Across[i], 0.1);
            double taken = bare ? flux / Math.Sqrt(nose) : Wake * flux;
            double settles = Math.Min(Math.Sqrt(Math.Sqrt(taken / (Emissivity * Sigma) + sunk)), stagnation);
            if (skin.AblatorKg > 0 && bare && settles > Chars
                && double3.Dot(-double3.UnitX.Transform(parts[i].Asmb2VehicleAsmb), ahead) > AblatorFacing)
            {
                skin.AblatorKg = Math.Max(0, skin.AblatorKg - taken * Math.PI * nose * nose * seconds / heating.HeatOfAblation);
                settles = Math.Min(settles, Shielded * skin.Max);
            }
            skin.Kelvin += (settles - skin.Kelvin) * share;
            warm |= skin.Kelvin > Cool + 60;
            ablator += skin.AblatorKg;
            ablatorFull += skin.AblatorFull;
            if (skin.Kelvin / skin.Max > worst)
            {
                worst = skin.Kelvin / skin.Max;
                reading = reading with { Hottest = parts[i].DisplayName, Kelvin = skin.Kelvin, MaxKelvin = skin.Max };
            }
            if (skin.Kelvin > skin.Max && !watch.Internal[i]) (failed ??= []).Add(parts[i]);
        }
        watch.Warm = warm;
        watch.Reading = new PublishedReading(reading with { AblatorLeft = ablatorFull > 0 ? ablator / ablatorFull : -1 });

        // A part past what it stands fails as the game makes parts fail in a crash: it blows, and what hung on it
        // comes away.
        if (failed is null || __instance.DestructionEvent is not null || __instance.PartFailureEvent is not null) return;
        Log.Info($"re-entry heating: {__instance.ReadOnlyVehicle.Id} loses {string.Join(", ", failed.Select(part => part.DisplayName))} at {flux / 1000:0} kW/m2.");
        __instance.PartFailureEvent = new PartFailureEvent { FailedParts = failed, DestroyWholeVehicle = PartFailure.TrippedTheFragmentGuard(failed.Count, tree.Count) };
    }

    private static void Survey(Watch watch, PartTree tree)
    {
        var parts = new List<Part>();
        var all = new PartTreeIterator(tree.Root);
        while (all.GetNextNode() is { } part) parts.Add(part);
        watch.PartCount = tree.Count;
        watch.Parts = [.. parts];
        watch.Skins = [.. parts.Select(part => LimitFor(part) is { } limit
            ? Skins.GetValue(part, _ => new Skin { Max = limit.Max, AblatorKg = limit.Ablator, AblatorFull = limit.Ablator }) : null)];
        watch.Mate = [.. parts.Select(part => Fairings.IsShell(part)
            ? parts.FindIndex(other => other != part && other.TreeParent == part.TreeParent && Fairings.IsShell(other)) : -1)];
        watch.Internal = [.. parts.Select(part => part.IsAttachedInternal)];
        watch.Shroud = [.. parts.Select(Shrouds.IsShroud)];
        watch.ShroudAttached = [.. parts.Select((part, i) => watch.Shroud[i] && Shrouds.IsWorn(part, watch.Parts))];
        watch.Animated = [.. parts.Select((part, i) => !watch.Shroud[i] && !Fairings.IsShell(part)
            && !(watch.Skins[i]?.AblatorFull > 0) && !part.Template.Id.Contains("HeatShield", StringComparison.OrdinalIgnoreCase)
            && PartAnimations.DeploymentOf(part) is not null)];
        watch.Open = new bool[parts.Count];
        watch.Along = new double[parts.Count];
        watch.Across = new double[parts.Count];
        watch.Centre = new double3[parts.Count];
        watch.Half = new double3[parts.Count];
    }

    private static Limit? LimitFor(Part part)
    {
        if (part.IsAttachedInternal || Shrouds.IsShroud(part)) return null;
        string id = part.Template.Id;
        if (Limits.TryGetValue(id, out var limit)) return limit;
        if (id.StartsWith("CoreThermalA_", StringComparison.Ordinal))
        {
            var (lo, hi) = part.BoundingBoxPartAsmb;
            double width = Math.Max(hi.Y - lo.Y, hi.Z - lo.Z);
            if (!(width > 0.2)) width = 2.5;
            return new Limit(3300, Math.Clamp(Math.Round(128 * width * width / 50) * 50, 50, 2400));
        }
        if (id.StartsWith("CoreCommand", StringComparison.Ordinal) || id.StartsWith("CoreFairing", StringComparison.Ordinal))
            return new Limit(2400);
        return new Limit(2000);
    }

    /// <summary>The flow reaches this part: none stands ahead of it wide enough to shade it, and none encloses it.
    /// Open bays and detached engine shrouds do not shield; depleted heat shields remain opaque until they fail.</summary>
    private static bool Bare(Watch watch, int index, double3 ahead)
    {
        for (int other = 0; other < watch.Parts.Length; other++)
        {
            if (other == index || watch.Internal[other]) continue;
            var apart = watch.Centre[index] - watch.Centre[other];
            var room = watch.Half[other] - watch.Half[index];
            if (watch.Shroud[other])
            {
                if (!watch.ShroudAttached[other]) continue;
                if (Shrouds.Covers(watch.Parts[other], watch.Parts[index])) return false;
                if (room.X > 0.03 && room.Y > 0.03 && room.Z > 0.03
                    && Math.Abs(apart.X) <= room.X && Math.Abs(apart.Y) <= room.Y && Math.Abs(apart.Z) <= room.Z)
                    return false;
                continue;
            }
            if (watch.Open[other])
            {
                if (Math.Abs(apart.X) <= watch.Half[other].X && Math.Abs(apart.Y) <= watch.Half[other].Y && Math.Abs(apart.Z) <= watch.Half[other].Z)
                    continue;
            }
            else if (room.X > 0.03 && room.Y > 0.03 && room.Z > 0.03
                && Math.Abs(apart.X) <= room.X && Math.Abs(apart.Y) <= room.Y && Math.Abs(apart.Z) <= room.Z)
                return false;
            if (watch.Along[other] <= watch.Along[index]) continue;
            double aside = (apart - double3.Dot(apart, ahead) * ahead).Length();
            if (aside + watch.Across[index] <= 1.05 * watch.Across[other] + 0.05) return false;
        }
        return true;
    }

    /// <summary>Snapshots spent ablator for every heat shield in the current universe onto the native save being written.</summary>
    internal static void Capture(UniverseData native)
    {
        var runtime = new Dictionary<uint, double>();
        if (Universe.CurrentSystem is { } system)
            foreach (var vessel in system.All.OfType<Vehicle>())
                foreach (var part in vessel.Parts.Parts)
                    if (!part.IsSubPart && Skins.TryGetValue(part, out var skin) && skin.AblatorFull > 0 && skin.AblatorKg < skin.AblatorFull)
                        runtime[part.InstanceId] = skin.AblatorKg;
        if (runtime.Count == 0) { Saved.Remove(native); return; }
        var entries = new List<SavedAblator>();
        foreach (var (vesselId, savedPart) in SavedParts(native))
            if (runtime.TryGetValue(savedPart.GlobalInstanceId, out double kg))
                entries.Add(new(vesselId, savedPart.LocalInstanceId, kg));
        if (entries.Count > 0) Saved.AddOrUpdate(native, [.. entries]);
        else Saved.Remove(native);
    }

    /// <summary>Serializes the captured ablator snapshot for <paramref name="native"/>, or null when all shields are whole.</summary>
    internal static XElement? ToXml(UniverseData native)
    {
        if (!Saved.TryGetValue(native, out var entries) || entries.Length == 0) return null;
        return new XElement(SaveElement, entries.Select(e => new XElement("Ablator",
            new XAttribute("v", e.VesselId),
            new XAttribute("p", e.LocalInstanceId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("kg", e.AblatorKg.ToString("R", CultureInfo.InvariantCulture)))));
    }

    /// <summary>Attaches persisted ablator entries read from <c>universe.xml</c> to the loaded native snapshot.</summary>
    internal static void FromXml(UniverseData native, XElement? element)
    {
        if (element is null) { Saved.Remove(native); return; }
        var entries = new List<SavedAblator>();
        foreach (var child in element.Elements("Ablator"))
        {
            string? vesselId = (string?)child.Attribute("v");
            if (string.IsNullOrEmpty(vesselId)
                || !uint.TryParse((string?)child.Attribute("p"), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint localId)
                || !double.TryParse((string?)child.Attribute("kg"), NumberStyles.Float, CultureInfo.InvariantCulture, out double kg)
                || !double.IsFinite(kg) || kg < 0) continue;
            entries.Add(new(vesselId, localId, kg));
        }
        if (entries.Count > 0) Saved.AddOrUpdate(native, [.. entries]);
        else Saved.Remove(native);
    }

    /// <summary>Restores saved ablator onto recreated parts right after <see cref="Universe.DeserializeSave"/>.</summary>
    internal static void Restore(UniverseData native)
    {
        if (!Saved.TryGetValue(native, out var entries) || entries.Length == 0 || Universe.CurrentSystem is not { } system) return;
        var wanted = new Dictionary<(string VesselId, uint LocalInstanceId), double>(entries.Length);
        foreach (var entry in entries) wanted[(entry.VesselId, entry.LocalInstanceId)] = entry.AblatorKg;
        var runtime = new Dictionary<uint, Part>();
        foreach (var vessel in system.All.OfType<Vehicle>())
            foreach (var part in vessel.Parts.Parts)
                if (!part.IsSubPart) runtime[part.InstanceId] = part;
        foreach (var (vesselId, savedPart) in SavedParts(native))
        {
            if (!wanted.TryGetValue((vesselId, savedPart.LocalInstanceId), out double kg)
                || !runtime.TryGetValue(savedPart.GlobalInstanceId, out var part)
                || LimitFor(part) is not { Ablator: > 0 } limit) continue;
            var skin = Skins.GetValue(part, _ => new Skin { Max = limit.Max, AblatorKg = limit.Ablator, AblatorFull = limit.Ablator });
            skin.AblatorKg = Math.Clamp(kg, 0, skin.AblatorFull);
        }
    }

    private static IEnumerable<(string VesselId, PartInstance Part)> SavedParts(UniverseData native)
    {
        foreach (var system in native.CelestialSystems)
            foreach (var vessel in system.Vehicles)
                if (vessel.RootPartInstance is { } root)
                {
                    var stack = new Stack<PartInstance>();
                    stack.Push(root);
                    while (stack.Count > 0)
                    {
                        var part = stack.Pop();
                        yield return (vessel.Id, part);
                        if (part.Children is null) continue;
                        foreach (var child in part.Children) stack.Push(child);
                    }
                }
    }
}
