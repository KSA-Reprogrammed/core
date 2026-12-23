using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;

namespace Campaign.Core.Tests;

public class MilestoneCatalogTests
{
    private static readonly WorldBody Hearth = new("Hearth", "Aster", 700_000, 55_000, true, 10_000_000, 3600, 0, HasOcean: true);
    private static readonly WorldBody Nyx = Hearth with { Id = "Nyx Prime", HasOcean = false };
    private static readonly ContractCatalog World = new([], [Hearth, Nyx]);
    private static readonly CampaignContent Rules = Fixtures.Content.ForHome(Hearth.Id).WithContracts(World);

    private const string Expansion = """
        {
          "Remove": ["Orbit"],
          "Add": [
            {
              "Id":"night.crew-orbit", "Event":"Orbit", "Title":"Night Voyage", "Headline":"Crew circles {body}.",
              "Body":"Nyx Prime", "Crewed":true, "PassiveReward":{"Funds":775,"Science":3,"Reputation":1}
            },
            {
              "Id":"night.robot-orbit", "Event":"Orbit", "Title":"Night Survey",
              "Body":"Nyx Prime", "Crewed":false, "PassiveReward":{"Funds":350}
            },
            {
              "Id":"night.future-world", "Event":"Orbit", "Title":"Further Shores",
              "Body":"Future planet", "PassiveReward":{"Funds":100}
            }
          ],
          "Destinations":{"Nyx Prime":7,"Future planet":9}
        }
        """;

    private const string RevisedVoyage = """
        {
          "Replace":[ {
            "Id":"night.crew-orbit", "Event":"Orbit", "Title":"Nyx Expedition",
            "Body":"Nyx Prime", "Crewed":true, "PassiveReward":{"Funds":9900}
          } ]
        }
        """;

    [Fact]
    public void InstalledLayerMatchesNativeBodyAndCrewAndRewardsOnlyOnceAcrossChanges()
    {
        var catalog = MilestoneCatalog.Load(packs: [("10-night.json", Expansion)]);
        var content = Rules.WithAchievements(catalog);
        Assert.False(content.Achievements.TryGet("Orbit", out _));
        Assert.Equal(7, MilestoneRules.Weight(content, Nyx));
        Assert.Empty(Orbit(content, Career(content), Hearth, true).Awarded);

        var robot = Orbit(content, Career(content), Nyx, false);
        Assert.Equal("night.robot-orbit", Assert.Single(robot.Awarded).Id);
        Assert.False(robot.State.Milestones.Has("night.crew-orbit", Nyx.Id));
        var crew = Orbit(content, robot.State, Nyx, true);
        var entry = Assert.Single(crew.Awarded);
        Assert.Equal(("night.crew-orbit", "Night Voyage", Nyx.Id, true), (entry.Id, entry.Title, entry.Body, entry.Crewed));
        Assert.Equal(new Payout(775, 3, 1), entry.Paid);
        Assert.False(crew.State.Milestones.Has("night.future-world", Nyx.Id));

        byte[] save = Encode(crew.State);
        var revised = Rules.WithAchievements(catalog.WithPack("20-reward.json", RevisedVoyage));
        Assert.True(revised.Achievements.TryGet("night.crew-orbit", out var changed));
        Assert.Equal("Nyx Expedition", changed.Title);
        var afterRestart = Orbit(revised, SaveCodec.Decode(save, revised).State, Nyx, true);
        Assert.Empty(afterRestart.Awarded);
        Assert.Equal(crew.State.Funds, afterRestart.State.Funds);

        var removed = Rules.WithAchievements(revised.Achievements.WithPack("30-archive.json", """{"Remove":["night.crew-orbit"]}"""));
        var archived = SaveCodec.Decode(save, removed).State;
        Assert.Equal(entry, archived.Milestones.Entries[1]);
        Assert.Equal("Crew circles {body}.", archived.Milestones.Entries[1].Headline);
        Assert.Empty(Orbit(removed, archived, Nyx, true).Awarded);
        Assert.Equal(entry, SaveCodec.Decode(Encode(archived), revised).State.Milestones.Entries[1]);
    }

