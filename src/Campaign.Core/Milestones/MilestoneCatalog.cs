using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Campaign.Core.Contracts;

namespace Campaign.Core.Milestones;

public enum MilestoneScope { Global, PerBody }

[Flags]
public enum MilestoneCapabilities { None = 0, Surface = 1, Ocean = 2, Atmosphere = 4, NonStar = 8 }

public sealed record MilestoneDefinition(string Id, MilestoneKind Event, string Title,
    string? ShortTitle = null, string? Headline = null, string? HomeHeadline = null,
    string? HeadlineKey = null, string? HomeHeadlineKey = null, string? Objective = null,
    MilestoneScope Scope = MilestoneScope.PerBody, string? Body = null, MilestoneCapabilities Requires = MilestoneCapabilities.None,
    bool? Crewed = null, double? HomeScore = null, double? OtherScore = null, bool Outlier = false, bool AtmosphericOutlier = false,
    Payout? PassiveReward = null, Payout? ContractBase = null, IReadOnlyList<double>? Thresholds = null,
    bool Intro = false, IReadOnlyList<ExplorationRule>? Exploration = null, string? ToastTitle = null)
{
    public const string AwayToken = "@away";

    [JsonIgnore] public bool IsGlobal => Scope == MilestoneScope.Global;
    [JsonIgnore] public bool IsRecord => Event.IsRecord();
    [JsonIgnore] public bool ImpliesCrewed => Crewed == true || Event.ImpliesCrewed();

    public bool IsApplicable(WorldBody body, string homeBody)
    {
        bool matches = Body switch
        {
            null => true,
            Scene.HomeToken => body.Id == homeBody,
            AwayToken => body.Id != homeBody,
            _ => body.Id == Body
        };
        return matches && (!Requires.HasFlag(MilestoneCapabilities.Surface) || body.HasSurface)
            && (!Requires.HasFlag(MilestoneCapabilities.Ocean) || body.HasOcean)
            && (!Requires.HasFlag(MilestoneCapabilities.Atmosphere) || body.AtmosphereHeightMeters > 0)
            && (!Requires.HasFlag(MilestoneCapabilities.NonStar) || !body.Star);
    }

    internal bool Accepts(WorldBody body, string homeBody, bool? crewed) =>
        (Crewed is null || Crewed == crewed) && IsApplicable(body, homeBody);

    public string Describe(string body) => (Objective ?? Title).Replace("{body}", body, StringComparison.Ordinal);

    internal IEnumerable<string> Problems()
    {
        const MilestoneCapabilities capabilities = MilestoneCapabilities.Surface | MilestoneCapabilities.Ocean
            | MilestoneCapabilities.Atmosphere | MilestoneCapabilities.NonStar;
        if (!MilestoneCatalog.ValidId(Id)) yield return "invalid ID";
        if (!Enum.IsDefined(Event) || !Enum.IsDefined(Scope)) yield return "unknown event or scope";
        if (string.IsNullOrWhiteSpace(Title)) yield return "missing title";
        if (Body is not null && (string.IsNullOrWhiteSpace(Body)
            || Body.StartsWith('@') && Body is not (Scene.HomeToken or AwayToken))) yield return "invalid body selector";
        if ((Requires & ~capabilities) != 0) yield return "unknown body capabilities";
        if (HomeScore is { } home && !Amount(home) || OtherScore is { } other && !Amount(other)) yield return "invalid reward scores";
        if (PassiveReward is { IsValid: false } || ContractBase is { IsValid: false }) yield return "invalid payout";
        if (Thresholds is { } tiers && (!IsRecord || tiers.Count == 0 || tiers.Any(t => !Amount(t) || t == 0)
            || tiers.Zip(tiers.Skip(1)).Any(pair => pair.First >= pair.Second)))
            yield return "record thresholds must be positive and increasing";
        if (Intro && IsRecord) yield return "intro definitions must be one-shot achievements";
        foreach (var route in Exploration ?? [])
        {
            if (route is null)
            {
                yield return "missing exploration rule";
                continue;
            }
            foreach (string problem in route.Problems()) yield return problem;
            if (IsRecord != (route.RecordTier > 0) || Thresholds is { } known && route.RecordTier > known.Count)
                yield return "invalid exploration record tier";
        }
    }

    private static bool Amount(double value) => double.IsFinite(value) && value >= 0;
}

/// <summary>Achievement definitions shared by progression, contracts and their displays.</summary>
public sealed class MilestoneCatalog
{
    private static readonly Lazy<MilestoneCatalog> Bundled = new(() =>
    {
        using var stream = typeof(MilestoneCatalog).Assembly.GetManifestResourceStream("Campaign.Core.Milestones.Default.json")
            ?? throw new InvalidOperationException("The bundled milestone definitions are missing.");
        using var reader = new StreamReader(stream);
        return Load(reader.ReadToEnd());
    });

    public static MilestoneCatalog Default => Bundled.Value;

    private sealed record CatalogDto(MilestoneDefinition[] Definitions, Dictionary<string, double>? Destinations = null);
    private sealed record PackDto(MilestoneDefinition[]? Add = null, MilestoneDefinition[]? Replace = null,
        string[]? Remove = null, Dictionary<string, double?>? Destinations = null);

