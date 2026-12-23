using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Campaign.Core.Contracts;
using static Campaign.Core.Tests.ContractKit;

namespace Campaign.Core.Tests;

/// <summary>The contract book in a save, through <see cref="SaveCodec"/>.</summary>
public class ContractSaveTests
{
    private static readonly Guid Generation = new("11111111-2222-3333-4444-555555555555");

    private static readonly ContractDefinition Written = new("c1", "One",
        new All([Be(FlightSituation.Orbiting, Scene.HomeToken) with { Sticky = true }, new Duration(30)]));

    private static readonly ContractDefinition Generated = new("Gen#4", "Satellite",
        new SameVessel([new NewVessel(), new Contracts.Crew(Max: 0), new Orbit(Fixtures.Kerbin, MinApoapsis: 90_000, MaxApoapsis: 110_000),
            new Duration(10) { Title = "Hold it" }]), Reward: new(300, 2, 1), Pack: "Gen");

    private static readonly ContractDefinition Offered = new("Gen#5", "Flag on the Mun", new PlantFlag(Fixtures.Mun), Body: Fixtures.Mun,
        Advance: new(50), Pack: "Gen");

    private static readonly CampaignContent Content = With(Written);

    private static CampaignState Rich()
    {
        var none = ContractProgress.None;
        var book = new ContractBook
        {
            Active =
            [
                new ActiveContract("c1", 5, new(none.Done.Add("0").Add("$0"), none.Since.Add("1", 7))),
                new ActiveContract("Gen#4", 6, new(none.Done.Add("0@sat"), none.Since.Add("3@sat", 8)), Generated)
            ],
            Completed = ContractBook.Empty.Completed.Add("c0", 2),
            CompletedAt = ContractBook.Empty.CompletedAt.Add("c0", 40),
            Feats = Names("Orbit:Kerbin", "Landing:Mun"),
            Trips = ContractBook.Empty.Trips.Add("v1", Names("Flyby:Mun")),
            Offers = [new ContractOffer(Offered, 900)],
            Drawn = 7,
            NextDrawAt = 1200
        };
        return Fixtures.NewState() with { UniverseSeconds = 100, ScienceBonus = 12.5, Contracts = book };
    }

    private static byte[] Encode(CampaignState state) =>
        SaveCodec.Encode(new(Generation, state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));

    private static byte[] Mutate(Action<JsonNode> change)
    {
        var node = JsonNode.Parse(Encode(Rich()))!;
        change(node);
        return Encoding.UTF8.GetBytes(node.ToJsonString());
    }

    private static JsonNode Book(JsonNode root) => root["Contracts"]!;

    [Fact]
    public void BookRoundTrips()
    {
        var state = Rich();
        byte[] bytes = Encode(state);
        var back = SaveCodec.Decode(bytes, Content).State;
        Assert.Equal(bytes, Encode(back));
        Assert.Equal(12.5, back.ScienceBonus);
        var (book, read) = (state.Contracts, back.Contracts);

        Assert.Equal(book.Active.Length, read.Active.Length);
        for (int i = 0; i < book.Active.Length; i++)
        {
            Assert.Equal(book.Active[i].Id, read.Active[i].Id);
            Assert.Equal(book.Active[i].AcceptedAt, read.Active[i].AcceptedAt);
            Assert.Equal(book.Active[i].Progress.Done, read.Active[i].Progress.Done);
            Assert.Equal(book.Active[i].Progress.Since.ToArray(), read.Active[i].Progress.Since.ToArray());
        }
        Assert.Null(read.Active[0].Own);
        var own = read.Active[1].Own!;
        Assert.Equal((Generated.Id, Generated.Title, Generated.Reward, Generated.Pack), (own.Id, own.Title, own.Reward, own.Pack));
        var parts = Assert.IsType<SameVessel>(own.Goal).Parts;
        Assert.Equal([typeof(NewVessel), typeof(Contracts.Crew), typeof(Orbit), typeof(Duration)], parts.Select(p => p.GetType()));
        Assert.Equal(Generated.Goal is SameVessel g ? g.Parts[2] : null, parts[2]);
        Assert.Equal("Hold it", parts[3].Title);

        Assert.Equal(book.Completed.ToArray(), read.Completed.ToArray());
        Assert.Equal(book.CompletedAt.ToArray(), read.CompletedAt.ToArray());
        Assert.Equal(book.Feats, read.Feats);
        Assert.Equal(book.Trips.Keys, read.Trips.Keys);
        Assert.Equal(book.Trips["v1"], read.Trips["v1"]);
        var offer = Assert.Single(read.Offers);
        Assert.Equal((Offered.Id, Offered.Title, Offered.Body, Offered.Advance, 900.0), (offer.Definition.Id, offer.Definition.Title,
            offer.Definition.Body, offer.Definition.Advance, offer.ExpiresAt));
        Assert.Equal(Offered.Goal, offer.Definition.Goal);
        Assert.Equal((7, 1200.0), (read.Drawn, read.NextDrawAt));
    }

