using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;
using Campaign.Ksa.Contracts;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Milestones;

/// <summary>Feeds native arrivals and flight telemetry into the campaign's shared record.</summary>
internal static class MilestoneRuntime
{
    private const long EveryMilliseconds = 250;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static AccessTools.FieldRef<ArrivalService, List<ArrivalEvent>> events = null!;

    private abstract record Notice;
    private sealed record ArrivalNotice(Vehicle Vessel, string Body, ArrivalEventKind Kind, FlightSituation Situation, bool Crewed,
        bool NearLaunch, bool HasNextSoi) : Notice;
    private sealed record DockNotice(string Into, Vehicle Gone, string Body, FlightSituation Situation, bool Crewed, bool Distinct) : Notice;
    private sealed record TransferNotice(string From, string To, string Body) : Notice;
    private sealed record LostNotice(Vehicle Vessel) : Notice;
    private static readonly ConcurrentQueue<Notice> Notices = new();

    private sealed record ArrivalSighting(string Body, FlightSituation? Situation, bool Left = false);
    private readonly record struct Launch(string Vessel, UniverseTime Time);
    private readonly record struct CrewPosition(string Vessel, string Body, Launch Launch);
    private readonly record struct ActiveSighting(string Vessel, string Body, FlightSituation Situation, bool Crewed, bool NearLaunch,
        bool ReachedSpace, bool Launched, bool Rendezvous, double Altitude, double Speed, double Distance, double Depth);
    private sealed record SeatLaunch(Launch Value);
    private sealed record DockState(Vehicle Gone, string Body, FlightSituation Situation, bool Crewed, bool Distinct);
    private static readonly Dictionary<Vehicle, ArrivalSighting> PreviousArrivals = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<Vehicle, Dictionary<string, double3>> LaunchOrigins = new(ReferenceEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<KeyHash, CrewPosition> CrewPositions = new();
    private static ConditionalWeakTable<IVASeat, SeatLaunch> seatLaunches = new();
    private static (Vehicle Vessel, string Body, FlightSituation Situation)? previousActive;
    private static double ascendingSince = double.NaN;
    private static ImmutableSortedDictionary<SubjectId, double>? credited;
    private static int flags;

    internal static void Install(Harmony harmony)
    {
        events = AccessTools.FieldRefAccess<ArrivalService, List<ArrivalEvent>>("_events");
        harmony.Patch(AccessTools.Method(typeof(ArrivalService), "Publish", [typeof(Vehicle), typeof(double)]),
            postfix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(AfterArrival)));
        harmony.Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Dock)),
            prefix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(BeforeDock)),
            postfix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(AfterDock)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.SetSeatCrew)),
            postfix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(AfterSeatCrew)));
        harmony.Patch(AccessTools.Method(typeof(EVADoor), "CreateKittenEva"),
            prefix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(BeforeEva)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.MoveCrew)),
            prefix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(BeforeMoveCrew)),
            postfix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(AfterMoveCrew)));
        harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DestroyVehicle)),
            prefix: new HarmonyMethod(typeof(MilestoneRuntime), nameof(BeforeDestroy)));
    }

    internal static void Reset(CampaignState? restored)
    {
        WorldBodies.Reset();
        MilestoneToasts.Reset();
        Notices.Clear();
        PreviousArrivals.Clear();
        LaunchOrigins.Clear();
        CrewPositions.Clear();
        seatLaunches = new();
        previousActive = null;
        ascendingSince = double.NaN;
        credited = restored?.CreditedScience;
        flags = restored?.Flags.Length ?? 0;
        Clock.Restart();
    }

    private static void AfterArrival(ArrivalService __instance, Vehicle vehicle, double now)
    {
        if (CampaignRuntime.State is null || vehicle.IsDisposed || vehicle.IsDebris
            || (vehicle is not KittenEva && !vehicle.HasLaunched)) return;
        var arrivals = events(__instance);
        if (arrivals.Count == 0) return;
        bool crewed = CountCrew(vehicle) > 0;
        foreach (var arrival in arrivals)
        {
            if (arrival.Destination.Shape != DestinationShape.Body || arrival.Destination.Source != DestinationSource.Body
                || arrival.Kind == ArrivalEventKind.Entered) continue;
            string body = arrival.Destination.Id;
            bool current = body == vehicle.Parent.Id && Math.Abs(arrival.Time - now) < 1e-3;
            FlightSituation situation = MappedSituation(arrival.Situations, current ? vehicle : null);
            bool nearLaunch = current && (situation is FlightSituation.Landed or FlightSituation.Splashed) && NearLaunchSite(vehicle);
            Notices.Enqueue(new ArrivalNotice(vehicle, body, arrival.Kind, situation, crewed, nearLaunch,
                arrival.Situations.HasFlag(DestinationSituations.InSoi)));
        }
    }

    private static FlightSituation MappedSituation(DestinationSituations situations, Vehicle? current)
    {
        if (situations.HasFlag(DestinationSituations.Landed)) return FlightSituation.Landed;
        if (situations.HasFlag(DestinationSituations.Splashed)) return FlightSituation.Splashed;
        if (situations.HasFlag(DestinationSituations.Flying)) return FlightSituation.Flying;
        if (situations.HasFlag(DestinationSituations.Orbiting)) return FlightSituation.Orbiting;
        return current is not null ? FlightOf(current) : FlightSituation.Escaping;
    }

    private static void BeforeDock(Vehicle thisVehicle, Vehicle otherVehicle, out DockState? __state)
    {
        __state = null;
        if (CampaignRuntime.State is null || thisVehicle.Parent != otherVehicle.Parent) return;
        var a = OriginOf(thisVehicle);
        var b = OriginOf(otherVehicle);
        bool distinct = thisVehicle.HasLaunched && otherVehicle.HasLaunched && DistinctLaunch(a, b);
        foreach (var seat in thisVehicle.Crew) seatLaunches.GetValue(seat, _ => new(a));
        foreach (var seat in otherVehicle.Crew) seatLaunches.GetValue(seat, _ => new(b));
        __state = new(thisVehicle, otherVehicle.Parent.Id, FlightOf(otherVehicle), CountCrew(thisVehicle) + CountCrew(otherVehicle) > 0, distinct);
    }

    private static void AfterDock(DockingPort __instance, Vehicle? __result, DockState? __state)
    {
        // The game can return the target vessel even when the connectors did not merge.
        if (__state is not { } dock || __result is null || !__instance.Docked || ReferenceEquals(dock.Gone, __result)) return;
        foreach (var seat in __result.Crew) RememberCrew(__result, seat);
        Notices.Enqueue(new DockNotice(__result.Id, dock.Gone, dock.Body, dock.Situation, dock.Crewed, dock.Distinct));
    }

    private static void AfterSeatCrew(IVASeat targetSeat, KeyHash kittenHash, string vehicleId, bool hasLaunched, CrewSeatResult __result)
    {
        if (__result != CrewSeatResult.Seated || kittenHash == KeyHash.Zero || CampaignRuntime.State is null) return;
        if (!hasLaunched)
        {
            CrewPositions.TryRemove(kittenHash, out _);
            return;
        }
        if (Universe.CurrentSystem?.Get<Vehicle>(vehicleId) is not { IsDisposed: false } vessel) return;
        var next = PositionOf(vessel, targetSeat);
        if (CrewPositions.TryGetValue(kittenHash, out var from)) Transfer(from, next);
        CrewPositions[kittenHash] = next;
    }

    private static void BeforeEva(Vehicle vehicle, IVASeat seat)
    {
        if (CampaignRuntime.State is not null && vehicle.HasLaunched) RememberCrew(vehicle, seat);
    }

    private static void BeforeMoveCrew(PartTree tree, KeyHash kittenHash, out CrewPosition? __state)
    {
        __state = tree.OwningVehicle is { HasLaunched: true } vessel && CampaignRuntime.State is not null
            && Vehicle.FindCrewSeat(tree, kittenHash) is { } seat ? PositionOf(vessel, seat) : null;
    }

    private static void AfterMoveCrew(PartTree tree, KeyHash kittenHash, IVASeat targetSeat, CrewMoveResult __result, CrewPosition? __state)
    {
        // Native internal transfers edit seats directly, without calling SetSeatCrew.
        if (__result != CrewMoveResult.Moved || __state is not { } from || tree.OwningVehicle is not { } vessel) return;
        var next = PositionOf(vessel, targetSeat);
        Transfer(from, next);
        CrewPositions[kittenHash] = next;
    }

    private static void BeforeDestroy(Vehicle vehicle, CrewDisposition crew)
    {
        if (CampaignRuntime.State is null || vehicle.IsDisposed) return;
        Notices.Enqueue(new LostNotice(vehicle));
        if (crew == CrewDisposition.Boarded) return;
        if (vehicle is KittenEva) CrewPositions.TryRemove(vehicle.Hash, out _);
        foreach (var seat in vehicle.Crew)
            if (seat.AssignedKittenHash != KeyHash.Zero) CrewPositions.TryRemove(seat.AssignedKittenHash, out _);
    }

    private static void Transfer(CrewPosition from, CrewPosition to)
    {
        if (from.Body == to.Body && DistinctLaunch(from.Launch, to.Launch))
            Notices.Enqueue(new TransferNotice(from.Vessel, to.Vessel, to.Body));
    }

    private static void RememberCrew(Vehicle vessel, IVASeat seat)
    {
        if (seat.AssignedKittenHash != KeyHash.Zero) CrewPositions[seat.AssignedKittenHash] = PositionOf(vessel, seat);
    }

    private static CrewPosition PositionOf(Vehicle vessel, IVASeat seat) =>
        new(vessel.Id, vessel.Parent.Id, seatLaunches.TryGetValue(seat, out var launch) ? launch.Value : OriginOf(vessel));

    private static Launch OriginOf(Vehicle vessel) => new(vessel.Id, vessel.LaunchGameTime);

    internal static bool DistinctLaunch(Vehicle a, Vehicle b) => DistinctLaunch(OriginOf(a), OriginOf(b));

    private static bool DistinctLaunch(Launch a, Launch b) => a.Time != UniverseTime.Zero && b.Time != UniverseTime.Zero
        ? Math.Abs((a.Time - b.Time).Seconds()) > 1e-3 : !string.Equals(a.Vessel, b.Vessel, StringComparison.Ordinal);

    internal static int CountCrew(Vehicle vessel)
    {
        if (vessel is KittenEva) return 1;
        int count = 0;
        foreach (var seat in vessel.Crew)
            if (seat.AssignedKittenHash != KeyHash.Zero) count++;
        return count;
    }

    internal static void FlushNotices()
    {
        if (Notices.IsEmpty) return;
        var queued = DrainNotices();
        CampaignRuntime.Enqueue(s => new(PassNotices(s, queued), null));
    }

    internal static CampaignState Recovered(CampaignState state, string vessel, bool hadLaunched, int crewCount)
    {
        var content = CampaignRuntime.Content;
        return Announce(state, MilestoneRules.CrewRecovered(state, content, content.Contracts, vessel, crewCount, hadLaunched).State);
    }

    internal static CampaignState ScienceCommitted(CampaignState before, CampaignState after, string vessel, bool crewed,
        IEnumerable<SubjectId>? subjects = null)
    {
        if (ReferenceEquals(before.CreditedScience, after.CreditedScience)) return after;
        var known = subjects ?? after.CreditedScience.Keys;
        var gained = known.Where(key => after.CreditedScience.GetValueOrDefault(key) > before.CreditedScience.GetValueOrDefault(key))
            .Select(key => key.BodyId);
        var content = CampaignRuntime.Content;
        return Announce(after, MilestoneRules.ScienceCredited(after, content, content.Contracts, gained, vessel, crewed).State);
    }

    internal static void Tick()
    {
        if (!Program.IsLoaded || CampaignRuntime.State is null || Universe.CurrentSystem is not { } system
            || Clock.ElapsedMilliseconds < EveryMilliseconds) return;
        Clock.Restart();
        try
        {
            var home = system.HomeBody as Celestial;
            var fleet = new List<Vehicle>();
            foreach (var vessel in system.All.OfType<Vehicle>())
            {
                if (vessel.IsDisposed || vessel.IsDebris || vessel is KittenEva) continue;
                fleet.Add(vessel);
                if (vessel.HasLaunched)
                    foreach (var seat in vessel.Crew) RememberCrew(vessel, seat);
                if (vessel.Parent is Celestial body && ConditionsMonitor.ContactOf(vessel) == Contact.Landed)
                    RememberOrigin(vessel, body, DirectionOn(vessel, body));
            }
            var sample = SampleActive(fleet, home);
            var queued = DrainNotices();
            CampaignRuntime.Enqueue(s => new(Pass(s, sample, queued), null));
        }
        catch (Exception e) { Log.Error("[Milestones] telemetry pass skipped: " + e); }
    }

    private static List<Notice> DrainNotices()
    {
        var queued = new List<Notice>();
        while (Notices.TryDequeue(out var notice)) queued.Add(notice);
        return queued;
    }

    private static ActiveSighting? SampleActive(IReadOnlyList<Vehicle> fleet, Celestial? home)
    {
        if (Program.ControlledVehicle is not { IsDisposed: false, IsDebris: false } vessel || vessel is KittenEva)
        {
            previousActive = null;
            ascendingSince = double.NaN;
            return null;
        }
        string body = vessel.Parent.Id;
        var orbit = vessel.Orbit;
        var position = vessel.GetPositionCci();
        double altitude = position.Length() - vessel.Parent.MeanRadius;
        var situation = ContractRuntime.SituationOf(vessel, altitude);
        bool crewed = CountCrew(vessel) > 0;
        bool launch, reachSpace;
        double distance = 0, depth = 0;
        bool nearLaunch = false;
        var previous = previousActive;
        bool sameFlight = previous is { } last && ReferenceEquals(last.Vessel, vessel) && last.Body == body;
        var surfaceVelocity = vessel.GetSurfaceVelocityCci();
        double speed = situation is FlightSituation.Flying or FlightSituation.Landed or FlightSituation.Splashed
            ? surfaceVelocity.Length() : orbit.StateVectors.VelocityCci.Length();
        double now = Universe.GetElapsedSeconds();
        bool airless = vessel.Parent.GetAtmosphereRadius() <= vessel.Parent.MeanRadius;
        bool launchedFromSurface = sameFlight && (double.IsFinite(ascendingSince)
            || previous?.Situation is FlightSituation.Prelaunch or FlightSituation.Landed or FlightSituation.Splashed);
        bool risingAfterLaunch = vessel.HasLaunched && double3.Dot(surfaceVelocity, position) >= 0
            && (situation == FlightSituation.Flying || airless && launchedFromSurface && situation == FlightSituation.SubOrbital);
        if (!sameFlight || !risingAfterLaunch)
            ascendingSince = double.NaN;
        if (risingAfterLaunch && double.IsNaN(ascendingSince))
            ascendingSince = now;
        launch = risingAfterLaunch && now - ascendingSince >= 1;
        reachSpace = !airless && sameFlight && previous?.Situation == FlightSituation.Flying && AboveAtmosphere(situation);
        previousActive = (vessel, body, situation);
        if (!vessel.HasLaunched) return null;
        if (vessel.Parent is Celestial celestial)
        {
            var here = DirectionOn(vessel, celestial);
            var nearest = Economy.NearestLaunchSite(celestial, here);
            if (LaunchOrigins.TryGetValue(vessel, out var origins) && origins.TryGetValue(body, out var origin))
                distance = Math.Acos(Math.Clamp(double3.Dot(here, origin), -1, 1)) * celestial.MeanRadius;
            else if (celestial == home)
            {
                RememberOrigin(vessel, celestial, nearest.Direction);
                distance = nearest.DistanceMeters;
            }
            nearLaunch = nearest.DistanceMeters <= CampaignRules.FullRecoveryMeters;
            if (situation == FlightSituation.Splashed) depth = Math.Max(0, -altitude);
        }
        bool rendezvous = InOrbit(situation) && IsRendezvous(vessel, fleet);
        return new(vessel.Id, body, situation, crewed, nearLaunch, reachSpace, launch, rendezvous, altitude, speed, distance, depth);
    }

    private static bool IsRendezvous(Vehicle vessel, IReadOnlyList<Vehicle> fleet)
    {
        var position = vessel.GetPositionEcl();
        var velocity = vessel.Orbit.StateVectors.VelocityCci;
        foreach (var other in fleet)
        {
            if (ReferenceEquals(vessel, other) || other.Parent != vessel.Parent || !other.HasLaunched || !DistinctLaunch(vessel, other)) continue;
            if ((other.GetPositionEcl() - position).LengthSquared() <= 2500 * 2500
                && (other.Orbit.StateVectors.VelocityCci - velocity).LengthSquared() < 50 * 50
                && InOrbit(FlightOf(other))) return true;
        }
        return false;
    }

    private static bool InOrbit(FlightSituation situation) => situation is FlightSituation.Orbiting or FlightSituation.Escaping;
    private static bool AboveAtmosphere(FlightSituation situation) => InOrbit(situation) || situation == FlightSituation.SubOrbital;
    private static FlightSituation FlightOf(Vehicle vessel) => ContractRuntime.SituationOf(vessel, vessel.GetPositionCci().Length() - vessel.Parent.MeanRadius);

    private static double3 DirectionOn(Vehicle vessel, Celestial body) =>
        double3.NormalizeOrZero(vessel.GetPositionCce().Transform(body.GetCce2Ccf()));

    private static void RememberOrigin(Vehicle vessel, Celestial body, double3 direction)
    {
        if (!LaunchOrigins.TryGetValue(vessel, out var origins))
            LaunchOrigins.Add(vessel, origins = new(StringComparer.Ordinal));
        origins.TryAdd(body.Id, direction);
    }

    private static bool NearLaunchSite(Vehicle vessel) => vessel.Parent is Celestial body
        && Economy.NearestLaunchSite(body, DirectionOn(vessel, body)).DistanceMeters <= CampaignRules.FullRecoveryMeters;

    private static CampaignState Pass(CampaignState state, ActiveSighting? sample, List<Notice> notices)
    {
        state = PassNotices(state, notices);
        var before = state;
        var content = CampaignRuntime.Content;
        var world = content.Contracts;
        if (credited is { } previous && !ReferenceEquals(previous, state.CreditedScience))
        {
            var gained = state.CreditedScience.Where(c => c.Value > previous.GetValueOrDefault(c.Key)).Select(c => c.Key.BodyId).Distinct(StringComparer.Ordinal);
            state = MilestoneRules.ScienceCredited(state, content, world, gained).State;
        }
        credited = state.CreditedScience;

        for (int i = flags; i < state.Flags.Length; i++)
        {
            var flag = state.Flags[i];
            state = MilestoneRules.FlagPlanted(state, content, world, flag.Body, flag.PlantedBy).State;
        }
        flags = state.Flags.Length;

        if (sample is { } at)
        {
            if (world.TryBody(at.Body, out var observedBody))
            {
                if (at.Launched) state = MilestoneRules.FirstLaunch(state, content, observedBody, at.Vessel, at.Crewed).State;
                if (at.ReachedSpace) state = MilestoneRules.ReachSpace(state, content, observedBody, at.Vessel, at.Crewed).State;
                state = MilestoneRules.ObserveRecords(state, content, observedBody, at.Vessel, at.Crewed, at.Situation, at.Altitude, at.Speed, at.Distance, at.Depth).State;
            }
            if (at.Body != content.HomeBody && at.Situation == FlightSituation.SubOrbital)
                state = MilestoneRules.RecordArrival(state, content, world, at.Vessel, at.Crewed, at.Body, at.Situation, null, null, at.NearLaunch).State;
            if (at.Rendezvous) state = MilestoneRules.Rendezvous(state, content, world, at.Body, at.Vessel, at.Crewed, distinctLaunch: true).State;
        }
        return Announce(before, state);
    }

    private static CampaignState PassNotices(CampaignState state, List<Notice> notices)
    {
        var before = state;
        var content = CampaignRuntime.Content;
        var world = content.Contracts;
        foreach (var notice in notices)
            switch (notice)
            {
                case ArrivalNotice arrival:
                    state = Arrived(state, content, world, arrival);
                    break;
                case DockNotice dock:
                    PreviousArrivals.Remove(dock.Gone);
                    LaunchOrigins.Remove(dock.Gone);
                    state = MilestoneRules.Docked(state, content, world, dock.Body, dock.Situation, dock.Into, dock.Gone.Id, dock.Crewed, dock.Distinct).State;
                    break;
                case TransferNotice transfer:
                    state = MilestoneRules.CrewTransferred(state, content, world, transfer.Body, transfer.From, transfer.To, distinctLaunch: true).State;
                    break;
                case LostNotice lost:
                    PreviousArrivals.Remove(lost.Vessel);
                    LaunchOrigins.Remove(lost.Vessel);
                    state = MilestoneRules.VesselLost(state, lost.Vessel.Id);
                    break;
            }
        return Announce(before, state);
    }

    private static CampaignState Arrived(CampaignState state, CampaignContent content, ContractCatalog world, ArrivalNotice arrival)
    {
        var vessel = arrival.Vessel;
        if (vessel is KittenEva)
            return arrival.Kind == ArrivalEventKind.Left ? state : MilestoneRules.Eva(state, content, world, arrival.Body, arrival.Situation, vessel.Id).State;

        PreviousArrivals.TryGetValue(vessel, out var previous);
        if (arrival.Kind == ArrivalEventKind.Left)
        {
            // Removing a vessel also publishes Left. Native SOI sweeps carry the next body's situation flags.
            if (!arrival.HasNextSoi || vessel.IsDisposed) return state;
            PreviousArrivals[vessel] = new(arrival.Body, previous?.Situation, Left: true);
            return vessel.Parent.Id != arrival.Body
                ? MilestoneRules.RecordArrival(state, content, world, vessel.Id, arrival.Crewed, vessel.Parent.Id,
                    FlightSituation.Prelaunch, previous?.Situation, arrival.Body, false).State
                : state;
        }

        string? left = previous is { } from && from.Body != arrival.Body ? from.Body : null;
        FlightSituation? previousSituation = previous?.Body == arrival.Body ? previous.Situation : null;
        PreviousArrivals[vessel] = new(arrival.Body, arrival.Situation);
        if (previousSituation == FlightSituation.Flying && AboveAtmosphere(arrival.Situation)
            && world.TryBody(arrival.Body, out var body))
            state = MilestoneRules.ReachSpace(state, content, body, vessel.Id, arrival.Crewed).State;
        return MilestoneRules.RecordArrival(state, content, world, vessel.Id, arrival.Crewed, arrival.Body,
            arrival.Situation, previousSituation, vessel.IsDisposed || previous is not { Left: true } ? null : left, arrival.NearLaunch).State;
    }

    private static CampaignState Announce(CampaignState before, CampaignState after)
    {
        MilestoneToasts.Publish(after.Milestones.Entries.AsSpan()[before.Milestones.Entries.Length..]);
        return after;
    }
}
