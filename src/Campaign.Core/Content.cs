using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core;

public enum CampaignMode { Campaign, Sandbox }

/// <summary>Which bodies an experiment works at.</summary>
public enum BodyFilter { Any, Atmospheric, NotStar }

/// <summary>
/// One experiment: megabytes of data, seconds for one full run,
/// electric charge (EC) per second while running. <c>Situations</c> uses the Kerbalism notation
/// (<c>"FlyingLow@Biomes"</c>). A sample experiment (<c>SampleRuns &gt; 0</c>) produces material that cannot be
/// transmitted and can only be run that many times per instrument; a <c>Gathered</c> one is a sample taken from the
/// place itself, so it never runs out. A <c>Crewed</c> one needs someone aboard; <c>Needs</c> a building's level.
/// </summary>
public sealed record ExperimentDefinition(string Id, string Title, double ScienceValue, double DataMb,
    double DurationSeconds, double EcPerSecond, IReadOnlyList<string> Situations, int SampleRuns = 0,
    BodyFilter Bodies = BodyFilter.Any, double? MinInclination = null, double? MaxInclination = null,
    bool Crewed = false, bool Gathered = false, FacilityNeed? Needs = null)
{
    [JsonIgnore] public double MbPerSecond => DataMb / DurationSeconds;
    [JsonIgnore] public bool IsSample => SampleRuns > 0 || Gathered;
}

/// <summary>A space center building and the level it must be at.</summary>
public sealed record FacilityNeed(string Facility, int Level);

/// <summary>
/// A laboratory: turns the vessel's samples into files antennas can send, <c>MbPerSecond</c> while someone with the
/// <c>Researcher</c> trait sits in its part (each of their levels adds <c>LevelBonus</c> of that, up to
/// <c>MostBonus</c> times it), drawing <c>EcPerSecond</c> while it works. The files go on its part's own drive.
/// Its researchers can also clean the vessel's used sample instruments for another run.
/// </summary>
public sealed record LabDefinition(double MbPerSecond, double EcPerSecond, string Researcher, double LevelBonus = 0.2, double MostBonus = 2)
{
    /// <summary>Megabytes a second with these researchers' levels at work.</summary>
    public double Rate(IEnumerable<int> levels) => MbPerSecond * Math.Clamp(1 + LevelBonus * levels.Sum(), 1, MostBonus);
}

/// <summary>
/// An antenna. Rate and cost apply while sending; <c>AntennaPower</c> sets its range against the home station.
/// A relay one also passes on what other vessels send (<see cref="RelayRules"/>).
/// </summary>
public sealed record TransmitterDefinition(double MbPerSecond, double EcPerSecond, double AntennaPower, bool Relay = false);

/// <summary>Research that enlarges a drive: once <c>Node</c> is researched it holds this much (0: unchanged).</summary>
public sealed record DriveUpgrade(string Node, double DataMb = 0, int SampleSlots = 0);

/// <summary>
/// Storage on a part: megabytes of files and whole sample slots (<see cref="DriveDefinition.MbPerSampleSlot"/> each),
/// more of either as <c>Upgrades</c> are researched (on every vessel, those already flying too).
/// A private drive only takes data from the instruments of its own part. An unlimited one (a crew member's pockets on
/// EVA) holds any amount of either.
/// </summary>
public sealed record DriveDefinition(double DataMb, int SampleSlots, bool Private = false, IReadOnlyList<DriveUpgrade>? Upgrades = null,
    bool Unlimited = false)
{
    public const double MbPerSampleSlot = 1024;

    /// <summary>What the drive holds with the given research; in a sandbox, or with no research given, its largest.</summary>
    public (double DataMb, double SampleMb) Capacity(IReadOnlySet<string>? unlockedNodes = null, CampaignMode mode = CampaignMode.Sandbox)
    {
        if (Unlimited) return (double.PositiveInfinity, double.PositiveInfinity);
        double data = DataMb;
        int slots = SampleSlots;
        foreach (var upgrade in Upgrades ?? [])
            if (mode == CampaignMode.Sandbox || unlockedNodes is null || unlockedNodes.Contains(upgrade.Node))
                (data, slots) = (Math.Max(data, upgrade.DataMb), Math.Max(slots, upgrade.SampleSlots));
        return (data, slots * MbPerSampleSlot);
    }
}

/// <summary>One choice for a configurable slot: an experiment, available once <c>Node</c> is researched.</summary>
public sealed record SetupDefinition(string ExperimentId, string Node);

/// <summary>The choices shared by every part that references the group.</summary>
public sealed record SetupGroup(string Id, IReadOnlyList<SetupDefinition> Setups);

public sealed record SlotUpgrade(string Node, int Slots);

/// <summary>Configurable slots on a part: how many, what they can hold, and research that adds more.</summary>
public sealed record SlotDefinition(string Group, int Count, IReadOnlyList<SlotUpgrade>? Upgrades = null);

/// <summary>What one part contributes: built-in experiments, configurable slots, a drive, an antenna, a laboratory.</summary>
public sealed record EquipmentDefinition(string PartId, IReadOnlyList<string>? Experiments = null,
    SlotDefinition? Slots = null, DriveDefinition? Drive = null, TransmitterDefinition? Transmitter = null,
    Observation.Telescope.TelescopeDefinition? Telescope = null, Observation.ScannerDefinition? Scanner = null,
    LabDefinition? Lab = null);

