using System.Text.Json.Serialization;
using Campaign.Core.Milestones;

namespace Campaign.Core.Contracts;

/// <summary>
/// What must be so for a contract to be on offer. A kind is one record below and one line here.
/// <c>Invert</c>: on offer only while it is not so.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Type")]
[JsonDerivedType(typeof(Completed), "Completed")]
[JsonDerivedType(typeof(Researched), "Researched")]
[JsonDerivedType(typeof(PartUnlocked), "PartUnlocked")]
[JsonDerivedType(typeof(FacilityLevel), "Facility")]
[JsonDerivedType(typeof(Done), "Done")]
[JsonDerivedType(typeof(CompletedOf), "CompletedOf")]
[JsonDerivedType(typeof(DoneOf), "DoneOf")]
[JsonDerivedType(typeof(AnyOf), "AnyOf")]
[JsonDerivedType(typeof(AllOf), "AllOf")]
[JsonDerivedType(typeof(VesselExists), "VesselExists")]
[JsonDerivedType(typeof(Mapped), "Mapped")]
[JsonDerivedType(typeof(MilestoneDone), "MilestoneDone")]
public abstract record Requirement
{
    public bool Invert { get; init; }
    /// <summary>Whether it holds; <paramref name="fleet"/> is every vessel flying, for those that ask about them.</summary>
    public bool Met(CampaignState state, CampaignContent content, IReadOnlyList<Sighting>? fleet = null) =>
        Applies(content) && Holds(state, content, fleet ?? []) != Invert;
    protected virtual bool Applies(CampaignContent content) => true;
    protected virtual bool Holds(CampaignState state, CampaignContent content, IReadOnlyList<Sighting> fleet) => Holds(state, content);
    protected virtual bool Holds(CampaignState state, CampaignContent content) => false;
    public virtual IEnumerable<string> Problems() => [];
}

/// <summary>Another contract completed this many times, the last one at least this long ago.</summary>
public sealed record Completed(string Contract, int MinCount = 1, double CooldownSeconds = 0) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) =>
        state.Contracts.Completed.GetValueOrDefault(Contract) >= MinCount
        && (CooldownSeconds <= 0 || state.UniverseSeconds - state.Contracts.CompletedAt.GetValueOrDefault(Contract) >= CooldownSeconds);
    public override IEnumerable<string> Problems() => string.IsNullOrEmpty(Contract) ? ["A 'Completed' requirement names no contract."] : [];
}

/// <summary>A tech node researched.</summary>
public sealed record Researched(string Node) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) => CampaignRules.IsResearched(state, content, Node);
}

/// <summary>A part available to build with.</summary>
public sealed record PartUnlocked(string Part) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) => CampaignRules.IsPartAvailable(state, content, Part);
}

/// <summary>A building of the space center at a level or above.</summary>
public sealed record FacilityLevel(string Facility, int MinLevel) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) => state.FacilityLevel(Facility) >= MinLevel;
}

/// <summary>Something any vessel has ever done, at a body ("@home": the home body) or anywhere.</summary>
public sealed record Done(Feat Feat, string? Body = null) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) => Body is null
        ? state.Contracts.Has(Feat) : state.Contracts.Has(Feat, Body == Scene.HomeToken ? content.HomeBody : Body);
    public override IEnumerable<string> Problems() => Enum.IsDefined(Feat) ? [] : ["A 'Done' requirement names a feat that does not exist."];
}

/// <summary>A milestone achieved at the named body, or at home when no body is named.</summary>
public sealed record MilestoneDone : Requirement
{
    public string Kind { get; init; }
    public string? Body { get; init; }
    public int Tier { get; init; }

    public MilestoneDone(MilestoneKind Kind, string? Body = null, bool Invert = false, int Tier = 0)
        : this(Kind.ToString(), Body, Invert, Tier) { }

    [JsonConstructor]
    public MilestoneDone(string Kind, string? Body = null, bool Invert = false, int Tier = 0)
    {
        this.Kind = Kind;
        this.Body = Body;
        this.Invert = Invert;
        this.Tier = Tier;
    }

    protected override bool Applies(CampaignContent content) => new Milestone(Kind, Body, Tier).Supported(content);
    protected override bool Holds(CampaignState state, CampaignContent content) =>
        content.Achievements.TryGet(Kind, out var definition)
        && state.Milestones.Has(Kind, definition.IsGlobal ? "" : Milestone.TargetBody(Body, definition, content.HomeBody), Tier);
    public override IEnumerable<string> Problems() => new Milestone(Kind, Body, Tier).Problems();
}

/// <summary>At least this many of these contracts completed.</summary>
public sealed record CompletedOf(IReadOnlyList<string> Contracts, int Min = 1) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) =>
        Contracts.Count(c => state.Contracts.Completed.GetValueOrDefault(c) > 0) >= Min;
    public override IEnumerable<string> Problems() => Contracts is null || Contracts.Count == 0 ? ["A 'CompletedOf' requirement names no contract."] : [];
}

/// <summary>The same thing done at this many of these bodies at least.</summary>
public sealed record DoneOf(Feat Feat, IReadOnlyList<string> Bodies, int Min = 1) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content) =>
        Bodies.Count(b => state.Contracts.Has(Feat, b == Scene.HomeToken ? content.HomeBody : b)) >= Min;
    public override IEnumerable<string> Problems() =>
        !Enum.IsDefined(Feat) || Bodies is null || Bodies.Count == 0 ? ["A 'DoneOf' requirement names no feat or no body."] : [];
}

public sealed record AnyOf(IReadOnlyList<Requirement> Of) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content, IReadOnlyList<Sighting> fleet) => Of.Any(r => r.Met(state, content, fleet));
    public override IEnumerable<string> Problems() => Of is null || Of.Any(r => r is null) ? ["An 'AnyOf' requirement is empty."] : Of.SelectMany(r => r.Problems());
}

public sealed record AllOf(IReadOnlyList<Requirement> Of) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content, IReadOnlyList<Sighting> fleet) => Of.All(r => r.Met(state, content, fleet));
    public override IEnumerable<string> Problems() => Of is null || Of.Any(r => r is null) ? ["An 'AllOf' requirement is empty."] : Of.SelectMany(r => r.Problems());
}

/// <summary>A vessel flying that answers this query (its body "@contract" is not allowed here: name the body).</summary>
public sealed record VesselExists(VesselQuery Query) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content, IReadOnlyList<Sighting> fleet) =>
        fleet.Any(v => Query.Matches(v, state.Contracts, content.HomeBody, null));
    public override IEnumerable<string> Problems() => Query is null ? ["A 'VesselExists' requirement has no query."] : Query.Problems();
}

/// <summary>So much of a body's surface known of one kind, as a percentage (SCANsat's coverage): at least <c>Min</c>, at most <c>Max</c>.</summary>
public sealed record Mapped(string Body, Observation.DataKind Kind, double? Min = null, double? Max = null) : Requirement
{
    protected override bool Holds(CampaignState state, CampaignContent content)
    {
        double percent = state.Knowledge.Coverage(Body == Scene.HomeToken ? content.HomeBody : Body, Kind) * 100;
        return percent >= (Min ?? double.NegativeInfinity) && percent <= (Max ?? double.PositiveInfinity);
    }
    public override IEnumerable<string> Problems() => string.IsNullOrEmpty(Body) || Kind == Observation.DataKind.None ? ["A 'Mapped' requirement names no body or kind."] : [];
}
