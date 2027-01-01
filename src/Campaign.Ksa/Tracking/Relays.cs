using Brutal.Numerics;
using Campaign.Core;
using KSA;
using LinkState = Campaign.Core.LinkState;

namespace Campaign.Ksa;

/// <summary>
/// The link network, read from the game's own data: its antennas (a vessel links home, or to a relay, with the
/// strongest aboard), its one ground station at the space center, its rules for range, sight and relay power. A
/// vessel with a relay antenna offers the link it has to others, who reach it by that antenna
/// (<see cref="RelayRules"/>). The game's own network takes its routes from here (<see cref="GameNetwork"/>), so
/// what it says of a vessel and what the science link does are one answer. What this adds to the game's: any
/// universe time, not only now (a link is foreseen along orbits, for warp), and signal strength.
/// <para>
/// Kept cheap, on the main thread, where every question about it is asked. The set of relays is taken stock of at
/// each step and stays the same object while nothing in it changed, so what was worked out for it stays good
/// (<see cref="Stamp"/>). The network at one instant is worked out once and shared by every vessel asking about
/// that instant: each body placed once, each relay placed from its own body's place, hops between relays tested
/// only against the bodies near enough to come between them, and the table of those hops kept once the map asks.
/// </para>
/// </summary>
internal static class Relays
{
    /// <summary>
    /// The relays there are: which vessels, the power each links up with and the power of its relay antenna, on what
    /// orbits, under what link settings and sight rule.
    /// </summary>
    private sealed record Set(Vehicle[] Vessels, double[] Powers, double[] Serves, Orbit?[] Orbits, LinkSettings Link, bool Sight);

    /// <summary>
    /// The network at one instant. <c>Reach</c> is how far from the home body's middle its relays and station go;
    /// <c>Near</c> the view past the bodies that reach inside that, the only ones that can come between two of them.
    /// <c>Bodies</c> is every body a signal cannot pass: none with the game's sight rule off.
    /// </summary>
    private sealed record Net(double Seconds, Set Of, Sphere Home, Vector3d? Station, CommsOccluder[] Bodies, Sight Near, double Reach,
        RelayNode[] Nodes, RelayRoutes Routes, Dictionary<IPosition, double3> Places)
    {
        private Sight? beyond;
        /// <summary>The view past every body, for a place outside the network's reach.</summary>
        internal Sight Beyond => beyond ??= Past(Bodies);

        private double[,]? hops;
        /// <summary>What each hop between two relays keeps: worked out when first asked for (the map does), then kept.</summary>
        internal double[,] Hops
        {
            get
            {
                if (hops is null) RelayRules.Hops(Of.Link, Nodes, Near, hops = new double[Nodes.Length, Nodes.Length]);
                return hops;
            }
        }
    }

    // The space center's place on the home body: the mod's own site, its stand-in, else the game's first launch pad.
    private static readonly string[] Sites = ["KSC", "KSC Stand-in"];

    private static volatile Set? set;
    private static volatile Net? last;
    private static (Celestial? Body, double3? DirCcf) site;
    private static (CelestialSystem? Of, IParentBody[] Bodies) bodies;

    private static Set Current => set ??= new([], [], [], [], CampaignRuntime.Content.Link, true);

    /// <summary>The link settings in force: the content's, with the home antenna the tracking station's level gives.</summary>
    internal static LinkSettings Settings => Current.Link;

    /// <summary>
    /// Stands for the relays as they are: the same object for as long as no relay appears, goes, changes power or
    /// orbit and the link settings and the game's sight rule stay. What was foreseen for a vessel's link holds while this does.
    /// </summary>
    internal static object Stamp => Current;

    internal static void Reset() => (set, last, site, bodies) = (null, null, default, default);