/// <summary>
/// Science multipliers of one body per situation, and optional altitude thresholds in metres. The entry with
/// id <c>*</c> applies to every body that has none of its own.
/// </summary>
public sealed record BodyDefinition(string Id, double Landed, double Splashed, double FlyingLow, double FlyingHigh,
    double SpaceLow, double SpaceHigh, double? FlyingHighAltitude = null, double? SpaceHighAltitude = null,
    bool Star = false);

/// <summary>
/// The link to the home station. Maximum range is <c>sqrt(vessel power × HomeAntennaPower) × RangeScale</c>;
/// data rate falls with signal strength raised to <c>SignalExponent</c>. Each of the rest is off when left out:
/// <c>HomeAntennaPowers</c> is the home power at each level of the tracking station (as in KSP) in place of
/// <c>HomeAntennaPower</c>; with <c>HomeStation</c> the home body receives at its space center only, not anywhere
/// on its surface.
/// </summary>
public sealed record LinkSettings(double HomeAntennaPower, double RangeScale, double SignalExponent,
    double ActiveEcFactor, double IdleEcFactor,
    IReadOnlyList<double>? HomeAntennaPowers = null, bool HomeStation = false);

public sealed record TechNode(string Id, string Title, double ScienceCost, IReadOnlyList<string> Prerequisites,
    IReadOnlyList<string> Parts, bool AnyPrerequisite = false);

/// <summary>What the level of a space center building limits.</summary>
public enum FacilityLimit { None, PartCount, LaunchMassTonnes, NodeScienceCost, ActiveContracts, ActiveCrew, PatchesAhead, ActiveStrategies }

/// <summary>
/// A building of the space center. It starts at level 1; <c>UpgradeCosts</c> are the funds each further level
/// costs. <c>Limits</c> is what <c>Limit</c> allows at each level from the first; a level the list does not reach
/// has no limit.
/// </summary>
public sealed record FacilityDefinition(string Id, string Title, IReadOnlyList<double> UpgradeCosts,
    FacilityLimit Limit = FacilityLimit.None, IReadOnlyList<double>? Limits = null)
{
    [JsonIgnore] public int Levels => UpgradeCosts.Count + 1;
    public double LimitAt(int level) =>
        Limits is { } limits && level <= limits.Count ? limits[Math.Max(level, 1) - 1] : double.PositiveInfinity;
    /// <summary>The first level that allows this much, or 0 when none does.</summary>
    public int LevelFor(double amount)
    {
        for (int level = 1; level <= Levels; level++) if (amount <= LimitAt(level)) return level;
        return 0;
    }
}

/// <summary>Starting treasury and the space center buildings.</summary>
public sealed record EconomySettings(double StartingFunds, IReadOnlyList<FacilityDefinition> Facilities, ReputationSettings? Reputation = null)
{
    /// <summary>Reputation after a gain or a loss, by the content's standing rules (the defaults when it gives none).</summary>
    public double Standing(double reputation, double change) => (Reputation ?? ReputationSettings.Default).Add(reputation, change);

    /// <summary>Content that says nothing of money: none of it, no building, nothing limited.</summary>
    public static readonly EconomySettings None = new(0, []);
}

/// <summary>
/// How reputation moves: it stays within ±<paramref name="Range"/>, and each point gained or lost counts for less or
/// more by where the reputation stands. The curves are Hermite keys [standing from -1 to 1, factor, tangent in, tangent out].
/// The defaults: a gain counts double at the bottom and for nothing at the top; a loss the other way round.
/// </summary>
public sealed record ReputationSettings(double Range, IReadOnlyList<double[]> Gain, IReadOnlyList<double[]> Loss)
{
    public static readonly ReputationSettings Default = new(1000, [[-1, 2, -1, -1], [1, 0, -1, -1]], [[-1, 0, 1, 1], [1, 2, 1, 1]]);

    /// <summary>
    /// The standing after a change, a point at a time, each weighed by where the standing is by then. What it is then
    /// short of the whole change, or past it, is weighed once more as a change of its own.
    /// </summary>
    public double Add(double reputation, double change)
    {
        if (!double.IsFinite(change)) change = 0;
        double standing = reputation;
        for (int points = (int)Math.Abs(change); points > 0; points--) standing = Moved(standing, Math.Sign(change));
        return Math.Clamp(Moved(standing, change - (standing - reputation)), -Range, Range);
    }

    private double Moved(double standing, double by) => standing + by * Physics.Hermite.Evaluate(by < 0 ? Loss : Gain, standing / Range);

    internal bool Valid => Range > 0 && double.IsFinite(Range) && Keys(Gain) && Keys(Loss);

    private static bool Keys(IReadOnlyList<double[]>? keys) => keys is { Count: > 0 }
        && keys.All(k => k is { Length: 4 } && k.All(double.IsFinite)) && keys.Zip(keys.Skip(1)).All(p => p.First[0] < p.Second[0]);
}

/// <summary>The serialized shape of <c>campaign.json</c>. Use <see cref="CampaignContent.Load"/> to obtain validated content.</summary>
public sealed record CampaignContentData(string HomeBody, double JoulesPerEc, LinkSettings Link,
    IReadOnlyList<BodyDefinition> Bodies, IReadOnlyList<ExperimentDefinition> Experiments,
    IReadOnlyList<SetupGroup> SetupGroups, IReadOnlyList<EquipmentDefinition> Equipment,
    IReadOnlyList<TechNode> TechNodes, IReadOnlyList<string> InitialNodes, EconomySettings? Economy = null,
    IReadOnlyList<HomeDefinition>? Homes = null, Milestones.MilestoneSettings? Milestones = null);

