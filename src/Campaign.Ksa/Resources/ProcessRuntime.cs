using System.Collections.Concurrent;
using Campaign.Core;
using Campaign.Core.Resources;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Resources;

/// <summary>
/// Kerbalism's processes on crew parts (content/crew/processes.json), at work on the game's own life support rather
/// than beside it. Every vessel with crew aboard runs them as jobs of its step
/// (<see cref="VesselWork"/>), for as many crew members as its seats serve, on power:
/// <list type="bullet">
/// <item>a scrubber takes the CO2 of the crew it serves: the game's canister count does not run down for them, and
/// its forecast stops counting down while the scrubber keeps up;</item>
/// <item>a water recycler gives back a share of the water they drink, into the vessel's water tanks, while there is
/// any water to drink.</item>
/// </list>
/// Without the file nothing is patched and the game's life support runs on its own.
/// </summary>
internal static class ProcessRuntime
{
    /// <summary>A vessel with crew, as last measured: crew aboard, seats, the part its power is drawn through.</summary>
    internal sealed record Crewed(int Crew, int Seats, Part Lead);

    private static readonly IReadOnlyDictionary<Vehicle, Crewed> None = new Dictionary<Vehicle, Crewed>();
    private static volatile IReadOnlyDictionary<Vehicle, Crewed> byVessel = None;
    // How each process did on each vessel's last step: share of what it was asked to serve, and why less.
    private static readonly ConcurrentDictionary<(Vehicle Vessel, int Process), (double Share, VesselWork.Short Why)> Done = new();

    [ThreadStatic] private static bool scrubbed;