    [Fact]
    public void EmptyBookLeavesNoContractsInTheSave()
    {
        var root = JsonNode.Parse(Encode(Fixtures.NewState()))!.AsObject();
        // Written as nothing: absent, or at most an explicit null.
        Assert.True(!root.ContainsKey("Contracts") || root["Contracts"] is null);
    }

    [Fact]
    public void SaveWithoutContractsLoadsAnEmptyBook()
    {
        var bytes = Mutate(n => { n.AsObject().Remove("Contracts"); n.AsObject().Remove("ScienceBonus"); });
        var state = SaveCodec.Decode(bytes, Content).State;
        Assert.Empty(state.Contracts.Active);
        Assert.Empty(state.Contracts.Offers);
        Assert.Empty(state.Contracts.Feats);
        Assert.Equal(0, state.ScienceBonus);
    }

    [Fact]
    public void ActiveContractOfAPackNoLongerInstalledIsDropped()
    {
        var other = Fixtures.Content.WithContracts(new ContractCatalog([new ContractPack("Other", Contracts: [new("x", "X", new ReturnHome())])], []));
        var state = SaveCodec.Decode(Encode(Rich()), other).State;
        Assert.Equal(["Gen#4"], state.Contracts.Active.Select(a => a.Id));
    }

    [Fact]
    public void NegativeTimeIsDamage() =>
        Assert.Throws<SaveException>(() => SaveCodec.Decode(Mutate(n => Book(n)["Active"]![0]!["AcceptedAt"] = -1), Content));

    [Fact]
    public void UnknownFeatIsDamage() =>
        Assert.Throws<SaveException>(() => SaveCodec.Decode(Mutate(n => Book(n)["Feats"]!.AsArray().Add("Teleport:Mun")), Content));

    [Fact]
    public void ContractActiveTwiceIsDamage() =>
        Assert.Throws<SaveException>(() => SaveCodec.Decode(Mutate(n => Book(n)["Active"]!.AsArray().Add(Book(n)["Active"]![0]!.DeepClone())), Content));
}

/// <summary>Contract packs: what loading refuses, every kind read from JSON, and fitting packs to a star system.</summary>
public class ContractCatalogTests
{
    private static void Rejected(string json) => Assert.Throws<ContentException>(() => ContractCatalog.Load([("bad.json", json)]));

    private const string Plain = """{ "Id": "c1", "Title": "One", "Goal": { "Type": "ReturnHome" } }""";

    [Fact]
    public void PlainPackLoads() => Assert.Equal("c1", Assert.Single(ContractCatalog.Load([("ok.json", $$"""{ "Pack": "P", "Contracts": [{{Plain}}] }""")]).Contracts).Id);

    [Fact]
    public void InvalidJsonRejected() => Rejected("""{ "Pack": "P", "Contracts": [""");