/// <summary>What changes with the home body of the star system in play: the scale of link ranges.</summary>
public sealed record HomeDefinition(string Body, double RangeScale);

public sealed class ContentException(string message) : Exception(message);

/// <summary>Validated, immutable campaign rules data with the lookups the rules need.</summary>
public sealed class CampaignContent
{
    public const string DefaultBodyId = "*";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    private readonly FrozenDictionary<string, ExperimentDefinition> experiments;
    private readonly FrozenDictionary<string, IReadOnlyList<SituationRule>> rules;
    private readonly FrozenDictionary<string, EquipmentDefinition> equipment;
    private readonly FrozenDictionary<string, SetupGroup> groups;
    private readonly FrozenDictionary<string, BodyDefinition> bodies;
    private readonly FrozenDictionary<string, TechNode> nodes;
    private readonly FrozenDictionary<string, TechNode> nodeByPart;
    private readonly FrozenSet<string> emptyNodes;
    private readonly FrozenDictionary<string, FacilityDefinition> facilities;
    private readonly BodyDefinition defaultBody;
    // The last set of nodes asked about and what it opens: the research screens ask every frame.
    private sealed record Reach(ImmutableSortedSet<string> Owned, FrozenSet<string> Open);
    private Reach? reach;

    public string HomeBody { get; }
    public double JoulesPerEc { get; }
    public LinkSettings Link { get; }
    private readonly LinkSettings[] linkLevels;
    private readonly string? trackingFacility;
    /// <summary>The building that is the tracking station (the one that limits how far orbits are followed), if any.</summary>
    public string? TrackingFacility => trackingFacility;
    /// <summary>The link with the home power of a tracking station at this level; the best there is beyond the last.</summary>
    public LinkSettings LinkAt(int level) => linkLevels[Math.Clamp(level, 1, linkLevels.Length) - 1];
    public IReadOnlyList<BodyDefinition> Bodies { get; }
    public IReadOnlyList<ExperimentDefinition> Experiments { get; }
    public IReadOnlyList<SetupGroup> SetupGroups { get; }
    public IReadOnlyList<EquipmentDefinition> Equipment { get; }
    /// <summary>Tech nodes in file order, which is also the display order.</summary>
    public IReadOnlyList<TechNode> TechNodes { get; }
    public IReadOnlyList<string> InitialNodes { get; }
    public EconomySettings Economy { get; }
    public Milestones.MilestoneSettings Milestones => data.Milestones ?? Core.Milestones.MilestoneSettings.Default;

    private readonly CampaignContentData data;
    private IReadOnlyDictionary<string, BiomeMap> biomeMaps = FrozenDictionary<string, BiomeMap>.Empty;

    /// <summary>These rules but for what is given.</summary>
    private CampaignContent But(CampaignContentData? data = null, IReadOnlyDictionary<string, BiomeMap>? maps = null, Contracts.ContractCatalog? contracts = null,
        Milestones.MilestoneCatalog? achievements = null, Crew.CrewSettings? crew = null, Strategies.StrategyCatalog? strategies = null, Colonies.ColonySettings? colonies = null) =>
        new(data ?? this.data)
        {
            biomeMaps = maps ?? biomeMaps, Contracts = contracts ?? Contracts, Achievements = achievements ?? Achievements,
            Crew = crew ?? Crew, Strategies = strategies ?? Strategies, Colonies = colonies ?? Colonies
        };

    /// <summary>
    /// These rules with another home body, in a world resized by <paramref name="world"/>: the link range scale the
    /// content gives for that home (else this one's) times the world's orbit scale, and every body's own space-high
    /// altitude times its radius scale. Sizes multiply, so take these rules as given, not already resized ones.
    /// </summary>
    public CampaignContent ForHome(string body, Physics.WorldScale? world = null)
    {
        world ??= Physics.WorldScale.Identity;
        if (body == HomeBody && world.IsIdentity) return this;
        double range = (data.Homes?.FirstOrDefault(h => h.Body == body)?.RangeScale ?? Link.RangeScale) * world.OrbitScale;
        var bodies = world.RadiusScale == 1 ? data.Bodies
            : data.Bodies.Select(b => b.SpaceHighAltitude is { } high ? b with { SpaceHighAltitude = high * world.RadiusScale } : b).ToList();
        return But(data with { HomeBody = body, Link = Link with { RangeScale = range }, Bodies = bodies });
    }

    /// <summary>
    /// These rules under the game's own signal rules, which the player sets: every range times
    /// <paramref name="rangeScale"/>, and the home station's reach times <paramref name="stationScale"/> more (its
    /// power by the square of it). Scales multiply, so take these rules as given, not already scaled ones.
    /// </summary>
    public CampaignContent WithSignalScales(double rangeScale, double stationScale)
    {
        if (rangeScale == 1 && stationScale == 1) return this;
        double power = stationScale * stationScale;
        var link = Link with
        {
            RangeScale = Link.RangeScale * rangeScale,
            HomeAntennaPower = Link.HomeAntennaPower * power,
            HomeAntennaPowers = Link.HomeAntennaPowers?.Select(p => p * power).ToList()
        };
        return But(data with { Link = link });
    }

