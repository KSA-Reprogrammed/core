using System.Collections.Immutable;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;
using M = Campaign.Core.Milestones.MilestoneKind;

namespace Campaign.Core.Tests;

public class ExplorationGeneratorTests
{
    private const string Home = Fixtures.Kerbin;
    private const string DockTech = "coupling";
    private const string Astronaut = "crew-building";
    private static readonly ExplorationGenerator Generator = new();
    private static readonly WorldBody Kerbin = Body(Home, "Kerbol", atmosphere: 70_000, ocean: true);
    private static readonly WorldBody Mun = Body("Mun", Home);
    private static readonly WorldBody Eve = Body("Eve", "Kerbol", atmosphere: 90_000, ocean: true);

    private static WorldBody Body(string id, string? parent, double atmosphere = 0, bool surface = true, bool ocean = false, bool star = false) =>
        new(id, parent, 100_000, atmosphere, surface, 1_000_000, 10_000, 1e9, Star: star, HasOcean: ocean);

    private static CampaignContent Content(IReadOnlyList<WorldBody> world, IReadOnlyDictionary<string, double>? weights = null)
    {
        var data = Fixtures.Data();
        return new CampaignContent(data with
        {
            Economy = new(0, [new(Astronaut, "Crew center", [100, 200], FacilityLimit.ActiveCrew, [2, 4])]),
            TechNodes = [.. data.TechNodes, new(DockTech, "Coupling", 1, ["start"], ["sample_DockINGPort2"])]
        }).WithContracts(new ContractCatalog([new ContractPack("Test", Generators: [Generator],
            Offers: new(Most: 0, EverySeconds: 100), Destinations: weights)], world));
    }

    private static readonly (M Kind, string Body)[] Intro = [(M.FirstLaunch, ""), (M.Science, Home), (M.ReachSpace, ""), (M.Orbit, Home)];

    private static CampaignState Start(CampaignContent content) => CampaignState.New(content, CampaignMode.Campaign, 0) with
    {
        CampaignId = new("00aa764f-c240-4d3d-9888-a02e223ebaab"),
        Contracts = ContractBook.Empty with { NextDrawAt = 100 }
    };

    private static CampaignState IntroDone(CampaignContent content) =>
        Intro.Aggregate(Start(content), (state, entry) => Achieve(state, entry.Kind, entry.Body));

    private static CampaignState Achieve(CampaignState state, M kind, string body) => state with
    {
        Milestones = state.Milestones with
        {
            Entries = state.Milestones.Entries.Add(new(kind, body, 0, 0, state.UniverseSeconds, "ship", Payout.None, true))
        }
    };

    private static CampaignState Finish(CampaignState state, WorldBody body, params M[] remaining) =>
        Enum.GetValues<M>().Where(kind => !kind.IsGlobal() && kind.IsApplicable(body, Home) && !remaining.Contains(kind)
            && !state.Milestones.Has(kind, body.Id)).Aggregate(state, (s, kind) => Achieve(s, kind, body.Id));

    private sealed class Picks(int seed = 0, int count = 1) : Random
    {
        private int call;
        public override int Next(int maxValue) => Math.Min(maxValue - 1, call++ switch { 1 => seed, 2 => count - 1, _ => 0 });
        public override int Next(int minValue, int maxValue) => minValue;
    }

    private static ContractDefinition? Draw(CampaignState state, CampaignContent content, int seed = 0, int count = 1) =>
        Generator.Draw(new Drawing(state, content, new Picks(seed, count), "test", Prestige.Trivial));

    private static Milestone[] ObjectivesOf(ContractDefinition? contract) => contract is null ? []
        : Objectives.Walk(contract.Goal).OfType<Milestone>().ToArray();