    [Fact]
    public void UnknownKeyRejected()
    {
        Rejected("""{ "Pack": "P", "Colour": "red" }""");
        Rejected("""{ "Pack": "P", "Contracts": [{ "Id": "c1", "Title": "One", "Goal": { "Type": "ReturnHome", "Colour": "red" } }] }""");
    }

    [Fact]
    public void DuplicateIdRejected() => Rejected($$"""{ "Pack": "P", "Contracts": [{{Plain}}, {{Plain}}] }""");

    [Fact]
    public void EmptyGroupRejected() =>
        Rejected("""{ "Pack": "P", "Contracts": [{ "Id": "c1", "Title": "One", "Goal": { "Type": "All", "Parts": [] } }] }""");

    [Fact]
    public void NegativePayRejected()
    {
        Rejected("""{ "Pack": "P", "Contracts": [{ "Id": "c1", "Title": "One", "Goal": { "Type": "ReturnHome" }, "Reward": { "Funds": -5 } }] }""");
        Rejected("""{ "Pack": "P", "Contracts": [{ "Id": "c1", "Title": "One", "Goal": { "Type": "ReturnHome", "Reward": { "Science": -1 } } }] }""");
        Rejected("""{ "Pack": "P", "Generators": [{ "Type": "Flag", "Advance": { "Funds": -1 } }] }""");
    }

    private const string Everything = """
        {
          "Pack": "Everything",
          "Title": "Every kind",
          "Offers": { "Most": 2, "EverySeconds": 60, "StandsSeconds": 600 },
          "Contracts": [
            {
              "Id": "all", "Title": "All kinds", "Synopsis": "s", "Agent": "a", "Prestige": "Significant", "Body": "Mun",
              "Advance": { "Funds": 1 }, "Reward": { "Funds": 2, "Science": 3, "Reputation": 4 }, "Failure": { "Reputation": 1 },
              "DeadlineSeconds": 1000, "MaxCompletions": 2, "AutoAccept": false, "Cancellable": true,
              "Requirements": [
                { "Type": "Completed", "Contract": "other", "MinCount": 1, "CooldownSeconds": 10 },
                { "Type": "Researched", "Node": "science" },
                { "Type": "PartUnlocked", "Part": "probe" },
                { "Type": "Facility", "Facility": "vab", "MinLevel": 2 },
                { "Type": "Done", "Feat": "Orbit", "Body": "@home" },
                { "Type": "AnyOf", "Of": [ { "Type": "Done", "Feat": "Landing" } ] },
                { "Type": "AllOf", "Of": [ { "Type": "Researched", "Node": "start", "Invert": true } ] }
              ],
              "Goal": { "Type": "All", "Parts": [
                { "Type": "SameVessel", "Parts": [
                  { "Type": "Reach", "Situations": ["Orbiting"], "Body": "@home", "MinAltitude": 70000, "MaxAltitude": 1000000, "MinSpeed": 10, "Sticky": true },
                  { "Type": "Orbit", "Body": "Mun", "MinApoapsis": 1, "MaxApoapsis": 2, "MinPeriapsis": 1, "MaxPeriapsis": 2, "MinInclination": 0,
                    "MaxInclination": 5, "MinEccentricity": 0, "MaxEccentricity": 0.1, "MinPeriod": 1, "MaxPeriod": 100, "InSequence": true },
                  { "Type": "Duration", "Seconds": 30 },
                  { "Type": "ReturnHome", "InSequence": true }
                ] },
                { "Type": "Any", "Parts": [ { "Type": "Crew", "Min": 1, "Max": 3 }, { "Type": "CrewCapacity", "Min": 2 } ] },
                { "Type": "AtLeast", "Count": 1, "Parts": [ { "Type": "NewVessel", "Optional": true },
                  { "Type": "ReturnScience", "Body": "Mun", "Situation": "Space", "Experiment": "temp", "Method": "Recover" } ] },
                { "Type": "PlantFlag", "Body": "Mun", "Title": "Flag", "Hidden": true, "Reward": { "Funds": 5 } }
              ] }
            }
          ],
          "Generators": [
            { "Type": "Satellite", "Weight": 2, "Reward": { "Funds": 100 } },
            { "Type": "Science", "Agent": "x" },
            { "Type": "Flag", "DeadlineSeconds": 100 },
            { "Type": "GrandTour", "Requirements": [ { "Type": "Done", "Feat": "Flyby" } ] }
          ]
        }
        """;