    /// <summary>The power a vessel sends data with: that of the strongest of its switched-on antennas.</summary>
    internal static double Power(CampaignState state, CampaignContent content, EquipmentPart[] parts)
    {
        double strongest = 0;
        foreach (var part in parts)
            if (state.Equipment.TryGetValue(part.Key, out var equipment) && equipment.TransmitterEnabled
                && content.TryEquipment(equipment.PartId, out var definition) && definition.Transmitter is { } transmitter)
                strongest = Math.Max(strongest, transmitter.AntennaPower);
        return strongest;
    }

    /// <summary>
    /// The two antennas of a vessel's signal. <paramref name="link"/>: the one it links home or to a relay with, as
    /// the game picks it, the strongest aboard of any kind (a command part's built-in one counts, and none is ever
    /// switched off). <paramref name="relay"/>: the one others reach it by, the strongest of its relay antennas (the
    /// content says which parts are); it may be the same one.
    /// </summary>
    internal static void Antennas(Vehicle vessel, CampaignContent content, out Antenna? link, out Antenna? relay)
    {
        (link, relay) = (null, null);
        foreach (var antenna in vessel.Parts.Modules.Get<Antenna>())
        {
            if (link is null || antenna.RangePowerMeters > link.RangePowerMeters) link = antenna;
            if ((relay is null || antenna.RangePowerMeters > relay.RangePowerMeters)
                && content.TryEquipment(antenna.Parent.FullPart.Template.Id, out var definition) && definition.Transmitter is { Relay: true })
                relay = antenna;
        }
    }

    /// <summary>The power a vessel links with when no data is at stake (control, its crew's contact with home): its strongest antenna's.</summary>
    internal static double SignalPower(Vehicle vessel)
    {
        double strongest = 0;
        foreach (var antenna in vessel.Parts.Modules.Get<Antenna>()) strongest = Math.Max(strongest, antenna.RangePowerMeters);
        return strongest;
    }

    /// <summary>True while a relay antenna may pass signal on: always, or with power to draw where the game's rules ask for it.</summary>
    internal static bool Powered(Vehicle vessel, Antenna relay) => !Universe.Rules.Comms.RelayPower || relay.Relay.HasPower(vessel.Parts);

    /// <summary>What is left of a vessel's signal at home now, for control or contact: 0 without a link; whether a relay carries it.</summary>
    internal static (double Strength, bool ViaRelay) Status(Vehicle vessel)
    {
        double power = SignalPower(vessel);
        var link = Link(vessel, Universe.GetElapsedSeconds(), power);
        return (LinkRules.Strength(Settings, power, link), link.ViaRelay);
    }

    /// <summary>
    /// The game's own ground stations on the home body are as strong as the content makes the home antenna (by the
    /// tracking station's level, where it says so). The game's network reads them each time it is worked out, and
    /// applies its own station scale, which the content's figure already carries.
    /// </summary>
    private static void SetStations(Celestial home, LinkSettings link)
    {
        if (link.HomeAntennaPowers is null) return;
        double scale = Universe.Rules.Comms.GroundStationScale, power = link.HomeAntennaPower / (scale * scale);
        foreach (var place in home.BodyTemplate.Locations)
            if (place.GroundStation is { } station && station.RangePowerMeters != power) station.RangePower = new(power);
    }