    [Fact]
    public void EveryIntroMilestoneIsRequiredAndTheFirstDrawIsImmediate()
    {
        var content = Content([Kerbin]);
        for (int missing = 0; missing < Intro.Length; missing++)
        {
            var state = Intro.Where((_, i) => i != missing)
                .Aggregate(Start(content), (s, entry) => Achieve(s, entry.Kind, entry.Body));
            Assert.Null(Draw(state, content));
            Assert.Empty(ContractRules.Tick(state, content).State.Contracts.Offers);
        }
        var ready = IntroDone(content);
        var draw = ContractRules.Tick(ready, content).State;
        Assert.Single(draw.Contracts.Offers);
        Assert.Equal(ready.Contracts.NextDrawAt, draw.Contracts.NextDrawAt);
    }

    [Fact]
    public void StockStarterOffersReadTheMilestonesAndKeepTheirAdvance()
    {
        // Kerbin's weight comes, as in a game, from the pack the player's machine makes (tools/port_kerbol.py): KSP's 1.
        string file = Shipped("contracts", "stock.json");
        const string kerbol = """{ "Pack": "Kerbol", "Title": "Kerbol system", "Destinations": { "Kerbin": 1 } }""";
        var catalog = ContractCatalog.Load([(file, File.ReadAllText(file)), ("Kerbol.json", kerbol)]);
        var content = Fixtures.Content.WithContracts(catalog.For([Kerbin], Home));
        var state = Start(content);
        var starters = ContractRules.Available(state, content).ToArray();
        Assert.Equal([1120.0, 2240.0, 8960.0, 11200.0], starters.Select(c => c.Advance!.Funds));
        Assert.All(starters, c =>
        {
            Assert.False(c.Declinable);
            Assert.False(c.Cancellable);
            Assert.IsType<Milestone>(c.Goal);
            Assert.True(Assert.IsType<MilestoneDone>(Assert.Single(c.Requirements!)).Invert);
        });
        var launched = Achieve(state, M.FirstLaunch, "");
        Assert.DoesNotContain(ContractRules.Available(launched, content), c => c.Id == "StockFirstLaunch");
    }

    [Fact]
    public void UnreachedDestinationsUseWeightedDepthFirstOrder()
    {
        var star = Body("Kerbol", null, surface: false, star: true);
        var minmus = Body("Minmus", Home);
        var duna = Body("Duna", star.Id, atmosphere: 50_000);
        var ike = Body("Ike", duna.Id);
        var gilly = Body("Gilly", Eve.Id);
        var dres = Body("Dres", star.Id);
        var jool = Body("Jool", star.Id, surface: false);
        var turn = new[] { Mun, minmus, duna, ike, Eve, gilly, dres, jool };
        var weights = new Dictionary<string, double>
        {
            [star.Id] = 4, [Home] = 1, [Mun.Id] = 2, [minmus.Id] = 2.5, [duna.Id] = 5, [ike.Id] = 5,
            [Eve.Id] = 5, [gilly.Id] = 6, [dres.Id] = 6, [jool.Id] = 6
        };
        var content = Content([star, Eve, gilly, jool, dres, duna, ike, Kerbin, minmus, Mun], weights);
        var state = Finish(Finish(IntroDone(content), Kerbin), star);
        foreach (var target in turn)
        {
            var milestone = Assert.Single(ObjectivesOf(Draw(state, content)));
            Assert.Equal((target.Id, nameof(M.Flyby)), (milestone.Body, milestone.Kind));
            state = Finish(state, target);
        }
        Assert.Null(Draw(state, content));
    }

    [Fact]
    public void EvaAndFlagsRequireTheSecondAstronautFacilityLevel()
    {
        var content = Content([Kerbin, Mun]);
        var state = Finish(Finish(IntroDone(content), Kerbin, M.Spacewalk), Mun, M.SurfaceEva, M.FlagPlant);
        Assert.Null(Draw(state, content));
        var upgraded = state with { Facilities = state.Facilities.SetItem(Astronaut, 2) };
        Assert.Equal(M.Spacewalk.ToString(), Assert.Single(ObjectivesOf(Draw(upgraded, content))).Kind);
        upgraded = Achieve(upgraded, M.Spacewalk, Home);
        Assert.Equal(M.SurfaceEva.ToString(), Assert.Single(ObjectivesOf(Draw(upgraded, content))).Kind);
        Assert.Equal(M.FlagPlant.ToString(), Assert.Single(ObjectivesOf(Draw(upgraded, content, seed: 1))).Kind);
        var unlimited = state with { Options = state.Options with { FacilityLimits = false } };
        Assert.Equal(M.Spacewalk.ToString(), Assert.Single(ObjectivesOf(Draw(unlimited, content))).Kind);
    }