    /// <summary>The contract packs in play (run-time data from their own files, not part of the content json). Empty: no contracts.</summary>
    public Contracts.ContractCatalog Contracts { get; private init; } = Core.Contracts.ContractCatalog.Empty;

    /// <summary>These rules with contract packs.</summary>
    public CampaignContent WithContracts(Contracts.ContractCatalog catalog) => But(contracts: catalog);

    public Milestones.MilestoneCatalog Achievements { get; private init; } = Core.Milestones.MilestoneCatalog.Default;

    public CampaignContent WithAchievements(Milestones.MilestoneCatalog catalog) => But(achievements: catalog);

    /// <summary>The crew rules' data (run-time data from its own file, not part of the content json). None: no crew system.</summary>
    public Crew.CrewSettings Crew { get; private init; } = Core.Crew.CrewSettings.None;

    /// <summary>These rules with crew settings.</summary>
    public CampaignContent WithCrew(Crew.CrewSettings settings) => But(crew: settings);

    /// <summary>The administration's strategies (run-time data from its own file, not part of the content json). Empty: no strategies.</summary>
    public Strategies.StrategyCatalog Strategies { get; private init; } = Core.Strategies.StrategyCatalog.Empty;

    /// <summary>These rules with strategies.</summary>
    public CampaignContent WithStrategies(Strategies.StrategyCatalog catalog) => But(strategies: catalog);

    /// <summary>The colony rules' data (run-time data from its own file, not part of the content json). None: no colonies.</summary>
    public Colonies.ColonySettings Colonies { get; private init; } = Core.Colonies.ColonySettings.None;

    /// <summary>These rules with colony settings.</summary>
    public CampaignContent WithColonies(Colonies.ColonySettings settings) => But(colonies: settings);

    /// <summary>
    /// These rules with the biome maps of the bodies that have them (run-time data from the game's files, not part of
    /// the content json). A body without a map keeps the latitude bands.
    /// </summary>
    public CampaignContent WithBiomeMaps(IReadOnlyDictionary<string, BiomeMap> maps) =>
        But(maps: maps.ToFrozenDictionary(StringComparer.Ordinal));

    /// <summary>The biomes experiments tell apart on a body: its map's, or the latitude bands.</summary>
    public IReadOnlyList<string> BiomesOf(string bodyId) =>
        biomeMaps.TryGetValue(bodyId, out var map) ? map.Names : Situations.Biomes;

    /// <summary>The biome at a place on a body: the map's answer, or the latitude band.</summary>
    public string BiomeAt(string bodyId, double latitudeDegrees, double longitudeDegrees) =>
        biomeMaps.TryGetValue(bodyId, out var map) ? map.At(latitudeDegrees, longitudeDegrees) : Situations.Biome(latitudeDegrees);

    public CampaignContent(CampaignContentData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        this.data = data;
        var errors = Validate(data);
        if (errors.Count > 0) throw new ContentException("Invalid campaign content: " + string.Join(" ", errors));
        HomeBody = data.HomeBody;
        JoulesPerEc = data.JoulesPerEc;
        Link = data.Link;
        linkLevels = data.Link.HomeAntennaPowers is { Count: > 0 } powers
            ? [.. powers.Select(power => data.Link with { HomeAntennaPower = power })] : [data.Link];
        trackingFacility = data.Economy?.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.PatchesAhead)?.Id;
        Bodies = [.. data.Bodies];
        Experiments = [.. data.Experiments];
        SetupGroups = [.. data.SetupGroups];
        Equipment = [.. data.Equipment];
        TechNodes = [.. data.TechNodes];
        InitialNodes = [.. data.InitialNodes];
        Economy = data.Economy ?? EconomySettings.None;
        facilities = Economy.Facilities.ToFrozenDictionary(f => f.Id, StringComparer.Ordinal);
        experiments = Experiments.ToFrozenDictionary(e => e.Id, StringComparer.Ordinal);
        rules = Experiments.ToFrozenDictionary<ExperimentDefinition, string, IReadOnlyList<SituationRule>>(
            e => e.Id, e => [.. e.Situations.Select(SituationRule.Parse)], StringComparer.Ordinal);
        equipment = Equipment.ToFrozenDictionary(e => e.PartId, StringComparer.Ordinal);
        groups = SetupGroups.ToFrozenDictionary(g => g.Id, StringComparer.Ordinal);
        bodies = Bodies.ToFrozenDictionary(b => b.Id, StringComparer.Ordinal);
        defaultBody = bodies[DefaultBodyId];
        nodes = TechNodes.ToFrozenDictionary(n => n.Id, StringComparer.Ordinal);
        nodeByPart = TechNodes.SelectMany(n => n.Parts.Select(p => (Part: p, Node: n)))
            .ToFrozenDictionary(x => x.Part, x => x.Node, StringComparer.Ordinal);
        var used = TechNodes.Where(n => n.Parts.Count > 0).Select(n => n.Id)
            .Concat(SetupGroups.SelectMany(g => g.Setups).Select(s => s.Node))
            .Concat(Equipment.SelectMany(e => e.Slots?.Upgrades ?? []).Select(u => u.Node))
            .Concat(Equipment.SelectMany(e => e.Drive?.Upgrades ?? []).Select(u => u.Node)).ToHashSet(StringComparer.Ordinal);
        emptyNodes = TechNodes.Where(n => !used.Contains(n.Id) && !InitialNodes.Contains(n.Id)).Select(n => n.Id).ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// A node of the tree that unlocks nothing in this campaign (no part, no slot setup, no slot or drive upgrade). It keeps its
    /// place and links, costs nothing and holds nothing back: it is open as soon as what it requires is.
    /// </summary>
    public bool IsEmpty(TechNode node) => emptyNodes.Contains(node.Id);