    /// <summary>Takes stock of the vessels relaying now and of the home antenna. Main thread, before conditions are measured.</summary>
    internal static void Refresh(CampaignState state, CampaignContent content)
    {
        var before = Current;
        var link = CampaignRules.Link(state, content);
        bool sight = Universe.Rules.Comms.LineOfSight;
        bool same = ReferenceEquals(before.Link, link) && before.Sight == sight;
        int count = 0;
        List<(Vehicle Vessel, double Power, double Serve)>? changed = null;
        if (Universe.CurrentSystem is { } system)
            foreach (var vessel in system.All.OfType<Vehicle>())
            {
                if (vessel.IsDisposed) continue;
                Antennas(vessel, content, out var up, out var relay);
                if (up is null || relay is not { RangePowerMeters: > 0 } || !Powered(vessel, relay)) continue;
                double power = up.RangePowerMeters, serve = relay.RangePowerMeters;
                // The usual step: the same relays in the same order, as they were. Nothing is made until one differs.
                if (same && changed is null && count < before.Vessels.Length && ReferenceEquals(before.Vessels[count], vessel)
                    && before.Powers[count] == power && before.Serves[count] == serve && ReferenceEquals(before.Orbits[count], OrbitOf(vessel)))
                {
                    count++;
                    continue;
                }
                if (changed is null)
                {
                    changed = [];
                    for (int i = 0; i < count; i++) changed.Add((before.Vessels[i], before.Powers[i], before.Serves[i]));
                }
                changed.Add((vessel, power, serve));
            }
        if (changed is null && (!same || count != before.Vessels.Length))
        {
            changed = [];
            for (int i = 0; i < count; i++) changed.Add((before.Vessels[i], before.Powers[i], before.Serves[i]));
        }
        if (changed is not null)
            set = new([.. changed.Select(r => r.Vessel)], [.. changed.Select(r => r.Power)], [.. changed.Select(r => r.Serve)],
                [.. changed.Select(r => OrbitOf(r.Vessel))], link, sight);
        if (Universe.CurrentSystem?.HomeBody is not Celestial home) return;
        if (!ReferenceEquals(site.Body, home)) FindSite(home);
        SetStations(home, link);
    }

    /// <summary>The orbit a relay is foreseen along; none for one on the ground, which turns with its body whatever its orbit says.</summary>
    private static Orbit? OrbitOf(Vehicle vessel) => vessel.Situation == Situation.Freefall ? vessel.Orbit : null;

    /// <summary>
    /// The link of a vessel sending with this power, at a universe time (now, or ahead along published orbits):
    /// straight home, or through the relay that leaves most of its signal.
    /// </summary>
    internal static LinkState Link(Vehicle vessel, double seconds, double power) => Link(vessel, seconds, power, out _, out _, out _);

    private static LinkState Link(Vehicle vessel, double seconds, double power, out Net? net, out int relay, out Vector3d position)
    {
        (relay, position) = (-1, default);
        if ((net = At(seconds)) is null) return LinkState.Blocked;
        // A relay is already placed.
        int self = Array.IndexOf(net.Of.Vessels, vessel);
        position = self >= 0 ? net.Nodes[self].Position : PositionAt(vessel, net);
        // A relay sending with the power it links by: its link is the one worked out with the network.
        if (self >= 0 && power == net.Nodes[self].Power && net.Routes.Next[self] is >= 0 and var next)
        {
            relay = next;
            return new(true, (net.Nodes[next].Position - position).Length, net.Nodes[next].Relay, net.Routes.Upstream[next]);
        }
        var open = View(net, position);
        var direct = LinkRules.Evaluate(position, net.Home, open, net.Station);
        return net.Nodes.Length == 0 ? direct : RelayRules.Best(net.Of.Link, power, position, direct,
            net.Nodes, net.Routes, open, self, out relay);
    }

    /// <summary>
    /// A vessel's way home now, as the game's network has routes: whether it has one, the vessel its signal goes to
    /// first (none: straight to the station), the hops it counts, the last one home included, and what is left of the
    /// signal at home.
    /// </summary>
    internal static (bool Linked, Vehicle? Via, int Hops, double Strength) Route(Vehicle vessel)
    {
        double seconds = Universe.GetElapsedSeconds();
        if (At(seconds) is not { } net) return default;
        // A relay's own way is the network's, worked out with the rest.
        int self = Array.IndexOf(net.Of.Vessels, vessel);
        if (self >= 0)
            return (net.Routes.Hops[self] > 0, net.Routes.Next[self] is >= 0 and var next ? net.Of.Vessels[next] : null, net.Routes.Hops[self],
                net.Routes.Upstream[self]);
        double power = SignalPower(vessel);
        var link = Link(vessel, seconds, power, out _, out int relay, out _);
        double strength = LinkRules.Strength(net.Of.Link, power, link);
        return strength > 0
            ? (true, relay >= 0 ? net.Of.Vessels[relay] : null, relay >= 0 ? net.Routes.Hops[relay] + 1 : 1, strength) : default;
    }

