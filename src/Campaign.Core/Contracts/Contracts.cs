using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core.Contracts;

public enum Prestige { Trivial, Significant, Exceptional }

/// <summary>Funds, science and reputation, given or taken together.</summary>
public sealed record Payout(double Funds = 0, double Science = 0, double Reputation = 0)
{
    public static readonly Payout None = new();
    [JsonIgnore] public bool IsNone => Funds == 0 && Science == 0 && Reputation == 0;
    [JsonIgnore] public bool IsValid => double.IsFinite(Funds) && Funds >= 0 && double.IsFinite(Science) && Science >= 0
        && double.IsFinite(Reputation) && Reputation >= 0;
    public static Payout operator +(Payout a, Payout b) => new(a.Funds + b.Funds, a.Science + b.Science, a.Reputation + b.Reputation);
}

/// <summary>
/// A contract: what is asked (<see cref="Goal"/>), when it is on offer (<see cref="Requirements"/>, all of them),
/// and what it pays. <c>Advance</c> is paid on taking it, <c>Reward</c> on completing it, <c>Failure</c> is taken on
/// giving it up or running out of time (<c>DeadlineSeconds</c> after taking it; 0: no deadline).
/// <c>MaxCompletions</c> 0: as often as it comes up. <c>AutoAccept</c>: taken as soon as it is on offer, and not
/// counted against how many contracts Mission Control can run.
/// <para>
/// <c>Target</c>: the contract is about a vessel already flying, picked when it is taken (and on offer only while one
/// fits); objectives and texts name it "@target" and "{target}". <c>Sites</c>: places it sends to, fixed when it is
/// taken. The contract taken holds both fixed (<see cref="ContractBinding"/>), the vessel in <c>TargetVessel</c>.
/// </para>
/// </summary>
public sealed record ContractDefinition(string Id, string Title, Objective Goal, string Synopsis = "", string Agent = "",
    Prestige Prestige = Prestige.Trivial, string? Body = null, Payout? Advance = null, Payout? Reward = null, Payout? Failure = null,
    double DeadlineSeconds = 0, IReadOnlyList<Requirement>? Requirements = null, int MaxCompletions = 1, bool AutoAccept = false,
    bool Cancellable = true, string Pack = "", VesselQuery? Target = null, IReadOnlyList<SiteDefinition>? Sites = null,
    string? TargetVessel = null, bool Declinable = true)
{
    public const string TargetToken = "@target", TargetName = "{target}";

    /// <summary>Everything it can pay: the advance, the reward, and every objective's own.</summary>
    [JsonIgnore] public Payout Worth => Objectives.Walk(Goal).Aggregate((Advance ?? Payout.None) + (Reward ?? Payout.None), (sum, o) => sum + (o.Reward ?? Payout.None));
    /// <summary>The bodies it names anywhere; "@home" among them stands for the home body.</summary>
    public IEnumerable<string> Bodies() => Goal.Bodies().Concat(Body is null ? [] : [Body]).Distinct(StringComparer.Ordinal);

    internal bool Supported(CampaignContent content) => Objectives.Walk(Goal).OfType<Milestone>().All(m => m.Supported(content));

    public IEnumerable<string> Problems()
    {
        if (string.IsNullOrWhiteSpace(Id)) yield return "A contract has no id.";
        if (string.IsNullOrWhiteSpace(Title)) yield return $"Contract '{Id}' has no title.";
        if (Goal is null) { yield return $"Contract '{Id}' asks for nothing."; yield break; }
        if (!Enum.IsDefined(Prestige) || MaxCompletions < 0 || !double.IsFinite(DeadlineSeconds) || DeadlineSeconds < 0)
            yield return $"Contract '{Id}' has a prestige, completion count or deadline out of range.";
        if (new[] { Advance, Reward, Failure }.Concat(Objectives.Walk(Goal).Select(o => o.Reward)).Any(p => p is { IsValid: false }))
            yield return $"Contract '{Id}' pays an amount that is negative or not a number.";
        foreach (string problem in Goal.Problems().Concat((Requirements ?? []).SelectMany(r => r is null ? ["A requirement is missing."] : r.Problems()))
                     .Concat(Target?.Problems() ?? []).Concat((Sites ?? []).SelectMany((s, i) => s is null ? ["A site is missing."] : s.Problems(i))))
            yield return $"Contract '{Id}': {problem}";
    }
}

/// <summary>
/// One file of contracts, which can be added or taken away whole: contracts written out, and generators that
/// make up new ones as the career goes. <c>Offers</c>, where a pack gives it, says how generated contracts come up.
/// <c>Destinations</c> is how much a generated contract's pay and time grow with the body it sends to (KSP's
/// recovery value of each body); a body no pack lists counts as its science multiplier in high space.
/// </summary>
public sealed record ContractPack(string Pack, string Title = "", IReadOnlyList<ContractDefinition>? Contracts = null,
    IReadOnlyList<ContractGenerator>? Generators = null, OfferPolicy? Offers = null,
    IReadOnlyDictionary<string, double>? Destinations = null);

