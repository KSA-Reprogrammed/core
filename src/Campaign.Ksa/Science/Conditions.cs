using Brutal.Numerics;
using Campaign.Core;
using KSA;
using LinkState = Campaign.Core.LinkState;

namespace Campaign.Ksa;

/// <summary>
/// Measures where vessels with science equipment are, in the terms the rules use: body, contact, altitude,
/// latitude, longitude, inclination and the link to home. A sample per vessel is taken on the main thread at each safe
/// point and published for the simulation workers and the UI; the same measurement applied to predicted
/// positions serves the step limiter.
/// </summary>
internal static class ConditionsMonitor
{
    private const double RadiansToDegrees = 180 / Math.PI;
    private static volatile Dictionary<Vehicle, VesselConditions> samples = new(ReferenceEqualityComparer.Instance);

    internal static void Reset()
    {
        samples = new(ReferenceEqualityComparer.Instance);
        Relays.Reset();
    }

    /// <summary>The vessel's conditions as of the last published step, or null before its first sample.</summary>
    internal static VesselConditions? Sample(Vehicle vessel) => samples.GetValueOrDefault(vessel);

    /// <summary>Where a vessel is now, whether or not it carries science equipment (the link is not worked out for one that does not).</summary>
    internal static VesselConditions Now(Vehicle vessel) => Sample(vessel) ?? Measure(vessel, ContactOf(vessel),
        vessel.GetPositionCce().Transform(vessel.Parent.GetCce2Cci()), Universe.GetElapsedSeconds(), LinkState.Clear);

    internal static void Refresh(CampaignState state)
    {
        var next = new Dictionary<Vehicle, VesselConditions>(ReferenceEqualityComparer.Instance);
        double now = Universe.GetElapsedSeconds();
        CampaignRuntime.FollowSignalRules();
        var content = CampaignRuntime.Content;
        Relays.Refresh(state, content);
        foreach (var (vessel, parts) in EquipmentIndex.ByVessel)
        {
            if (vessel.IsDisposed) continue;
            var link = state.LinkOverride switch
            {
                LinkOverride.Linked => LinkState.Clear,
                LinkOverride.Blocked => LinkState.Blocked,
                _ => Link(vessel, now, Relays.Power(state, content, parts))
            };
            var conditions = next[vessel] = Measure(vessel, ContactOf(vessel),
                vessel.GetPositionCce().Transform(vessel.Parent.GetCce2Cci()), now, link) with { Crew = CrewOf(vessel, parts, state, content) };
            if (ReferenceEquals(vessel, Program.ControlledVehicle)) KspBiomes.LogFirst(vessel.Id, conditions);
        }
        samples = next;
    }

    /// <summary>Conditions of a coasting vessel at a universe time ahead, along its published orbit.</summary>
    internal static VesselConditions At(Vehicle vessel, double seconds) =>
        Measure(vessel, Contact.None, vessel.GetPositionCci(new UniverseTime(seconds)), seconds, LinkState.Clear);

    // The body-centred inertial frame has the spin axis as Z, so latitude needs no rotation angle; longitude does:
    // the position in the body-fixed frame at that time, east positive, -180..180.
    private static VesselConditions Measure(Vehicle vessel, Contact contact, double3 positionCci, double seconds, LinkState link)
    {
        var parent = vessel.Parent;
        double distance = positionCci.Length();
        double latitude = distance > 0 ? Math.Asin(Math.Clamp(positionCci.Z / distance, -1, 1)) * RadiansToDegrees : 0;
        double longitude = Celestial.GetLongitudeFromCcf(positionCci.Transform(parent.GetCci2Ccf(new UniverseTime(seconds))));
        var body = new BodyFacts(parent.Id, parent.MeanRadius, Math.Max(0, parent.GetAtmosphereRadius() - parent.MeanRadius));
        return new(body, contact, distance - parent.MeanRadius, latitude, longitude, vessel.Orbit.Inclination * RadiansToDegrees, link);
    }

    /// <summary>
    /// Who is aboard: each seated crew member with the equipped part they sit in, or the character on EVA, the only
    /// one aboard its own vessel.
    /// </summary>
    private static Crewman[] CrewOf(Vehicle vessel, EquipmentPart[] parts, CampaignState state, CampaignContent content)
    {
        Crewman Of(string name, PartKey part) =>
            state.Crew.Find(name) is { } kerbal ? new(name, part, kerbal.Trait, Core.Crew.CrewRules.Level(kerbal, state, content)) : new(name, part, "", 0);
        if (vessel is KittenEva walker) return [Of(walker.Id, parts.Length > 0 ? parts[0].Key : default)];
        if (Universe.KittenRoster is not { } roster) return [];
        var crew = new List<Crewman>();
        foreach (var seat in vessel.Crew)
        {
            if (seat.AssignedKittenHash == KeyHash.Zero || roster.Find(seat.AssignedKittenHash) is not { } kitten) continue;
            var hull = Hull(seat.Parent.FullPart);
            crew.Add(Of(kitten.Name, Array.Find(parts, p => ReferenceEquals(p.Part, hull)).Key));
        }
        return [.. crew];
    }

    /// <summary>The part a seat's crew is in: a ported pod's seats are in its interior, a part hung under it.</summary>
    internal static Part Hull(Part part)
    {
        if (part.TreeParent is not { } host) return part;
        foreach (var inside in host.Modules.Get<AttachedInternal>())
            if (inside.InstanceOf == part.Template.Id) return host;
        return part;
    }

    /// <summary>
    /// Whether a vessel rests on something. A character on EVA counts by how it moves: walking on ground, swimming, or on
    /// a ladder as the vessel it climbs.
    /// </summary>
    internal static Contact ContactOf(Vehicle vessel) => vessel is KittenEva walker ? walker.LocomotionState.Mode switch
    {
        LocomotionMode.Grounded => Contact.Landed,
        LocomotionMode.Swimming => Contact.Splashed,
        LocomotionMode.Ladder when walker.LadderHost is { } host => ContactOf(host.Situation),
        _ => ContactOf(walker.Situation)
    } : ContactOf(vessel.Situation);

    internal static Contact ContactOf(Situation situation) => situation switch
    {
        Situation.Landed or Situation.Rolling or Situation.Dragging => Contact.Landed,
        Situation.Sailing or Situation.Floating or Situation.Bottomed => Contact.Splashed,
        _ => Contact.None
    };

    internal static bool Linked(Vehicle vessel, double seconds, double power) =>
        LinkRules.Strength(Relays.Settings, power, Link(vessel, seconds, power)) > 0;

    /// <summary>
    /// The link geometry applied to predicted positions at a universe time (now, or ahead along published orbits),
    /// for antennas of this power together: straight home, or through a relay (<see cref="Relays"/>).
    /// </summary>
    internal static LinkState Link(Vehicle vessel, double seconds, double power = 0) => Relays.Link(vessel, seconds, power);
}