    /// <summary>
    /// The way home of a vessel's signal now, hop by hop: where each hop starts and ends (ecliptic) and how strong
    /// that hop is by itself. Empty when the vessel is not linked.
    /// </summary>
    internal static void Path(Vehicle vessel, List<(Vector3d From, Vector3d To, double Strength)> hops)
    {
        hops.Clear();
        double power = SignalPower(vessel);
        var link = Link(vessel, Universe.GetElapsedSeconds(), power, out var net, out int relay, out var from);
        if (net is null || !(LinkRules.Strength(net.Of.Link, power, link) > 0)) return;
        hops.Add((from, relay >= 0 ? net.Nodes[relay].Position : HomeEnd(net, from), LinkRules.Strength(net.Of.Link, power, link with { Upstream = 1 })));
        for (int guard = 0; relay >= 0 && guard <= net.Nodes.Length; guard++)
        {
            int next = net.Routes.Next[relay];
            from = net.Nodes[relay].Position;
            // What a relay keeps is its hop times what the next keeps: so the hop by itself is the one over the other.
            hops.Add((from, next >= 0 ? net.Nodes[next].Position : HomeEnd(net, from),
                next >= 0 && net.Routes.Upstream[next] > 0 ? net.Routes.Upstream[relay] / net.Routes.Upstream[next] : net.Routes.Upstream[relay]));
            relay = next;
        }
    }

    /// <summary>
    /// Every link a vessel could use now, whether its signal goes that way or not: to the home body, and to each relay
    /// in range and in sight. With no vessel named: every such link there is, between relays (read from the table the
    /// network already has), from each relay home, and from every other vessel that can be controlled.
    /// </summary>
    internal static void Links(Vehicle? only, List<(Vector3d From, Vector3d To, double Strength)> hops)
    {
        hops.Clear();
        if (At(Universe.GetElapsedSeconds()) is not { } net || Universe.CurrentSystem is not { } system) return;
        if (only is null)
            for (int i = 0; i < net.Nodes.Length; i++)
            {
                Home(net, net.Nodes[i].Position, net.Nodes[i].Power, hops);
                // One line a pair, the better of the two ways along it (each sends up with its own antenna).
                for (int j = i + 1; j < net.Nodes.Length; j++)
                    if (Math.Max(net.Hops[i, j], net.Hops[j, i]) is > 0 and var strength) hops.Add((net.Nodes[i].Position, net.Nodes[j].Position, strength));
            }
        foreach (var vessel in system.All.OfType<Vehicle>())
        {
            int place = Array.IndexOf(net.Of.Vessels, vessel);
            if (only is null ? place >= 0 || vessel.IsDisposed || vessel is KittenEva || !vessel.HasControlModule : !ReferenceEquals(vessel, only)) continue;
            var from = place >= 0 ? net.Nodes[place].Position : PositionAt(vessel, net);
            double sends = place >= 0 ? net.Nodes[place].Power : SignalPower(vessel);
            Home(net, from, sends, hops);
            var open = View(net, from);
            for (int j = 0; j < net.Nodes.Length; j++)
                if (j != place && (place >= 0 ? net.Hops[place, j] : RelayRules.Hop(net.Of.Link, from, sends, net.Nodes[j], open)) is > 0 and var strength)
                    hops.Add((from, net.Nodes[j].Position, strength));
        }
    }

