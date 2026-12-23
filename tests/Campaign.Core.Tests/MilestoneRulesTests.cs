using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;
using Campaign.Core.Strategies;

namespace Campaign.Core.Tests;

public class MilestoneRulesTests
{
    private const string Vessel = "Surveyor";
    private static readonly WorldBody Star = new("Sun", null, 260_000_000, 0, false, 0, 0, 0, Star: true);
    private static readonly WorldBody Home = new("Kerbin", Star.Id, 600_000, 70_000, true, 84_000_000, 21600, 0, HasOcean: true);
    private static readonly WorldBody Mun = new("Mun", Home.Id, 200_000, 0, true, 2_400_000, 0, 0);
    private static readonly WorldBody Eve = new("Eve", Star.Id, 700_000, 90_000, true, 85_000_000, 0, 0, HasOcean: true);
    private static readonly WorldBody Jool = new("Jool", Star.Id, 6_000_000, 200_000, false, 2_460_000_000, 0, 0);
    private static readonly ContractCatalog WithoutPacks = new([], [Star, Home, Mun, Eve, Jool]);
    private static readonly ContractCatalog Weighted = new(
        [new ContractPack("test", Destinations: new Dictionary<string, double> { [Home.Id] = 1, [Mun.Id] = 2, [Eve.Id] = 5, [Jool.Id] = 6 })],
        WithoutPacks.World);
    private static readonly CampaignContent Content = Fixtures.Content.WithContracts(WithoutPacks);
    private static CampaignState Career(CampaignMode mode = CampaignMode.Campaign) => CampaignState.New(Content, mode, 120);

    [Theory]
    [InlineData(MilestoneKind.FirstLaunch, "", 1600, 0, 0)]
    [InlineData(MilestoneKind.ReachSpace, "", 16000, 2, 3)]
    [InlineData(MilestoneKind.Orbit, "Kerbin", 24000, 2, 5)]
    [InlineData(MilestoneKind.Flyby, "Mun", 26000, 2, 4)]
    [InlineData(MilestoneKind.Orbit, "Mun", 20800, 2, 3)]
    [InlineData(MilestoneKind.Landing, "Mun", 46800, 4, 7)]
    [InlineData(MilestoneKind.ReturnFromSurface, "Mun", 46800, 4, 7)]
    [InlineData(MilestoneKind.ReturnFromSurface, "Eve", 118800, 5, 11)]
    [InlineData(MilestoneKind.Flyby, "Jool", 50000, 2, 4)]
    public void PassiveRewardsMatchTable(MilestoneKind kind, string bodyId, double funds, double science, double reputation)
    {
        var content = Content.WithContracts(Weighted);
        WorldBody? body = Weighted.TryBody(bodyId, out var found) ? found : null;
        double weight = MilestoneRules.Weight(content, body);
        double Reward(Currency currency) => MilestoneRules.StandardReward(currency, kind, body, Home.Id, content.Milestones, weight);
        Assert.Equal(new Payout(funds, science, reputation), new Payout(Reward(Currency.Funds), Reward(Currency.Science), Reward(Currency.Reputation)));
    }

    [Fact]
    public void ARemoteLandingIsExceptionalAndOnlyAtmosphericReturnsGetTheOutlierFactor()
    {
        Assert.Equal(Prestige.Trivial, MilestoneRules.PrestigeOf(MilestoneKind.Landing, Home, Home.Id));
        Assert.Equal(Prestige.Exceptional, MilestoneRules.PrestigeOf(MilestoneKind.Landing, Mun, Home.Id));
        Assert.False(MilestoneRules.IsOutlier(MilestoneKind.ReturnFromSurface, Mun));
        Assert.True(MilestoneRules.IsOutlier(MilestoneKind.ReturnFromSurface, Eve));
        Assert.Equal(2, MilestoneRules.Weight(Content, Mun));
    }

    [Theory]
    [InlineData(MilestoneKind.AltitudeRecord, 500d, 2000d, 7000d, 22000d, 70000d)]
    [InlineData(MilestoneKind.SpeedRecord, 25d, 80d, 250d, 790d, 2500d)]
    [InlineData(MilestoneKind.DistanceRecord, 1000d, 3000d, 10000d, 32000d, 100000d)]
    [InlineData(MilestoneKind.DepthRecord, 10d, 20d, 80d, 240d, 750d)]
    public void HomeRecordThresholdsMatchTable(MilestoneKind kind, double first, double second, double third, double fourth, double fifth) =>
        Assert.Equal(new[] { first, second, third, fourth, fifth }, MilestoneRules.RecordThresholds(kind, Home, Content.Milestones));