    /// <summary>Whether the researched tree offers a part matching the given predicate.</summary>
    public bool HasUnlockedPart(CampaignState state, Func<string, bool> predicate) =>
        TechNodes.Any(node => state.UnlockedNodes.Contains(node.Id) && node.Parts.Any(predicate));

    /// <summary>A node's prerequisites with each empty one replaced by its own, for a chart that leaves empty nodes out.</summary>
    public IReadOnlyList<string> Through(TechNode node)
    {
        var result = new List<string>();
        void Add(TechNode at, int depth)
        {
            foreach (string id in at.Prerequisites)
                if (!emptyNodes.Contains(id)) { if (!result.Contains(id)) result.Add(id); }
                else if (depth < 32 && nodes.TryGetValue(id, out var parent)) Add(parent, depth + 1);
        }
        Add(node, 0);
        return result;
    }

    /// <summary>The nodes these owned ones make researched: themselves, and every empty node whose prerequisites they meet.</summary>
    public IReadOnlySet<string> Researched(ImmutableSortedSet<string> owned)
    {
        if (reach is { } last && ReferenceEquals(last.Owned, owned)) return last.Open;
        var open = new HashSet<string>(owned, StringComparer.Ordinal);
        for (bool grew = emptyNodes.Count > 0; grew;)
        {
            grew = false;
            foreach (var node in TechNodes)
                if (emptyNodes.Contains(node.Id) && !open.Contains(node.Id) && CampaignRules.PrerequisitesMet(node, open)) grew |= open.Add(node.Id);
        }
        var result = open.ToFrozenSet(StringComparer.Ordinal);
        reach = new(owned, result);
        return result;
    }

    public static CampaignContent Load(string json)
    {
        CampaignContentData? data;
        try { data = JsonSerializer.Deserialize<CampaignContentData>(json, JsonOptions); }
        catch (JsonException e) { throw new ContentException("Campaign content is not valid JSON for this version: " + e.Message); }
        return new CampaignContent(data ?? throw new ContentException("Campaign content is empty."));
    }

    public ExperimentDefinition Experiment(string id) => experiments[id];
    public TechNode Node(string id) => nodes[id];
    public SetupGroup Group(string id) => groups[id];
    public bool TryNode(string id, out TechNode node) => nodes.TryGetValue(id, out node!);
    public bool TryExperiment(string id, out ExperimentDefinition experiment) => experiments.TryGetValue(id, out experiment!);
    public bool TryEquipment(string partId, out EquipmentDefinition definition) => equipment.TryGetValue(partId, out definition!);
    public bool TryFacility(string id, out FacilityDefinition facility) => facilities.TryGetValue(id, out facility!);

    /// <summary>The node that makes a part available, or false for a part the campaign does not know.</summary>
    public bool TryNodeForPart(string partId, out TechNode node) => nodeByPart.TryGetValue(partId, out node!);

    /// <summary>Multipliers and thresholds for a body; the default entry when the body has none of its own.</summary>
    public BodyDefinition Body(string bodyId) => bodies.GetValueOrDefault(bodyId, defaultBody);

    public IReadOnlyList<SituationRule> Rules(ExperimentDefinition experiment) => rules[experiment.Id];

    /// <summary>Energy an amount of electric charge represents in the game's own unit.</summary>
    public double Joules(double ec) => ec * JoulesPerEc;

    /// <summary>
    /// The subject an experiment would study under the given conditions. When it cannot run there,
    /// <paramref name="obstacle"/> says why.
    /// <paramref name="biome"/> names the biome instead of the one under the vessel: what it would be doing over there.
    /// </summary>
    public SubjectId? SubjectFor(ExperimentDefinition experiment, VesselConditions conditions, out CollectionStatus obstacle,
        string? biome = null)
    {
        obstacle = CollectionStatus.WrongSituation;
        var body = conditions.Body;
        if (experiment.Bodies == BodyFilter.Atmospheric && !body.HasAtmosphere) return null;
        if (experiment.Bodies == BodyFilter.NotStar && Body(body.Id).Star) return null;
        var situation = Situations.Classify(Body(body.Id), conditions);
        foreach (var rule in Rules(experiment))
        {
            if (!rule.Situation.Covers(situation)) continue;
            // Orbit requirements only make sense off the ground.
            if (conditions.Contact == Contact.None
                && (conditions.InclinationDegrees < (experiment.MinInclination ?? double.NegativeInfinity)
                    || conditions.InclinationDegrees > (experiment.MaxInclination ?? double.PositiveInfinity)))
            {
                obstacle = CollectionStatus.Requirement;
                return null;
            }
            return new SubjectId(experiment.Id, body.Id, rule.Situation,
                rule.ByBiome ? biome ?? BiomeAt(body.Id, conditions.LatitudeDegrees, conditions.LongitudeDegrees) : "");
        }
        return null;
    }

    /// <summary>True when the experiment has a rule that produces exactly this subject's situation and biome use.</summary>
    public bool IsValidSubject(SubjectId subject) =>
        experiments.TryGetValue(subject.ExperimentId, out var experiment)
        && !string.IsNullOrEmpty(subject.BodyId)
        && Rules(experiment).Any(r => r.Situation == subject.Situation
            && (r.ByBiome ? BiomesOf(subject.BodyId).Contains(subject.Biome) : subject.Biome.Length == 0));