    private static readonly JsonSerializerOptions Writer = new() { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void EveryKindLoadsAndRoundTrips()
    {
        var catalog = ContractCatalog.Load([("everything.json", Everything)]);
        var contract = Assert.Single(catalog.Contracts);
        Assert.Equal(("Everything", Prestige.Significant, 2), (contract.Pack, contract.Prestige, contract.MaxCompletions));
        Assert.Equal([typeof(Completed), typeof(Researched), typeof(PartUnlocked), typeof(FacilityLevel), typeof(Done), typeof(AnyOf), typeof(AllOf)],
            contract.Requirements!.Select(r => r.GetType()));
        Assert.True(((AllOf)contract.Requirements![6]).Of[0].Invert);
        var parts = Assert.IsType<All>(contract.Goal).Parts;
        Assert.Equal([typeof(SameVessel), typeof(Any), typeof(AtLeast), typeof(PlantFlag)], parts.Select(p => p.GetType()));
        Assert.Equal([typeof(Reach), typeof(Orbit), typeof(Duration), typeof(ReturnHome)], ((Group)parts[0]).Parts.Select(p => p.GetType()));
        Assert.Equal([typeof(Contracts.Crew), typeof(CrewCapacity)], ((Group)parts[1]).Parts.Select(p => p.GetType()));
        Assert.Equal([typeof(NewVessel), typeof(ReturnScience)], ((Group)parts[2]).Parts.Select(p => p.GetType()));
        Assert.Equal(new ReturnScience(Fixtures.Mun, ScienceSituation.Space, "temp", ScienceMethod.Recover) { }, ((Group)parts[2]).Parts[1]);
        Assert.Equal(new Payout(5), parts[3].Reward);
        Assert.Equal([typeof(SatelliteGenerator), typeof(ScienceGenerator), typeof(FlagGenerator), typeof(GrandTourGenerator)],
            catalog.Generators.Select(g => g.GetType()));
        Assert.All(catalog.Generators, g => Assert.Equal("Everything", g.Pack));
        Assert.Equal(new OfferPolicy(2, 60, 600), catalog.Offers);

        string written = JsonSerializer.Serialize(catalog.Packs[0], Writer);
        var again = ContractCatalog.Load([("again.json", written)]);
        Assert.Equal(written, JsonSerializer.Serialize(again.Packs[0], Writer));
    }

    [Fact]
    public void ForDropsContractsNamingAbsentBodies()
    {
        var catalog = new ContractCatalog([new ContractPack("P", Contracts:
        [
            new("mun", "Mun", Be(FlightSituation.Orbiting, Fixtures.Mun)),
            new("jool", "Jool", new Orbit("Jool")),
            new("home", "Home", Be(FlightSituation.Orbiting, Scene.HomeToken)),
            new("far", "Far", new ReturnHome(), Body: "Jool")
        ])], []);
        var placed = catalog.For([.. World.Where(b => b.Id is Fixtures.Kerbin or Fixtures.Mun)], Fixtures.Kerbin);
        Assert.Equal(["mun", "home"], placed.Contracts.Select(c => c.Id));
        Assert.True(placed.TryBody(Fixtures.Mun, out _));
        Assert.False(placed.TryBody(Fixtures.Duna, out _));
        Assert.Equal(4, catalog.Contracts.Count);
    }
}