    [Fact]
    public void CustomRecordTracksShareMeasurementsButHaveIndependentTargetsAndScopes()
    {
        const string replacement = """
            {
              "Definitions": [
                {"Id":"travel.speed", "Event":"SpeedRecord", "Title":"Cruise speed", "Scope":"Global",
                 "Thresholds":[30,70], "PassiveReward":{"Funds":501,"Science":2.5}},
                {"Id":"travel.local-speed", "Event":"SpeedRecord", "Title":"Regional speed", "Scope":"PerBody",
                 "Thresholds":[15,80], "PassiveReward":{"Funds":200}}
              ]
            }
            """;
        var content = Rules.WithAchievements(MilestoneCatalog.Load(replacement));
        var first = MilestoneRules.ObserveRecords(Career(content), content, Nyx, "Pioneer", false, FlightSituation.Flying, 0, 75, 0, 0);
        Assert.Equal(new[] { "travel.speed", "travel.speed", "travel.local-speed" }, first.Awarded.Select(e => e.Id));
        Assert.Equal(new[] { 30d, 70d, 15d }, first.Awarded.Select(e => e.Value));
        Assert.Equal(501, first.Awarded.Where(e => e.Body == "").Sum(e => e.Paid.Funds));
        Assert.Equal(2.5, first.State.ScienceEarned);
        Assert.Equal(Nyx.Id, first.Awarded[0].ObservedBody);

        var read = SaveCodec.Decode(Encode(first.State), content).State;
        var next = MilestoneRules.ObserveRecords(read, content, Hearth, "Pioneer", true, FlightSituation.Flying, 0, 95, 0, 0);
        Assert.Equal(new[] { Hearth.Id, Hearth.Id }, next.Awarded.Select(e => e.Body));
        Assert.Equal(95, next.State.Milestones.BestRecords["travel.speed"]);
        Assert.Equal(75, next.State.Milestones.BestRecords["travel.local-speed:Nyx Prime"]);
        Assert.Equal(1, next.State.Milestones.RecordTiers["travel.local-speed:Nyx Prime"]);
        Assert.Equal(2, next.State.Milestones.RecordTiers["travel.local-speed:Hearth"]);
    }

    [Fact]
    public void UnknownScienceCrewStatusDoesNotSatisfyEitherExplicitCrewFilter()
    {
        var catalog = MilestoneCatalog.Load("""
            { "Definitions":[
                {"Id":"ordinary", "Event":"Science", "Title":"Science"},
                {"Id":"crew", "Event":"Science", "Title":"Crew Science", "Crewed":true},
                {"Id":"probe", "Event":"Science", "Title":"Probe Science", "Crewed":false}
            ] }
            """);
        var content = Rules.WithAchievements(catalog);
        var unknown = MilestoneRules.ScienceCredited(Career(content), content, World, [Nyx.Id]);
        Assert.Equal("ordinary", Assert.Single(unknown.Awarded).Id);
        var known = MilestoneRules.ScienceCredited(unknown.State, content, World, [Nyx.Id], "Scout", crewed: false);
        Assert.Equal("probe", Assert.Single(known.Awarded).Id);
    }

    [Fact]
    public void StockSchemaThreeEntriesWithoutIdsAlreadyCountInTheCatalog()
    {
        var baseContent = Rules.WithAchievements(MilestoneCatalog.Default);
        var first = MilestoneRules.FirstLaunch(Career(baseContent), baseContent, Hearth, "Classic", false).State;
        var old = JsonNode.Parse(Encode(first))!;
        var savedEntry = old["Milestones"]!["Entries"]![0]!.AsObject();
        foreach (string field in new[] { "Id", "Title", "Headline", "ObservedBody" }) savedEntry.Remove(field);
        var decoded = SaveCodec.Decode(Encoding.UTF8.GetBytes(old.ToJsonString()), baseContent).State;
        Assert.True(decoded.Milestones.Has("FirstLaunch"));
        Assert.Empty(MilestoneRules.FirstLaunch(decoded, baseContent, Hearth, "Classic", false).Awarded);
    }

