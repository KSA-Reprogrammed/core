using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Campaign.Core;
using Campaign.Core.Crew;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Crew;

/// <summary>
/// Kerbalism's stress in the game (content/crew/stress.json). Every crew member aboard a vessel
/// runs stress up at the rate of their quarters: living space (Kerbalism's volume of each cabin where the install
/// gives one, <c>ported/&lt;mod&gt;/habitats.json</c> by tools/port_kerbalism_habitats.py, else the game's), pressure,
/// comforts. Worked out at each safe point over the time since the last, exactly (<see cref="StressRules"/>), so far
/// vessels and warp give what real time would; a step never runs past the next danger level or breakdown, and warp
/// drops to 1 on it. Back home (aboard nothing, or living at a colony) a crew member is rested, as Kerbalism's
/// recovery. A crew member out on a walk keeps their stress as it was until they are back aboard.
/// Without the file nobody is stressed. Works in a sandbox too: courage and stupidity come from the crew records when
/// there are some.
/// </summary>
internal static class StressRuntime
{
    private sealed record Cabin(double? Volume, bool Pressurized = true, string[]? Comforts = null);

    private const int EveryMilliseconds = 250;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static Dictionary<string, Cabin> cabins = [];
    private static IReadOnlyDictionary<Vehicle, Quarters> quarters = new Dictionary<Vehicle, Quarters>();
    private static double next = double.PositiveInfinity;

    internal static StressSettings Settings { get; private set; } = StressSettings.None;

    /// <summary>Warp stops made for stress (proofs).</summary>
    internal static int Stops { get; private set; }

    /// <summary>Breakdowns told, as (crew member, kind), oldest first (proofs).</summary>
    internal static List<(string Name, string Kind)> Told { get; } = [];

