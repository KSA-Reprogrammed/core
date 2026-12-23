using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class ContentTests
{
    private static readonly JsonSerializerOptions WriteOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private static string Json(CampaignContentData data) => JsonSerializer.Serialize(data, WriteOptions);

    private static JsonNode DataNode() => JsonNode.Parse(Json(Data()))!;

    private static void Invalid(CampaignContentData data, string fragment)
    {
        var e = Assert.Throws<ContentException>(() => new CampaignContent(data));
        Assert.Contains(fragment, e.Message);
    }

    private static void InvalidJson(string json, string fragment)
    {
        var e = Assert.Throws<ContentException>(() => CampaignContent.Load(json));
        Assert.Contains(fragment, e.Message);
    }

    private static IReadOnlyList<T> Change<T>(IReadOnlyList<T> list, Func<T, bool> match, Func<T, T> change) =>
        [.. list.Select(x => match(x) ? change(x) : x)];

    private static CampaignContentData Experiment(string id, Func<ExperimentDefinition, ExperimentDefinition> change)
    {
        var data = Data();
        return data with { Experiments = Change(data.Experiments, e => e.Id == id, change) };
    }

    private static CampaignContentData Equipment(string partId, Func<EquipmentDefinition, EquipmentDefinition> change)
    {
        var data = Data();
        return data with { Equipment = Change(data.Equipment, e => e.PartId == partId, change) };
    }

    private static CampaignContentData Node(string id, Func<TechNode, TechNode> change)
    {
        var data = Data();
        return data with { TechNodes = Change(data.TechNodes, n => n.Id == id, change) };
    }

    private static CampaignContentData Body(string id, Func<BodyDefinition, BodyDefinition> change)
    {
        var data = Data();
        return data with { Bodies = Change(data.Bodies, b => b.Id == id, change) };
    }

    private static CampaignContentData Group(Func<SetupGroup, SetupGroup> change)
    {
        var data = Data();
        return data with { SetupGroups = Change(data.SetupGroups, _ => true, change) };
    }

    private static CampaignContentData AddEquipment(EquipmentDefinition definition, string node = "start")
    {
        var data = Data();
        return data with
        {
            Equipment = [.. data.Equipment, definition],
            TechNodes = Change(data.TechNodes, n => n.Id == node, n => n with { Parts = [.. n.Parts, definition.PartId] })
        };
    }

    // ---- Loading -------------------------------------------------------------------------------------------

    [Fact]
    public void ValidContentLoads()
    {
        var content = new CampaignContent(Data());
        Assert.Equal(Kerbin, content.HomeBody);
        Assert.Equal(1, content.JoulesPerEc);
        Assert.Equal(8, content.Experiments.Count);
        Assert.Equal(8, content.Equipment.Count);
        Assert.Equal(["start", "science", "comms", "advanced", "either"], content.TechNodes.Select(n => n.Id));
        Assert.Equal(["start"], content.InitialNodes);
        Assert.Equal(1, content.Experiment("temp").MbPerSecond, 12);
        Assert.Equal(2, content.Experiment("mag").MbPerSecond, 12);
        Assert.True(content.Experiment("goo").IsSample);
        Assert.False(content.Experiment("temp").IsSample);
        Assert.Equal(1024, Definition("canister").Drive!.Capacity().SampleMb);
        Assert.Equal(3, content.Group("probe").Setups.Count);
    }

    /// <summary>The campaign that ships, on the mod's own tree: what a game without an export from KSP plays.</summary>
    [Fact]
    public void ShippedCampaignLoads()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KSA-Reprogrammed.slnx"))) dir = dir.Parent;
        var content = CampaignContent.Load(File.ReadAllText(Path.Combine(dir!.FullName, "content", "campaign.json")));
        Assert.Equal(["start"], content.InitialNodes);
        Assert.Contains(content.TechNodes, n => n.Id == "engineering101" && n.Parts.Count > 0);
    }

    [Fact]
    public void JsonRoundTripLoads()
    {
        var content = CampaignContent.Load(Json(Data()));
        Assert.Equal(Content.Experiments, content.Experiments.ToArray(), new ExperimentComparer());
        Assert.True(content.TryEquipment("probe", out var probe));
        Assert.Equal(new DriveDefinition(5, 0), probe.Drive);
        Assert.Equal("probe", probe.Slots!.Group);
        Assert.Equal(new SlotUpgrade("science", 2), Assert.Single(probe.Slots.Upgrades!));
        Assert.True(content.TryEquipment("dish", out var dish));
        Assert.Equal(DishTx, dish.Transmitter);
        Assert.Equal(BodyFilter.NotStar, content.Experiment("mag").Bodies);
        Assert.Equal(80, content.Experiment("polar").MinInclination);
        Assert.True(content.Body(Sun).Star);
        Assert.Equal(18_000, content.Body(Kerbin).FlyingHighAltitude);
        Assert.True(content.Node("either").AnyPrerequisite);
        Assert.Equal(SimpleLink, content.Link);
    }

    private sealed class ExperimentComparer : IEqualityComparer<ExperimentDefinition>
    {
        public bool Equals(ExperimentDefinition? a, ExperimentDefinition? b) =>
            a is not null && b is not null && (a with { Situations = b.Situations }) == b && a.Situations.SequenceEqual(b.Situations);
        public int GetHashCode(ExperimentDefinition e) => e.Id.GetHashCode();
    }

    [Fact]
    public void JsonAllowsCommentsAndTrailingCommas()
    {
        string json = DataNode().ToJsonString().Replace("\"InitialNodes\":[\"start\"]", "\"InitialNodes\":[\"start\",] // initial\n");
        Assert.Equal(["start"], CampaignContent.Load(json).InitialNodes);
    }

    [Fact]
    public void OptionalJsonMembersMayBeOmitted()
    {
        var node = DataNode();
        var temp = node["Experiments"]![0]!.AsObject();
        temp.Remove("SampleRuns");
        temp.Remove("Bodies");
        temp.Remove("MinInclination");
        var content = CampaignContent.Load(node.ToJsonString());
        Assert.Equal(0, content.Experiment("temp").SampleRuns);
        Assert.Equal(BodyFilter.Any, content.Experiment("temp").Bodies);
    }

    [Fact]
    public void UnknownJsonMemberRejected()
    {
        var node = DataNode();
        node["Bogus"] = 1;
        InvalidJson(node.ToJsonString(), "Bogus");
    }

    [Fact]
    public void UnknownNestedJsonMemberRejected()
    {
        var node = DataNode();
        node["Experiments"]![0]!["Colour"] = "red";
        InvalidJson(node.ToJsonString(), "Colour");
    }

    [Fact]
    public void MissingJsonMemberRejected()
    {
        var node = DataNode();
        node.AsObject().Remove("InitialNodes");
        InvalidJson(node.ToJsonString(), "InitialNodes");
    }

    [Fact]
    public void MissingNestedJsonMemberRejected()
    {
        var node = DataNode();
        node["TechNodes"]![1]!.AsObject().Remove("ScienceCost");
        InvalidJson(node.ToJsonString(), "ScienceCost");
    }

    [Fact]
    public void EnumAsNumberRejected()
    {
        var node = DataNode();
        node["Experiments"]![1]!["Bodies"] = 2;
        Assert.Throws<ContentException>(() => CampaignContent.Load(node.ToJsonString()));
    }

    [Fact]
    public void UnknownEnumNameRejected()
    {
        var node = DataNode();
        node["Experiments"]![1]!["Bodies"] = "Gaseous";
        Assert.Throws<ContentException>(() => CampaignContent.Load(node.ToJsonString()));
    }

    [Fact]
    public void NullJsonMemberRejected()
    {
        var node = DataNode();
        node["Experiments"]![0]!["Situations"] = null;
        Assert.Throws<ContentException>(() => CampaignContent.Load(node.ToJsonString()));
    }

    [Fact]
    public void NullExperimentElementRejected()
    {
        var node = DataNode();
        node["Experiments"]!.AsArray().Add(null);
        Assert.Throws<ContentException>(() => CampaignContent.Load(node.ToJsonString()));
    }

    [Fact]
    public void NullSituationElementRejected()
    {
        var node = DataNode();
        node["Experiments"]![0]!["Situations"]!.AsArray().Add(null);
        Assert.Throws<ContentException>(() => CampaignContent.Load(node.ToJsonString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    public void GarbageJsonRejected(string json) => Assert.Throws<ContentException>(() => CampaignContent.Load(json));

    // ---- Validation: one test per rule ---------------------------------------------------------------------

    [Fact]
    public void NullListRejected() => Invalid(Data() with { SetupGroups = null! }, "list or list element is missing");

    [Fact]
    public void NullListElementRejected()
    {
        var data = Data();
        Invalid(data with { Bodies = [.. data.Bodies, null!] }, "list or list element is missing");
    }

    [Fact]
    public void NullSlotUpgradeRejected() =>
        Invalid(Equipment("probe", q => q with { Slots = q.Slots! with { Upgrades = [null!] } }), "list or list element is missing");

    [Fact]
    public void BlankHomeBodyRejected() => Invalid(Data() with { HomeBody = " " }, "No home body");

    [Fact]
    public void RulesFollowTheHomeOfTheSystem()
    {
        var content = new CampaignContent(Data() with { Homes = [new("Earth", 32), new(Kerbin, 1)] });
        Assert.Same(content, content.ForHome(Kerbin));
        var earth = content.ForHome("Earth");
        Assert.Equal(("Earth", 32.0), (earth.HomeBody, earth.Link.RangeScale));
        Assert.Equal(1, earth.ForHome(Kerbin).Link.RangeScale);
        Assert.Equal(32, earth.ForHome("Elsewhere").Link.RangeScale);
        Invalid(Data() with { Homes = [new("Earth", 0)] }, "A home needs");
    }

    [Fact]
    public void RulesFollowTheSizeOfTheSystem()
    {
        var content = new CampaignContent(Data() with { Homes = [new("Earth", 32), new(Kerbin, 1)] });
        var small = new Physics.WorldScale(RadiusScale: 0.5, OrbitScale: 0.25);
        var earth = content.ForHome("Earth", small);
        Assert.Equal(8, earth.Link.RangeScale);
        Assert.Equal(125_000, earth.Body(Kerbin).SpaceHighAltitude);
        Assert.Null(earth.Body(Mun).SpaceHighAltitude);
        Assert.Equal(250_000, content.ForHome("Earth").Body(Kerbin).SpaceHighAltitude);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidJoulesPerEcRejected(double joules) => Invalid(Data() with { JoulesPerEc = joules }, "JoulesPerEc must be positive");

    [Theory]
    [InlineData(0, 1, 1, 1, 0)]
    [InlineData(1, 0, 1, 1, 0)]
    [InlineData(1, 1, 0, 1, 0)]
    [InlineData(1, 1, 1, 0, 0)]
    [InlineData(1, 1, 1, 1, -0.1)]
    [InlineData(double.NaN, 1, 1, 1, 0)]
    [InlineData(1, double.PositiveInfinity, 1, 1, 0)]
    public void InvalidLinkSettingsRejected(double home, double scale, double exponent, double active, double idle) =>
        Invalid(Data() with { Link = new LinkSettings(home, scale, exponent, active, idle) }, "Link settings need positive");

    [Fact]
    public void ZeroIdleIsAllowed()
    {
        var content = WithLink(SimpleLink with { IdleEcFactor = 0 });
        Assert.Equal(0, content.Link.IdleEcFactor);
    }

    [Fact]
    public void TheGamesSignalScalesStretchRangesAndTheHomeStation()
    {
        var content = WithLink(SimpleLink with { HomeAntennaPower = 100, HomeAntennaPowers = [100, 400] });
        Assert.Same(content, content.WithSignalScales(1, 1));
        var scaled = content.WithSignalScales(2, 3);
        Assert.Equal(2, scaled.Link.RangeScale);
        Assert.Equal(900, scaled.Link.HomeAntennaPower);
        Assert.Equal([900, 3600], scaled.Link.HomeAntennaPowers);
        // A vessel reaches the station six times as far: twice by the range, three times by the station.
        Assert.Equal(6 * LinkRules.Range(content.Link, 4, 100), LinkRules.Range(scaled.Link, 4, scaled.Link.HomeAntennaPower), 9);
    }

    [Fact]
    public void BlankBodyIdRejected() => Invalid(Body(Mun, b => b with { Id = "" }), "A body has no id");

    [Fact]
    public void DuplicateBodyRejected()
    {
        var data = Data();
        Invalid(data with { Bodies = [.. data.Bodies, data.Bodies[2]] }, "Duplicate body 'Mun'");
    }

    [Theory]
    [InlineData(0, 1, 1, 1, 1, 1)]
    [InlineData(1, -1, 1, 1, 1, 1)]
    [InlineData(1, 1, double.NaN, 1, 1, 1)]
    [InlineData(1, 1, 1, 0, 1, 1)]
    [InlineData(1, 1, 1, 1, double.PositiveInfinity, 1)]
    [InlineData(1, 1, 1, 1, 1, 0)]
    public void NonPositiveMultiplierRejected(double landed, double splashed, double low, double high, double spaceLow, double spaceHigh) =>
        Invalid(Body(Mun, b => new BodyDefinition(Mun, landed, splashed, low, high, spaceLow, spaceHigh)), "Body 'Mun' needs six positive multipliers");

    [Theory]
    [InlineData(0.0, null)]
    [InlineData(-5.0, null)]
    [InlineData(null, 0.0)]
    [InlineData(null, double.NaN)]
    public void InvalidAltitudeThresholdRejected(double? flying, double? space) =>
        Invalid(Body(Mun, b => b with { FlyingHighAltitude = flying, SpaceHighAltitude = space }), "Body 'Mun' has an invalid altitude threshold");

    [Fact]
    public void MissingDefaultBodyRejected()
    {
        var data = Data();
        Invalid(data with { Bodies = [.. data.Bodies.Where(b => b.Id != "*")] }, "No default body entry ('*')");
    }

    [Fact]
    public void BlankExperimentIdOrTitleRejected()
    {
        Invalid(Experiment("temp", e => e with { Id = " " }), "An experiment has no id or title");
        Invalid(Experiment("temp", e => e with { Title = "" }), "An experiment has no id or title");
    }

    [Fact]
    public void DuplicateExperimentRejected()
    {
        var data = Data();
        Invalid(data with { Experiments = [.. data.Experiments, Temp()] }, "Duplicate experiment 'temp'");
    }

    [Theory]
    [InlineData(0, 10, 10, 2)]
    [InlineData(10, -1, 10, 2)]
    [InlineData(10, 10, 0, 2)]
    [InlineData(10, 10, 10, double.NaN)]
    [InlineData(double.PositiveInfinity, 10, 10, 2)]
    public void NonPositiveExperimentNumbersRejected(double value, double data, double duration, double ec) =>
        Invalid(Experiment("temp", e => e with { ScienceValue = value, DataMb = data, DurationSeconds = duration, EcPerSecond = ec }),
            "Experiment 'temp' needs positive finite value, data and duration, and a finite EC rate of zero or more");

    [Fact]
    public void NegativeSampleRunsRejected() =>
        Invalid(Experiment("temp", e => e with { SampleRuns = -1 }), "Experiment 'temp' has a negative sample count");

    [Fact]
    public void UnknownBodyFilterRejected() =>
        Invalid(Experiment("temp", e => e with { Bodies = (BodyFilter)99 }), "Experiment 'temp' has an unknown body filter");

    [Theory]
    [InlineData(10.0, 5.0)]
    [InlineData(double.NaN, null)]
    [InlineData(null, double.PositiveInfinity)]
    public void InvalidInclinationRangeRejected(double? min, double? max) =>
        Invalid(Experiment("polar", e => e with { MinInclination = min, MaxInclination = max }), "Experiment 'polar' has an invalid inclination range");

    [Fact]
    public void OpenEndedInclinationRangeAllowed()
    {
        var content = new CampaignContent(Experiment("polar", e => e with { MaxInclination = null }));
        Assert.Null(content.Experiment("polar").MaxInclination);
    }

    [Fact]
    public void ExperimentWithoutSituationRejected() =>
        Invalid(Experiment("temp", e => e with { Situations = [] }), "Experiment 'temp' has no situation");

    [Theory]
    [InlineData("Orbiting")]
    [InlineData("inspacelow")]
    [InlineData("InSpaceLow@biomes")]
    [InlineData("3")]
    [InlineData("")]
    public void UnreadableSituationRejected(string text) =>
        Invalid(Experiment("temp", e => e with { Situations = [text] }), $"Experiment 'temp' has an unreadable situation '{text}'");

    [Theory]
    [InlineData("Space", "InSpaceLow")]
    [InlineData("SrfLanded@Biomes", "SrfLanded")]
    [InlineData("BodyGlobal", "FlyingHigh")]
    [InlineData("Surface", "SrfSplashed@Biomes")]
    [InlineData("Flying", "FlyingLow")]
    public void OverlappingSituationsRejected(string a, string b) =>
        Invalid(Experiment("temp", e => e with { Situations = [a, b] }), "Experiment 'temp' lists overlapping situations");

    [Fact]
    public void DisjointMergedSituationsAllowed()
    {
        var content = new CampaignContent(Experiment("temp", e => e with { Situations = ["Surface", "Flying@Biomes", "Space"] }));
        Assert.Equal(3, content.Rules(content.Experiment("temp")).Count);
    }

    [Fact]
    public void BlankNodeIdOrTitleRejected()
    {
        Invalid(Node("comms", n => n with { Title = " " }), "A tech node has no id or title");
        Invalid(Node("either", n => n with { Id = "" }), "A tech node has no id or title");
    }

    [Fact]
    public void DuplicateNodeRejected()
    {
        var data = Data();
        Invalid(data with { TechNodes = [.. data.TechNodes, new TechNode("comms", "Again", 1, ["start"], [])] }, "Duplicate tech node 'comms'");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidNodeCostRejected(double cost) =>
        Invalid(Node("comms", n => n with { ScienceCost = cost }), "Tech node 'comms' has an invalid cost");

    [Fact]
    public void BlankPartInNodeRejected() =>
        Invalid(Node("comms", n => n with { Parts = ["dish", ""] }), "Tech node 'comms' lists a blank part");

    [Fact]
    public void PartInTwoNodesRejected() =>
        Invalid(Node("comms", n => n with { Parts = ["dish", "tank"] }), "Part 'tank' is unlocked by more than one tech node");

    [Fact]
    public void UnknownPrerequisiteRejected() =>
        Invalid(Node("advanced", n => n with { Prerequisites = ["ghost"] }), "Tech node 'advanced' requires unknown node 'ghost'");

    [Fact]
    public void MissingInitialNodeRejected() => Invalid(Data() with { InitialNodes = [] }, "No initial tech node");

    [Fact]
    public void UnknownInitialNodeRejected() => Invalid(Data() with { InitialNodes = ["start", "ghost"] }, "Initial node 'ghost' does not exist");

    [Fact]
    public void InitialNodeWithCostRejected() =>
        Invalid(Node("start", n => n with { ScienceCost = 1 }), "Initial node 'start' must be free and have no prerequisite");

    [Fact]
    public void InitialNodeWithPrerequisiteRejected() =>
        Invalid(Data() with { InitialNodes = ["start", "comms"] }, "Initial node 'comms' must be free");

    [Fact]
    public void CyclicNodesRejected()
    {
        var data = Data();
        Invalid(data with
        {
            TechNodes = [.. data.TechNodes, new TechNode("x", "X", 1, ["y"], []), new TechNode("y", "Y", 1, ["x"], [])]
        }, "can never be purchased");
    }

    [Fact]
    public void SelfRequiringNodeRejected()
    {
        var data = Data();
        Invalid(data with { TechNodes = [.. data.TechNodes, new TechNode("loop", "Loop", 1, ["loop"], [])] }, "can never be purchased");
    }

    [Fact]
    public void AnyPrerequisiteCycleWithReachableBranchIsReachable()
    {
        // "x" needs either "start" or "y", and "y" needs "x": both can be bought, start → x → y.
        var data = Data();
        var content = new CampaignContent(data with
        {
            TechNodes = [.. data.TechNodes, new TechNode("x", "X", 1, ["y", "start"], [], AnyPrerequisite: true),
                new TechNode("y", "Y", 1, ["x"], [])]
        });
        Assert.True(content.TryNode("y", out _));
    }

    [Fact]
    public void BlankSetupGroupIdRejected() => Invalid(Group(g => g with { Id = "" }), "A setup group has no id");

    [Fact]
    public void DuplicateSetupGroupRejected()
    {
        var data = Data();
        Invalid(data with { SetupGroups = [.. data.SetupGroups, new SetupGroup("probe", [new("rad", "start")])] }, "Duplicate setup group 'probe'");
    }

    [Fact]
    public void EmptySetupGroupRejected() => Invalid(Group(g => g with { Setups = [] }), "Setup group 'probe' is empty");

    [Fact]
    public void SetupGroupRepeatingAnExperimentRejected() =>
        Invalid(Group(g => g with { Setups = [.. g.Setups, new("rad", "science")] }), "Setup group 'probe' offers an experiment twice");

    [Fact]
    public void SetupWithUnknownExperimentRejected() =>
        Invalid(Group(g => g with { Setups = [.. g.Setups, new("ghost", "start")] }), "Setup group 'probe' references unknown experiment 'ghost'");

    [Fact]
    public void SetupOfferingSampleRejected() =>
        Invalid(Group(g => g with { Setups = [.. g.Setups, new("goo", "start")] }), "offers sample experiment 'goo'");

    [Fact]
    public void SetupWithUnknownNodeRejected() =>
        Invalid(Group(g => g with { Setups = [new("rad", "ghost")] }), "Setup 'rad' in group 'probe' requires unknown node 'ghost'");

    [Fact]
    public void BlankEquipmentPartIdRejected() =>
        Invalid(Data() with { Equipment = [.. Data().Equipment, new EquipmentDefinition(" ", ["temp"])] }, "An equipment entry has no part id");

    [Fact]
    public void DuplicateEquipmentRejected()
    {
        var data = Data();
        Invalid(data with { Equipment = [.. data.Equipment, new EquipmentDefinition("sensor", ["temp"])] }, "Duplicate equipment for part 'sensor'");
    }

    [Fact]
    public void EquipmentPartNotInAnyNodeRejected()
    {
        var data = Data();
        Invalid(data with { Equipment = [.. data.Equipment, new EquipmentDefinition("orphan", ["temp"])] },
            "Equipment part 'orphan' is not unlocked by any tech node");
    }

    [Fact]
    public void EquipmentWithNothingRejected() =>
        Invalid(AddEquipment(new EquipmentDefinition("tank2")), "Equipment 'tank2' has no experiment, slot, drive or transmitter");

    [Fact]
    public void EquipmentRepeatingAnExperimentRejected() =>
        Invalid(Equipment("magboom", q => q with { Experiments = ["mag", "mag"] }), "Equipment 'magboom' lists an experiment twice");

    [Fact]
    public void EquipmentWithUnknownExperimentRejected() =>
        Invalid(Equipment("sensor", q => q with { Experiments = ["nope"] }), "Equipment 'sensor' references unknown experiment 'nope'");

    [Fact]
    public void EquipmentWithUnknownSetupGroupRejected() =>
        Invalid(Equipment("probe", q => q with { Slots = q.Slots! with { Group = "ghost" } }), "Equipment 'probe' references unknown setup group 'ghost'");

    [Fact]
    public void BuiltInExperimentAlsoOfferedBySlotRejected() =>
        Invalid(Equipment("probe", q => q with { Experiments = ["rad"] }), "Equipment 'probe' has a built-in experiment that its slots also offer");

    [Fact]
    public void ZeroSlotsRejected() =>
        Invalid(Equipment("probe", q => q with { Slots = q.Slots! with { Count = 0 } }), "Equipment 'probe' needs at least one slot");

    [Theory]
    [InlineData("ghost", 2)]
    [InlineData("science", 1)]
    [InlineData("science", 0)]
    public void InvalidSlotUpgradeRejected(string node, int slots) =>
        Invalid(Equipment("probe", q => q with { Slots = q.Slots! with { Upgrades = [new SlotUpgrade(node, slots)] } }),
            "Equipment 'probe' has a slot upgrade with an unknown node or no extra slot");

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    [InlineData(5, -1)]
    [InlineData(double.NaN, 1)]
    public void DriveWithoutCapacityRejected(double mb, int slots) =>
        Invalid(Equipment("capsule", q => q with { Drive = new DriveDefinition(mb, slots) }), "Drive on 'capsule' needs a capacity");

    [Fact]
    public void PrivateDriveWithoutExperimentRejected() =>
        Invalid(AddEquipment(new EquipmentDefinition("vault", Drive: new DriveDefinition(10, 0, Private: true))),
            "Private drive on 'vault' has no experiment to serve");

    [Fact]
    public void PrivateDriveOnSlotPartAllowed()
    {
        var content = new CampaignContent(Equipment("probe", q => q with { Drive = q.Drive! with { Private = true } }));
        Assert.True(content.TryEquipment("probe", out var probe));
        Assert.True(probe.Drive!.Private);
    }

    [Theory]
    [InlineData(0, 2, 1e12)]
    [InlineData(1, double.NaN, 1e12)]
    [InlineData(-1, 2, 1e12)]
    [InlineData(1, 2, 0)]
    public void InvalidTransmitterRejected(double rate, double ec, double power) =>
        Invalid(Equipment("antenna", q => q with { Transmitter = new TransmitterDefinition(rate, ec, power) }),
            "Transmitter on 'antenna' needs positive finite rate, EC rate and antenna power");

    [Fact]
    public void AllErrorsAreReportedTogether()
    {
        var e = Assert.Throws<ContentException>(() => new CampaignContent(Data() with { HomeBody = "", JoulesPerEc = 0 }));
        Assert.Contains("No home body", e.Message);
        Assert.Contains("JoulesPerEc", e.Message);
    }

    // ---- Lookups -------------------------------------------------------------------------------------------

    [Fact]
    public void TryNodeForPartFindsOwningNode()
    {
        Assert.True(Content.TryNodeForPart("tank", out var start));
        Assert.Equal("start", start.Id);
        Assert.True(Content.TryNodeForPart("dish", out var comms));
        Assert.Equal("comms", comms.Id);
        Assert.False(Content.TryNodeForPart("mystery", out _));
    }

    [Fact]
    public void LookupsReportUnknownIds()
    {
        Assert.False(Content.TryEquipment("tank", out _));
        Assert.False(Content.TryExperiment("ghost", out _));
        Assert.False(Content.TryNode("ghost", out _));
        Assert.Throws<KeyNotFoundException>(() => Content.Experiment("ghost"));
        Assert.Throws<KeyNotFoundException>(() => Content.Group("ghost"));
    }

    [Fact]
    public void UnlistedBodyUsesDefaultEntry()
    {
        Assert.Equal("*", Content.Body(Duna).Id);
        Assert.Equal(Kerbin, Content.Body(Kerbin).Id);
        Assert.Equal("*", Content.Body("kerbin").Id);
    }

    [Fact]
    public void RulesAreParsedInListOrder()
    {
        Assert.Equal(
            [new SituationRule(ScienceSituation.SrfLanded, true), new SituationRule(ScienceSituation.FlyingLow, true),
             new SituationRule(ScienceSituation.InSpaceLow, false), new SituationRule(ScienceSituation.InSpaceHigh, false)],
            Content.Rules(Content.Experiment("temp")));
    }

    [Fact]
    public void JoulesScaleWithJoulesPerEc()
    {
        Assert.Equal(5, Content.Joules(5));
        var scaled = new CampaignContent(Data() with { JoulesPerEc = 1000 });
        Assert.Equal(5000, scaled.Joules(5));
    }

    [Fact]
    public void SlotCountFollowsResearchAndMode()
    {
        var slots = Definition("probe").Slots!;
        string[] none = [];
        Assert.Equal(1, CampaignContent.SlotCount(slots, new HashSet<string>(none), CampaignMode.Campaign));
        Assert.Equal(2, CampaignContent.SlotCount(slots, new HashSet<string> { "science" }, CampaignMode.Campaign));
        Assert.Equal(2, CampaignContent.SlotCount(slots, new HashSet<string>(none), CampaignMode.Sandbox));
        Assert.Equal(2, CampaignContent.MaxSlotCount(slots));
        Assert.Equal(3, CampaignContent.MaxSlotCount(new SlotDefinition("probe", 3)));
        Assert.Equal(4, CampaignContent.SlotCount(new SlotDefinition("probe", 1, [new("a", 4), new("b", 2)]),
            new HashSet<string> { "a", "b" }, CampaignMode.Campaign));
    }

    [Fact]
    public void ContentCopiesInputLists()
    {
        var experiments = new List<ExperimentDefinition>(Data().Experiments);
        var content = new CampaignContent(Data() with { Experiments = experiments });
        experiments.Clear();
        Assert.Equal(8, content.Experiments.Count);
    }
}
