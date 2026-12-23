using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core.Strategies;

public enum Currency { Funds, Science, Reputation }

/// <summary>
/// Why money, science or standing changes hands, under the names a strategy file uses.
/// Not every one has a rule here yet; a strategy that names one of those simply never meets it.
/// </summary>
[Flags]
public enum Reason
{
    None = 0,
    ContractAdvance = 1 << 0,
    ContractReward = 1 << 1,
    ContractPenalty = 1 << 2,
    VesselRollout = 1 << 3,
    VesselRecovery = 1 << 4,
    ScienceTransmission = 1 << 5,
    StructureRepair = 1 << 6,
    StructureConstruction = 1 << 7,
    RnDPartPurchase = 1 << 8,
    Progression = 1 << 9
}

/// <summary>
/// What a strategy's effect does, as KSP's four: Convert takes a share of what comes in and pays it in another
/// currency; Operate adds to, multiplies or sets what comes in; Exchange trades a share of what is held, once, and
/// the strategy is over; Value changes a named figure of the rules.
/// </summary>
public enum EffectKind { Convert, Operate, Exchange, Value }

public enum Operation { Add, Multiply, Set }

/// <summary>A figure that runs from its least to its most with the commitment (0 to 1) a strategy is taken at.</summary>
public readonly record struct Span(double Min, double Max)
{
    public double At(double factor) => Min + (Max - Min) * Math.Clamp(factor, 0, 1);
    [JsonIgnore] public bool IsNone => Min == 0 && Max == 0;
    [JsonIgnore] public bool IsValid => double.IsFinite(Min) && double.IsFinite(Max);
}

/// <summary>
/// One effect. Convert and Exchange: <c>Share</c> of <c>Input</c> becomes <c>Output</c> at <c>Rate</c>. Operate:
/// <c>Operation</c> with <c>Rate</c> on <c>Input</c>. Value: the figure <c>ValueId</c> times <c>Rate</c>.
/// <c>Reasons</c> says which transactions Convert and Operate act on; <c>Text</c> ends the line that describes it.
/// </summary>
public sealed record StrategyEffect(EffectKind Kind, Span Rate, Currency Input = Currency.Funds, Currency Output = Currency.Funds,
    Span Share = default, Reason Reasons = Reason.None, Operation Operation = Operation.Add, string ValueId = "", string Text = "");

/// <summary>
/// A strategy, as a STRATEGY of KSP's files. Two tags name its group; the reputation it asks and what it costs to
/// set up run with the commitment, as its effects do.
/// </summary>
public sealed record StrategyDefinition(string Id, string Title, string Description, string Department, IReadOnlyList<string> Tags,
    IReadOnlyList<StrategyEffect> Effects, Span RequiredReputation = default, Span Funds = default, Span Science = default,
    Span Reputation = default, string Icon = "")
{
    /// <summary>Over as soon as it is taken: all it does is trade once.</summary>
    [JsonIgnore] public bool Instant => Effects.Count > 0 && Effects.All(e => e.Kind == EffectKind.Exchange);
}

/// <summary>A department of the administration and who heads it. <c>Color</c> is rrggbb.</summary>
public sealed record Department(string Id, string Title, string Head, string Description, string Color = "ffffff");

/// <summary>The strategies in play (run-time data from its own file, not part of the content json). Empty: no strategies.</summary>
public sealed record StrategyCatalog(IReadOnlyList<Department> Departments, IReadOnlyList<StrategyDefinition> Strategies)
{
    public static readonly StrategyCatalog Empty = new([], []);

    /// <summary>The commitments a strategy can be taken at: twenty steps, as KSP's slider.</summary>
    public const double Step = 0.05;

    private FrozenDictionary<string, StrategyDefinition>? byId;
    [JsonIgnore] public bool Enabled => Strategies.Count > 0;

    public bool TryGet(string id, out StrategyDefinition strategy)
    {
        byId ??= Strategies.ToFrozenDictionary(s => s.Id, StringComparer.Ordinal);
        return byId.TryGetValue(id ?? "", out strategy!);
    }

    /// <summary>Reads and checks a strategy file. Throws <see cref="InvalidDataException"/> with every fault found.</summary>
    public static StrategyCatalog Load(string json)
    {
        StrategyCatalog catalog;
        try { catalog = JsonSerializer.Deserialize<StrategyCatalog>(json, CampaignContent.JsonOptions) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new InvalidDataException("Strategies cannot be read: " + e.Message); }
        var errors = catalog.Validate();
        return errors.Count == 0 ? catalog : throw new InvalidDataException("Invalid strategies:\n" + string.Join("\n", errors));
    }

    private List<string> Validate()
    {
        var errors = new List<string>();
        if (Departments is null || Strategies is null) { errors.Add("Departments and strategies are both needed."); return errors; }
        var departments = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in Departments)
            if (d is null || string.IsNullOrWhiteSpace(d.Id) || string.IsNullOrWhiteSpace(d.Title) || d.Head is null || d.Description is null
                || d.Color is not { Length: 6 } || !d.Color.All(Uri.IsHexDigit) || !departments.Add(d.Id))
                errors.Add($"Department '{d?.Id}' is incomplete or listed twice.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in Strategies)
        {
            if (s is null || string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Title) || s.Description is null || s.Icon is null
                || s.Tags is null || s.Effects is null)
            { errors.Add($"Strategy '{s?.Id}' is incomplete."); continue; }
            if (!ids.Add(s.Id)) errors.Add($"Duplicate strategy '{s.Id}'.");
            if (!departments.Contains(s.Department ?? "")) errors.Add($"Strategy '{s.Id}' belongs to unknown department '{s.Department}'.");
            if (s.Tags.Any(string.IsNullOrWhiteSpace)) errors.Add($"Strategy '{s.Id}' has an empty tag.");
            if (!s.RequiredReputation.IsValid || !Cost(s.Funds) || !Cost(s.Science) || !Cost(s.Reputation))
                errors.Add($"Strategy '{s.Id}' needs finite figures, and costs not below zero.");
            if (s.Effects.Count == 0) errors.Add($"Strategy '{s.Id}' does nothing.");
            foreach (var e in s.Effects)
            {
                if (e is null || !Enum.IsDefined(e.Kind) || !Enum.IsDefined(e.Input) || !Enum.IsDefined(e.Output) || !Enum.IsDefined(e.Operation)
                    || !e.Rate.IsValid || !e.Share.IsValid || e.ValueId is null || e.Text is null)
                { errors.Add($"Strategy '{s.Id}' has an effect that cannot be read."); continue; }
                bool trade = e.Kind is EffectKind.Convert or EffectKind.Exchange;
                if (trade && (e.Input == e.Output || e.Share.Min < 0 || e.Share.Max > 1 || e.Share.Min > e.Share.Max || e.Rate.Min < 0 || e.Rate.Max < 0))
                    errors.Add($"Strategy '{s.Id}' trades a currency for itself, or outside a share of 0 to 1.");
                if (e.Kind is EffectKind.Convert or EffectKind.Operate && e.Reasons == Reason.None)
                    errors.Add($"Strategy '{s.Id}' has an effect that acts on nothing.");
                if (e.Kind == EffectKind.Value && e.ValueId.Length == 0) errors.Add($"Strategy '{s.Id}' changes a figure it does not name.");
            }
            if (s.Effects.Any(e => e?.Kind == EffectKind.Exchange) && !s.Instant)
                errors.Add($"Strategy '{s.Id}' mixes a one-time exchange with lasting effects.");
        }
        return errors;

        static bool Cost(Span span) => span.IsValid && span.Min >= 0 && span.Max >= 0;
    }
}