/// <summary>
/// How generated contracts come up: at most <c>Most</c> on offer at once, a new draw every <c>EverySeconds</c>,
/// each offer standing for <c>StandsSeconds</c>. Harder contracts come up from the reputations given.
/// </summary>
public sealed record OfferPolicy(int Most = 6, double EverySeconds = 21600, double StandsSeconds = 21600 * 7,
    double SignificantReputation = 30, double ExceptionalReputation = 150)
{
    public static readonly OfferPolicy Default = new();
    [JsonIgnore] public bool IsValid => Most >= 0 && double.IsFinite(EverySeconds) && EverySeconds > 0 && double.IsFinite(StandsSeconds) && StandsSeconds > 0
        && double.IsFinite(SignificantReputation) && double.IsFinite(ExceptionalReputation);
}

/// <summary>A body of the star system in play, as generators need it. Lengths in metres, times in seconds.</summary>
public sealed record WorldBody(string Id, string? Parent, double RadiusMeters, double AtmosphereHeightMeters, bool HasSurface,
    double SphereOfInfluenceMeters, double RotationSeconds, double GravitationalParameter, bool Star = false, bool Minor = false,
    bool HasOcean = false);

/// <summary>Every contract pack in play, checked, with the lookups the rules need. Empty: no contracts at all.</summary>
public sealed class ContractCatalog
{
    public static readonly ContractCatalog Empty = new([], []);

    private readonly FrozenDictionary<string, ContractDefinition> byId;
    private readonly FrozenDictionary<string, WorldBody> bodies;
    private readonly FrozenDictionary<string, double> weights;

    /// <summary>Written-out contracts in pack and file order, which is also the display order.</summary>
    public IReadOnlyList<ContractDefinition> Contracts { get; }
    public IReadOnlyList<ContractGenerator> Generators { get; }
    public OfferPolicy Offers { get; }
    public IReadOnlyList<ContractPack> Packs { get; }
    /// <summary>The star system in play; empty until <see cref="For"/> gives it.</summary>
    public IReadOnlyList<WorldBody> World { get; }

    public ContractCatalog(IEnumerable<ContractPack> packs, IEnumerable<WorldBody> world)
    {
        Packs = [.. packs];
        World = [.. world];
        var errors = new List<string>();
        foreach (var pack in Packs)
        {
            if (string.IsNullOrWhiteSpace(pack.Pack)) errors.Add("A contract pack has no name.");
            if (pack.Offers is { IsValid: false }) errors.Add($"Pack '{pack.Pack}' has an offer policy out of range.");
            if (pack.Destinations?.Values.Any(w => !double.IsFinite(w) || w <= 0) == true) errors.Add($"Pack '{pack.Pack}' has a destination weight that is not above zero.");
            errors.AddRange((pack.Contracts ?? []).SelectMany(c => c is null ? [$"Pack '{pack.Pack}' has an empty contract."] : c.Problems()));
            errors.AddRange((pack.Generators ?? []).SelectMany(g => g is null ? [$"Pack '{pack.Pack}' has an empty generator."] : g.Problems()));
        }
        Contracts = [.. Packs.SelectMany(p => (p.Contracts ?? []).Where(c => c is not null).Select(c => c with { Pack = p.Pack }))];
        Generators = [.. Packs.SelectMany(p => (p.Generators ?? []).Where(g => g is not null).Select(g => g with { Pack = p.Pack }))];
        errors.AddRange(Contracts.GroupBy(c => c.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"Contract id '{g.Key}' is used twice."));
        if (errors.Count > 0) throw new ContentException("Invalid contracts: " + string.Join(" ", errors.Distinct()));
        Offers = Packs.Select(p => p.Offers).FirstOrDefault(o => o is not null) ?? OfferPolicy.Default;
        // The first pack to weigh a body decides.
        weights = Packs.SelectMany(p => p.Destinations ?? new Dictionary<string, double>()).GroupBy(w => w.Key, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        byId = Contracts.ToFrozenDictionary(c => c.Id, StringComparer.Ordinal);
        bodies = World.ToFrozenDictionary(b => b.Id, StringComparer.Ordinal);
    }

    /// <summary>The packs of these files' contents. A file that is not a valid pack stops the load, saying which.</summary>
    public static ContractCatalog Load(IEnumerable<(string Name, string Json)> files)
    {
        var packs = new List<ContractPack>();
        foreach (var (name, json) in files)
        {
            try { packs.Add(JsonSerializer.Deserialize<ContractPack>(json, CampaignContent.JsonOptions) ?? throw new JsonException("empty")); }
            catch (JsonException e) { throw new ContentException($"Contract pack '{name}' is not valid: {e.Message}"); }
        }
        return new(packs, []);
    }

    /// <summary>
    /// These packs in a star system: contracts naming a body it does not have are left out, and generators get its bodies.
    /// </summary>
    public ContractCatalog For(IReadOnlyList<WorldBody> world, string home)
    {
        var known = world.Select(b => b.Id).Append(Scene.HomeToken).Append(VesselQuery.ContractBody).ToHashSet(StringComparer.Ordinal);
        if (world.Any(b => b.Minor)) known.Add(Scene.MinorToken);
        return new(Packs.Select(p => p with { Contracts = [.. (p.Contracts ?? []).Where(c => c.Bodies().All(known.Contains))] }), world);
    }

    public bool TryGet(string id, out ContractDefinition contract) => byId.TryGetValue(id, out contract!);
    public bool TryBody(string id, out WorldBody body) => bodies.TryGetValue(id, out body!);
    /// <summary>How much a generated contract grows for a body, where a pack says.</summary>
    public double? Weight(string body) => weights.TryGetValue(body, out double weight) ? weight : null;
}

/// <summary>A contract taken, and how far it has come. <c>Own</c>: its definition, when it was generated and so is in no pack.</summary>
public sealed record ActiveContract(string Id, double AcceptedAt, ContractProgress Progress, ContractDefinition? Own = null);

/// <summary>A generated contract on offer until a time.</summary>
public sealed record ContractOffer(ContractDefinition Definition, double ExpiresAt);

/// <summary>What a vessel has done at a body, which requirements and generators ask about.</summary>
public enum Feat { Flight, Space, Flyby, Orbit, Landing, Splashdown, ReturnFromFlyby, ReturnFromOrbit, ReturnFromSurface }

/// <summary>
/// Everything the campaign remembers about contracts. <c>Feats</c> are "Feat:Body" ever done by any vessel;
/// <c>Trips</c> the same per vessel still out, which become the "ReturnFrom" feats when it comes home.
/// </summary>
public sealed record ContractBook
{
    // Before Empty: statics are made in the order written, and Empty's sets start as this one.
    private static readonly ImmutableSortedSet<string> NoNames = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);
    public static readonly ContractBook Empty = new();