    /// <summary>Science a fully delivered subject is worth: the experiment's value times the body's multiplier.</summary>
    public double SubjectValue(SubjectId subject) =>
        Experiment(subject.ExperimentId).ScienceValue * Multiplier(subject.BodyId, subject.Situation);

    /// <summary>A body's multiplier for a situation; merged situations take the column Kerbalism takes.</summary>
    public double Multiplier(string bodyId, ScienceSituation situation)
    {
        var body = Body(bodyId);
        return situation switch
        {
            ScienceSituation.SrfLanded or ScienceSituation.Surface => body.Landed,
            ScienceSituation.SrfSplashed => body.Splashed,
            ScienceSituation.FlyingLow => body.FlyingLow,
            ScienceSituation.FlyingHigh or ScienceSituation.Flying => body.FlyingHigh,
            ScienceSituation.InSpaceHigh => body.SpaceHigh,
            ScienceSituation.InSpaceLow => body.SpaceLow,
            _ => body.Star ? body.SpaceHigh : body.SpaceLow // Space, BodyGlobal
        };
    }

    /// <summary>Slots a part has with the given research.</summary>
    public static int SlotCount(SlotDefinition slots, IReadOnlySet<string> unlockedNodes, CampaignMode mode)
    {
        int count = slots.Count;
        foreach (var upgrade in slots.Upgrades ?? [])
            if (mode == CampaignMode.Sandbox || unlockedNodes.Contains(upgrade.Node)) count = Math.Max(count, upgrade.Slots);
        return count;
    }

    /// <summary>Largest slot count any research can give the part.</summary>
    public static int MaxSlotCount(SlotDefinition slots) =>
        Math.Max(slots.Count, (slots.Upgrades ?? []).Select(u => u.Slots).DefaultIfEmpty(0).Max());

    private static List<string> Validate(CampaignContentData data)
    {
        var errors = new List<string>();
        static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
        static bool Positive(double x) => double.IsFinite(x) && x > 0;
        static bool Amount(double x) => double.IsFinite(x) && x >= 0;

        // Shape first: every later check may then assume lists and their elements exist.
        if (data.Link is null || data.Bodies is null || data.Experiments is null || data.SetupGroups is null
            || data.Equipment is null || data.TechNodes is null || data.InitialNodes is null
            || data.Bodies.Any(b => b is null)
            || data.Experiments.Any(e => e is null || e.Situations is null || e.Situations.Any(s => s is null))
            || data.SetupGroups.Any(g => g is null || g.Setups is null || g.Setups.Any(s => s is null))
            || data.Equipment.Any(q => q is null || (q.Experiments?.Any(x => x is null) ?? false)
                || (q.Slots?.Upgrades?.Any(u => u is null) ?? false))
            || data.TechNodes.Any(n => n is null || n.Prerequisites is null || n.Parts is null)
            || data.InitialNodes.Any(id => id is null))
        {
            errors.Add("A list or list element is missing (null).");
            return errors;
        }

        if (Blank(data.HomeBody)) errors.Add("No home body.");
        if (data.Homes is { } homes && homes.Any(h => h is null || Blank(h.Body) || !Positive(h.RangeScale)))
            errors.Add("A home needs a body and a positive range scale.");
        if (!Positive(data.JoulesPerEc)) errors.Add("JoulesPerEc must be positive.");
        var link = data.Link;
        if (!Positive(link.HomeAntennaPower) || !Positive(link.RangeScale) || !Positive(link.SignalExponent)
            || !Positive(link.ActiveEcFactor) || !Amount(link.IdleEcFactor))
            errors.Add("Link settings need positive finite values.");
        if (link.HomeAntennaPowers?.All(Positive) == false)
            errors.Add("Link settings: home powers by level must be positive.");

        var bodyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in data.Bodies)
        {
            if (Blank(b.Id)) { errors.Add("A body has no id."); continue; }
            if (!bodyIds.Add(b.Id)) errors.Add($"Duplicate body '{b.Id}'.");
            if (!Positive(b.Landed) || !Positive(b.Splashed) || !Positive(b.FlyingLow) || !Positive(b.FlyingHigh)
                || !Positive(b.SpaceLow) || !Positive(b.SpaceHigh))
                errors.Add($"Body '{b.Id}' needs six positive multipliers.");
            if (b.FlyingHighAltitude is { } f && !Positive(f) || b.SpaceHighAltitude is { } s && !Positive(s))
                errors.Add($"Body '{b.Id}' has an invalid altitude threshold.");
        }
        if (!bodyIds.Contains(DefaultBodyId)) errors.Add($"No default body entry ('{DefaultBodyId}').");

