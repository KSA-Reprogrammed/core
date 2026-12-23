using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class RelayTests
{
    // Home power 100 and scale 1: an antenna of power p reaches home at 10 sqrt(p), and one of power q at sqrt(p q).
    private static readonly LinkSettings Settings = new(HomeAntennaPower: 100, RangeScale: 1, SignalExponent: 1,
        ActiveEcFactor: 1, IdleEcFactor: 0);
    private static readonly Sphere Home = new(new(0, 0, 0), 1);
    private static readonly Sphere Moon = new(new(50, 0, 0), 2);
    private static readonly Vector3d BehindMoon = new(55, 0, 0);

    private static LinkState Best(double power, Vector3d vessel, RelayNode[] relays, Sphere[] others, int self = -1)
    {
        var open = Past([Home, .. others]);
        return RelayRules.Best(Settings, power, vessel, LinkRules.Evaluate(vessel, Home, open), relays,
            RelayRules.Routes(Settings, relays, Home, open), open, self);
    }

    [Fact]
    public void WithoutRelaysTheLinkIsTheDirectOne()
    {
        var direct = LinkRules.Evaluate(BehindMoon, Home, Past(Home, Moon));
        Assert.Equal(direct, Best(100, BehindMoon, [], [Moon]));
        Assert.False(direct.LineOfSight);
    }

    [Fact]
    public void ARelayInViewOfBothCarriesAHiddenVesselHome()
    {
        var relay = new RelayNode(new(50, 20, 0), 100);
        var link = Best(100, BehindMoon, [relay], [Moon]);
        Assert.True(link.ViaRelay);
        Assert.Equal((relay.Position - BehindMoon).Length, link.DistanceMeters, 9);
        double upstream = LinkRules.Strength(relay.Position.Length - 1, 100);
        Assert.Equal(upstream, link.Upstream, 9);
        Assert.Equal(LinkRules.Strength(link.DistanceMeters, 100) * upstream, LinkRules.Strength(Settings, 100, link), 9);
    }

    [Fact]
    public void ARelayItselfHiddenOrOutOfRangeCarriesNothing()
    {
        Assert.False(Best(100, BehindMoon, [new(new(60, 0, 0), 100)], [Moon]).LineOfSight);   // behind the moon too
        Assert.False(Best(100, BehindMoon, [new(new(50, 20, 0), 0.01)], [Moon]).ViaRelay);     // 1 from home at most
    }

    [Fact]
    public void RelaysChainAndThePathKeepsTheProductOfItsHops()
    {
        // The far relay cannot reach home by itself (range 10 sqrt(4) = 20 < 39) but reaches the near one (sqrt(4 x 400) = 40).
        RelayNode near = new(new(0, 20, 0), 400), far = new(new(0, 40, 0), 4);
        var routes = RelayRules.Routes(Settings, [far, near], Home, Past(Home));
        double nearHome = LinkRules.Strength(19, 200);
        Assert.Equal(nearHome, routes.Upstream[1], 9);
        Assert.Equal(LinkRules.Strength(20, 40) * nearHome, routes.Upstream[0], 9);
        Assert.Equal([2, 1], routes.Hops);
    }

    [Fact]
    public void ASignalTakesTheWayThatKeepsMostNotTheOneOfFewestHops()
    {
        // The far relay reaches home by itself, weakly (range 10 sqrt(25) = 50 for 39), and far better through the
        // near one.
        RelayNode near = new(new(0, 20, 0), 400), far = new(new(0, 40, 0), 25);
        var routes = RelayRules.Routes(Settings, [far, near], Home, Past(Home));
        Assert.Equal([2, 1], routes.Hops);
        Assert.Equal([1, -1], routes.Next);
        Assert.Equal(LinkRules.Strength(20, 100) * LinkRules.Strength(19, 200), routes.Upstream[0], 9);
        Assert.True(routes.Upstream[0] > LinkRules.Strength(39, 50));
    }

    [Fact]
    public void AVesselTakesTheRelayThatLeavesMost()
    {
        // Just behind the moon the vessel sees a relay close by, which needs a second one (hidden from the vessel) to
        // get home, and a far one: the way through the close one keeps more.
        Vector3d vessel = new(53, 0, 0);
        RelayNode close = new(new(53, 6, 0), 1), second = new(new(30, 0, 0), 10000), lone = new(new(50, -80, 0), 100);
        RelayNode[] relays = [close, second, lone];
        var routes = RelayRules.Routes(Settings, relays, Home, Past(Home, Moon));
        Assert.Equal([2, 1, 2], routes.Hops);
        var link = RelayRules.Best(Settings, 100, vessel, LinkRules.Evaluate(vessel, Home, Past(Home, Moon)), relays, routes, Past(Home, Moon), -1, out int through);
        Assert.Equal(0, through);
        Assert.True(LinkRules.Strength(Settings, 100, link) > RelayRules.Hop(Settings, vessel, 100, lone, Past(Home, Moon)) * routes.Upstream[2]);
    }

    // ---- Two antennas: one to link with, one to relay with -------------------------------------------------

    [Fact]
    public void OthersReachARelayByItsRelayAntennaNotItsStrongest()
    {
        // The relay links home with a strong dish (range 10 sqrt(10000) = 1000) and serves others with a small relay
        // antenna (power 1): a vessel of power 100 reaches it within sqrt(100 x 1) = 10, not sqrt(100 x 10000) = 1000.
        RelayNode relay = new(new(56, 7, 0), Power: 10000, Relay: 1);
        var routes = RelayRules.Routes(Settings, [relay], Home, Past(Home, Moon));
        Assert.Equal(LinkRules.Strength(relay.Position.Length - 1, 1000), routes.Upstream[0], 9);
        Assert.False(Best(100, new(70, 0, 0), [relay], [Moon]).LineOfSight);   // behind the moon, 15.7 from the relay
        var near = BehindMoon;                                                  // behind the moon, 7.1 from it
        var link = Best(100, near, [relay], [Moon]);
        Assert.True(link.ViaRelay);
        Assert.Equal(1, link.PeerPower);
        Assert.Equal(LinkRules.Strength((relay.Position - near).Length, 10) * routes.Upstream[0], LinkRules.Strength(Settings, 100, link), 9);
    }

    [Fact]
    public void ARelaySendsOnWithItsStrongestAntennaToTheNextOnesRelayAntenna()
    {
        // Far: strong dish (400), small relay antenna (1). Near: one relay antenna of 100.
        // Far up to near is sqrt(400 x 100) = 200 in range; near could not send up to far (sqrt(100 x 1) = 10).
        RelayNode far = new(new(0, 150, 0), Power: 400, Relay: 1), near = new(new(0, 50, 0), 100);
        var table = new double[2, 2];
        RelayRules.Hops(Settings, [far, near], Past(Home), table);
        Assert.Equal(LinkRules.Strength(100, 200), table[0, 1], 9);
        Assert.Equal(0, table[1, 0]);
        // Far reaches home by itself (range 10 sqrt(400) = 200 for 149) and keeps more through near.
        var routes = RelayRules.Routes(Settings, [far, near], Home, Past(Home));
        Assert.Equal([1, -1], routes.Next);
        Assert.Equal(table[0, 1] * LinkRules.Strength(49, 100), routes.Upstream[0], 9);
        Assert.True(routes.Upstream[0] > LinkRules.Strength(149, 200));
    }

    [Fact]
    public void TheDirectLinkIsKeptWhenItIsTheStronger()
    {
        var vessel = new Vector3d(0, 5, 0);
        Assert.False(Best(100, vessel, [new(new(0, 60, 0), 100)], []).ViaRelay);
    }

    [Fact]
    public void AWeakDirectLinkGivesWayToAStrongerOneThroughARelay()
    {
        // 98 from home with a range of 100: next to nothing direct; a strong relay halfway keeps far more.
        var vessel = new Vector3d(0, 99, 0);
        RelayNode relay = new(new(0, 50, 0), 10000);
        var link = Best(100, vessel, [relay], []);
        Assert.True(link.ViaRelay);
        Assert.True(LinkRules.Strength(Settings, 100, link) > LinkRules.Strength(98, 100));
    }

    [Fact]
    public void AVesselDoesNotRelayForItself()
    {
        var relay = new RelayNode(new(50, 20, 0), 100);
        Assert.False(Best(100, relay.Position, [relay], [], self: 0).ViaRelay);
    }

    [Fact]
    public void TheHomeBodyHidesARelayBehindIt()
    {
        var relay = new RelayNode(new(-5, 0, 0), 100);
        Assert.False(Best(100, new(5, 0, 0), [relay], []).ViaRelay);
    }

    [Fact]
    public void QualityCountsTheRangeToTheRelayAndTheWayHome()
    {
        TransmitterDefinition[] antennas = [new(MbPerSecond: 2, EcPerSecond: 1, AntennaPower: 100)];
        var quality = LinkRules.Quality(Settings, antennas, new(true, 10, PeerPower: 4, Upstream: 0.5));
        Assert.Equal(20, quality.MaxRangeMeters, 9);
        Assert.Equal(LinkRules.Strength(10, 20) * 0.5, quality.Strength, 9);
        Assert.Equal(2 * quality.Strength, quality.MbPerSecond, 9);
    }

    // ---- The home station ------------------------------------------------------------------------------------

    private static readonly Vector3d Station = new(0, 1, 0);

    [Fact]
    public void AStationReceivesOnlyOnItsSideOfTheHomeBody()
    {
        var over = LinkRules.Evaluate(new(0, 5, 0), Home, Past(Home), Station);
        Assert.Equal(new LinkState(true, 4), over);
        var behind = LinkRules.Evaluate(new(0, -5, 0), Home, Past(Home), Station);
        Assert.False(behind.LineOfSight);
        Assert.True(LinkRules.Evaluate(new(0, -5, 0), Home, Past(Home)).LineOfSight);   // anywhere on the surface, without one
        Assert.True(LinkRules.Evaluate(new(0.01, 1, 0), Home, Past(Home), Station).LineOfSight);   // standing next to it
        Assert.False(LinkRules.Evaluate(new(0, 60, 0), Home, Past(Home, new(new(0, 30, 0), 2)), Station).LineOfSight);
    }

    [Fact]
    public void ARelayInViewOfTheStationCarriesAVesselBehindTheHomeBody()
    {
        Vector3d vessel = new(0, -5, 0);
        RelayNode relay = new(new(8, 4, 0), 100);
        var open = Past(Home);
        var routes = RelayRules.Routes(Settings, [relay], Home, open, Station);
        Assert.Equal(LinkRules.Strength((relay.Position - Station).Length, 100), routes.Upstream[0], 9);
        Assert.Equal(-1, routes.Next[0]);
        var link = RelayRules.Best(Settings, 100, vessel, LinkRules.Evaluate(vessel, Home, open, Station), [relay], routes, open, -1, out int through);
        Assert.True(link.ViaRelay);
        Assert.Equal(0, through);
    }

    [Fact]
    public void EachRelayKnowsWhereItSendsOn()
    {
        RelayNode near = new(new(0, 20, 0), 400), far = new(new(0, 40, 0), 4);
        Assert.Equal([1, -1], RelayRules.Routes(Settings, [far, near], Home, Past(Home)).Next);
    }
}