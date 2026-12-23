using System.Collections.Immutable;
using Campaign.Core.Contracts;
using static Campaign.Core.Tests.ContractKit;

namespace Campaign.Core.Tests;

/// <summary>Vessels, scenes and content for the contract tests. Home is Kerbin; one vessel "v1" in low Kerbin orbit by default.</summary>
internal static class ContractKit
{
    public const string Home = Fixtures.Kerbin;

    /// <summary>The star system as generators see it.</summary>
    public static readonly WorldBody[] World =
    [
        new(Fixtures.Kerbin, Fixtures.Sun, 600_000, 70_000, true, 84_159_286, 21_549, 3.5316e12),
        new(Fixtures.Mun, Fixtures.Kerbin, 200_000, 0, true, 2_429_559, 138_984, 6.5138e10),
        new(Fixtures.Duna, Fixtures.Sun, 320_000, 50_000, true, 47_921_949, 65_517, 3.0136e11),
        new(Fixtures.Sun, null, 261_600_000, 0, false, 1e13, 432_000, 1.1723e18, Star: true)
    ];

    public static Sighting Ship(string body = Fixtures.Kerbin, FlightSituation situation = FlightSituation.Orbiting, string vessel = "v1",
        double altitude = 100_000, double speed = 2_300, double apoapsis = 100_000, double periapsis = 100_000, double inclination = 0,
        double eccentricity = 0, double period = 2_000, int crew = 1, int capacity = 1, double launchedAt = 0) =>
        new(vessel, body, situation, altitude, speed, apoapsis, periapsis, inclination, eccentricity, period, crew, capacity, launchedAt);

    public static Scene See(Sighting? vessel, double now = 0, double acceptedAt = 0) => new(Home, now, acceptedAt, vessel);

    public static Scene Science(bool recovered, params SubjectId[] subjects) => new(Home, 0, 0, Science: subjects, Recovered: recovered);

    public static Reach Be(FlightSituation situation, string? body = null) => new([situation], body);

    /// <summary>The fixture content with these contracts in one pack, "Test".</summary>
    public static CampaignContent With(params ContractDefinition[] contracts) =>
        Fixtures.Content.WithContracts(new ContractCatalog([new ContractPack("Test", Contracts: contracts)], []));

    /// <summary>Feat or trip names, built here rather than from <c>ContractBook.Empty.Feats</c>.</summary>
    public static ImmutableSortedSet<string> Names(params string[] names) => ImmutableSortedSet.Create(StringComparer.Ordinal, names);

    public static bool MetAt(this Objectives.Verdict verdict, string path) => verdict.Status.Single(s => s.Path == path).Met;
}

/// <summary>Judging a contract's goal: conditions, groups, order, vessels, time, and rewards.</summary>
public class ContractObjectiveTests
{
    private static Objectives.Verdict Judge(Objective goal, Scene scene, ContractProgress? progress = null) =>
        Objectives.Judge(goal, scene, progress ?? ContractProgress.None);

    private static bool Complete(Objective goal, Sighting vessel) => Judge(goal, See(vessel)).Complete;

    // ---- Conditions ----------------------------------------------------------------------------------------

    [Fact]
    public void ReachNeedsTheBodyAndOneOfTheSituations()
    {
        var reach = new Reach([FlightSituation.Orbiting, FlightSituation.Escaping], Fixtures.Mun);
        Assert.True(reach.Met(See(Ship(Fixtures.Mun))));
        Assert.True(reach.Met(See(Ship(Fixtures.Mun, FlightSituation.Escaping))));
        Assert.False(reach.Met(See(Ship(Fixtures.Mun, FlightSituation.Landed))));
        Assert.False(reach.Met(See(Ship(Fixtures.Kerbin))));
        Assert.False(reach.Met(See(null)));
    }

    [Fact]
    public void ReachAtHomeMeansTheHomeBody()
    {
        var reach = Be(FlightSituation.Landed, Scene.HomeToken);
        Assert.True(reach.Met(See(Ship(Fixtures.Kerbin, FlightSituation.Landed))));
        Assert.False(reach.Met(See(Ship(Fixtures.Mun, FlightSituation.Landed))));
        Assert.True(Be(FlightSituation.Landed).Met(See(Ship(Fixtures.Mun, FlightSituation.Landed))));  // no body: anywhere
    }

