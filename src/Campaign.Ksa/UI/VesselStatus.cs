using System.Runtime.CompilerServices;
using Campaign.Core;
using Campaign.Core.Crew;
using Campaign.Ksa.ActionGroups;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>An action group of a vessel, as a switch of the panel: lit while it is on.</summary>
internal readonly record struct Switch(int Group, string Label, string Name, bool On);

/// <summary>
/// A vessel at a glance, for the panel's first page: how it flies, who is aboard and what they have left, what it
/// holds, what can be switched, and what wants attention. Lengths are metres (radii from the body's centre),
/// times seconds (infinite when there is none to give).
/// </summary>
internal sealed record Status(bool Landed, double Speed, double Radius, double BodyRadius, double AirRadius, double Apoapsis, double Periapsis,
    double ToApoapsis, double ToPeriapsis, double Eccentricity, string Event, double EventIn, float DeltaV,
    List<(string Name, string Role)> Crew, int Seats, List<(string Name, double Seconds)> Supplies, double DosePerHour,
    List<(string Name, double Have, double Most)> Stores, List<Switch> Switches, List<string> Alerts)
{
    /// <summary>On its way up: the high point comes before the low one (or there is no low one ahead).</summary>
    internal bool Climbing => ToApoapsis < ToPeriapsis;
}

internal static class VesselStatus
{
    private sealed class Bound
    {
        internal double At = double.NegativeInfinity;
        internal int Mask;
    }

    private static readonly ConditionalWeakTable<Vehicle, Bound> BoundOf = [];
    // The panel's switches in their order: the first three on every vessel, the rest where a part answers to them.
    // Staging and abort are not for a panel.
    private static readonly int[] Order = [Groups.Sas, Groups.Rcs, Groups.Light, Groups.Gear, Groups.Brakes, .. Enumerable.Range(Groups.Custom, Groups.Count - Groups.Custom)];
    private const int Always = 3;

    internal static Status Of(Vehicle vessel, CampaignState state, VesselConditions conditions, float power, bool sending, bool linked, bool driveFull)
    {
        var content = CampaignRuntime.Content;
        var orbit = vessel.Orbit;
        bool landed = conditions.Contact != Contact.None;
        double bodyRadius = conditions.Body.RadiusMeters, airRadius = bodyRadius + conditions.Body.AtmosphereHeightMeters;
        // The flight plan of what rests on the ground ends where it stands: no event.
        var (what, eventIn) = landed ? ("", double.PositiveInfinity) : Next(vessel, conditions.Body.Id);

        var crew = new List<(string, string)>();
        int seats = 0;
        foreach (var seat in vessel.Crew)
        {
            seats++;
            if (Universe.KittenRoster.Find(seat.AssignedKittenHash)?.Name is not { Length: > 0 } name) continue;
            crew.Add((name.ToUpperInvariant(), state.Crew.Find(name) is { } kerbal
                ? $"{kerbal.Trait} {CrewRules.Level(kerbal, state, content)}".ToUpperInvariant() : ""));
        }
        var supplies = Supplies(vessel);
        double dose = crew.Count == 0 ? 0
            : Radiation.ComputeDoseRates(vessel.Parent, vessel.GetPositionCci(), vessel.GetPositionEcl()).Total.Value() * 3600;

        var stores = Flight.FlightKspSkin.Resources(vessel);
        stores.RemoveAll(s => s.Name == "ElectricCharge" || s.Most <= 0);

        var switches = new List<Switch>();
        int bound = Answered(vessel);
        for (int i = 0; i < Order.Length; i++)
            if (Order[i] is var group && (i < Always || (bound & Groups.Bit(group)) != 0))
            {
                string name = Groups.Name(group).ToUpperInvariant();
                switches.Add(new(group, group >= Groups.Custom ? $"G{group - Groups.Custom + 1}" : name, name, Groups.IsOn(vessel, group)));
            }

        var alerts = new List<string>();
        if (what == "IMPACT") alerts.Add("IMPACT IN " + VesselPanel.Clock(eventIn));
        else if (!landed && orbit.Periapsis < airRadius && conditions.AltitudeMeters > conditions.Body.AtmosphereHeightMeters)
            alerts.Add(orbit.Periapsis < bodyRadius ? "LOW POINT UNDER THE GROUND" : "LOW POINT IN THE AIR");
        foreach (var (name, seconds) in supplies)
            if (seconds < LifeSupportForecast.LOW_SECONDS) alerts.Add($"{name} {VesselPanel.Clock(seconds)} LEFT");
        if (power is >= 0 and < 0.1f) alerts.Add("BATTERY LOW");
        if (sending && !linked) alerts.Add("NO LINK");
        if (driveFull) alerts.Add("DRIVE FULL");
        if (Reentry.TryRead(vessel, out var heat) && heat.MaxKelvin > 0 && heat.Kelvin > heat.MaxKelvin * 0.85)
            alerts.Add($"{heat.Hottest.ToUpperInvariant()} AT {heat.Kelvin / heat.MaxKelvin * 100:0}% OF ITS HEAT");

        return new Status(landed, landed || conditions.AltitudeMeters < conditions.Body.AtmosphereHeightMeters ? vessel.GetSurfaceSpeed() : vessel.OrbitalSpeed,
            bodyRadius + conditions.AltitudeMeters, bodyRadius, airRadius, orbit.Apoapsis, orbit.Periapsis,
            Until(vessel.NextApoapsisTime), Until(vessel.NextPeriapsisTime), orbit.Eccentricity, what, eventIn,
            vessel.Parts.PerformanceSequences.TotalDeltaV, crew, seats, supplies, dose, stores, switches, alerts);
    }