    public ImmutableArray<ActiveContract> Active { get; init; } = [];
    public ImmutableSortedDictionary<string, int> Completed { get; init; } = ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal);
    /// <summary>When each contract was last completed, for those that come back after a rest.</summary>
    public ImmutableSortedDictionary<string, double> CompletedAt { get; init; } = ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal);
    public ImmutableSortedSet<string> Feats { get; init; } = NoNames;
    public ImmutableSortedDictionary<string, ImmutableSortedSet<string>> Trips { get; init; } =
        ImmutableSortedDictionary.Create<string, ImmutableSortedSet<string>>(StringComparer.Ordinal);
    public ImmutableArray<ContractOffer> Offers { get; init; } = [];
    /// <summary>When each vessel still out was first seen off the pad: what tells a vessel launched for a contract from an older one.</summary>
    public ImmutableSortedDictionary<string, double> Seen { get; init; } = ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal);
    /// <summary>How many generated contracts have been drawn: each draw is its own, and the same after a reload.</summary>
    public int Drawn { get; init; }
    /// <summary>When generated offers are next drawn.</summary>
    public double NextDrawAt { get; init; }
    /// <summary>Vessels remembered under a name by the contracts they met (<see cref="SameVessel.Define"/>).</summary>
    public ImmutableSortedDictionary<string, ImmutableSortedSet<string>> Defined { get; init; } =
        ImmutableSortedDictionary.Create<string, ImmutableSortedSet<string>>(StringComparer.Ordinal);
    /// <summary>Vessels that docked into another and live on in it: each with the one it went into.</summary>
    public ImmutableSortedDictionary<string, string> Merged { get; init; } = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    /// <summary>The vessels that docked into this one, directly or through others.</summary>
    public IReadOnlyList<string> MembersOf(string vessel)
    {
        if (Merged.IsEmpty) return [];
        var found = new List<string>();
        foreach (var (from, into) in Merged)
            for (string at = into; ; )
            {
                if (at == vessel) { found.Add(from); break; }
                if (!Merged.TryGetValue(at, out var next) || found.Count > Merged.Count) break;
                at = next;
            }
        return found;
    }

    public bool Has(Feat feat, string body) => Feats.Contains(Name(feat, body));
    public bool Has(Feat feat) => Feats.Any(f => f.StartsWith(feat + ":", StringComparison.Ordinal));
    public IEnumerable<string> BodiesOf(Feat feat) =>
        Feats.Where(f => f.StartsWith(feat + ":", StringComparison.Ordinal)).Select(f => f[(f.IndexOf(':') + 1)..]);
    public bool IsActive(string id) => Active.Any(a => a.Id == id);
    public static string Name(Feat feat, string body) => $"{feat}:{body}";
    internal static ImmutableSortedSet<string> Names(IEnumerable<string>? names = null) => names is null ? NoNames : NoNames.Union(names);
}