    /// <summary>The link of one end straight home, if it has one.</summary>
    private static void Home(Net net, Vector3d from, double power, List<(Vector3d From, Vector3d To, double Strength)> hops)
    {
        double strength = LinkRules.Strength(net.Of.Link, power, LinkRules.Evaluate(from, net.Home, View(net, from), net.Station));
        if (strength > 0) hops.Add((from, HomeEnd(net, from), strength));
    }

    /// <summary>Where a hop home ends: at the station, or where the way to the home body's middle meets its surface.</summary>
    private static Vector3d HomeEnd(Net net, Vector3d from)
    {
        var toHome = net.Home.Center - from;
        return net.Station ?? from + toHome * (1 - net.Home.Radius / toHome.Length);
    }

    /// <summary>
    /// The view between a place and the network: for one within the network's reach, only the bodies near can be in
    /// the way (a straight line between two places inside a ball stays inside it); for one beyond, all of them.
    /// </summary>
    private static Sight View(Net net, Vector3d from) =>
        (from - net.Home.Center).LengthSquared <= net.Reach * net.Reach ? net.Near : net.Beyond;

    /// <summary>The view past these bodies, by the game's own test of what stands in a signal's way.</summary>
    private static Sight Past(CommsOccluder[] bodies)
    {
        var occluders = CommsOccluders.From(bodies);
        return (from, to) => occluders.FindBlocking(new(from.X, from.Y, from.Z), new(to.X, to.Y, to.Z)) < 0;
    }

    /// <summary>Where the home station is at a universe time (ecliptic) and its direction in the home body's own frame; null without one.</summary>
    internal static (Vector3d At, double3 DirCcf)? Station(double seconds) =>
        At(seconds)?.Station is { } at && site.DirCcf is { } dir ? (at, dir) : null;

    private static Net? At(double seconds)
    {
        var relays = Current;
        if (last is { } kept && kept.Seconds == seconds && ReferenceEquals(kept.Of, relays)) return kept;
        if (Universe.CurrentSystem is not { HomeBody: { } home } system) return null;
        if (!ReferenceEquals(bodies.Of, system))
        {
            var found = new List<IParentBody>();
            foreach (var body in system.All.OfType<Astronomical>())
                if (body is IParentBody parent && body is not Vehicle) found.Add(parent);
            bodies = (system, [.. found]);
        }

        // Every body placed once; the relays and the station then only add their own step from their body's place.
        var time = new UniverseTime(seconds);
        var places = new Dictionary<IPosition, double3>(bodies.Bodies.Length, ReferenceEqualityComparer.Instance);
        var solid = relays.Sight ? Array.ConvertAll(bodies.Bodies, body => new CommsOccluder(Place(body, time, places), body.MeanRadius)) : [];
        var middle = Place(home, time, places);
        var homeSphere = new Sphere(ToVector(middle), home.MeanRadius);
        var net = new Net(seconds, relays, homeSphere, null, solid, (_, _) => true, 0, new RelayNode[relays.Vessels.Length], RelayRoutes.None, places);
        // The station stands on the mean ground, where the game has it.
        var station = relays.Link.HomeStation && home is Celestial celestial && site.DirCcf is { } dir
            ? Ecliptic(celestial, dir * celestial.MeanRadius, net) : (Vector3d?)null;
        double reach = station is { } stands ? (stands - homeSphere.Center).Length : homeSphere.Radius;
        for (int i = 0; i < net.Nodes.Length; i++)
        {
            net.Nodes[i] = new(PositionAt(relays.Vessels[i], net), relays.Powers[i], relays.Serves[i]);
            reach = Math.Max(reach, (net.Nodes[i].Position - homeSphere.Center).Length);
        }
        var near = Past(Array.FindAll(solid, body => (body.CentreEcl - middle).Length() - body.Radius <= reach));
        return last = net with { Station = station, Near = near, Reach = reach, Routes = RelayRules.Routes(relays.Link, net.Nodes, homeSphere, near, station) };
    }

