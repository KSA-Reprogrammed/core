using Campaign.Core.Contracts;
using static Campaign.Core.Tests.ContractKit;

namespace Campaign.Core.Tests;

/// <summary>Generated offers: when and how many are drawn, how they lapse, taking and turning them down, and doing one.</summary>
public class ContractGeneratorTests
{
    private static readonly Guid CareerId = new("0badc0de-0000-4000-8000-000000000001");
    private static readonly OfferPolicy Policy = new(Most: 3, EverySeconds: 100, StandsSeconds: 500);

    private static CampaignContent Generating(params ContractGenerator[] generators) => GeneratingWith([], generators);

    private static CampaignContent GeneratingWith(ContractDefinition[] contracts, params ContractGenerator[] generators) =>
        Fixtures.Content.WithContracts(new ContractCatalog([new ContractPack("Gen", Contracts: contracts, Generators: generators, Offers: Policy)], World));

    /// <summary>A career with a fixed id, so its draws are the same every run, having done these feats.</summary>
    private static CampaignState Career(params string[] feats) => Fixtures.NewState() with
    {
        CampaignId = CareerId,
        Contracts = ContractBook.Empty with { Feats = Names(feats) }
    };

    private static CampaignContent Mixed() =>
        Generating(new SatelliteGenerator { Reward = new(1000) }, new ScienceGenerator { Reward = new(500) });

    [Fact]
    public void TickDrawsUpToTheMostOnOffer()
    {
        var result = ContractRules.Tick(Career("Orbit:Kerbin", "Orbit:Mun") with { UniverseSeconds = 50 }, Mixed());
        var offers = result.State.Contracts.Offers;
        Assert.Equal(Policy.Most, offers.Length);
        Assert.All(offers, o => Assert.Matches(@"^Gen#\d+$", o.Definition.Id));
        Assert.All(offers, o => Assert.Equal(550, o.ExpiresAt));
        Assert.Equal(150, result.State.Contracts.NextDrawAt);
        Assert.True(result.State.Contracts.Drawn >= offers.Length);
        Assert.Equal(offers.Select(o => o.Definition.Id), result.News.Where(n => n.Kind == NewsKind.Offered).Select(n => n.Contract));
    }

    [Fact]
    public void DrawsAreDeterministic()
    {
        var state = Career("Orbit:Kerbin", "Orbit:Mun");
        var first = ContractRules.Tick(state, Mixed()).State.Contracts.Offers;
        var second = ContractRules.Tick(state, Mixed()).State.Contracts.Offers;
        Assert.Equal(first.Select(o => (o.Definition.Id, o.Definition.Title, o.Definition.Reward)),
            second.Select(o => (o.Definition.Id, o.Definition.Title, o.Definition.Reward)));
    }

    [Fact]
    public void NoSatelliteWhereNothingWasReached() =>
        Assert.Null(new SatelliteGenerator().Draw(new Drawing(Career(), Mixed().WithContracts(ContractCatalog.Empty), new Random(1), "test", Prestige.Trivial)));

    [Fact]
    public void NoDrawBeforeNextDrawAt()
    {
        var content = Mixed();
        var drawn = ContractRules.Tick(Career("Orbit:Kerbin", "Orbit:Mun"), content).State;
        var emptied = drawn with { Contracts = drawn.Contracts with { Offers = [] }, UniverseSeconds = 99 };
        Assert.Empty(ContractRules.Tick(emptied, content).State.Contracts.Offers);
        Assert.NotEmpty(ContractRules.Tick(emptied with { UniverseSeconds = 100 }, content).State.Contracts.Offers);
    }

    [Fact]
    public void OffersLapseAfterTheyStand()
    {
        var content = Mixed();
        var drawn = ContractRules.Tick(Career("Orbit:Kerbin", "Orbit:Mun"), content).State;
        var held = drawn with { Contracts = drawn.Contracts with { NextDrawAt = 1e9 } };
        Assert.Equal(Policy.Most, ContractRules.Tick(held with { UniverseSeconds = 499 }, content).State.Contracts.Offers.Length);
        Assert.Empty(ContractRules.Tick(held with { UniverseSeconds = 500 }, content).State.Contracts.Offers);
    }