    [Fact]
    public void FormerDestinationsKeepTheirAwardsAndRecordProgressAfterTheSystemChanges()
    {
        var catalog = MilestoneCatalog.Load("""
            { "Definitions":[
                {"Id":"travel.local-speed", "Event":"SpeedRecord", "Title":"Regional speed", "Thresholds":[30,70]},
                {"Id":"travel.initial-launch", "Event":"FirstLaunch", "Title":"First departure", "Scope":"Global", "Body":"@home"}
            ] }
            """);
        var content = Rules.WithAchievements(catalog);
        var first = MilestoneRules.FirstLaunch(Career(content), content, Hearth, "Pioneer", false).State;
        var former = MilestoneRules.ObserveRecords(first, content, Nyx, "Pioneer", false, FlightSituation.Flying, 0, 60, 0, 0).State;
        var newHome = Hearth with { Id = "Kendel" };
        var newSystem = content.ForHome(newHome.Id).WithContracts(new([], [newHome]));
        var reloaded = SaveCodec.Decode(Encode(former), newSystem).State;
        Assert.False(newSystem.Contracts.TryBody(Nyx.Id, out _));
        Assert.Equal(60, reloaded.Milestones.BestRecords["travel.local-speed:Nyx Prime"]);
        Assert.True(reloaded.Milestones.Has("travel.local-speed", Nyx.Id, tier: 1));
        Assert.Empty(MilestoneRules.FirstLaunch(reloaded, newSystem, newHome, "Pioneer", false).Awarded);
        var observed = MilestoneRules.ObserveRecords(reloaded, newSystem, newHome, "Pioneer", false, FlightSituation.Flying, 0, 40, 0, 0);
        Assert.Equal(newHome.Id, Assert.Single(observed.Awarded).Body);
        Assert.Equal(1, observed.State.Milestones.RecordTiers["travel.local-speed:Nyx Prime"]);
        Assert.Equal(1, observed.State.Milestones.RecordTiers["travel.local-speed:Kendel"]);
    }

    [Fact]
    public void LayersUseOrdinalOrderAndFailWithoutChangingTheirInputCatalog()
    {
        var catalog = MilestoneCatalog.Load(packs: [("20-reward.json", RevisedVoyage), ("10-night.json", Expansion)]);
        Assert.True(catalog.TryGet("night.crew-orbit", out var voyage));
        Assert.Equal(9900, voyage.PassiveReward!.Funds);
        Assert.Throws<ContentException>(() => catalog.WithPack("bad", """{"Remove":["night.crew-orbit","Future"]}"""));
        Assert.Throws<ContentException>(() => catalog.WithPack("duplicate", """{"Add":[{"Id":"night.crew-orbit","Event":"Orbit","Title":"Other"}]}"""));
        Assert.Throws<ContentException>(() => catalog.WithPack("missing-event", """{"Add":[{"Id":"would-launch","Title":"Missing event"}]}"""));
        Assert.Throws<ContentException>(() => catalog.WithPack("bad-thresholds", """{"Add":[{"Id":"bad-target","Event":"DepthRecord","Title":"Unsorted","Thresholds":[50,10]}]}"""));
        Assert.True(catalog.TryGet("night.crew-orbit", out _));
        Assert.False(catalog.TryGet("would-launch", out _));
        Assert.Empty(MilestoneCatalog.Load("""{"Definitions":[]}""").Definitions);
    }

    [Theory]
    [InlineData("""{"Id":"typed","Event":"Orbit","Title":"Typo","PassveReward":{"Funds":100}}""")]
    [InlineData("""{"Id":"typed","Event":"Orbit","Title":"Typo","PassiveReward":{"fund":100}}""")]
    [InlineData("""{"Id":"typed","Event":"Orbit","Title":"Typo","Requires":"Surface, Cloudy"}""")]
    [InlineData("""{"Id":"typed","Event":"Orbit","Title":"Typo","Requires":99}""")]
    [InlineData("""{"Id":"typed","Event":"Orbit","Title":"Typo","Body":"@hmoe"}""")]
    public void OptionalFieldsRejectMisspellingsAndUnknownFlags(string definition)
    {
        Assert.Throws<ContentException>(() => MilestoneCatalog.Load($$"""{"Definitions":[{{definition}}]}"""));
    }

    private static CampaignState Career(CampaignContent content) => CampaignState.New(content, CampaignMode.Campaign, 42);

    private static MilestoneResult Orbit(CampaignContent content, CampaignState state, WorldBody body, bool crewed) =>
        MilestoneRules.RecordArrival(state, content, World, "Pioneer", crewed, body.Id, FlightSituation.Orbiting,
            FlightSituation.SubOrbital, null, false);

    private static byte[] Encode(CampaignState state) =>
        SaveCodec.Encode(new(Guid.NewGuid(), state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));
}
