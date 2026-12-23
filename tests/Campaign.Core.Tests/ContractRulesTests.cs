using Campaign.Core.Contracts;
using static Campaign.Core.Tests.ContractKit;

namespace Campaign.Core.Tests;

/// <summary>Taking, completing, failing and giving up contracts, what time does to them, and what vessels have done.</summary>
public class ContractRulesTests
{
    private static readonly Objective OrbitHome = Be(FlightSituation.Orbiting, Scene.HomeToken);

    /// <summary>
    /// A new career with 1000 funds. Its book is built afresh rather than <c>ContractBook.Empty</c>, whose Feats come out
    /// null (see <see cref="NewCareerBookHasNoFeats"/>), so the other tests here judge their own behaviour.
    /// </summary>
    private static CampaignState Fresh() => Fixtures.NewState() with { Funds = 1000, Contracts = new ContractBook() };

    private static string[] Ids(IEnumerable<ContractDefinition> contracts) => [.. contracts.Select(c => c.Id)];

    private static CampaignState Taken(CampaignState state, CampaignContent content, params string[] ids)
    {
        foreach (string id in ids)
        {
            var outcome = ContractRules.Accept(state, content, id);
            Assert.True(outcome.Ok, outcome.Error);
            state = outcome.State;
        }
        return state;
    }

    private static CampaignContent WithMissionControl(params ContractDefinition[] contracts) =>
        new CampaignContent(Fixtures.Data() with
        {
            Economy = new EconomySettings(1000,
                [new FacilityDefinition("mission", "Mission Control", [100], FacilityLimit.ActiveContracts, [1, 2])])
        }).WithContracts(new ContractCatalog([new ContractPack("Test", Contracts: contracts)], []));

    // ---- Off ----------------------------------------------------------------------------------------------