    [Fact]
    public void DockOffersNeedProgressAndDockTechnology()
    {
        var content = Content([Kerbin, Mun]);
        var state = Finish(Finish(IntroDone(content), Kerbin), Mun, M.Docking, M.BaseConstruction, M.StationConstruction);
        var techOnly = state with { UnlockedNodes = state.UnlockedNodes.Add(DockTech) };
        var facilities = state.Facilities.SetItem(Astronaut, 2);
        Assert.True(content.HasUnlockedPart(techOnly, part => part == "sample_DockINGPort2"));
        Assert.Null(Draw(techOnly, content));
        Assert.Null(Draw(state with { Facilities = facilities }, content));
        var ready = techOnly with { Facilities = facilities };
        Assert.Equal(M.Docking.ToString(), Assert.Single(ObjectivesOf(Draw(ready, content, count: 3))).Kind);
        var docked = Achieve(ready, M.Docking, Mun.Id);
        Assert.Equal(M.BaseConstruction.ToString(), Assert.Single(ObjectivesOf(Draw(docked, content))).Kind);
        Assert.Equal(M.StationConstruction.ToString(), Assert.Single(ObjectivesOf(Draw(docked, content, seed: 1))).Kind);
    }

    [Fact]
    public void AtmosphericReturnWaitsForPrimaryMilestones()
    {
        var content = Content([Kerbin, Eve]);
        var state = Finish(Finish(IntroDone(content), Kerbin), Eve, M.Landing, M.ReturnFromSurface);
        Assert.Equal(M.Landing.ToString(), Assert.Single(ObjectivesOf(Draw(state, content, count: 3))).Kind);
        var landed = Achieve(state, M.Landing, Eve.Id);
        var offer = Draw(landed, content);
        Assert.NotNull(offer);
        Assert.Equal(M.ReturnFromSurface.ToString(), Assert.Single(ObjectivesOf(offer)).Kind);
        Assert.Equal(Prestige.Exceptional, offer.Prestige);
    }

    [Fact]
    public void PendingOfferWithdrawsAndCannotBeAcceptedAfterItsMilestoneIsRecorded()
    {
        var content = Content([Kerbin]);
        var state = ContractRules.Tick(IntroDone(content), content).State;
        var offer = Assert.Single(state.Contracts.Offers);
        Assert.Single(ContractRules.Tick(state, content).State.Contracts.Offers);
        Assert.InRange(offer.ExpiresAt, 21600, 21600 * 7);
        Assert.Equal(0, offer.ExpiresAt % 21600);
        Assert.False(offer.Definition.Declinable);
        Assert.False(offer.Definition.Cancellable);
        Assert.Equal(0, offer.Definition.DeadlineSeconds);
        Assert.False(ContractRules.Decline(state, content, offer.Definition.Id).Ok);
        var goal = Assert.Single(ObjectivesOf(offer.Definition));
        var achieved = Achieve(state, Enum.Parse<M>(goal.Kind), goal.Body!);
        Assert.False(ContractRules.Accept(achieved, content, offer.Definition.Id).Ok);
        Assert.DoesNotContain(ContractRules.Tick(achieved, content).State.Contracts.Offers,
            o => o.Definition.Id == offer.Definition.Id);
    }

