using System.Collections.Immutable;
using Campaign.Core.Contracts;
using Campaign.Core.Observation;
using static Campaign.Core.Tests.ContractKit;

namespace Campaign.Core.Tests;

/// <summary>Contracts about vessels already flying, sites, docking, losses, kinds of vessel and what they carry.</summary>
public class ContractVesselTests
{
    private static CampaignState Fresh() => Fixtures.NewState() with { Funds = 1000, Contracts = new ContractBook() };

    private static CampaignContent Ready(params ContractDefinition[] contracts) =>
        Fixtures.Content.WithContracts(new ContractCatalog([new ContractPack("Test", Contracts: contracts)], World));

    private static Sighting Station(string id = "st", int crew = 0, int seats = 4) => Ship(vessel: id, crew: crew, capacity: seats) with
    {
        Fitted = new Dictionary<string, int> { [Fitting.Ports] = 2, [Fitting.FreePorts] = 2, [Fitting.Power] = 1 },
        Resources = new Dictionary<string, Stock> { ["LiquidFuel"] = new(100, 400) }
    };

    private static Sighting Rover(string id = "r1", double lat = 0, double lon = 0) =>
        Ship(Fixtures.Mun, FlightSituation.Landed, id, altitude: 0, crew: 0, capacity: 0) with
        {
            Latitude = lat, Longitude = lon, TerrainAltitude = 0.5, BodyRadius = 200_000,
            Fitted = new Dictionary<string, int> { [Fitting.Wheels] = 4 }
        };

    private static CampaignState Take(CampaignState state, CampaignContent content, string id, params Sighting[] fleet)
    {
        var outcome = ContractRules.Accept(state, content, id, fleet);
        Assert.True(outcome.Ok, outcome.Error);
        return outcome.State;
    }

    [Fact]
    public void KindsAreToldFromTheVessel()
    {
        Assert.True(Rover().IsA(VesselKind.Rover));
        Assert.False(Rover().IsA(VesselKind.Base));
        Assert.True(Station().IsA(VesselKind.Station));
        Assert.False((Station() with { Situation = FlightSituation.Landed }).IsA(VesselKind.Station));
        var hut = Ship(Fixtures.Mun, FlightSituation.Landed, capacity: 3) with { Fitted = new Dictionary<string, int> { [Fitting.Power] = 2 } };
        Assert.True(hut.IsA(VesselKind.Base));
    }

    [Fact]
    public void AContractAboutAVesselIsOnOfferOnlyWhileOneFitsAndPicksItWhenTaken()
    {
        var resupply = new ContractDefinition("resupply", "Refuel {target}",
            new All([new Carry("LiquidFuel", 0, Room: true), new Docked(ContractDefinition.TargetToken)]),
            Target: new VesselQuery(VesselKind.Station, FreePort: true, Short: ["LiquidFuel"]));
        var content = Ready(resupply);
        Assert.Empty(ContractRules.Available(Fresh(), content, [Ship()]));
        Assert.Single(ContractRules.Available(Fresh(), content, [Ship(), Station()]));

        var state = Take(Fresh(), content, "resupply", Ship(), Station());
        var own = state.Contracts.Active.Single().Own!;
        Assert.Equal("st", own.TargetVessel);
        Assert.Equal("Refuel st", own.Title);
        var parts = ((All)own.Goal).Parts;
        Assert.Equal(300, ((Carry)parts[0]).Min);
        Assert.Equal("st", ((Docked)parts[1]).With);
        // A vessel taken by one contract is not picked by another.
        Assert.Empty(ContractBinding.Candidates(resupply with { Id = "again" }, state, content, [Station()]));
    }

    [Fact]
    public void DockingCountsForTheVesselDockedIntoAndItsProgressFollowsTheMerge()
    {
        var dock = new ContractDefinition("dock", "Dock", new SameVessel([new NewVessel(), new Docked(ContractDefinition.TargetToken) { Sticky = true }]),
            Target: new VesselQuery(VesselKind.Station));
        var content = Ready(dock);
        var state = Take(Fresh() with { UniverseSeconds = 10 }, content, "dock", Station());
        var ferry = Ship(vessel: "ferry", launchedAt: 20);
        state = ContractRules.Observe(state, content, ferry).State;
        Assert.Single(state.Contracts.Active);

        // The ferry docks into the station: the station lives on with the ferry in it, launched when the ferry was.
        state = ContractRules.VesselMerged(state with { Contracts = state.Contracts with { Seen = state.Contracts.Seen.SetItem("ferry", 20).SetItem("st", 0) } },
            "ferry", "st");
        Assert.Equal(["ferry"], state.Contracts.MembersOf("st"));
        var joined = Station() with
        {
            LaunchedAtSeconds = ContractRules.LaunchedAt(state, "st"), Members = state.Contracts.MembersOf("st"),
            Fitted = new Dictionary<string, int> { [Fitting.Ports] = 2, [Fitting.DockedPorts] = 1 }
        };
        var result = ContractRules.Observe(state, content, joined);
        Assert.Empty(result.State.Contracts.Active);
        Assert.Equal(1, result.State.Contracts.Completed["dock"]);
    }