    [Fact]
    public void SandboxHasNoContracts()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome));
        var sandbox = Fixtures.NewState(CampaignMode.Sandbox);
        Assert.Empty(ContractRules.Available(sandbox, content));
        Assert.False(ContractRules.Accept(sandbox, content, "c1").Ok);
        var seen = ContractRules.Observe(sandbox, content, Ship());
        Assert.Same(sandbox, seen.State);
        Assert.Empty(seen.News);
    }

    [Fact]
    public void EmptyCatalogHasNoContracts()
    {
        var state = Fresh();
        Assert.Empty(ContractRules.Available(state, Fixtures.Content));
        Assert.False(ContractRules.Accept(state, Fixtures.Content, "c1").Ok);
        var seen = ContractRules.Observe(state, Fixtures.Content, Ship());
        Assert.Same(state, seen.State);
        Assert.Empty(seen.News);
    }

    [Fact]
    public void NewCareerBookHasNoFeats()
    {
        var state = Fixtures.NewState();
        Assert.NotNull(state.Contracts.Feats);
        Assert.Empty(state.Contracts.Feats);
        var content = With(new ContractDefinition("c1", "One", OrbitHome));
        Assert.Equal(["Orbit:Kerbin", "Space:Kerbin"], ContractRules.Observe(state, content, Ship()).State.Contracts.Feats);
    }

    // ---- On offer -----------------------------------------------------------------------------------------

    [Fact]
    public void AvailableNeedsRequirementsNotActiveAndCompletionsLeft()
    {
        var content = With(
            new ContractDefinition("first", "First", OrbitHome),
            new ContractDefinition("then", "Then", OrbitHome, Requirements: [new Completed("first")]),
            new ContractDefinition("again", "Again", OrbitHome, MaxCompletions: 0));
        var state = Fresh();
        Assert.Equal(["first", "again"], Ids(ContractRules.Available(state, content)));
        var done = state with { Contracts = state.Contracts with { Completed = state.Contracts.Completed.Add("first", 1).Add("again", 5) } };
        Assert.Equal(["then", "again"], Ids(ContractRules.Available(done, content)));
        Assert.Equal(["again"], Ids(ContractRules.Available(Taken(done, content, "then"), content)));
    }

    [Fact]
    public void CompletedRequirementCountsCooldownAndInvert()
    {
        var content = With(new ContractDefinition("first", "First", OrbitHome, MaxCompletions: 0));
        var state = Fresh() with { UniverseSeconds = 120 };
        CampaignState After(int count, double at) => state with
        {
            Contracts = state.Contracts with
            {
                Completed = state.Contracts.Completed.SetItem("first", count),
                CompletedAt = state.Contracts.CompletedAt.SetItem("first", at)
            }
        };
        Assert.False(new Completed("first", MinCount: 2).Met(After(1, 0), content));
        Assert.True(new Completed("first", MinCount: 2).Met(After(2, 0), content));
        Assert.False(new Completed("first", CooldownSeconds: 100).Met(After(1, 50), content));
        Assert.True(new Completed("first", CooldownSeconds: 100).Met(After(1, 20), content));
        var never = new Completed("first") { Invert = true };
        Assert.True(never.Met(state, content));
        Assert.False(never.Met(After(1, 0), content));
    }

    // ---- Accept -------------------------------------------------------------------------------------------

    [Fact]
    public void AcceptPaysTheAdvanceScaledAndMakesItActive()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome, Advance: new(100, 5, 3)));
        var state = Fresh() with { Options = new CareerOptions(FundsRewards: 2), UniverseSeconds = 42 };
        var outcome = ContractRules.Accept(state, content, "c1");
        Assert.True(outcome.Ok);
        Assert.Equal(1200, outcome.State.Funds, 9);
        Assert.Equal(5, outcome.State.ScienceBonus, 9);
        Assert.Equal(5, outcome.State.ScienceBalance, 9);
        Assert.Equal(Fixtures.Standing(0, 3), outcome.State.Reputation, 9);
        var active = Assert.Single(outcome.State.Contracts.Active);
        Assert.Equal(("c1", 42.0), (active.Id, active.AcceptedAt));
        Assert.Null(active.Own);
    }

    [Fact]
    public void AcceptRefusedWhenNotOnOffer()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome),
            new ContractDefinition("locked", "Locked", OrbitHome, Requirements: [new Researched("advanced")]));
        var state = Fresh();
        Assert.False(ContractRules.Accept(state, content, "ghost").Ok);
        Assert.False(ContractRules.Accept(state, content, "locked").Ok);
        var once = Taken(state, content, "c1");
        var twice = ContractRules.Accept(once, content, "c1");
        Assert.False(twice.Ok);
        Assert.Same(once, twice.State);
    }

    [Fact]
    public void AcceptRefusedOverTheMissionControlLimit()
    {
        var content = WithMissionControl(new("a", "A", OrbitHome), new("b", "B", OrbitHome));
        var state = Taken(CampaignState.New(content, CampaignMode.Campaign, 0), content, "a");
        Assert.Equal(1, ContractRules.ActiveLimit(state, content));
        var refused = ContractRules.Accept(state, content, "b");
        Assert.False(refused.Ok);
        Assert.Contains("Mission Control", refused.Error);
        var upgraded = CampaignRules.UpgradeFacility(state, content, "mission");
        Assert.True(upgraded.Ok);
        Assert.True(ContractRules.Accept(upgraded.State, content, "b").Ok);
    }

    [Fact]
    public void AutoAcceptContractsDoNotCountAgainstTheLimit()
    {
        var content = WithMissionControl(new("a", "A", OrbitHome), new("auto", "Auto", OrbitHome, AutoAccept: true));
        var fresh = CampaignState.New(content, CampaignMode.Campaign, 0);
        var auto = ContractRules.Tick(fresh, content).State;
        Assert.True(auto.Contracts.IsActive("auto"));
        Assert.Equal(0, ContractRules.ActiveCount(auto, content));
        Assert.True(ContractRules.Accept(auto, content, "a").Ok);
        Assert.True(ContractRules.Accept(Taken(fresh, content, "a"), content, "auto").Ok);  // taken even at the limit
    }

    // ---- Complete, cancel, fail ---------------------------------------------------------------------------

    [Fact]
    public void CompletingPaysObjectiveAndContractRewards()
    {
        var goal = new All([Be(FlightSituation.Orbiting, Scene.HomeToken) with { Reward = new(10, 1, 1), Title = "Get to orbit" }]);
        var content = With(new ContractDefinition("c1", "One", goal, Reward: new(100, 5, 2)));
        var state = Taken(Fresh() with { UniverseSeconds = 10 }, content, "c1") with { UniverseSeconds = 20 };
        var result = ContractRules.Observe(state, content, Ship());
        Assert.Equal(1110, result.State.Funds, 9);
        Assert.Equal(6, result.State.ScienceBonus, 9);
        Assert.Equal(state.ScienceBalance + 6, result.State.ScienceBalance, 9);
        Assert.Equal(Fixtures.Standing(0, 3), result.State.Reputation, 9);
        Assert.Empty(result.State.Contracts.Active);
        Assert.Equal(1, result.State.Contracts.Completed["c1"]);
        Assert.Equal(20, result.State.Contracts.CompletedAt["c1"]);
        Assert.Equal([NewsKind.Objective, NewsKind.Completed], result.News.Select(n => n.Kind));
        Assert.Equal("Get to orbit", result.News[0].Text);
        Assert.Equal(new Payout(100, 5, 2), result.News[1].Paid);
    }

    [Fact]
    public void CancelTakesThePenaltyInFullEvenBelowZero()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome, Failure: new(500, 0, 10)));
        var state = Taken(Fresh() with { Funds = 100, Reputation = 3 }, content, "c1");
        var cancelled = ContractRules.Cancel(state, content, "c1");
        Assert.True(cancelled.Ok);
        Assert.Equal((-400.0, Fixtures.Standing(3, -10)), (cancelled.State.Funds, cancelled.State.Reputation));
        Assert.False(cancelled.State.Contracts.IsActive("c1"));

        var paid = ContractRules.Cancel(Taken(Fresh(), content, "c1") with { Reputation = 30 }, content, "c1").State;
        Assert.Equal((500.0, Fixtures.Standing(30, -10)), (paid.Funds, paid.Reputation));
    }

    [Fact]
    public void CancelRefusedWhenNotCancellableOrNotActive()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome),
            new ContractDefinition("stuck", "Stuck", OrbitHome, Cancellable: false));
        var state = Taken(Fresh(), content, "stuck");
        Assert.False(ContractRules.Cancel(state, content, "stuck").Ok);
        Assert.True(state.Contracts.IsActive("stuck"));
        Assert.False(ContractRules.Cancel(state, content, "c1").Ok);
    }

    // ---- Tick ---------------------------------------------------------------------------------------------

    [Fact]
    public void TickFailsAContractPastItsDeadline()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome, Failure: new(50), DeadlineSeconds: 100));
        var state = Taken(Fresh(), content, "c1");
        var onTime = ContractRules.Tick(state with { UniverseSeconds = 100 }, content);
        Assert.Empty(onTime.News);
        Assert.True(onTime.State.Contracts.IsActive("c1"));
        var late = ContractRules.Tick(state with { UniverseSeconds = 101 }, content);
        Assert.False(late.State.Contracts.IsActive("c1"));
        var news = Assert.Single(late.News);
        Assert.Equal((NewsKind.Failed, "c1"), (news.Kind, news.Contract));
        Assert.Equal(950, late.State.Funds, 9);
    }

    [Fact]
    public void TickTakesAutoAcceptContracts()
    {
        var content = With(new ContractDefinition("auto", "Auto", OrbitHome, Advance: new(25), AutoAccept: true));
        var result = ContractRules.Tick(Fresh(), content);
        Assert.True(result.State.Contracts.IsActive("auto"));
        Assert.Equal(1025, result.State.Funds, 9);
        var news = Assert.Single(result.News);
        Assert.Equal((NewsKind.Accepted, "auto"), (news.Kind, news.Contract));
    }

    [Fact]
    public void TickDropsAContractWhoseDefinitionIsGoneAtNoCost()
    {
        var content = With(new ContractDefinition("c1", "One", OrbitHome));
        var state = Fresh() with
        {
            UniverseSeconds = 1000,
            Contracts = ContractBook.Empty with { Active = [new ActiveContract("gone", 0, ContractProgress.None)] }
        };
        var result = ContractRules.Tick(state, content);
        Assert.Empty(result.State.Contracts.Active);
        Assert.Empty(result.News);
        Assert.Equal((1000.0, 0.0), (result.State.Funds, result.State.Reputation));
    }

    // ---- Feats --------------------------------------------------------------------------------------------

    private static readonly CampaignContent Feats = With(new ContractDefinition("c1", "One", OrbitHome));

    private static CampaignState See(CampaignState state, Sighting sighting) => ContractRules.Observe(state, Feats, sighting).State;

    /// <summary>One vessel: flies, leaves the air, orbits home, orbits and lands on the Mun.</summary>
    private static CampaignState Outbound()
    {
        var state = See(Fresh(), Ship(situation: FlightSituation.Flying, altitude: 5_000));
        state = See(state, Ship(situation: FlightSituation.SubOrbital));
        state = See(state, Ship());
        state = See(state, Ship(Fixtures.Mun));
        return See(state, Ship(Fixtures.Mun, FlightSituation.Landed));
    }

    [Fact]
    public void ObserveRecordsFeatsAtHomeAndAway()
    {
        Assert.Equal(["Flight:Kerbin"], See(Fresh(), Ship(situation: FlightSituation.Flying, altitude: 5_000)).Contracts.Feats);
        Assert.Equal(["Space:Kerbin"], See(Fresh(), Ship(situation: FlightSituation.SubOrbital)).Contracts.Feats);
        Assert.Equal(["Orbit:Kerbin", "Space:Kerbin"], See(Fresh(), Ship()).Contracts.Feats);
        Assert.Equal(["Flyby:Mun"], See(Fresh(), Ship(Fixtures.Mun, FlightSituation.Escaping)).Contracts.Feats);
        Assert.Equal(["Flyby:Mun", "Orbit:Mun"], See(Fresh(), Ship(Fixtures.Mun)).Contracts.Feats);
        Assert.Equal(["Flyby:Mun", "Landing:Mun"], See(Fresh(), Ship(Fixtures.Mun, FlightSituation.Landed)).Contracts.Feats);
        Assert.Equal(["Flyby:Mun", "Landing:Mun", "Orbit:Kerbin", "Orbit:Mun", "Space:Kerbin"], Outbound().Contracts.Trips["v1"]);
    }

    [Fact]
    public void LandingHomeTurnsTheTripIntoReturnFeats()
    {
        var home = See(Outbound(), Ship(situation: FlightSituation.Landed));
        Assert.False(home.Contracts.Trips.ContainsKey("v1"));
        Assert.Equal(["ReturnFromFlyby:Mun", "ReturnFromOrbit:Kerbin", "ReturnFromOrbit:Mun", "ReturnFromSurface:Mun"],
            home.Contracts.Feats.Where(f => f.StartsWith("Return", StringComparison.Ordinal)));
    }

    [Fact]
    public void DoneRequirementSeesFeats()
    {
        var state = See(Outbound(), Ship(situation: FlightSituation.Splashed));
        Assert.True(new Done(Feat.Landing, Fixtures.Mun).Met(state, Feats));
        Assert.False(new Done(Feat.Landing, Fixtures.Duna).Met(state, Feats));
        Assert.True(new Done(Feat.Orbit, Scene.HomeToken).Met(state, Feats));
        Assert.False(new Done(Feat.Landing, Scene.HomeToken).Met(state, Feats));
        Assert.True(new Done(Feat.ReturnFromSurface).Met(state, Feats));
        Assert.False(new Done(Feat.Splashdown).Met(state, Feats));
    }

    [Fact]
    public void VesselGoneClearsItsTripAndProgress()
    {
        var goal = new SameVessel([Be(FlightSituation.Orbiting, Scene.HomeToken) with { Sticky = true }, Be(FlightSituation.Landed, Fixtures.Mun)]);
        var content = With(new ContractDefinition("c1", "One", goal));
        var state = Taken(Fresh(), content, "c1");
        state = ContractRules.Observe(state, content, Ship(vessel: "a")).State;
        state = ContractRules.Observe(state, content, Ship(vessel: "b")).State;
        Assert.Equal(["0@a", "0@b"], Assert.Single(state.Contracts.Active).Progress.Done);
        var gone = ContractRules.VesselGone(state, "a");
        Assert.Equal(["0@b"], Assert.Single(gone.Contracts.Active).Progress.Done);
        Assert.False(gone.Contracts.Trips.ContainsKey("a"));
        Assert.True(gone.Contracts.Trips.ContainsKey("b"));
    }

    // ---- Science and flags --------------------------------------------------------------------------------

    [Fact]
    public void ScienceReturnedCompletesMatchingObjective()
    {
        var content = With(new ContractDefinition("sci", "Science", new ReturnScience(Fixtures.Mun, ScienceSituation.Space, Method: ScienceMethod.Recover)));
        var state = Taken(Fresh(), content, "sci");
        Assert.Empty(ContractRules.ScienceReturned(state, content, [Fixtures.TempMunLow], recovered: false).News);
        Assert.Empty(ContractRules.ScienceReturned(state, content, [Fixtures.TempLow], recovered: true).News);
        var returned = ContractRules.ScienceReturned(state, content, [Fixtures.TempMunLow], recovered: true);
        var news = Assert.Single(returned.News);
        Assert.Equal((NewsKind.Completed, "sci"), (news.Kind, news.Contract));
        Assert.Empty(returned.State.Contracts.Active);
    }

    [Fact]
    public void FlagPlantedCompletesMatchingObjective()
    {
        var content = With(new ContractDefinition("flag", "Flag", new PlantFlag(Fixtures.Mun)));
        var state = Taken(Fresh(), content, "flag");
        Assert.Empty(ContractRules.FlagPlanted(state, content, Fixtures.Duna).News);
        var planted = ContractRules.FlagPlanted(state, content, Fixtures.Mun);
        Assert.Equal((NewsKind.Completed, "flag"), (Assert.Single(planted.News).Kind, planted.News[0].Contract));
        Assert.Equal(1, planted.State.Contracts.Completed["flag"]);
    }
}