    /// <summary>Finds the home body's site, once a system, and says where it is.</summary>
    private static void FindSite(Celestial body)
    {
        var places = (body.BodyTemplate as CelestialTemplate)?.Locations;
        var place = Sites.Select(key => places?.Find(p => p.Key == key)).FirstOrDefault(p => p is not null)
                    ?? places?.Find(p => p is LandmarkReference { IsLaunchPad: true });
        site = (body, place?.ForwardCcf);
        last = null;
        // One station, at the space center: the game's own on this body's other places go, and the site gets one if
        // it has none. The game's network is told to count its stations again.
        if (place is not null && places is not null)
        {
            foreach (var other in places)
                if (!ReferenceEquals(other, place)) other.GroundStation = null;
            place.GroundStation ??= new() { RangePower = new(GroundStationTemplate.PAD_RANGE_POWER_METERS) };
            GameNetwork.CountStationsAgain();
        }
        // How far the nearest vessel on the ground is from it: one on the launch pad is a few metres off, the proof
        // that the station is at the space center.
        double nearest = double.PositiveInfinity;
        if (place is not null && Universe.CurrentSystem is { } system)
            foreach (var vessel in system.All.OfType<Vehicle>())
                if (vessel.Situation != Situation.Freefall && ReferenceEquals(vessel.Parent, body))
                    nearest = Math.Min(nearest, (vessel.GetPositionCce().Transform(body.GetCce2Cci()).Transform(body.GetCci2Ccf())
                                                 - place.ForwardCcf * body.MeanRadius).Length());
        Log.Info(place is null ? $"link: {body.Id} has no site for a station."
            : $"link: home station at '{place.Key}' on {body.Id}; nearest vessel on the ground {nearest:F0} m away.");
    }

    /// <summary>
    /// Where a vessel is at the network's instant: along its orbit while it coasts; otherwise where it stands on its
    /// body, turning with it (a landed relay has no orbit to follow).
    /// </summary>
    private static Vector3d PositionAt(Vehicle vessel, Net net) =>
        vessel.Situation == Situation.Freefall || vessel.Parent is not Celestial parent
            ? ToVector(Place(vessel, new UniverseTime(net.Seconds), net.Places))
            : Ecliptic(parent, vessel.GetPositionCce().Transform(parent.GetCce2Cci()).Transform(parent.GetCci2Ccf()), net);

    /// <summary>A place fixed to a body (in its own turning frame), in the ecliptic frame at the network's instant.</summary>
    private static Vector3d Ecliptic(Celestial body, double3 ccf, Net net)
    {
        var time = new UniverseTime(net.Seconds);
        var cce = ccf.Transform(body.GetCcf2Cci(time)).Transform(body.GetCci2Cce());
        return ToVector(Place(body, time, net.Places) + body.GetPositionEclFromCce(cce) - body.GetPositionEcl());
    }

    /// <summary>
    /// Ecliptic position of a body or vessel at a universe time, following its chain of orbits as
    /// <see cref="OrbitEvents.PositionAt"/> does, but with each body worked out once: those already placed are
    /// read, and a body newly placed is remembered (a vessel is not: it is asked about once).
    /// </summary>
    private static double3 Place(IPosition body, UniverseTime time, Dictionary<IPosition, double3> places)
    {
        if (places.TryGetValue(body, out var at)) return at;
        if (body is not IOrbiter { Orbit: { } orbit } || orbit.Parent is not { } parent || ReferenceEquals(parent, body))
            at = body.GetPositionEcl();
        else
        {
            var relative = orbit.GetStateVectorsAt(time).PositionCci.Transform(parent.GetCci2Cce());
            at = Place(parent, time, places) + parent.GetPositionEclFromCce(relative) - parent.GetPositionEcl();
        }
        if (body is not Vehicle) places[body] = at;
        return at;
    }

    private static Vector3d ToVector(double3 v) => new(v.X, v.Y, v.Z);
}