    [Fact]
    public void ReachHoldsAltitudeAndSpeedBounds()
    {
        var reach = new Reach([FlightSituation.Flying], Fixtures.Kerbin, MinAltitude: 10_000, MaxAltitude: 20_000, MinSpeed: 300);
        Assert.True(reach.Met(See(Ship(situation: FlightSituation.Flying, altitude: 15_000, speed: 400))));
        Assert.True(reach.Met(See(Ship(situation: FlightSituation.Flying, altitude: 10_000, speed: 300))));
        Assert.False(reach.Met(See(Ship(situation: FlightSituation.Flying, altitude: 9_999, speed: 400))));
        Assert.False(reach.Met(See(Ship(situation: FlightSituation.Flying, altitude: 20_001, speed: 400))));
        Assert.False(reach.Met(See(Ship(situation: FlightSituation.Flying, altitude: 15_000, speed: 299))));
    }

    [Fact]
    public void OrbitHoldsEveryBound()
    {
        var orbit = new Orbit(Fixtures.Kerbin, MinApoapsis: 90_000, MaxApoapsis: 110_000, MinPeriapsis: 80_000, MaxPeriapsis: 100_000,
            MinInclination: 80, MaxInclination: 100, MinEccentricity: 0.01, MaxEccentricity: 0.1, MinPeriod: 1_000, MaxPeriod: 3_000);
        Sighting Good(double ap = 100_000, double pe = 90_000, double inc = 90, double ecc = 0.05, double period = 2_000) =>
            Ship(apoapsis: ap, periapsis: pe, inclination: inc, eccentricity: ecc, period: period);
        Assert.True(orbit.Met(See(Good())));
        Assert.False(orbit.Met(See(Good(ap: 89_000))));
        Assert.False(orbit.Met(See(Good(ap: 111_000))));
        Assert.False(orbit.Met(See(Good(pe: 79_000))));
        Assert.False(orbit.Met(See(Good(pe: 101_000))));
        Assert.False(orbit.Met(See(Good(inc: 79))));
        Assert.False(orbit.Met(See(Good(inc: 101))));
        Assert.False(orbit.Met(See(Good(ecc: 0.001))));
        Assert.False(orbit.Met(See(Good(ecc: 0.2))));
        Assert.False(orbit.Met(See(Good(period: 999))));
        Assert.False(orbit.Met(See(Good(period: 3_001))));
        Assert.False(orbit.Met(See(Good() with { Body = Fixtures.Mun })));
    }

    [Fact]
    public void OrbitNeedsToBeOrbiting()
    {
        var orbit = new Orbit(Fixtures.Kerbin, MinApoapsis: 90_000);
        Assert.True(orbit.Met(See(Ship())));
        Assert.False(orbit.Met(See(Ship(situation: FlightSituation.SubOrbital))));
        Assert.False(orbit.Met(See(Ship(situation: FlightSituation.Escaping))));
    }

    // ---- Sticky and in sequence ----------------------------------------------------------------------------

    [Fact]
    public void ConditionThatIsNotStickyRevertsWhenNoLongerMet()
    {
        var goal = new All([Be(FlightSituation.Orbiting, Home), Be(FlightSituation.Landed, Fixtures.Mun)]);
        var orbiting = Judge(goal, See(Ship()));
        Assert.True(orbiting.MetAt("0"));
        Assert.DoesNotContain("0", orbiting.Progress.Done);
        Assert.False(Judge(goal, See(Ship(situation: FlightSituation.Landed)), orbiting.Progress).MetAt("0"));
    }

    [Fact]
    public void StickyConditionStaysMet()
    {
        var goal = new All([Be(FlightSituation.Orbiting, Home) with { Sticky = true }, Be(FlightSituation.Landed, Fixtures.Mun)]);
        var orbiting = Judge(goal, See(Ship()));
        Assert.Contains("0", orbiting.Progress.Done);
        var landed = Judge(goal, See(Ship(situation: FlightSituation.Landed)), orbiting.Progress);
        Assert.True(landed.MetAt("0"));
        Assert.Contains("0", landed.Progress.Done);
    }

    [Fact]
    public void InSequenceWaitsForTheOnesBefore()
    {
        var goal = new All([
            Be(FlightSituation.Landed, Fixtures.Mun) with { Sticky = true },
            Be(FlightSituation.Orbiting, Home) with { Sticky = true, InSequence = true }]);
        var early = Judge(goal, See(Ship()));                                   // its own condition holds, but not its turn
        Assert.False(early.MetAt("1"));
        Assert.Empty(early.Progress.Done);
        var landed = Judge(goal, See(Ship(Fixtures.Mun, FlightSituation.Landed)), early.Progress);
        Assert.False(landed.Complete);
        var back = Judge(goal, See(Ship()), landed.Progress);
        Assert.True(back.Complete);
    }