    /// <summary>The first thing that wants attention on a vessel the panel is not on: what the picker marks its line with.</summary>
    internal static string Urgent(Vehicle vessel, float power, bool? heard)
    {
        if (ConditionsMonitor.ContactOf(vessel) == Contact.None && Next(vessel, "").What == "IMPACT") return "IMPACT";
        foreach (var (name, seconds) in Supplies(vessel))
            if (seconds < LifeSupportForecast.LOW_SECONDS) return name;
        return power is >= 0 and < 0.1f ? "BATTERY" : heard == false ? "NO LINK" : "";
    }

    /// <summary>What the crew has left of each supply; nothing for a vessel with nobody aboard.</summary>
    private static List<(string Name, double Seconds)> Supplies(Vehicle vessel)
    {
        var forecast = vessel.LifeSupportForecast;
        if (forecast.Kittens <= 0) return [];
        return
        [
            ("AIR", Lasting(forecast.AirRemaining)), ("WATER", Lasting(forecast.WaterRemaining)),
            ("FOOD", Lasting(forecast.FoodRemaining)), ("SCRUBBER", Lasting(forecast.ScrubberRemaining)),
        ];
    }

    /// <summary>A supply's time left; one that outlasts a century has no end worth counting.</summary>
    private static double Lasting(UniverseTime left) => LifeSupportForecast.ToSeconds(left) is var seconds && seconds < 3.2e9 ? seconds : double.PositiveInfinity;

    /// <summary>What the flight plan ends its first leg with, when that is not just more of the same orbit.</summary>
    private static (string What, double In) Next(Vehicle vessel, string body)
    {
        foreach (var patch in vessel.FlightPlan.Patches)
            switch (patch.EndTransition)
            {
                case PatchTransition.Impact: return ("IMPACT", Until(patch.EndTime));
                case PatchTransition.Escape: return ("LEAVES " + body.ToUpperInvariant(), Until(patch.EndTime));
                case PatchTransition.Encounter: return ("REACHES " + (patch.EncounterBody?.Id ?? "").ToUpperInvariant(), Until(patch.EndTime));
            }
        return ("", double.PositiveInfinity);
    }

    private static double Until(UniverseTime at) => at.IsEndOfTime() ? double.PositiveInfinity : Math.Max(0, (at - Universe.GetElapsedTime()).Seconds());

    /// <summary>The groups some part of the vessel answers to, looked up again once a second of real time.</summary>
    private static int Answered(Vehicle vessel)
    {
        var bound = BoundOf.GetOrCreateValue(vessel);
        double now = Brutal.ImGuiApi.ImGui.GetTime();
        if (now - bound.At < 1) return bound.Mask;
        (bound.At, bound.Mask) = (now, 0);
        foreach (var part in vessel.Parts.Parts)
        {
            if (part.IsSubPart || part.IsAttachedInternal) continue;
            foreach (var action in PartActions.Of(part)) bound.Mask |= Assignments.Of(part, action);
        }
        return bound.Mask;
    }
}