        var experimentIds = new HashSet<string>(StringComparer.Ordinal);
        var samples = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in data.Experiments)
        {
            if (Blank(e.Id) || Blank(e.Title)) { errors.Add("An experiment has no id or title."); continue; }
            if (!experimentIds.Add(e.Id)) errors.Add($"Duplicate experiment '{e.Id}'.");
            if (!Positive(e.ScienceValue) || !Positive(e.DataMb) || !Positive(e.DurationSeconds) || !(e.EcPerSecond >= 0 && double.IsFinite(e.EcPerSecond)))
                errors.Add($"Experiment '{e.Id}' needs positive finite value, data and duration, and a finite EC rate of zero or more.");
            if (e.SampleRuns < 0) errors.Add($"Experiment '{e.Id}' has a negative sample count.");
            if (e.Gathered && e.SampleRuns > 0) errors.Add($"Experiment '{e.Id}' is gathered on the spot, so it has no sample count.");
            if (e.IsSample) samples.Add(e.Id);
            if (e.Needs is { } need && (Blank(need.Facility) || need.Level < 1
                || data.Economy?.Facilities?.Any(f => f?.Id == need.Facility && need.Level <= f.Levels) != true))
                errors.Add($"Experiment '{e.Id}' needs a level of a building the content does not have.");
            if (!Enum.IsDefined(e.Bodies)) errors.Add($"Experiment '{e.Id}' has an unknown body filter.");
            if (e.MinInclination is { } min && !double.IsFinite(min) || e.MaxInclination is { } max && !double.IsFinite(max)
                || e.MinInclination > e.MaxInclination)
                errors.Add($"Experiment '{e.Id}' has an invalid inclination range.");
            if (e.Situations.Count == 0) errors.Add($"Experiment '{e.Id}' has no situation.");
            var parsed = new List<SituationRule>();
            foreach (string text in e.Situations)
                if (SituationRule.TryParse(text, out var rule)) parsed.Add(rule);
                else errors.Add($"Experiment '{e.Id}' has an unreadable situation '{text}'.");
            // Two rules that could both claim a vessel would make the subject depend on list order.
            for (int i = 0; i < parsed.Count; i++)
                for (int k = i + 1; k < parsed.Count; k++)
                    if (parsed[i].Situation.Overlaps(parsed[k].Situation))
                        errors.Add($"Experiment '{e.Id}' lists overlapping situations '{parsed[i].Situation}' and '{parsed[k].Situation}'.");
        }

        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        var partOwners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in data.TechNodes)
        {
            if (Blank(n.Id) || Blank(n.Title)) { errors.Add("A tech node has no id or title."); continue; }
            if (!nodeIds.Add(n.Id)) errors.Add($"Duplicate tech node '{n.Id}'.");
            if (!Amount(n.ScienceCost)) errors.Add($"Tech node '{n.Id}' has an invalid cost.");
            foreach (string part in n.Parts)
                if (Blank(part)) errors.Add($"Tech node '{n.Id}' lists a blank part.");
                else if (!partOwners.Add(part)) errors.Add($"Part '{part}' is unlocked by more than one tech node.");
        }
        foreach (var n in data.TechNodes)
            foreach (string p in n.Prerequisites)
                if (!nodeIds.Contains(p)) errors.Add($"Tech node '{n.Id}' requires unknown node '{p}'.");
        if (data.InitialNodes.Count == 0) errors.Add("No initial tech node.");
        foreach (string id in data.InitialNodes)
        {
            var node = data.TechNodes.FirstOrDefault(n => n.Id == id);
            if (node is null) errors.Add($"Initial node '{id}' does not exist.");
            else if (node.ScienceCost != 0 || node.Prerequisites.Count != 0) errors.Add($"Initial node '{id}' must be free and have no prerequisite.");
        }
        if (errors.Count == 0 && !AllReachable(data)) errors.Add("A tech node can never be purchased (prerequisite cycle or unreachable node).");

        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in data.SetupGroups)
        {
            if (Blank(g.Id)) { errors.Add("A setup group has no id."); continue; }
            if (!groupIds.Add(g.Id)) errors.Add($"Duplicate setup group '{g.Id}'.");
            if (g.Setups.Count == 0) errors.Add($"Setup group '{g.Id}' is empty.");
            if (g.Setups.Select(s => s.ExperimentId).Distinct(StringComparer.Ordinal).Count() != g.Setups.Count)
                errors.Add($"Setup group '{g.Id}' offers an experiment twice.");
            foreach (var s in g.Setups)
            {
                if (!experimentIds.Contains(s.ExperimentId ?? "")) errors.Add($"Setup group '{g.Id}' references unknown experiment '{s.ExperimentId}'.");
                // A slot can be emptied and refilled, which would refill a sample for free.
                else if (samples.Contains(s.ExperimentId!)) errors.Add($"Setup group '{g.Id}' offers sample experiment '{s.ExperimentId}'; samples need a dedicated part.");
                if (!nodeIds.Contains(s.Node ?? "")) errors.Add($"Setup '{s.ExperimentId}' in group '{g.Id}' requires unknown node '{s.Node}'.");
            }
        }

        var equipmentParts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in data.Equipment)
        {
            if (Blank(q.PartId)) { errors.Add("An equipment entry has no part id."); continue; }
            if (!equipmentParts.Add(q.PartId)) errors.Add($"Duplicate equipment for part '{q.PartId}'.");
            if (!partOwners.Contains(q.PartId)) errors.Add($"Equipment part '{q.PartId}' is not unlocked by any tech node.");
            var own = q.Experiments ?? [];
            if (q.Scanner?.Problem(experimentIds) is { } scanProblem) errors.Add($"Scanner on '{q.PartId}' {scanProblem}.");
            if (q.Lab is { } lab && (!Positive(lab.MbPerSecond) || !Amount(lab.EcPerSecond) || Blank(lab.Researcher) || !Amount(lab.LevelBonus)
                || !(lab.MostBonus >= 1 && double.IsFinite(lab.MostBonus)) || q.Drive is not { Private: false } labDrive || !(labDrive.Unlimited || labDrive.DataMb > 0)))
                errors.Add($"Laboratory on '{q.PartId}' needs a positive rate, a researcher, a bonus of 1 or more and a shared drive for its files.");
            if (own.Count == 0 && q.Slots is null && q.Drive is null && q.Transmitter is null && q.Scanner is null && q.Telescope is null)
                errors.Add($"Equipment '{q.PartId}' has no experiment, slot, drive or transmitter.");
            if (own.Distinct(StringComparer.Ordinal).Count() != own.Count) errors.Add($"Equipment '{q.PartId}' lists an experiment twice.");
            foreach (string id in own)
                if (!experimentIds.Contains(id)) errors.Add($"Equipment '{q.PartId}' references unknown experiment '{id}'.");
            if (q.Slots is { } slots)
            {
                var group = data.SetupGroups.FirstOrDefault(g => g.Id == slots.Group);
                if (group is null) errors.Add($"Equipment '{q.PartId}' references unknown setup group '{slots.Group}'.");
                else if (group.Setups.Any(s => own.Contains(s.ExperimentId))) errors.Add($"Equipment '{q.PartId}' has a built-in experiment that its slots also offer.");
                if (slots.Count < 1) errors.Add($"Equipment '{q.PartId}' needs at least one slot.");
                foreach (var u in slots.Upgrades ?? [])
                    if (!nodeIds.Contains(u.Node ?? "") || u.Slots <= slots.Count)
                        errors.Add($"Equipment '{q.PartId}' has a slot upgrade with an unknown node or no extra slot.");
            }
            if (q.Drive is { } drive)
            {
                if (!Amount(drive.DataMb) || drive.SampleSlots < 0 || (drive.DataMb == 0 && drive.SampleSlots == 0 && !drive.Unlimited))
                    errors.Add($"Drive on '{q.PartId}' needs a capacity.");
                if (drive.Private && own.Count == 0 && q.Slots is null) errors.Add($"Private drive on '{q.PartId}' has no experiment to serve.");
                foreach (var u in drive.Upgrades ?? [])
                    if (u is null || !nodeIds.Contains(u.Node ?? "") || !Amount(u.DataMb) || u.SampleSlots < 0 || u.DataMb <= drive.DataMb && u.SampleSlots <= drive.SampleSlots)
                        errors.Add($"Drive on '{q.PartId}' has an upgrade with an unknown node or nothing more to hold.");
            }
            if (q.Transmitter is { } t && (!Positive(t.MbPerSecond) || !Positive(t.EcPerSecond) || !Positive(t.AntennaPower)))
                errors.Add($"Transmitter on '{q.PartId}' needs positive finite rate, EC rate and antenna power.");
        }
        if (data.Economy is { } economy)
        {
            if (!Amount(economy.StartingFunds)) errors.Add("Economy settings need finite starting funds, not below zero.");
            if (economy.Reputation is { Valid: false }) errors.Add("Reputation needs a range above zero and curves of [standing, factor, tangent in, tangent out] keys in rising order.");
            var facilityIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in economy.Facilities ?? [])
            {
                if (f is null || Blank(f.Id) || Blank(f.Title) || f.UpgradeCosts is null) { errors.Add("A facility has no id, title or upgrade costs."); continue; }
                if (!facilityIds.Add(f.Id)) errors.Add($"Duplicate facility '{f.Id}'.");
                if (f.UpgradeCosts.Any(c => !Positive(c))) errors.Add($"Facility '{f.Id}' has an upgrade without a price.");
                if (!Enum.IsDefined(f.Limit) || (f.Limit == FacilityLimit.None) != (f.Limits is null))
                    errors.Add($"Facility '{f.Id}' needs both what it limits and the limits, or neither.");
                else if (f.Limits is { } limits && (limits.Count > f.Levels || limits.Any(l => !Positive(l) && !(l == 0 && f.Limit == FacilityLimit.PatchesAhead))
                    || limits.Zip(limits.Skip(1)).Any(pair => pair.Second < pair.First)))
                    errors.Add($"Facility '{f.Id}' needs positive limits that never shrink, one per level at most.");
            }
            if (economy.Facilities is null) errors.Add("Economy without a facility list.");
            else if (economy.Facilities.Count(f => f?.Limit == FacilityLimit.NodeScienceCost) > 1) errors.Add("More than one facility limits research.");
        }
        if (data.Milestones is { } milestones &&
            (!Amount(milestones.FundsBase) || !Amount(milestones.ScienceBase) || !Amount(milestones.ReputationBase)
             || milestones.PassiveRatio is not (>= 0 and <= 1) || milestones.BodyRatio is not (>= 0 and <= 1)
             || !Positive(milestones.OutlierMultiplier) || milestones.RecordSplit < 1
             || !Positive(milestones.FallbackMaxAltitudeMeters) || !Positive(milestones.MaxSpeedMetersPerSecond)
             || !Positive(milestones.MaxDistanceMeters) || !Positive(milestones.MaxDepthMeters)))
            errors.Add("Milestone settings contain an invalid payout or record scale.");
        return errors;
    }

    private static bool AllReachable(CampaignContentData data)
    {
        var owned = new HashSet<string>(data.InitialNodes, StringComparer.Ordinal);
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var n in data.TechNodes)
                if (!owned.Contains(n.Id) && CampaignRules.PrerequisitesMet(n, owned)) grew |= owned.Add(n.Id);
        }
        return owned.Count == data.TechNodes.Count;
    }
}