    [Fact]
    public void NoTwoOffersWithTheSameTitle()
    {
        // The flag generator has one contract to make here: the Mun. However often it is drawn, it is offered once.
        var content = Generating(new FlagGenerator(), new SatelliteGenerator { Weight = 0.01 });
        var offers = ContractRules.Tick(Career("Landing:Mun"), content).State.Contracts.Offers;
        Assert.Equal(offers.Length, offers.Select(o => o.Definition.Title).Distinct().Count());
        Assert.Single(offers, o => o.Definition.Title == "Plant a flag on Mun");
        var again = ContractRules.Tick(Career("Landing:Mun") with { Contracts = Career("Landing:Mun").Contracts with { Offers = offers } }
            with { UniverseSeconds = 1 }, content).State.Contracts.Offers;
        Assert.Equal(again.Length, again.Select(o => o.Definition.Title).Distinct().Count());
    }

    [Fact]
    public void GeneratorWhoseRequirementsFailDrawsNothing()
    {
        var content = Generating(new SatelliteGenerator { Requirements = [new Researched("advanced")] });
        var result = ContractRules.Tick(Career("Orbit:Kerbin"), content);
        Assert.Empty(result.State.Contracts.Offers);
        Assert.Empty(result.News);
        Assert.Equal(100, result.State.Contracts.NextDrawAt);
    }

    [Fact]
    public void FlagGeneratorNeedsALanding()
    {
        var content = Generating(new FlagGenerator());
        Assert.Empty(ContractRules.Tick(Career("Orbit:Mun", "Flyby:Mun"), content).State.Contracts.Offers);
        var offer = Assert.Single(ContractRules.Tick(Career("Landing:Mun"), content).State.Contracts.Offers);
        Assert.Equal("Plant a flag on Mun", offer.Definition.Title);
        Assert.Equal(new PlantFlag(Fixtures.Mun), offer.Definition.Goal);
    }

    [Fact]
    public void AcceptingAnOfferKeepsItsDefinition()
    {
        var content = Generating(new SatelliteGenerator(), new FlagGenerator());
        var state = ContractRules.Tick(Career("Landing:Mun"), content).State;
        var offer = state.Contracts.Offers[0].Definition;
        var taken = ContractRules.Accept(state, content, offer.Id);
        Assert.True(taken.Ok);
        Assert.DoesNotContain(taken.State.Contracts.Offers, o => o.Definition.Id == offer.Id);
        var active = Assert.Single(taken.State.Contracts.Active);
        Assert.Equal(offer.Id, active.Id);
        Assert.Same(offer, active.Own);
    }

    [Fact]
    public void DeclineRemovesAnOfferButNotAWrittenContract()
    {
        var content = GeneratingWith([new ContractDefinition("written", "Written", new ReturnHome())], new SatelliteGenerator(), new FlagGenerator());
        var state = ContractRules.Tick(Career("Landing:Mun"), content).State;
        var offer = state.Contracts.Offers[^1].Definition;
        var declined = ContractRules.Decline(state, content, offer.Id);
        Assert.True(declined.Ok);
        Assert.Equal(state.Contracts.Offers.Length - 1, declined.State.Contracts.Offers.Length);
        Assert.DoesNotContain(declined.State.Contracts.Offers, o => o.Definition.Id == offer.Id);
        Assert.False(ContractRules.Decline(state, content, "written").Ok);
        Assert.Contains("written", ContractRules.Available(state, content).Select(c => c.Id));
    }

    [Fact]
    public void SatelliteContractCanBeCompleted()
    {
        var content = Generating(new SatelliteGenerator { Reward = new(1000) });
        var state = ContractRules.Tick(Career() with { UniverseSeconds = 10 }, content).State;
        var offer = state.Contracts.Offers[0].Definition;
        state = ContractRules.Accept(state, content, offer.Id).State;
        var orbit = Assert.IsType<SameVessel>(offer.Goal).Parts.OfType<Orbit>().Single();
        double altitude = (orbit.MinApoapsis!.Value + orbit.MaxApoapsis!.Value) / 2;
        var satellite = Ship(orbit.Body!, vessel: "sat", altitude: altitude, apoapsis: altitude, periapsis: altitude,
            inclination: orbit.MinInclination is null ? 0 : 90, crew: 0, capacity: 0, launchedAt: 10);

        var start = ContractRules.Observe(state, content, satellite);
        Assert.DoesNotContain(start.News, n => n.Kind == NewsKind.Completed);
        var early = ContractRules.Observe(start.State with { UniverseSeconds = 15 }, content, satellite);
        Assert.DoesNotContain(early.News, n => n.Kind == NewsKind.Completed);
        var held = ContractRules.Observe(early.State with { UniverseSeconds = 21 }, content, satellite);
        Assert.Contains(held.News, n => n.Kind == NewsKind.Completed && n.Contract == offer.Id);
        Assert.Empty(held.State.Contracts.Active);
        Assert.True(held.State.Funds >= 1000);
    }
}
