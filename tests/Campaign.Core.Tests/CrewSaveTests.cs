using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Campaign.Core.Crew;

namespace Campaign.Core.Tests;

/// <summary>The crew roster in a save, through <see cref="SaveCodec"/>.</summary>
public class CrewSaveTests
{
    private static readonly Guid Generation = new("11111111-2222-3333-4444-555555555555");
    private static readonly CampaignContent Content = CrewRulesTests.WithCrew();

    /// <summary>A roster with someone of every status, logs in the record and under way, and an applicant.</summary>
    private static CampaignState Rich()
    {
        const string jeb = "Orrin Starling", bill = "Tobin Starling", bob = "Ewart Starling", val = "Maren Starling";
        var state = CrewRules.Tick(Fixtures.NewState() with { Funds = 1_000_000 }, Content);
        state = CrewRules.Aboard(state, "v1", [jeb, bill]);
        state = CrewRules.Log(state, "v1", CrewRules.Orbit, Fixtures.Kerbin);
        state = CrewRules.Recovered(state, Content, "v1");
        state = CrewRules.Aboard(state, "v2", [jeb]);
        state = CrewRules.Log(state, "v2", CrewRules.Flyby, Fixtures.Mun);
        state = CrewRules.Killed(state, Content, bob);
        state = CrewRules.Vanished(CrewRules.Aboard(state, "v3", [val]), Content, "v3");
        return state with { UniverseSeconds = 100 };
    }

    private static byte[] Encode(CampaignState state) =>
        SaveCodec.Encode(new(Generation, state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));

    private static JsonElement Element(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    private static JsonNode RichCrew() => JsonNode.Parse(Encode(Rich()))!["Crew"]!;

    [Fact]
    public void EmptyRosterIsLeftOut()
    {
        Assert.Null(CrewSave.Encode(CrewRoster.Empty));
        Assert.Null(CrewSave.Encode(new CrewRoster([])));
        Assert.NotNull(CrewSave.Encode(CrewRoster.Empty with { Mustered = true }));
        Assert.Same(CrewRoster.Empty, CrewSave.Decode(null));

        var node = JsonNode.Parse(Encode(Fixtures.NewState()))!.AsObject();
        Assert.True(!node.ContainsKey("Crew") || node["Crew"] is null);
        Assert.Same(CrewRoster.Empty, SaveCodec.Decode(Encode(Fixtures.NewState()), Content).State.Crew);
    }

    [Fact]
    public void RosterRoundTrips()
    {
        var state = Rich();
        byte[] bytes = Encode(state);
        var back = SaveCodec.Decode(bytes, Content).State;
        Assert.Equal(bytes, Encode(back));

        var (roster, read) = (state.Crew, back.Crew);
        Assert.True(read.Mustered);
        Assert.Equal(roster.Drawn, read.Drawn);
        Assert.Equal(roster.Members.Length, read.Members.Length);
        for (int i = 0; i < roster.Members.Length; i++)
        {
            var (a, b) = (roster.Members[i], read.Members[i]);
            Assert.Equal((a.Name, a.Gender, a.Trait, a.Courage, a.Stupidity, a.Badass, a.Veteran),
                (b.Name, b.Gender, b.Trait, b.Courage, b.Stupidity, b.Badass, b.Veteran));
            Assert.Equal((a.Hired, a.Status, a.Until, a.Vessel), (b.Hired, b.Status, b.Until, b.Vessel));
            Assert.Equal(a.Career.ToArray(), b.Career.ToArray());
            Assert.Equal(a.Flight.ToArray(), b.Flight.ToArray());
        }
        Assert.Contains(read.Members, k => k.Status == RosterStatus.Dead);
        Assert.Contains(read.Members, k => k.Status == RosterStatus.Missing);
        Assert.Contains(read.Members, k => k.Status == RosterStatus.Assigned && k.Flight.Length == 1);
        Assert.Contains(read.Members, k => !k.Hired);
    }

    [Fact]
    public void DuplicateNamesAreRefused()
    {
        var crew = RichCrew();
        var members = crew["Members"]!.AsArray();
        members.Add(members[0]!.DeepClone());
        Assert.Throws<SaveException>(() => CrewSave.Decode(Element(crew)));
    }

    [Fact]
    public void CourageOutOfRangeIsRefused()
    {
        var crew = RichCrew();
        crew["Members"]![0]!["Courage"] = 1.5;
        Assert.Throws<SaveException>(() => CrewSave.Decode(Element(crew)));
        crew["Members"]![0]!["Courage"] = -0.1;
        Assert.Throws<SaveException>(() => CrewSave.Decode(Element(crew)));
    }

    [Fact]
    public void UnknownMemberIsRefused()
    {
        var crew = RichCrew();
        crew["Members"]![0]!["Mood"] = "cheerful";
        Assert.Throws<SaveException>(() => CrewSave.Decode(Element(crew)));

        var top = RichCrew();
        top["Morale"] = 1;
        Assert.Throws<SaveException>(() => CrewSave.Decode(Element(top)));
    }

    [Fact]
    public void DamageReachesTheSaveCodec()
    {
        var root = JsonNode.Parse(Encode(Rich()))!;
        root["Crew"]!["Members"]![0]!["Stupidity"] = 2;
        Assert.Throws<SaveException>(() => SaveCodec.Decode(Encoding.UTF8.GetBytes(root.ToJsonString()), Content));
    }
}