    [Fact]
    public void AcceptedExplorationPaysAdvanceCompletionAndMilestoneExactlyOnce()
    {
        var content = Content([Kerbin], new Dictionary<string, double> { [Home] = 1 });
        var state = ContractRules.Tick(IntroDone(content), content).State;
        var offer = Assert.Single(state.Contracts.Offers).Definition;
        Assert.Equal(M.ReturnFromOrbit.ToString(), Assert.Single(ObjectivesOf(offer)).Kind);
        Assert.Equal(new Payout(11200), offer.Advance);
        Assert.Equal(new Payout(20800, 4, 7), offer.Reward);
        Assert.Equal(new Payout(32000, 4, 7), offer.Goal.Reward);
        var taken = ContractRules.Accept(state, content, offer.Id);
        Assert.True(taken.Ok);
        Assert.Equal(11200, taken.State.Funds);
        Assert.False(ContractRules.Cancel(taken.State, content, offer.Id).Ok);
        Assert.Empty(ContractRules.Tick(taken.State, content).State.Contracts.Offers);
        var completed = ContractRules.Tick(Achieve(taken.State, M.ReturnFromOrbit, Home), content);
        Assert.Contains(completed.News, n => n.Kind == NewsKind.Completed && n.Contract == offer.Id);
        Assert.Empty(completed.State.Contracts.Active);
        Assert.Equal(64000, completed.State.Funds);
        Assert.Equal(8, completed.State.ScienceEarned);
        Assert.Equal(Fixtures.Standing(0, 7, 7), completed.State.Reputation, 9);
        Assert.Equal(64000, ContractRules.Tick(completed.State, content).State.Funds);
    }

    [Fact]
    public void BundledGoalsFollowTheFlightSequenceAndFundsAloneUseBodyWeight()
    {
        var content = Content([Kerbin, Mun], new Dictionary<string, double> { [Mun.Id] = 2 });
        var state = Achieve(Finish(IntroDone(content), Kerbin), M.Science, Mun.Id);
        var offer = Draw(state, content, count: 3);
        Assert.NotNull(offer);
        Assert.Equal(Prestige.Exceptional, offer.Prestige);
        Assert.Equal([nameof(M.Flyby), nameof(M.Orbit), nameof(M.ReturnFromFlyby)], ObjectivesOf(offer).Select(m => m.Kind));
        Assert.Equal(new Payout(96000, 6, 10), ObjectivesOf(offer)[0].Reward);
        Assert.Equal(new Payout(94080), offer.Advance);
        Assert.Equal(new Payout(174720, 16, 30), offer.Reward);

        var orbiter = Achieve(state, M.Flyby, Mun.Id);
        Assert.Equal([nameof(M.Orbit), nameof(M.Landing), nameof(M.ReturnFromOrbit)], ObjectivesOf(Draw(orbiter, content, count: 3)).Select(m => m.Kind));
    }