    [Fact]
    public void RecordJumpPaysEveryThresholdAndKeepsBestBeyondLastTier()
    {
        var state = Career();
        var jump = MilestoneRules.ObserveRecords(state, Content, Home, Vessel, false, FlightSituation.Flying, 80_000, 0, 0, 0);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, jump.Awarded.Select(e => e.Tier));
        Assert.Equal(new[] { 500d, 2000d, 7000d, 22000d, 70000d }, jump.Awarded.Select(e => e.Value));
        Assert.All(jump.Awarded, e =>
        {
            Assert.Equal(MilestoneKind.AltitudeRecord, e.Kind);
            Assert.Equal((9600, 1), (e.Paid.Funds, e.Paid.Science));
            Assert.Equal(2, e.Paid.Reputation, 3); // what the standing made of it: a hair under, more so as it rises
            Assert.Empty(e.Body);
        });
        Assert.Equal(80_000, jump.State.Milestones.BestRecords[nameof(MilestoneKind.AltitudeRecord)]);
        Assert.Equal(5, jump.State.Milestones.RecordTiers[nameof(MilestoneKind.AltitudeRecord)]);
        Assert.Equal(5, jump.State.Milestones.Unseen);
        var next = MilestoneRules.ObserveRecords(jump.State, Content, Home, Vessel, false, FlightSituation.Flying, 85_000, 0, 0, 0);
        Assert.Empty(next.Awarded);
        Assert.Equal(85_000, next.State.Milestones.BestRecords[nameof(MilestoneKind.AltitudeRecord)]);
        Assert.Equal(0, MilestoneRules.MarkSeen(next.State).Milestones.Unseen);
    }

    [Fact]
    public void RecordTargetsDeduplicateAndPayFractionalStepsAcrossTheTrack()
    {
        var settings = Content.Milestones with { MaxDepthMeters = 45, ScienceBase = 3, ReputationBase = 5 };
        Assert.Equal(new[] { 10d, 45d }, MilestoneRules.RecordThresholds(MilestoneKind.DepthRecord, Home, settings));
        Assert.Equal(new[] { 45d }, MilestoneRules.RecordThresholds(MilestoneKind.DepthRecord, Home, settings with { RecordSplit = 1 }));
        double[] Steps(Currency currency) =>
            [.. Enumerable.Range(1, 5).Select(tier => MilestoneRules.IntervalReward(currency, MilestoneKind.SpeedRecord, null, Home.Id, settings, tier, 5))];
        Assert.Equal(new[] { 0d, 0d, 1d, 0d, 1d }, Steps(Currency.Science));
        Assert.Equal(new[] { 0d, 1d, 0d, 1d, 1d }, Steps(Currency.Reputation));
    }

    [Fact]
    public void HomeAndBodyCapabilitiesConstrainAchievements()
    {
        var state = Career();
        foreach (var kind in Enum.GetValues<MilestoneKind>().Where(MilestoneKinds.IsNonHomeOnly))
            Assert.False(kind.IsApplicable(Home, Home.Id));
        foreach (var kind in new[] { MilestoneKind.Landing, MilestoneKind.FlagPlant, MilestoneKind.BaseConstruction, MilestoneKind.SurfaceEva })
            Assert.False(kind.IsApplicable(Jool, Home.Id));
        Assert.False(MilestoneKind.Splashdown.IsApplicable(Mun, Home.Id));
        Assert.False(MilestoneKind.DepthRecord.IsApplicable(Home with { HasOcean = false }, Home.Id));
        Assert.False(MilestoneKind.Escape.IsApplicable(Star, Home.Id));
        Assert.False(MilestoneKind.ReturnFromOrbit.IsApplicable(Star, Home.Id));
        Assert.True(MilestoneKind.Orbit.IsApplicable(Star, Home.Id));

        Assert.Empty(Arrive(state, Home.Id, FlightSituation.Flying).Awarded);
        Assert.Empty(Arrive(state, Home.Id, FlightSituation.SubOrbital).Awarded);
        Assert.Empty(Arrive(state, Home.Id, FlightSituation.Landed, FlightSituation.Flying, nearLaunchSite: true).Awarded);
        Assert.Equal(MilestoneKind.Landing, Assert.Single(Arrive(state, Home.Id, FlightSituation.Landed, FlightSituation.Flying).Awarded).Kind);
        Assert.Empty(Arrive(state, Jool.Id, FlightSituation.Landed).Awarded);
        Assert.Empty(Arrive(state, Mun.Id, FlightSituation.Splashed).Awarded);
        Assert.Empty(MilestoneRules.FlagPlanted(state, Content, WithoutPacks, Jool.Id, Vessel).Awarded);
        Assert.DoesNotContain(MilestoneRules.Docked(state, Content, WithoutPacks, Jool.Id, FlightSituation.Landed, Vessel, "A", true, true).Awarded,
            e => e.Kind == MilestoneKind.BaseConstruction);
        Assert.Empty(MilestoneRules.ObserveRecords(state, Content, Home with { HasOcean = false },
            Vessel, false, FlightSituation.Splashed, 0, 0, 0, 100).Awarded);
        Assert.Empty(MilestoneRules.ObserveRecords(state, Content, Home,
            Vessel, false, FlightSituation.Flying, 0, 0, 0, 100).Awarded);
        Assert.Empty(MilestoneRules.ObserveRecords(state, Content, Home,
            Vessel, false, FlightSituation.Prelaunch, 1000, 500, 3000, 100).Awarded);
    }

    [Fact]
    public void LaunchedTogetherCanMergeTripsAndReturnWithoutJointFlightAchievements()
    {
        var state = Arrive(Career(), Home.Id, FlightSituation.Orbiting).State;
        state = Arrive(state, Mun.Id, FlightSituation.Landed, leftBody: Home.Id, vessel: "Lander").State;
        Assert.Empty(MilestoneRules.Rendezvous(state, Content, WithoutPacks, Mun.Id, Vessel, true, false).Awarded);
        Assert.Empty(MilestoneRules.CrewTransferred(state, Content, WithoutPacks, Mun.Id, "Lander", Vessel, false).Awarded);
        var copied = MilestoneRules.CrewTransferred(state, Content, WithoutPacks, Mun.Id, "Lander", Vessel, false).State;
        Assert.Equal(TripMarks.Surface | TripMarks.Flyby, copied.Milestones.Trips[Vessel][Mun.Id]);
        Assert.True(copied.Milestones.Trips.ContainsKey("Lander"));

        var docked = MilestoneRules.Docked(state, Content, WithoutPacks, Mun.Id, FlightSituation.Orbiting, Vessel, "Lander", true, false);
        Assert.Empty(docked.Awarded);
        Assert.False(docked.State.Milestones.Trips.ContainsKey("Lander"));
        Assert.Equal(TripMarks.Surface | TripMarks.Flyby, docked.State.Milestones.Trips[Vessel][Mun.Id]);
        Assert.Equal(TripMarks.Orbit, docked.State.Milestones.Trips[Vessel][Home.Id]);
        var back = MilestoneRules.CrewRecovered(docked.State, Content, WithoutPacks, Vessel, 2, hadLaunched: true);
        Assert.Equal(new[] { MilestoneKind.ReturnFromOrbit, MilestoneKind.ReturnFromSurface, MilestoneKind.ReturnFromFlyby, MilestoneKind.CrewRecovery },
            back.Awarded.Select(e => e.Kind));
        Assert.Empty(back.State.Milestones.Trips);
    }

    [Fact]
    public void DistinctLaunchesCanRendezvousDockBuildAndTransferCrew()
    {
        var state = Career();
        Assert.Equal(MilestoneKind.Rendezvous, Assert.Single(MilestoneRules.Rendezvous(state, Content, WithoutPacks, Home.Id, Vessel, true, true).Awarded).Kind);
        Assert.Equal(new[] { MilestoneKind.Docking, MilestoneKind.StationConstruction },
            MilestoneRules.Docked(state, Content, WithoutPacks, Home.Id, FlightSituation.Orbiting, Vessel, "A", true, true).Awarded.Select(e => e.Kind));
        Assert.Equal(new[] { MilestoneKind.Docking, MilestoneKind.BaseConstruction },
            MilestoneRules.Docked(state, Content, WithoutPacks, Mun.Id, FlightSituation.Landed, Vessel, "A", true, true).Awarded.Select(e => e.Kind));
        Assert.Equal(MilestoneKind.CrewTransfer,
            Assert.Single(MilestoneRules.CrewTransferred(state, Content, WithoutPacks, Home.Id, "A", Vessel, true).Awarded).Kind);
    }

    [Fact]
    public void ARepeatWithCrewUpgradesTheLedgerWithoutPayOrAlert()
    {
        var first = Arrive(Career(), Mun.Id, FlightSituation.Orbiting);
        Assert.False(first.State.Milestones.HasCrewed(MilestoneKind.Orbit, Mun.Id));
        Assert.False(first.State.Milestones.ReachedBody(Mun.Id, Home.Id, crewedOnly: true));
        var crew = Arrive(first.State, Mun.Id, FlightSituation.Orbiting, vessel: "Crewsailer", crewed: true);
        Assert.Empty(crew.Awarded);
        Assert.Equal(first.State.Milestones.Unseen, crew.State.Milestones.Unseen);
        Assert.Equal(first.State.Funds, crew.State.Funds);
        Assert.Equal(first.State.ScienceEarned, crew.State.ScienceEarned);
        Assert.Equal(first.State.Reputation, crew.State.Reputation);
        Assert.Equal(Assert.Single(first.Awarded) with { Crewed = true }, Assert.Single(crew.State.Milestones.Entries));
        Assert.True(crew.State.Milestones.HasCrewed(MilestoneKind.Orbit, Mun.Id));
        Assert.True(crew.State.Milestones.ReachedBody(Mun.Id, Home.Id, crewedOnly: true));
    }

    [Fact]
    public void LeadershipInitiativeChangesTheLoggedPayoutAndTheCareerOptionOnlyScalesFunds()
    {
        const string initiative = "LeadershipInitiative";
        const string department = "Operations";
        var definition = new StrategyDefinition(initiative, "Leadership Initiative", "", department, ["Progress"],
            Enum.GetValues<Currency>().Select(currency => new StrategyEffect(EffectKind.Operate, new(1, 1.5),
                currency, Reasons: Reason.Progression, Operation: Operation.Multiply)).ToArray(), new(-1000, -1000));
        var content = Content.WithStrategies(new StrategyCatalog([new(department, department, "", "")], [definition]));
        var state = Career() with
        {
            Strategies = CampaignState.NoStrategies.Add(initiative, 1),
            Options = new CareerOptions(FundsRewards: 2)
        };
        var result = MilestoneRules.ReachSpace(state, content, Home, Vessel, false);
        Assert.Equal(new Payout(48000, 3, Fixtures.Standing(0, 4.5)), Assert.Single(result.Awarded).Paid);
        Assert.Equal((48000, 3, Fixtures.Standing(0, 4.5)), (result.State.Funds, result.State.ScienceEarned, result.State.Reputation));
    }

    [Fact]
    public void SandboxKeepsTheLedgerWithZeroPayouts()
    {
        var state = Career(CampaignMode.Sandbox) with { Funds = 100, ScienceBonus = 3, Reputation = 4 };
        var result = MilestoneRules.ReachSpace(state, Content, Home, Vessel, true);
        Assert.Equal(Payout.None, Assert.Single(result.Awarded).Paid);
        Assert.Equal((state.Funds, state.ScienceEarned, state.Reputation), (result.State.Funds, result.State.ScienceEarned, result.State.Reputation));
        Assert.True(result.State.Milestones.HasCrewed(MilestoneKind.ReachSpace, Home.Id));
    }

    [Fact]
    public void SaveRoundTripsAllMilestoneDataAndReadsLegacySchemaThree()
    {
        var state = Arrive(Career(), Mun.Id, FlightSituation.Orbiting, leftBody: Home.Id).State;
        state = MilestoneRules.ObserveRecords(state, Content, Home, "Homeflight", true, FlightSituation.Flying, 350, 125, 2200, 0).State;
        byte[] bytes = SaveCodec.Encode(new(Guid.NewGuid(), state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));
        var read = SaveCodec.Decode(bytes, Content);
        Assert.Equal(bytes, SaveCodec.Encode(read));
        Assert.Equal(state.Milestones.Entries.ToArray(), read.State.Milestones.Entries.ToArray());
        Assert.Equal(state.Milestones.BestRecords.ToArray(), read.State.Milestones.BestRecords.ToArray());
        Assert.Equal(state.Milestones.RecordTiers.ToArray(), read.State.Milestones.RecordTiers.ToArray());
        Assert.Equal(state.Milestones.Trips[Vessel].ToArray(), read.State.Milestones.Trips[Vessel].ToArray());
        Assert.Equal(state.Milestones.Unseen, read.State.Milestones.Unseen);

        var legacy = JsonNode.Parse(bytes)!.AsObject();
        legacy.Remove("Milestones");
        Assert.Same(MilestoneBook.Empty, SaveCodec.Decode(Encoding.UTF8.GetBytes(legacy.ToJsonString()), Content).State.Milestones);
    }

    [Theory]
    [InlineData("Kind", "unknown")]
    [InlineData("Kind", "0")]
    [InlineData("Value", "-1")]
    [InlineData("UniverseSeconds", "Infinity")]
    public void SaveRefusesCorruptMilestoneEntries(string field, string invalid)
    {
        var state = MilestoneRules.ReachSpace(Career(), Content, Home, Vessel, true).State;
        var save = new CampaignSave(Guid.NewGuid(), state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty);
        var json = JsonNode.Parse(SaveCodec.Encode(save))!;
        json["Milestones"]!["Entries"]![0]![field] = invalid == "-1" ? JsonValue.Create(-1) : JsonValue.Create(invalid);
        Assert.Throws<SaveException>(() => SaveCodec.Decode(Encoding.UTF8.GetBytes(json.ToJsonString()), Content));
    }

    private static MilestoneResult Arrive(CampaignState state, string body, FlightSituation situation,
        FlightSituation? previous = FlightSituation.Flying, string? leftBody = null, bool nearLaunchSite = false,
        string vessel = Vessel, bool crewed = false) =>
        MilestoneRules.RecordArrival(state, Content, WithoutPacks, vessel, crewed, body, situation, previous, leftBody, nearLaunchSite);
}
