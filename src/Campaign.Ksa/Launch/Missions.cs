using System.Reflection;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

internal enum MissionEnd { Recovered, Destroyed, NoControl }

/// <summary>One line of a debrief's science: what was measured, where, and what it brought.</summary>
internal readonly record struct ScienceLine(string Title, string Place, double Science);

/// <summary>
/// What a flight came to, for its debrief (<see cref="UI.Debrief"/>). Science, pay and reputation are the career's
/// change since the vessel was first flown, so data sent home on the way counts with what was carried back.
/// <c>Crew</c> is who was aboard when a vessel was lost (empty for a recovery).
/// </summary>
internal sealed record MissionReport(MissionEnd End, string Vessel, string Where, FlightLog? Log,
    IReadOnlyList<ScienceLine> Science, double ScienceTotal, double Refund, double Share, double SciencePay,
    double Cost, double Reputation, bool Sandbox, IReadOnlyList<string>? Crew = null);

/// <summary>
/// Follows the vessel the player flies (<see cref="FlightLog"/>) and notices how its flight ends: recovered by
/// the game, destroyed, or left with nothing to steer it. Each end opens the debrief, and the debrief goes back
/// to the space center.
/// </summary>
internal static class Missions
{
    /// <param name="Start">The career as it was when the vessel was first flown, after its launch was paid.</param>
    private sealed record Flight(FlightLog Log, CampaignState Start, double Cost)
    {
        internal bool Ended;
    }

    private static readonly Dictionary<Vehicle, Flight> Flights = new(ReferenceEqualityComparer.Instance);

    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DestroyVehicle)),
            prefix: new HarmonyMethod(typeof(Missions), nameof(BeforeDestroy)));

    internal static void Reset() => Flights.Clear();

    /// <summary>Main thread, after each simulation step: one more sample of the flown vessel's flight.</summary>
    internal static void Tick()
    {
        if (CampaignRuntime.State is not { } state || Program.Editor != null
            || Program.ControlledVehicle is not { IsDisposed: false } vessel || vessel is KittenEva) return;
        try
        {
            double now = Universe.GetElapsedSeconds();
            if (!Flights.TryGetValue(vessel, out var flight))
            {
                foreach (var gone in Flights.Keys.Where(v => v.IsDisposed).ToList()) Flights.Remove(gone);
                Flights[vessel] = flight = new(new FlightLog(vessel.Id, now), state, Economy.Value(vessel));
            }
            flight.Log.Add(now, ConditionsMonitor.Now(vessel), vessel.GetSurfaceSpeed());

            // Nothing left aboard to steer it, on a vessel that had: the flight is over, whatever is still falling.
            bool steered = vessel.HasControlModule;
            flight.Log.HadControl |= steered;
            if (flight.Log.HadControl && !steered && vessel.HasLaunched && !flight.Ended)
            {
                flight.Ended = true;
                UI.Debrief.Open(Report(MissionEnd.NoControl, vessel.Id, Where(vessel), flight, state, state, 0, 0));
            }
        }
        catch (Exception e)
        {
            Log.Error("flight log stopped for this vessel: " + e);
            Flights.Remove(vessel);
        }
    }

    // The game takes a vessel away. Recovered ones come through Economy (crew ends its mission); killed ones are
    // a loss, and the player's own is debriefed. Pieces shed on the way were never flown, so they have no flight.
    private static void BeforeDestroy(Vehicle vehicle, CrewDisposition crew)
    {
        if (vehicle.IsDisposed || crew != CrewDisposition.Kill || !Flights.Remove(vehicle, out var flight) || flight.Ended) return;
        if (!ReferenceEquals(vehicle, Program.ControlledVehicle) || CampaignRuntime.State is not { } state) return;
        try
        {
            UI.Debrief.Open(Report(MissionEnd.Destroyed, vehicle.Id, Where(vehicle), flight, state, state, 0, 0));
        }
        catch (Exception e) { Log.Error("no debrief for the lost vessel: " + e); }
    }

    /// <summary>The flight of a vessel about to be recovered, taken before the vessel goes; null for one never flown.</summary>
    internal static object? Take(Vehicle vessel) => Flights.Remove(vessel, out var flight) ? flight : null;

    /// <summary>The game recovered a vessel and the career was paid: its debrief, straight away.</summary>
    internal static void Recovered(object? taken, string vessel, string where, CampaignState before, CampaignState after, double refund, double share) =>
        UI.Debrief.Open(Report(MissionEnd.Recovered, vessel, where, taken as Flight, before, after, refund, share));

    internal static string Where(Vehicle vessel)
    {
        var at = ConditionsMonitor.Now(vessel);
        string how = at.Contact switch
        {
            Contact.Landed => "LANDED ON",
            Contact.Splashed => "SPLASHED DOWN ON",
            _ => at.Body.HasAtmosphere && at.AltitudeMeters < at.Body.AtmosphereHeightMeters ? "FLYING OVER" : "IN SPACE NEAR"
        };
        return $"{how} {at.Body.Id.ToUpperInvariant()}";
    }

    private static MissionReport Report(MissionEnd end, string vessel, string where, Flight? flight, CampaignState before,
        CampaignState after, double refund, double share)
    {
        var start = flight?.Start ?? before;
        var content = CampaignRuntime.Content;
        var science = new List<ScienceLine>();
        foreach (var (subject, credited) in after.CreditedScience)
        {
            double gained = credited - start.Credited(subject);
            if (gained < 0.005) continue;
            string title = content.TryExperiment(subject.ExperimentId, out var experiment) ? experiment.Title : subject.ExperimentId;
            string biome = subject.Biome.Length > 0 ? ", " + Situations.BiomeTitle(subject.Biome) : "";
            science.Add(new(title, $"{subject.BodyId}, {subject.Situation.Title()}{biome}", gained));
        }
        science.Sort((a, b) => b.Science.CompareTo(a.Science));
        bool sandbox = after.Mode == CampaignMode.Sandbox;
        // What the career's funds rose by since the flight began, the vessel's own value apart: its science's pay.
        double pay = sandbox ? 0 : Math.Max(0, after.Funds - start.Funds - refund);
        // Who was aboard a lost one: the game still has them seated while the vessel goes.
        string[] crew = end == MissionEnd.Recovered || Universe.KittenRoster is not { } roster ? []
            : [.. roster.Kittens.Where(k => k.AssignedVehicleId == vessel).Select(k => k.Name)];
        return new(end, vessel, where, flight?.Log, science, science.Sum(s => s.Science), refund, share, pay,
            sandbox ? 0 : flight?.Cost ?? 0, Math.Max(0, after.Reputation - start.Reputation), sandbox, crew);
    }

    /// <summary>
    /// Back to the space center: the editor mod's own way in (Vab.Ksa's Ksc.EnterNext, by name: this mod has no
    /// reference to it), which brings the camera down to the site. Nothing happens without that mod.
    /// </summary>
    internal static void ToSpaceCenter()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (assembly.GetType("Vab.Ksa.Ksc")?.GetField("EnterNext", BindingFlags.Public | BindingFlags.Static) is { } enter)
            {
                enter.SetValue(null, true);
                return;
            }
    }
}