    // ---- Groups --------------------------------------------------------------------------------------------

    private static readonly Objective Yes = Be(FlightSituation.Orbiting, Fixtures.Kerbin);
    private static readonly Objective AlsoYes = new Contracts.Crew(Min: 1);
    private static readonly Objective No = Be(FlightSituation.Landed);

    [Fact]
    public void AllNeedsEveryPart()
    {
        Assert.True(Complete(new All([Yes, AlsoYes]), Ship()));
        Assert.False(Complete(new All([Yes, No]), Ship()));
    }

    [Fact]
    public void AnyNeedsOnePart()
    {
        Assert.True(Complete(new Any([No, Yes]), Ship()));
        Assert.False(Complete(new Any([No, No]), Ship()));
    }

    [Fact]
    public void AtLeastNeedsItsCount()
    {
        Assert.True(Complete(new AtLeast(2, [Yes, No, AlsoYes]), Ship()));
        Assert.False(Complete(new AtLeast(2, [Yes, No, No]), Ship()));
    }

    [Fact]
    public void OptionalPartsDoNotCount()
    {
        Assert.True(Complete(new All([Yes, No with { Optional = true }]), Ship()));
        Assert.False(Complete(new Any([Yes with { Optional = true }, No]), Ship()));
        Assert.False(Complete(new AtLeast(1, [Yes with { Optional = true }, No]), Ship()));
    }

    // ---- One vessel ----------------------------------------------------------------------------------------

    /// <summary>The shape of the imported "Establish Stable Orbit &amp; Return".</summary>
    private static readonly Objective OrbitAndReturn = new SameVessel([
        Be(FlightSituation.Orbiting, Scene.HomeToken) with { Sticky = true, InSequence = true },
        new Reach([FlightSituation.Landed, FlightSituation.Splashed], Scene.HomeToken) { InSequence = true }]);

    [Fact]
    public void SameVesselDoesNotCountAnotherVesselsDoings()
    {
        var orbited = Judge(OrbitAndReturn, See(Ship(vessel: "a")));
        Assert.Contains("0@a", orbited.Progress.Done);
        var other = Judge(OrbitAndReturn, See(Ship(situation: FlightSituation.Landed, vessel: "b")), orbited.Progress);
        Assert.False(other.Complete);
        Assert.False(other.MetAt("0"));
    }

    [Fact]
    public void OneVesselOrbitingThenLandingHomeCompletesOrbitAndReturn()
    {
        var orbited = Judge(OrbitAndReturn, See(Ship(vessel: "a")));
        Assert.False(orbited.Complete);
        var other = Judge(OrbitAndReturn, See(Ship(situation: FlightSituation.Landed, vessel: "b")), orbited.Progress);
        var back = Judge(OrbitAndReturn, See(Ship(situation: FlightSituation.Splashed, vessel: "a")), other.Progress);
        Assert.True(back.Complete);
    }

    // ---- Duration ------------------------------------------------------------------------------------------

    [Fact]
    public void DurationCompletesAfterThePartsBeforeHeldLongEnough()
    {
        var goal = new All([Be(FlightSituation.Orbiting, Home), new Duration(10)]);
        var start = Judge(goal, See(Ship(), now: 100));
        Assert.False(start.Complete);
        Assert.Equal(100, start.Progress.Since["1"]);
        var halfway = Judge(goal, See(Ship(), now: 105), start.Progress);
        Assert.False(halfway.Complete);
        Assert.Equal(5, halfway.Status.Single(s => s.Path == "1").HeldSeconds, 9);
        Assert.True(Judge(goal, See(Ship(), now: 110), halfway.Progress).Complete);
    }

    [Fact]
    public void DurationRestartsWhenThePartsBreak()
    {
        var goal = new All([Be(FlightSituation.Orbiting, Home), new Duration(10)]);
        var start = Judge(goal, See(Ship(), now: 0));
        var broken = Judge(goal, See(Ship(situation: FlightSituation.SubOrbital), now: 5), start.Progress);
        Assert.False(broken.Progress.Since.ContainsKey("1"));
        var again = Judge(goal, See(Ship(), now: 6), broken.Progress);
        Assert.False(Judge(goal, See(Ship(), now: 15), again.Progress).Complete);
        Assert.True(Judge(goal, See(Ship(), now: 16), again.Progress).Complete);
    }

    // ---- Science and flags ---------------------------------------------------------------------------------