    private readonly FrozenDictionary<string, MilestoneDefinition> byId;
    private readonly FrozenDictionary<MilestoneKind, ImmutableArray<MilestoneDefinition>> byEvent;
    private readonly ImmutableSortedDictionary<string, double> weights;

    public ImmutableArray<MilestoneDefinition> Definitions { get; }

    private MilestoneCatalog(IEnumerable<MilestoneDefinition> definitions, ImmutableSortedDictionary<string, double> weights)
    {
        Definitions = [.. definitions];
        this.weights = weights;
        byId = Definitions.ToFrozenDictionary(d => d.Id, StringComparer.Ordinal);
        byEvent = Definitions.GroupBy(d => d.Event).ToFrozenDictionary(g => g.Key, g => g.ToImmutableArray());
    }

    public bool TryGet(string id, out MilestoneDefinition definition) => byId.TryGetValue(id, out definition!);
    public ImmutableArray<MilestoneDefinition> ForEvent(MilestoneKind kind) =>
        byEvent.TryGetValue(kind, out var matches) ? matches : [];
    public double? Weight(string body) => weights.TryGetValue(body, out double weight) ? weight : null;

    /// <summary>A supplied file replaces the baseline. Pack layers apply in ordinal filename order.</summary>
    public static MilestoneCatalog Load(string? catalogJson = null, IEnumerable<(string Name, string Json)>? packs = null)
    {
        MilestoneCatalog catalog;
        if (catalogJson is not null)
        {
            const string name = "milestones.json";
            var data = Read<CatalogDto>(name, catalogJson);
            if (data.Definitions is null) throw Invalid(name, "definitions are missing");
            var definitions = ReadDefinitions(name, data.Definitions).ToArray();
            if (definitions.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() != definitions.Length)
                throw Invalid(name, "a definition ID is listed twice");
            catalog = new(definitions, MergeWeights(name, ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal),
                data.Destinations?.Select(pair => KeyValuePair.Create<string, double?>(pair.Key, pair.Value))));
        }
        else catalog = Default;
        foreach (var (name, json) in (packs ?? []).OrderBy(p => p.Name, StringComparer.Ordinal))
            catalog = catalog.WithPack(name, json);
        return catalog;
    }

    /// <summary>Add requires a fresh ID. Replace and Remove require IDs already present before this layer.</summary>
    public MilestoneCatalog WithPack(string name, string json)
    {
        var pack = Read<PackDto>(name, json);
        var additions = ReadDefinitions(name, pack.Add ?? []).ToArray();
        var replacements = ReadDefinitions(name, pack.Replace ?? []).ToArray();
        var removals = pack.Remove ?? [];
        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in additions.Select(d => d.Id).Concat(replacements.Select(d => d.Id)).Concat(removals))
        {
            if (!ValidId(id)) throw Invalid(name, "invalid target ID");
            if (!touched.Add(id)) throw Invalid(name, $"'{id}' has more than one operation");
        }
        foreach (var addition in additions)
            if (byId.ContainsKey(addition.Id)) throw Invalid(name, $"cannot add existing ID '{addition.Id}'");
        foreach (string id in replacements.Select(d => d.Id).Concat(removals))
            if (!byId.ContainsKey(id)) throw Invalid(name, $"unknown target ID '{id}'");
        var replace = replacements.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var remove = removals.ToHashSet(StringComparer.Ordinal);
        var definitions = Definitions.Where(d => !remove.Contains(d.Id)).Select(d => replace.GetValueOrDefault(d.Id, d)).Concat(additions);
        return new(definitions, MergeWeights(name, weights, pack.Destinations));
    }

    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 128 } && char.IsAsciiLetter(id[0])
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static T Read<T>(string name, string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, CampaignContent.JsonOptions) ?? throw new JsonException("empty file"); }
        catch (JsonException e) { throw Invalid(name, e.Message); }
    }

    private static IEnumerable<MilestoneDefinition> ReadDefinitions(string name, IEnumerable<MilestoneDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            if (definition is null) throw Invalid(name, "an entry is missing");
            string[] problems = [.. definition.Problems()];
            if (problems.Length > 0) throw Invalid(name, $"definition '{definition.Id}' has {string.Join(", ", problems)}");
            yield return definition with
            {
                Thresholds = definition.Thresholds is { } thresholds ? thresholds.ToImmutableArray() : null,
                Exploration = definition.Exploration is { } exploration ? [.. exploration.Select(route => route with
                {
                    Complements = route.Complements is { } complements ? complements.ToImmutableArray() : null
                })] : null
            };
        }
    }

    private static ImmutableSortedDictionary<string, double> MergeWeights(string name, ImmutableSortedDictionary<string, double> before,
        IEnumerable<KeyValuePair<string, double?>>? changes)
    {
        var weights = before.ToBuilder();
        foreach (var (body, value) in changes ?? [])
        {
            if (string.IsNullOrWhiteSpace(body) || body.StartsWith('@') || value is { } weight && (!double.IsFinite(weight) || weight <= 0))
                throw Invalid(name, $"invalid reward weight for '{body}'");
            if (value is { } replacement) weights[body] = replacement;
            else weights.Remove(body);
        }
        return weights.ToImmutable();
    }

    private static ContentException Invalid(string name, string problem) => new($"Milestone file '{name}' is invalid: {problem}.");
}