    internal static ProcessSettings Settings { get; private set; } = ProcessSettings.None;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string path = Path.Combine(modDirectory, "crew", "processes.json");
        try { if (File.Exists(path)) Settings = ProcessSettings.Load(File.ReadAllText(path)); }
        catch (ContentException e) { Log.Error("[Processes] " + e.Message); }
        Log.Info(Settings.Enabled ? $"[Processes] {string.Join(", ", Settings.Processes.Select(p => p.Title))} on every crewed part." : "[Processes] no settings: none run.");
        if (!Settings.Enabled) return;
        VesselWork.Add(harmony, static vehicle => byVessel.ContainsKey(vehicle), Jobs);
        if (Settings.Processes.Any(p => p.Effect == CrewProcess.Scrubber))
            harmony.Patch(AccessTools.Method(typeof(LifeSupport), "Draw"),
                prefix: new HarmonyMethod(typeof(ProcessRuntime), nameof(BeforeDraw)), postfix: new HarmonyMethod(typeof(ProcessRuntime), nameof(AfterDraw)));
        harmony.Patch(AccessTools.Method(typeof(LifeSupport), nameof(LifeSupport.ComputeZoneForecasts)),
            prefix: new HarmonyMethod(typeof(ProcessRuntime), nameof(BeforeForecasts)), postfix: new HarmonyMethod(typeof(ProcessRuntime), nameof(AfterForecasts)));
        UI.PartLines.Add(Lines);
    }

    /// <summary>Main thread, at the safe point: the vessels with crew aboard.</summary>
    internal static void Refresh()
    {
        if (!Settings.Enabled || Universe.CurrentSystem is not { } system) return;
        Dictionary<Vehicle, Crewed>? found = null;
        foreach (var vehicle in system.All.OfType<Vehicle>())
        {
            if (vehicle.IsDisposed || vehicle is KittenEva) continue;
            var seats = vehicle.Crew;
            int crew = 0;
            Part? lead = null;
            foreach (var seat in seats)
                if (seat.AssignedKittenHash != KeyHash.Zero)
                {
                    crew++;
                    lead ??= seat.Parent.FullPart;
                }
            if (crew > 0) (found ??= new(ReferenceEqualityComparer.Instance))[vehicle] = new(crew, seats.Length, lead!);
        }
        byVessel = found ?? None;
    }

    internal static void Reset()
    {
        byVessel = None;
        Done.Clear();
    }

    /// <summary>Share of a vessel's crew a process served on its last step (0 to 1); 0 when it has none.</summary>
    internal static double Coverage(Vehicle vehicle, string effect)
    {
        if (!byVessel.TryGetValue(vehicle, out var crewed)) return 0;
        double covered = 0;
        for (int i = 0; i < Settings.Processes.Count; i++)
            if (Settings.Processes[i].Effect == effect && Done.TryGetValue((vehicle, i), out var done))
                covered += done.Share * Settings.Served(crewed.Seats, crewed.Crew) / crewed.Crew;
        return Math.Min(covered, 1);
    }

    // ---- Vessel steps (worker threads) -------------------------------------------------------------------------

    private static readonly Dictionary<string, double> Nothing = [];

    private static void Jobs(Vehicle vehicle, CampaignState state, List<VesselWork.Job> jobs)
    {
        if (!byVessel.TryGetValue(vehicle, out var crewed)) return;
        double served = Settings.Served(crewed.Seats, crewed.Crew), joulesPerEc = CampaignRuntime.Content.JoulesPerEc;
        for (int i = 0; i < Settings.Processes.Count; i++)
        {
            var process = Settings.Processes[i];
            int index = i;
            var outOf = process.Effect == CrewProcess.WaterRecycler
                ? new Dictionary<string, double> { [Water] = process.Recovery * LifeSupport.WATER_PER_DAY / 86400.0 * served }
                : Nothing;
            jobs.Add(new(crewed.Lead, Nothing, outOf, 1, process.EcPerCrew * served * joulesPerEc,
                (share, why) => Done[(vehicle, index)] = (share, why), process.Effect == CrewProcess.WaterRecycler ? [Water] : null));
        }
    }

    private const string Water = "H2O(l)";

    // The scrubbers take the CO2 of the crew they serve: what the game is about to count against its canisters for
    // them this step is taken off first (their power is as of the last step: the step is solved after this one).
    private static void BeforeDraw(Habitat lead, ref LifeSupportState state, double deltaTime, OutsideAir outside)
    {
        scrubbed = false;
        if (outside == OutsideAir.Breathable || VesselWork.Current is not { } vehicle || lead.Zone is not { } zone) return;
        double covered = Coverage(vehicle, CrewProcess.Scrubber);
        if (covered <= 0) return;
        state.CanisterUsedKittenDays -= covered * zone.CountKittens() * deltaTime / 86400.0;
        scrubbed = covered >= 1 - 1e-9;
    }

    private static void AfterDraw(ref LifeSupportState state)
    {
        if (!scrubbed) return;
        scrubbed = false;
        state.CanisterUsedKittenDays = Math.Max(0, state.CanisterUsedKittenDays);
        state.IsScrubberShort = false;
    }

    // The game's forecast (and the crew's condition, which follows it): canisters last as long as the scrubbers leave
    // them to, and water as long as the recyclers stretch it.
    private static void BeforeForecasts(List<LifeSupportForecast> results, out int __state) => __state = results.Count;

    private static void AfterForecasts(PartTree tree, List<LifeSupportForecast> results, int __state)
    {
        if (tree.OwningVehicle is not { } vehicle || !byVessel.ContainsKey(vehicle)) return;
        double scrubber = Coverage(vehicle, CrewProcess.Scrubber);
        double recycled = Settings.Processes.Where(p => p.Effect == CrewProcess.WaterRecycler).Select(p => p.Recovery).DefaultIfEmpty(0).Max()
            * Coverage(vehicle, CrewProcess.WaterRecycler);
        if (scrubber <= 0 && recycled <= 0) return;
        for (int i = __state; i < results.Count; i++)
        {
            var f = results[i];
            if (f.Kittens <= 0 || f.IsSuit) continue;
            double canisters = scrubber >= 1 - 1e-9 ? 1e9 : f.ScrubberKittenDays / (1 - scrubber);  // kitten-days: some 2.7 million years for one
            results[i] = new LifeSupportForecast(f.Kittens, f.AirMass, (float)(f.WaterMass / (1 - recycled)), f.Meals, canisters, f.AssumesAllSeats, f.Outside, f.IsSuit)
            {
                Zone = f.Zone,
                CrewedZones = f.CrewedZones
            };
        }
    }

    // ---- Part window -------------------------------------------------------------------------------------------

    /// <summary>On the crewed part the vessel's power goes through: each process, the crew it serves and how it does.</summary>
    private static IEnumerable<UI.PartLine> Lines(Part part, Vehicle vehicle)
    {
        if (!byVessel.TryGetValue(vehicle, out var crewed) || !ReferenceEquals(crewed.Lead, part)) yield break;
        double served = Settings.Served(crewed.Seats, crewed.Crew);
        for (int i = 0; i < Settings.Processes.Count; i++)
        {
            var process = Settings.Processes[i];
            string how = !Done.TryGetValue((vehicle, i), out var done) ? "starting"
                : done.Share >= 0.999 ? $"{served:0.#} of {crewed.Crew} crew, {process.EcPerCrew * served:0.###} EC/s"
                : done.Share > 0 ? $"{done.Share:0%} load"
                : done.Why switch { VesselWork.Short.Full => "water tanks full", VesselWork.Short.Empty => "no water", _ => "no power" };
            yield return new($"{process.Title}: {how}");
        }
    }
}