    [Fact]
    public void ReturnScienceMatchesBodyFromAScienceScene()
    {
        Assert.True(new ReturnScience(Fixtures.Mun).Met(Science(true, Fixtures.TempMunLow)));
        Assert.False(new ReturnScience(Fixtures.Mun).Met(Science(true, Fixtures.TempLow)));
        Assert.True(new ReturnScience(Scene.HomeToken).Met(Science(true, Fixtures.TempLow)));
        Assert.True(new ReturnScience().Met(Science(false, Fixtures.TempMunLow)));
        Assert.False(new ReturnScience().Met(See(Ship())));
    }

    [Fact]
    public void ReturnScienceMergedSituationCoversItsParts()
    {
        var space = new ReturnScience(Situation: ScienceSituation.Space);
        Assert.True(space.Met(Science(true, Fixtures.TempLow)));
        Assert.True(space.Met(Science(true, Fixtures.TempHigh)));
        Assert.False(space.Met(Science(true, Fixtures.TempLanded)));
        Assert.False(new ReturnScience(Situation: ScienceSituation.InSpaceHigh).Met(Science(true, Fixtures.TempLow)));
    }

    [Fact]
    public void ReturnScienceMatchesExperiment()
    {
        Assert.True(new ReturnScience(Experiment: "mag").Met(Science(true, Fixtures.TempLow, Fixtures.MagSpace)));
        Assert.False(new ReturnScience(Experiment: "mag").Met(Science(true, Fixtures.TempLow)));
    }

    [Fact]
    public void ReturnScienceMethodRecoverOrTransmit()
    {
        var recover = new ReturnScience(Method: ScienceMethod.Recover);
        var transmit = new ReturnScience(Method: ScienceMethod.Transmit);
        Assert.True(recover.Met(Science(true, Fixtures.TempLow)));
        Assert.False(recover.Met(Science(false, Fixtures.TempLow)));
        Assert.True(transmit.Met(Science(false, Fixtures.TempLow)));
        Assert.False(transmit.Met(Science(true, Fixtures.TempLow)));
    }

    [Fact]
    public void ReturnScienceLatches()
    {
        var goal = new All([new ReturnScience(Fixtures.Mun), Be(FlightSituation.Landed, Fixtures.Mun)]);
        var returned = Judge(goal, Science(true, Fixtures.TempMunLow));
        Assert.Contains("0", returned.Progress.Done);
        Assert.True(Judge(goal, See(Ship()), returned.Progress).MetAt("0"));
    }

    [Fact]
    public void PlantFlagLatchesFromTheFlagsBody()
    {
        Scene Flag(string body) => new(Home, 0, 0, FlagBody: body);
        Assert.True(new PlantFlag(Fixtures.Mun).Met(Flag(Fixtures.Mun)));
        Assert.False(new PlantFlag(Fixtures.Duna).Met(Flag(Fixtures.Mun)));
        Assert.True(new PlantFlag().Met(Flag(Fixtures.Duna)));
        Assert.True(new PlantFlag(Scene.HomeToken).Met(Flag(Fixtures.Kerbin)));
        Assert.False(new PlantFlag(Fixtures.Mun).Met(See(Ship(Fixtures.Mun, FlightSituation.Landed))));
        var goal = new All([new PlantFlag(Fixtures.Mun), No]);
        var planted = Judge(goal, Flag(Fixtures.Mun));
        Assert.Contains("0", planted.Progress.Done);
        Assert.True(Judge(goal, See(Ship()), planted.Progress).MetAt("0"));
    }

    // ---- Rewards and progress ------------------------------------------------------------------------------

    [Fact]
    public void ObjectiveRewardIsReportedOnce()
    {
        var paid = Yes with { Reward = new(10) };
        var goal = new All([paid, No]);
        var first = Judge(goal, See(Ship()));
        Assert.Same(paid, Assert.Single(first.Rewarded));
        var second = Judge(goal, See(Ship()), first.Progress);
        Assert.Empty(second.Rewarded);
        var away = Judge(goal, See(Ship(situation: FlightSituation.SubOrbital)), second.Progress);
        Assert.Empty(Judge(goal, See(Ship()), away.Progress).Rewarded);
    }

    [Fact]
    public void WithoutForgetsOnlyThatVessel()
    {
        var progress = new ContractProgress(ContractProgress.None.Done.Union(["0@a", "0@b", "1", "2@ba"]),
            ContractProgress.None.Since.Add("3@a", 1).Add("3@b", 2));
        var left = progress.Without("a");
        Assert.Equal(["0@b", "1", "2@ba"], left.Done);
        Assert.Equal(["3@b"], left.Since.Keys);
    }
}