    [Fact]
    public void SitesArePlacedWhenTakenAndVisitedOnTheGround()
    {
        var drive = new ContractDefinition("drive", "Drive", new All([new VisitSite(1, 100), new VisitSite(2, 100)]),
            Body: Fixtures.Mun, Target: new VesselQuery(VesselKind.Rover, Body: VesselQuery.ContractBody),
            Sites: [new SiteDefinition(AtTarget: true), new SiteDefinition(Near: 0, MinMeters: 500, MaxMeters: 1000), new SiteDefinition(Near: 1, MinMeters: 500, MaxMeters: 2000)]);
        var content = Ready(drive);
        var state = Take(Fresh(), content, "drive", Rover());
        var sites = ((All)state.Contracts.Active.Single().Own!.Goal).Parts.Cast<VisitSite>().ToList();
        Assert.All(sites, s => Assert.True(s.Placed));
        double first = Geo.Distance(200_000, 0, 0, sites[0].Latitude, sites[0].Longitude);
        Assert.InRange(first, 499, 1001);

        var there = Rover() with { Latitude = sites[0].Latitude, Longitude = sites[0].Longitude };
        var verdict = Objectives.Judge(state.Contracts.Active.Single().Own!.Goal, See(there) with { State = state }, ContractProgress.None);
        Assert.True(verdict.MetAt("0"));
        Assert.False(verdict.MetAt("1"));
        Assert.EndsWith("m " + verdict.Status.Single(s => s.Path == "1").Note.Split(' ')[^1], verdict.Status.Single(s => s.Path == "1").Note);
        // Flying over a site is not visiting it.
        Assert.False(Objectives.Judge(sites[0], See(there with { TerrainAltitude = 5000 }), ContractProgress.None).Complete);
    }

    [Fact]
    public void AnImpactCompletesOnTheVesselLostNearTheGround()
    {
        var impact = new ContractDefinition("impact", "Impact the Mun",
            new SameVessel([new Contracts.Crew(0, 0), new Lost(Fixtures.Mun, 1000)]));
        var content = Ready(impact);
        var state = Take(Fresh(), content, "impact");
        var falling = Ship(Fixtures.Mun, FlightSituation.SubOrbital, "probe", altitude: 800, crew: 0) with { TerrainAltitude = 300 };
        Assert.Single(ContractRules.Observe(state, content, falling).State.Contracts.Active);
        var lost = ContractRules.VesselLost(state, content, falling);
        Assert.Equal(1, lost.State.Contracts.Completed["impact"]);
        // Lost high above the ground is no impact.
        Assert.Empty(ContractRules.VesselLost(state, content, falling with { TerrainAltitude = 20_000 }).State.Contracts.Completed);
    }

    [Fact]
    public void AVesselRememberedByOneContractIsTheTargetOfTheNext()
    {
        var scout = new ContractDefinition("scout", "Scout", new SameVessel([new IsKind(VesselKind.Rover)]) { Define = "MunRover" });
        var core = new ContractDefinition("core", "Base by {target}", new All([new VisitSite(0, 2000)]),
            Target: new VesselQuery(From: "MunRover"), Sites: [new SiteDefinition(AtTarget: true)]);
        var content = Ready(scout, core);
        var state = Take(Fresh(), content, "scout");
        Assert.DoesNotContain(ContractRules.Available(state, content, [Rover("other")]), c => c.Id == "core");
        state = ContractRules.Observe(state, content, Rover()).State;
        Assert.Contains("r1", state.Contracts.Defined["MunRover"]);
        Assert.DoesNotContain(ContractRules.Available(state, content, [Rover("other")]), c => c.Id == "core");
        state = Take(state, content, "core", Rover("other"), Rover());
        Assert.Equal("Base by r1", state.Contracts.Active.Single().Own!.Title);
    }

    [Fact]
    public void CrewComeHomeAndMapsFillWithoutAVessel()
    {
        var content = Ready(new ContractDefinition("map", "Map", new All([new Coverage(Fixtures.Mun, DataKind.AltimetryHi, 50)])));
        var state = Take(Fresh(), content, "map");
        Assert.Single(ContractRules.Tick(state, content).State.Contracts.Active);
        state.Knowledge.Cover(Fixtures.Mun, DataKind.AltimetryHi, new Cap(0, 0, 180));
        Assert.Empty(ContractRules.Tick(state, content).State.Contracts.Active);
    }

    [Fact]
    public void AWaitIsNotBrokenByAPassThatSeesNoVessel()
    {
        var content = Ready(new ContractDefinition("hold", "Hold", new All([Be(FlightSituation.Orbiting), new Duration(100)])));
        var state = ContractRules.Observe(Take(Fresh(), content, "hold"), content, Ship()).State;
        state = ContractRules.Tick(state with { UniverseSeconds = 50 }, content).State;
        Assert.Equal(1, ContractRules.Observe(state with { UniverseSeconds = 120 }, content, Ship()).State.Contracts.Completed["hold"]);
    }

    [Fact]
    public void BoundContractsAndTheBookSurviveASave()
    {
        var resupply = new ContractDefinition("resupply", "Refuel {target}", new All([new Carry("LiquidFuel", 0, Room: true), new Docked(ContractDefinition.TargetToken)]),
            Target: new VesselQuery(VesselKind.Station));
        var content = Ready(resupply);
        var state = Take(Fresh(), content, "resupply", Station());
        state = ContractRules.VesselMerged(state, "ferry", "st") with
        {
            Contracts = ContractRules.VesselMerged(state, "ferry", "st").Contracts with { Defined = state.Contracts.Defined.SetItem("S", ImmutableSortedSet.Create("st")) }
        };
        var book = ContractSave.Decode(ContractSave.Encode(state.Contracts), content);
        Assert.Equal("st", book.Active.Single().Own!.TargetVessel);
        Assert.Equal("st", book.Merged["ferry"]);
        Assert.Contains("st", book.Defined["S"]);
    }
}