    [Fact]
    public void OverlayAddsReplacesAndRemovesGoalsInAnotherSystem()
    {
        var haven = Body("Haven", "Glass", atmosphere: 64_000);
        var cinder = Body("Cinder", "Glass");
        var pearl = Body("Pearl", "Haven");
        var glass = Body("Glass", null, surface: false, star: true);
        var baseline = MilestoneCatalog.Load("""
            { "Definitions": [
                { "Id": "Depart", "Event": "FirstLaunch", "Title": "Original name", "Body": "@home", "Scope": "Global", "Intro": true },
                { "Id": "Omitted", "Event": "Science", "Title": "Omitted goal", "Body": "@home", "Intro": true }
            ] }
            """);
        var changed = baseline.WithPack("research.json", """
            {
                "Remove": ["Omitted"],
                "Replace": [
                    { "Id": "Depart", "Event": "FirstLaunch", "Title": "Departure recorded",
                      "Body": "@home", "Scope": "Global", "Intro": true, "PassiveReward": { "Funds": 17 } }
                ],
                "Add": [
                    { "Id": "RemotePass", "Event": "Flyby", "Title": "Scout pass",
                      "Body": "@away", "Requires": "NonStar", "Objective": "Scout the space around {body}",
                      "PassiveReward": { "Funds": 23 }, "ContractBase": { "Funds": 400 },
                      "Exploration": [{ "At": "Away", "UnreachedRank": 1, "Requires": "Depart" }] }
                ],
                "Destinations": { "Pearl": 1.5, "Cinder": 8 }
            }
            """);
        var omitted = new ContractDefinition("omitted", "Omitted", new Milestone("Omitted", Scene.HomeToken),
            Requirements: [new MilestoneDone("Omitted", Scene.HomeToken, Invert: true)]);
        var world = new ContractCatalog([new ContractPack("Test", Contracts: [omitted], Generators: [Generator])], [glass, haven, cinder, pearl]);
        var content = new CampaignContent(Fixtures.Data() with { HomeBody = haven.Id }).WithContracts(world).WithAchievements(changed);
        var state = Start(content);
        Assert.Empty(ContractRules.Available(state, content));
        Assert.Null(Draw(state, content));
        var left = MilestoneRules.FirstLaunch(state, content, haven, "scout", crewed: false);
        var departure = Assert.Single(left.Awarded);
        Assert.Equal(("Depart", "Departure recorded", 17d), (departure.Id, departure.Title, departure.Paid.Funds));
        var offered = ContractRules.Tick(left.State, content).State;
        var offer = Assert.Single(ContractRules.Available(offered, content));
        var goal = Assert.IsType<Milestone>(offer.Goal);
        Assert.Equal(("RemotePass", pearl.Id), (goal.Kind, goal.Body));
        Assert.Equal("Scout the space around Pearl", goal.TextFor(content));
        Assert.Equal(new Payout(105), offer.Advance);
        Assert.Equal(new Payout(195), offer.Reward);
        Assert.Equal(new Payout(300), goal.Reward);

        var taken = ContractRules.Accept(offered, content, offer.Id);
        Assert.True(taken.Ok);
        byte[] save = SaveCodec.Encode(new(state.CampaignId, taken.State, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));
        var reloaded = SaveCodec.Decode(save, content).State;
        Assert.Equal("RemotePass", Assert.IsType<Milestone>(Assert.Single(reloaded.Contracts.Active).Own!.Goal).Kind);
        var arrival = MilestoneRules.RecordArrival(reloaded, content, world, "scout", crewed: false, pearl.Id,
            FlightSituation.SubOrbital, fromSituation: null, leftBodyId: haven.Id, nearLaunchSite: false);
        Assert.Equal(("RemotePass", 23d), (Assert.Single(arrival.Awarded).Id, arrival.Awarded[0].Paid.Funds));
        var completed = ContractRules.Tick(arrival.State, content);
        Assert.Contains(completed.News, n => n.Kind == NewsKind.Completed && n.Contract == offer.Id);

        var removed = content.WithAchievements(changed.WithPack("remove.json", """{ "Remove": ["RemotePass"] }"""));
        Assert.Empty(SaveCodec.Decode(save, removed).State.Contracts.Active);
        var afterRemoval = ContractRules.Tick(taken.State, removed).State;
        Assert.Empty(afterRemoval.Contracts.Active);
        Assert.Equal(taken.State.Funds, afterRemoval.Funds);
        Assert.True(ContractRules.Tick(completed.State, removed).State.Milestones.Has("RemotePass", pearl.Id));
    }