    internal static bool Active => Settings.Enabled && CampaignRuntime.State is not null;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string path = Path.Combine(modDirectory, "crew", "stress.json");
        try { if (File.Exists(path)) Settings = StressSettings.Load(File.ReadAllText(path)); }
        catch (ContentException e) { Log.Error("[Stress] " + e.Message); }
        string ported = Path.Combine(modDirectory, "ported");
        if (Settings.Enabled && Directory.Exists(ported))
            foreach (string file in Directory.GetFiles(ported, "habitats.json", SearchOption.AllDirectories))
                try
                {
                    foreach (var (id, cabin) in JsonSerializer.Deserialize<Dictionary<string, Cabin>>(File.ReadAllText(file), Json) ?? []) cabins[id] = cabin;
                }
                catch (Exception e) when (e is JsonException or IOException) { Log.Error($"[Stress] {file} is not readable ({e.Message}); the game's cabins are used."); }
        Log.Info(Settings.Enabled ? $"[Stress] on; Kerbalism cabins for {cabins.Count} part(s)." : "[Stress] no settings: nobody is stressed.");
        if (!Settings.Enabled) return;
        Resources.VesselWork.Hook(harmony);  // a "wrong valve" breakdown lets go through the vessel's step
        UI.PartLines.Add(Lines);
    }

    internal static void Reset()
    {
        quarters = new Dictionary<Vehicle, Quarters>();
        next = double.PositiveInfinity;
    }

    /// <summary>The quarters a vessel's crew had at the last safe point, if it has crew.</summary>
    internal static Quarters? QuartersOf(Vehicle vehicle) => quarters.GetValueOrDefault(vehicle);

    /// <summary>Main thread, after each simulation step and before the queued commands are applied.</summary>
    internal static void Tick()
    {
        if (!Active || CampaignRuntime.State is not { } state || Universe.CurrentSystem is not { } system || Universe.KittenRoster is not { } roster) return;
        double now = Universe.GetElapsedSeconds();
        // A step never runs past the next danger level or breakdown; the one planned to reach it is not a warped one.
        if (next > now && double.IsFinite(next)) Universe.LimitNextStep(new UniverseTime(next));
        if (Universe.GetNextSimStep().NextTime.Seconds() >= next - 1e-6 && Universe.GetSimulationSpeed() > 1)
            Universe.SetSimulationSpeed(1, alert: false);
        if (now < next && Clock.ElapsedMilliseconds < EveryMilliseconds) return;
        Clock.Restart();

        var content = CampaignRuntime.Content;
        // A year is the home body's, as in Kerbalism's calendar.
        var settings = system.HomeBody is Celestial { Orbit.Period: > 0 and var year } ? Settings with { YearSeconds = year } : Settings;
        var found = new Dictionary<Vehicle, Quarters>(ReferenceEqualityComparer.Instance);
        var stress = state.Stress.ToBuilder();
        var aboard = new HashSet<string>(StringComparer.Ordinal);
        var happened = new List<StressHappening>();
        double soonest = double.PositiveInfinity;
        foreach (var vehicle in system.All.OfType<Vehicle>())
        {
            if (vehicle.IsDisposed) continue;
            if (vehicle is KittenEva) { aboard.Add(vehicle.Id); continue; }  // out on a walk: held as it was
            var names = new List<string>();
            foreach (var seat in vehicle.Crew)
                if (seat.AssignedKittenHash != KeyHash.Zero && roster.Find(seat.AssignedKittenHash) is { Kia: false } kitten) names.Add(kitten.Name);
            if (names.Count == 0) continue;
            var q = found[vehicle] = Measure(vehicle, names.Count, state, content, now);
            foreach (string name in names)
            {
                aboard.Add(name);
                var temper = TemperOf(name, state, content);
                double rate = StressRules.Rate(settings, q, temper);
                var before = stress.GetValueOrDefault(name) ?? new StressState(0, 0, 0, now);
                happened.Clear();
                var after = stress[name] = StressRules.Advance(settings, before, rate, temper.Stupidity, name, now, happened);
                foreach (var happening in happened) Tell(vehicle, name, happening, state);
                soonest = Math.Min(soonest, StressRules.NextStop(settings, after, rate, temper.Stupidity, name));
            }
        }
        // Home again, or living at a colony: rested, as Kerbalism's recovery.
        foreach (string name in stress.Keys.Where(n => !aboard.Contains(n)).ToList()) stress.Remove(name);
        quarters = found;
        next = soonest;
        // Applied where nothing else changed a crew member's stress since it was read.
        var from = state.Stress;
        var result = stress.ToImmutable();
        CampaignRuntime.Enqueue(s =>
        {
            var merged = s.Stress.ToBuilder();
            foreach (var name in from.Keys.Union(result.Keys))
                if (Equals(s.Stress.GetValueOrDefault(name), from.GetValueOrDefault(name)))
                {
                    if (result.TryGetValue(name, out var now)) merged[name] = now;
                    else merged.Remove(name);
                }
            return new(s with { Stress = merged.ToImmutable() }, null);
        });
    }

    private static Quarters Measure(Vehicle vehicle, int crew, CampaignState state, CampaignContent content, double now)
    {
        // One cabin a part: Kerbalism's volume for it where the install gives one, else the game's habitable volume.
        var native = new Dictionary<Part, double>(ReferenceEqualityComparer.Instance);
        foreach (var habitat in vehicle.Parts.Modules.Get<KSA.Habitat>())
            native[habitat.Parent.FullPart] = native.GetValueOrDefault(habitat.Parent.FullPart) + habitat.HabitableVolume;
        double volume = 0, sealedVolume = 0;
        var comforts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (part, own) in native)
        {
            var cabin = cabins.GetValueOrDefault(part.Template.Id);
            double v = cabin?.Volume ?? own;
            volume += v;
            if (cabin?.Pressurized != false) sealedVolume += v;
            foreach (string c in cabin?.Comforts ?? []) comforts.Add(c);
        }
        bool landed = ConditionsMonitor.ContactOf(vehicle.Situation) != Contact.None;
        double power = Relays.SignalPower(vehicle);
        bool linked = state.LinkOverride switch
        {
            LinkOverride.Linked => true,
            LinkOverride.Blocked => false,
            _ => power > 0 && LinkRules.Strength(Relays.Settings, power, Relays.Link(vehicle, now, power)) > 0
        };
        return new(crew, volume, volume > 0 ? sealedVolume / volume : 1, landed, linked, comforts);
    }

    internal static Temper TemperOf(string name, CampaignState state, CampaignContent content) =>
        state.Crew.Find(name) is { } kerbal
            ? new(kerbal.Courage, kerbal.Stupidity, content.Crew.Enabled ? CrewRules.Level(kerbal, state, content) : 0)
            : new(0.5, 0.5, 0);

    // ---- What stress does --------------------------------------------------------------------------------------

    private static void Tell(Vehicle vehicle, string name, StressHappening happening, CampaignState state)
    {
        switch (happening.Kind)
        {
            case StressEvent.Warning:
                TimedAlert.CreateWarning($"{name} ({vehicle.Id}) is feeling the strain.", 8);
                break;
            case StressEvent.Danger:
                TimedAlert.CreateWarning($"{name} ({vehicle.Id}) is close to breaking down.", 10);
                Stop();
                break;
            case StressEvent.Breakdown:
                Breakdown(vehicle, name, happening.At, state);
                Stop();
                break;
        }
    }

    private static void Stop()
    {
        if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, alert: false);
        Stops++;
    }

    private static readonly string[] Supplies = ["O2(g)", "H2O(l)"];

    // Kerbalism's breakdown: mumbling, pressing buttons (the vessel's science data lost) or the
    // wrong valve (a share of a supply lost), one of those that can happen; reputation lost in a career. Which one is
    // drawn from the name and the count, as the breakdown itself.
    private static void Breakdown(Vehicle vehicle, string name, double at, CampaignState state)
    {
        uint draw = StressRules.Hash32(name + "@" + at.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        var data = EquipmentIndex.ByVessel.TryGetValue(vehicle, out var parts)
            ? parts.Select(p => p.Key).Where(k => state.Equipment.TryGetValue(k, out var e) && e.HoldsData).ToArray() : [];
        string[] kinds = data.Length > 0 ? ["mumbling", "fat finger", "wrong valve"] : ["mumbling", "wrong valve"];
        string kind = kinds[draw % (uint)kinds.Length];
        string what;
        switch (kind)
        {
            case "fat finger":
                CampaignRuntime.Enqueue(s => new(StressRules.LoseData(s, data), null));
                what = "is pressing buttons at random: the science data aboard is lost";
                break;
            case "wrong valve":
                string supply = Supplies[(draw >> 8) % (uint)Supplies.Length];
                Resources.VesselWork.Vent(vehicle, supply, Settings.ValveLoss);
                what = $"opened the wrong valve: {Settings.ValveLoss:0%} of the {Colonies.ColonyRuntime.Label(supply)} is lost";
                break;
            default:
                what = "has been in space too long, and mumbles";
                break;
        }
        if (state.Mode == CampaignMode.Campaign && Settings.BreakdownReputation > 0)
            CampaignRuntime.Enqueue(s => new(s with { Reputation = s.Reputation - Settings.BreakdownReputation }, null));
        Told.Add((name, kind));
        TimedAlert.CreateWarning($"{name} ({vehicle.Id}) breaks down: {what}.", 12);
    }

    // ---- Part window -------------------------------------------------------------------------------------------

    /// <summary>On a crewed part: each crew member seated there, their stress and radiation dose; on the first, the quarters.</summary>
    private static IEnumerable<UI.PartLine> Lines(Part part, Vehicle vehicle)
    {
        var lines = new List<UI.PartLine>();
        if (CampaignRuntime.State is not { } state || Universe.KittenRoster is not { } roster) return lines;
        Part? lead = null;
        bool told = false;
        foreach (var seat in vehicle.Crew)
        {
            if (seat.AssignedKittenHash == KeyHash.Zero || roster.Find(seat.AssignedKittenHash) is not { } kitten) continue;
            lead ??= seat.Parent.FullPart;
            if (!ReferenceEquals(seat.Parent.FullPart, part)) continue;
            if (!told && ReferenceEquals(lead, part) && quarters.GetValueOrDefault(vehicle) is { } q)
            {
                var comforts = StressRules.ComfortsOf(q).ToList();
                lines.Add(new($"Quarters: {q.Volume / Math.Max(1, q.Crew):0.#} m3 a head, comfort {StressRules.Comfort(Settings, q):0%}"
                    + (comforts.Count > 0 ? $" ({string.Join(", ", comforts)})" : "") + (q.Pressurized >= Settings.PressurizedShare ? "" : ", unpressurized")));
                told = true;
            }
            double level = state.Stress.GetValueOrDefault(kitten.Name)?.Level ?? 0;
            string band = level >= Settings.Danger ? " (danger)" : level >= Settings.Warning ? " (strained)" : "";
            lines.Add(new($"{kitten.Name}: stress {level / Settings.Breakdown:0%}{band}, dose {kitten.AcuteDose.Value() * 1000:0.#} mSv"));
        }
        return lines;
    }
}