    [Fact]
    public void ComplementsWaitUntilPrerequisiteAndHomeMoonsAreRecorded()
    {
        var catalog = MilestoneCatalog.Load("""
            { "Definitions": [
                { "Id": "Seed", "Event": "Orbit", "Title": "Home orbit", "Body": "@home",
                  "Exploration": [{ "At": "Home", "Complements": ["Companion"] }] },
                { "Id": "Gate", "Event": "ReachSpace", "Title": "Gateway", "Body": "@home", "Scope": "Global" },
                { "Id": "Visited", "Event": "Flyby", "Title": "Moon arrival", "Body": "@away" },
                { "Id": "Companion", "Event": "Escape", "Title": "Leave home", "Body": "@home",
                  "Exploration": [{ "At": "Home", "Rank": 2, "Requires": "Gate", "AllHomeMoons": true }] }
            ] }
            """);
        var content = Content([Kerbin, Mun]).WithAchievements(catalog);
        var start = Start(content);
        Assert.Equal("Seed", Assert.Single(ObjectivesOf(Draw(start, content, count: 3))).Kind);
        var reachedSpace = MilestoneRules.ReachSpace(start, content, Kerbin, "scout", crewed: false).State;
        Assert.Equal("Seed", Assert.Single(ObjectivesOf(Draw(reachedSpace, content, count: 3))).Kind);
        var visited = MilestoneRules.RecordArrival(reachedSpace, content, content.Contracts, "scout", crewed: false, Mun.Id,
            FlightSituation.SubOrbital, fromSituation: null, leftBodyId: null, nearLaunchSite: false).State;
        Assert.Equal(["Seed", "Companion"], ObjectivesOf(Draw(visited, content, count: 3)).Select(m => m.Kind));
        var withoutGate = content.WithAchievements(catalog.WithPack("remove.json", """{ "Remove": ["Gate"] }"""));
        Assert.Equal("Seed", Assert.Single(ObjectivesOf(Draw(visited, withoutGate, count: 3))).Kind);
    }

    [Fact]
    public void ShippedExampleLoadsAndPaysItsCustomizedAwards()
    {
        string file = Shipped("examples", "milestones", "30-lunar-survey.json");
        var catalog = MilestoneCatalog.Default.WithPack(Path.GetFileName(file), File.ReadAllText(file));
        var earth = Body("Earth", "Sol", atmosphere: 100_000, ocean: true);
        var luna = Body("Luna", earth.Id);
        var world = new ContractCatalog([], [earth, luna]);
        var content = new CampaignContent(Fixtures.Data() with { HomeBody = earth.Id }).WithContracts(world).WithAchievements(catalog);
        var start = Start(content);
        Assert.False(catalog.TryGet("DepthRecord", out _));
        var clearance = MilestoneRules.ReachSpace(start, content, earth, "Scout", crewed: false);
        var departure = Assert.Single(clearance.Awarded);
        Assert.Equal("Spaceflight Clearance", departure.Title);
        Assert.Equal(new Payout(15000, 3, content.Economy.Standing(start.Reputation, 4) - start.Reputation), departure.Paid);
        var report = MilestoneRules.ObserveRecords(clearance.State, content, luna, "Scout", crewed: false,
            FlightSituation.Orbiting, 230_000, 0, 0, 0);
        Assert.Equal([1, 2], report.Awarded.Select(e => e.Tier));
        Assert.All(report.Awarded, e =>
        {
            Assert.Equal(("LunaSurveyAltitude", "Luna"), (e.Id, e.Body));
            Assert.Equal((10000d, 3d), (e.Paid.Funds, e.Paid.Science));
        });
        double beforeReputation = clearance.State.Reputation;
        double afterReputation = content.Economy.Standing(content.Economy.Standing(beforeReputation, 1), 1);
        Assert.Equal(afterReputation - beforeReputation, report.Awarded.Sum(e => e.Paid.Reputation), precision: 10);
        var goal = new Milestone("LunaSurveyAltitude", Tier: 1);
        Assert.Equal("Survey Luna at altitude (1)", goal.TextFor(content));
        Assert.True(goal.Met(new Scene(content.HomeBody, 0, 0, State: report.State, Content: content)));
        Assert.True(new MilestoneDone("LunaSurveyAltitude", Tier: 1).Met(report.State, content));
        Assert.Equal(2.75, MilestoneRules.Weight(content, luna));
    }

    private static string Shipped(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "KSA-Reprogrammed.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return Path.Combine([folder.FullName, "content", .. parts]);
    }
}
