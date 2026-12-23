using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Campaign.Core.Milestones;

namespace Campaign.Core.Contracts;

/// <summary>Where a vessel is in its flight, as KSP tells it.</summary>
public enum FlightSituation { Prelaunch, Landed, Splashed, Flying, SubOrbital, Orbiting, Escaping }

/// <summary>
/// One vessel as the contracts see it at one moment. Altitudes are above the body's surface, in metres; the
/// orbit's figures are those of its present path round <see cref="Body"/>.
/// </summary>
public sealed record Sighting(string Vessel, string Body, FlightSituation Situation, double AltitudeMeters,
    double SpeedMetersPerSecond, double ApoapsisMeters, double PeriapsisMeters, double InclinationDegrees,
    double Eccentricity, double PeriodSeconds, int Crew, int CrewCapacity, double LaunchedAtSeconds)
{
    /// <summary>Where it is over its body, in degrees, and how high above the ground under it, in metres.</summary>
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double TerrainAltitude { get; init; } = double.PositiveInfinity;
    /// <summary>The mean radius of its body, in metres.</summary>
    public double BodyRadius { get; init; } = 1;
    /// <summary>The body it is at is a minor one (an asteroid or a comet).</summary>
    public bool MinorBody { get; init; }
    /// <summary>How far the nearest other vessel is, in metres.</summary>
    public double NearestVesselMeters { get; init; } = double.PositiveInfinity;
    /// <summary>Vessels that docked into this one and so live on in it.</summary>
    public IReadOnlyList<string> Members { get; init; } = [];
    /// <summary>What it is fitted with: part ids and <see cref="Fitting"/> tags, each with how many.</summary>
    public IReadOnlyDictionary<string, int> Fitted { get; init; } = Fitting.None;
    /// <summary>What it carries, in KSP's units (electric charge in EC): held and room for each resource.</summary>
    public IReadOnlyDictionary<string, Stock> Resources { get; init; } = Fitting.NoStock;

    /// <summary>This vessel, or one docked into it.</summary>
    public bool Is(string vessel) => Vessel == vessel || Members.Contains(vessel);
    public int Count(string fitting) => Fitted.GetValueOrDefault(fitting);
}

/// <summary>How much of a resource a vessel holds, and how much it can.</summary>
public readonly record struct Stock(double Amount, double Capacity);

/// <summary>How science came home.</summary>
public enum ScienceMethod { Any, Recover, Transmit }

/// <summary>
/// What an objective is judged against: a vessel, something that just happened (science credited, a flag planted), or
/// time alone. <see cref="Home"/> is the home body, which objectives name as "@home". <c>Lost</c>: the vessel was just
/// destroyed, and <see cref="Vessel"/> is the last of it seen. <c>State</c>: the campaign, for what objectives read of
/// it (the roster, what is known of the bodies).
/// </summary>
public readonly record struct Scene(string Home, double Now, double AcceptedAt, Sighting? Vessel = null,
    IReadOnlyList<SubjectId>? Science = null, bool Recovered = false, string? FlagBody = null, bool Lost = false,
    CampaignState? State = null, CampaignContent? Content = null)
{
    public const string HomeToken = "@home";
    /// <summary>Stands for any minor body (an asteroid or a comet) where a body is named.</summary>
    public const string MinorToken = "@minor";

    /// <summary>Whether an objective's body (none: any) is this one.</summary>
    public bool Is(string? wanted, string body) => wanted is null || (wanted == HomeToken ? Home : wanted) == body;
    /// <summary>The same, for a vessel: minor bodies answer to <see cref="MinorToken"/>.</summary>
    public bool At(string? wanted, Sighting vessel) => wanted == MinorToken ? vessel.MinorBody : Is(wanted, vessel.Body);
    public string Resolve(string body) => body == HomeToken ? Home : body;
    public static string Resolve(string? body, string home) => body is null or HomeToken ? home : body;
}

/// <summary>
/// One thing a contract asks for. A kind is one record below and one line here; a contract's goal is a tree of them.
/// <c>Sticky</c>: once met it stays met. <c>InSequence</c>: it is not looked at until everything before it in its
/// group is met. <c>Reward</c> is paid the first time it is met, whatever becomes of the contract.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Type")]
[JsonDerivedType(typeof(All), "All")]
[JsonDerivedType(typeof(Any), "Any")]
[JsonDerivedType(typeof(AtLeast), "AtLeast")]
[JsonDerivedType(typeof(SameVessel), "SameVessel")]
[JsonDerivedType(typeof(Reach), "Reach")]
[JsonDerivedType(typeof(Orbit), "Orbit")]
[JsonDerivedType(typeof(ReturnHome), "ReturnHome")]
[JsonDerivedType(typeof(Crew), "Crew")]
[JsonDerivedType(typeof(CrewCapacity), "CrewCapacity")]
[JsonDerivedType(typeof(NewVessel), "NewVessel")]
[JsonDerivedType(typeof(Duration), "Duration")]
[JsonDerivedType(typeof(ReturnScience), "ReturnScience")]
[JsonDerivedType(typeof(PlantFlag), "PlantFlag")]
[JsonDerivedType(typeof(VisitSite), "VisitSite")]
[JsonDerivedType(typeof(Docked), "Docked")]
[JsonDerivedType(typeof(Near), "Near")]
[JsonDerivedType(typeof(Lost), "Lost")]
[JsonDerivedType(typeof(IsKind), "IsKind")]
[JsonDerivedType(typeof(Fitted), "Fitted")]
[JsonDerivedType(typeof(Carry), "Carry")]
[JsonDerivedType(typeof(Coverage), "Coverage")]
[JsonDerivedType(typeof(CrewHome), "CrewHome")]
[JsonDerivedType(typeof(Milestone), "Milestone")]
public abstract record Objective
{
    /// <summary>What the player reads; the kind's own wording when empty.</summary>
    public string Title { get; init; } = "";
    public Payout? Reward { get; init; }
    public bool InSequence { get; init; }
    public bool Sticky { get; init; }
    public bool Hidden { get; init; }
    public bool Optional { get; init; }

    /// <summary>Met by something that happens, not by a state that lasts: always kept once met.</summary>
    [JsonIgnore] public virtual bool Latches => false;
    /// <summary>The bodies it names, for telling whether a star system can serve it.</summary>
    public virtual IEnumerable<string> Bodies() => [];
    /// <summary>Its own wording, for a contract that gives it no title.</summary>
    public abstract string Describe();
    /// <summary>How it stands for this scene, in a few words ("1.2 km NE"); empty when there is nothing to say.</summary>
    public virtual string Note(in Scene scene) => "";
    [JsonIgnore] public string Text => Title.Length > 0 ? Title : Describe();
    public string TextFor(CampaignContent content) => Title.Length > 0 ? Title : Describe(content);
    public virtual string Describe(CampaignContent content) => Describe();

    /// <summary>Problems in what the content says, for the loader.</summary>
    public virtual IEnumerable<string> Problems() => [];

    protected static string At(string? body) => body switch
    {
        null => "", Scene.HomeToken => " at home", Scene.MinorToken => " on an asteroid or comet", _ => " at " + body
    };
    protected static bool Within(double value, double? least, double? most) =>
        (least is not { } low || value >= low) && (most is not { } high || value <= high);
}

/// <summary>An objective judged on its own, from one scene.</summary>
public abstract record Condition : Objective
{
    public abstract bool Met(in Scene scene);
}

/// <summary>A milestone recorded in the Kerbalkind ledger.</summary>
[method: JsonConstructor]
public sealed record Milestone(string Kind, string? Body = null, int Tier = 0) : Condition
{
    public Milestone(MilestoneKind kind, string? body = null, int tier = 0) : this(kind.ToString(), body, tier) { }

    public override bool Latches => true;
    public override bool Met(in Scene scene) => scene.State is { } state
        && (scene.Content?.Achievements ?? MilestoneCatalog.Default).TryGet(Kind, out var definition)
        && state.Milestones.Has(Kind, definition.IsGlobal ? "" : TargetBody(Body, definition, scene.Home), Tier);
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override IEnumerable<string> Problems() => MilestoneCatalog.ValidId(Kind) && Tier >= 0
        ? [] : ["A milestone objective needs an achievement ID and a nonnegative tier."];
    public override string Describe() => Describe("");
    public string Describe(string home) => Describe(MilestoneCatalog.Default, home);
    public override string Describe(CampaignContent content) => Describe(content.Achievements, content.HomeBody);

    private string Describe(MilestoneCatalog catalog, string home)
    {
        if (!catalog.TryGet(Kind, out var definition)) return Kind;
        string body = Body is null && GlobalWithoutTarget(definition) ? "an eligible body" : TargetBody(Body, definition, home);
        string title = definition.Describe(body.Length == 0 ? "home" : body);
        return Tier > 0 ? $"{title} ({Tier})" : title;
    }

    internal static string TargetBody(string? body, MilestoneDefinition definition, string home) =>
        body is null && definition.Body is { } selector && !selector.StartsWith('@') ? selector : Scene.Resolve(body, home);

    private static bool GlobalWithoutTarget(MilestoneDefinition definition) =>
        definition.IsGlobal && definition.Body is null or MilestoneDefinition.AwayToken;

    internal bool Supported(CampaignContent content)
    {
        if (!content.Achievements.TryGet(Kind, out var definition) || definition.IsRecord != (Tier > 0)) return false;
        if (content.Contracts.World.Count == 0) return true;
        bool Applies(WorldBody target) => definition.IsApplicable(target, content.HomeBody)
            && (!definition.IsRecord || Tier <= MilestoneRules.RecordThresholds(definition, target, content.Milestones).Count);
        if (Body is null && GlobalWithoutTarget(definition)) return content.Contracts.World.Any(Applies);
        return content.Contracts.TryBody(TargetBody(Body, definition, content.HomeBody), out var target) && Applies(target);
    }
}

/// <summary>Objectives taken together. How many of them it takes is the kind's.</summary>
public abstract record Group(IReadOnlyList<Objective> Parts) : Objective
{
    /// <summary>How many of its parts that are not optional must be met, of that many.</summary>
    public abstract int Needed(int required);
    public override IEnumerable<string> Bodies() => Parts.SelectMany(p => p.Bodies());
    public override IEnumerable<string> Problems() =>
        Parts is null || Parts.Count == 0 || Parts.Any(p => p is null) ? ["A group of objectives is empty."] : Parts.SelectMany(p => p.Problems());
}

public sealed record All(IReadOnlyList<Objective> Parts) : Group(Parts)
{
    public override int Needed(int required) => required;
    public override string Describe() => "All of these";
}

public sealed record Any(IReadOnlyList<Objective> Parts) : Group(Parts)
{
    public override int Needed(int required) => Math.Min(1, required);
    public override string Describe() => "Any one of these";
}

public sealed record AtLeast(int Count, IReadOnlyList<Objective> Parts) : Group(Parts)
{
    public override int Needed(int required) => Math.Min(Count, required);
    public override string Describe() => $"At least {Count} of these";
    public override IEnumerable<string> Problems() => Count < 1 ? ["AtLeast needs a count of 1 or more."] : base.Problems();
}

/// <summary>
/// All of its parts, by one and the same vessel: what one vessel has done does not count for another. <c>Vessel</c>:
/// that vessel only ("@target" in a pack: the contract's target, fixed when it is taken). <c>Define</c>: once met,
/// the vessel is remembered under this name, for later contracts to pick (<see cref="VesselQuery.From"/>).
/// </summary>
public sealed record SameVessel(IReadOnlyList<Objective> Parts) : Group(Parts)
{
    public string? Vessel { get; init; }
    public string? Define { get; init; }
    public override int Needed(int required) => required;
    public override string Describe() => Vessel is null ? "With one vessel" : "With " + ContractDefinition.TargetName;
}

/// <summary>A vessel in one of these situations at a body (none: anywhere), within an altitude or above a speed.</summary>
/// <c>MaxTerrainAltitude</c> is above the ground under the vessel; <c>Body</c> "@minor" is any asteroid or comet.
public sealed record Reach(IReadOnlyList<FlightSituation> Situations, string? Body = null, double? MinAltitude = null,
    double? MaxAltitude = null, double? MinSpeed = null, double? MaxTerrainAltitude = null) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && scene.At(Body, v)
        && (Situations.Count == 0 || Situations.Contains(v.Situation))
        && Within(v.AltitudeMeters, MinAltitude, MaxAltitude) && Within(v.SpeedMetersPerSecond, MinSpeed, null)
        && Within(v.TerrainAltitude, null, MaxTerrainAltitude);
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override string Describe() => (Situations.Count == 0 ? "Be" : string.Join(" or ", Situations.Select(Word))) + At(Body)
        + (MinAltitude is { } low ? $", above {low / 1000:0.#} km" : "") + (MaxAltitude is { } high ? $", below {high / 1000:0.#} km" : "")
        + (MaxTerrainAltitude is { } ground ? $", within {ground:0} m of the ground" : "")
        + (MinSpeed is { } speed ? $", faster than {speed:0} m/s" : "");
    public override IEnumerable<string> Problems() =>
        Situations is null || Situations.Any(s => !Enum.IsDefined(s)) ? ["Reach names a situation that does not exist."] : [];

    private static string Word(FlightSituation situation) => situation switch
    {
        FlightSituation.Prelaunch => "On the pad", FlightSituation.Landed => "Land", FlightSituation.Splashed => "Splash down",
        FlightSituation.Flying => "Fly", FlightSituation.SubOrbital => "Fly above the atmosphere",
        FlightSituation.Orbiting => "Orbit", _ => "Fly by"
    };
}

/// <summary>A vessel in orbit of a body (none: any), its orbit within these bounds. Altitudes in metres, angles in degrees.</summary>
public sealed record Orbit(string? Body = null, double? MinApoapsis = null, double? MaxApoapsis = null, double? MinPeriapsis = null,
    double? MaxPeriapsis = null, double? MinInclination = null, double? MaxInclination = null, double? MinEccentricity = null,
    double? MaxEccentricity = null, double? MinPeriod = null, double? MaxPeriod = null) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { Situation: FlightSituation.Orbiting } v && scene.Is(Body, v.Body)
        && Within(v.ApoapsisMeters, MinApoapsis, MaxApoapsis) && Within(v.PeriapsisMeters, MinPeriapsis, MaxPeriapsis)
        && Within(v.InclinationDegrees, MinInclination, MaxInclination) && Within(v.Eccentricity, MinEccentricity, MaxEccentricity)
        && Within(v.PeriodSeconds, MinPeriod, MaxPeriod);
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override string Describe() => "Orbit" + At(Body)
        + Span(", apoapsis", MinApoapsis, MaxApoapsis, 0.001, " km") + Span(", periapsis", MinPeriapsis, MaxPeriapsis, 0.001, " km")
        + Span(", inclination", MinInclination, MaxInclination, 1, "°") + Span(", eccentricity", MinEccentricity, MaxEccentricity, 1, "")
        + Span(", period", MinPeriod, MaxPeriod, 1 / 3600.0, " h");

    private static string Span(string name, double? least, double? most, double scale, string unit) => (least, most) switch
    {
        ({ } low, { } high) => $"{name} {low * scale:0.##} to {high * scale:0.##}{unit}",
        ({ } low, null) => $"{name} above {low * scale:0.##}{unit}",
        (null, { } high) => $"{name} below {high * scale:0.##}{unit}",
        _ => ""
    };
}

/// <summary>A vessel down on the home body, on land or water.</summary>
public sealed record ReturnHome : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { Situation: FlightSituation.Landed or FlightSituation.Splashed } v && v.Body == scene.Home;
    public override string Describe() => "Return home";
}

/// <summary>A vessel carrying this many people. <c>Seats</c> "min" or "max": that bound is the target's seats, fixed
/// when the contract is taken (the minimum stays a floor).</summary>
public sealed record Crew(int Min = 0, int Max = int.MaxValue) : Condition
{
    public string? Seats { get; init; }
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.Crew >= Min && v.Crew <= Max;
    public override string Describe() => Max == 0 ? "Nobody aboard" : Max == int.MaxValue ? $"At least {Min} aboard" : $"{Min} to {Max} aboard";
}

/// <summary>A vessel with room for this many people.</summary>
public sealed record CrewCapacity(int Min = 0, int Max = int.MaxValue) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.CrewCapacity >= Min && v.CrewCapacity <= Max;
    public override string Describe() => Max == 0 ? "No seats: a probe" : Max == int.MaxValue ? $"Seats for at least {Min}" : $"Seats for {Min} to {Max}";
}

/// <summary>A vessel launched after the contract was taken.</summary>
public sealed record NewVessel : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.LaunchedAtSeconds >= scene.AcceptedAt;
    public override string Describe() => "A vessel launched for this contract";
}

/// <summary>
/// Everything before it in its group, held for this long without a break. Judged by its group, which keeps the time.
/// </summary>
public sealed record Duration(double Seconds) : Objective
{
    public override string Describe() => $"Hold for {Clock(Seconds)}";
    public override IEnumerable<string> Problems() => double.IsFinite(Seconds) && Seconds > 0 ? [] : ["A duration must be positive."];

    private static string Clock(double seconds) =>
        seconds >= 86400 ? $"{seconds / 86400:0.#} days" : seconds >= 3600 ? $"{seconds / 3600:0.#} hours" : $"{seconds / 60:0.#} minutes";
}

/// <summary>Science credited from a body, in a situation, by an experiment, by recovery or transmission, of a biome (a telescope's
/// "LookingAt" target): each one or any.</summary>
public sealed record ReturnScience(string? Body = null, ScienceSituation? Situation = null, string? Experiment = null,
    ScienceMethod Method = ScienceMethod.Any, string? Biome = null) : Condition
{
    public override bool Latches => true;
    public override bool Met(in Scene scene)
    {
        if (scene.Science is not { } science || Method == (scene.Recovered ? ScienceMethod.Transmit : ScienceMethod.Recover)) return false;
        foreach (var subject in science)
            if (scene.Is(Body, subject.BodyId) && (Experiment is null || Experiment == subject.ExperimentId)
                && (Situation is not { } wanted || wanted.Covers(subject.Situation)) && (Biome is null || Biome == subject.Biome)) return true;
        return false;
    }
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override string Describe() => (Method switch { ScienceMethod.Recover => "Recover", ScienceMethod.Transmit => "Transmit", _ => "Return" })
        + " science" + (Experiment is null ? "" : $" ({Experiment})") + (Body is null ? "" : " from " + (Body == Scene.HomeToken ? "home" : Body));
}

/// <summary>A flag planted on a body (none: anywhere).</summary>
public sealed record PlantFlag(string? Body = null) : Condition
{
    public override bool Latches => true;
    public override bool Met(in Scene scene) => scene.FlagBody is { } body && scene.Is(Body, body);
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override string Describe() => "Plant a flag" + At(Body).Replace(" at ", " on ");
}

/// <summary>
/// A vessel at a site of the contract: on its body, within <c>Meters</c> of it along the ground and no higher than
/// that above it. <c>Site</c> is its place in the contract's <see cref="ContractDefinition.Sites"/>; where it is
/// (body, latitude, longitude in degrees) is fixed when the contract is taken.
/// </summary>
public sealed record VisitSite(int Site, double Meters = 100, string? Body = null, double Latitude = double.NaN, double Longitude = double.NaN) : Condition
{
    [JsonIgnore] public bool Placed => Body is not null && double.IsFinite(Latitude) && double.IsFinite(Longitude);
    public override bool Met(in Scene scene) => Placed && scene.Vessel is { } v && scene.Is(Body, v.Body)
        && v.TerrainAltitude <= Meters && Geo.Distance(v.BodyRadius, v.Latitude, v.Longitude, Latitude, Longitude) <= Meters;
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override string Describe() => $"Visit site {Geo.SiteName(Site)}" + (Placed ? $" ({Geo.Place(Latitude, Longitude)})" : "");
    public override string Note(in Scene scene) => Placed && scene.Vessel is { } v && scene.Is(Body, v.Body)
        ? Geo.Way(v.BodyRadius, v.Latitude, v.Longitude, Latitude, Longitude) : "";
    public override IEnumerable<string> Problems() => Meters > 0 && Site >= 0 ? [] : ["A site to visit needs a site and a distance above zero."];
}

/// <summary>A vessel docked: to anything, or (<c>With</c>, "@target" in a pack) to that vessel, which may be the one docked into.</summary>
public sealed record Docked(string? With = null) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.Count(Fitting.DockedPorts) > 0 && (With is null || v.Is(With) && v.Members.Count > 0);
    public override string Describe() => With is null ? "Dock with another vessel" : "Dock with " + ContractDefinition.TargetName;
}

/// <summary>A vessel within this distance of another (a rendezvous).</summary>
public sealed record Near(double Meters) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.NearestVesselMeters <= Meters;
    public override string Describe() => $"Come within {Meters:0} m of another vessel";
    public override string Note(in Scene scene) => scene.Vessel is { NearestVesselMeters: var d } && double.IsFinite(d) ? Geo.Length(d) + " away" : "";
    public override IEnumerable<string> Problems() => Meters > 0 ? [] : ["A rendezvous distance must be above zero."];
}

/// <summary>
/// A vessel destroyed (not recovered, not docked into another): anywhere, or at a body and within so many metres of
/// the ground when last seen (an impact). <c>Vessel</c> ("@target" in a pack): that vessel only.
/// </summary>
public sealed record Lost(string? Body = null, double? MaxTerrainAltitude = null, string? Vessel = null) : Condition
{
    public override bool Latches => true;
    public override bool Met(in Scene scene) => scene.Lost && scene.Vessel is { } v && scene.At(Body, v)
        && Within(v.TerrainAltitude, null, MaxTerrainAltitude) && (Vessel is null || v.Is(Vessel));
    public override IEnumerable<string> Bodies() => Body is null ? [] : [Body];
    public override string Describe() => (Vessel is null ? (MaxTerrainAltitude is null ? "Lose the vessel" : "Impact") : "Bring down " + ContractDefinition.TargetName)
        + At(Body).Replace(" at ", " on ");
}

/// <summary>A vessel of this kind, as its parts and situation tell it (<see cref="VesselKinds"/>).</summary>
public sealed record IsKind(VesselKind Kind) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.IsA(Kind);
    public override string Describe() => VesselKinds.Describe(Kind);
    public override IEnumerable<string> Problems() => Enum.IsDefined(Kind) ? [] : ["A vessel kind that does not exist."];
}

/// <summary>A vessel fitted with at least <c>Min</c> of these, together: part ids or <see cref="Fitting"/> tags. <c>Name</c> is what to call them.</summary>
public sealed record Fitted(IReadOnlyList<string> Any, int Min = 1, string Name = "") : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && Any.Sum(v.Count) >= Min;
    public override string Describe() => (Min == 1 ? "Fitted with " : $"Fitted with {Min} of ") + (Name.Length > 0 ? Name : string.Join(" or ", Any));
    public override IEnumerable<string> Problems() => Any is { Count: > 0 } && Min > 0 ? [] : ["A fitting objective names nothing."];
}

/// <summary>
/// A vessel holding at least <c>Min</c> of a resource (KSP's units; electric charge in EC), or with room for that
/// much (<c>Capacity</c>). <c>Room</c>: <c>Min</c> becomes what the target lacks of it, fixed when the contract is taken.
/// </summary>
public sealed record Carry(string Resource, double Min, bool Capacity = false, bool Room = false) : Condition
{
    public override bool Met(in Scene scene) => scene.Vessel is { } v && v.Resources.TryGetValue(Resource, out var stock)
        && (Capacity ? stock.Capacity : stock.Amount) >= Min - 1e-6;
    public override string Describe() => (Capacity ? $"Room for {Min:0.#} " : $"Carry {Min:0.#} ") + Resource;
    public override string Note(in Scene scene) => scene.Vessel is { } v && v.Resources.TryGetValue(Resource, out var s)
        ? $"{(Capacity ? s.Capacity : s.Amount):0.#} of {Min:0.#}" : "";
    public override IEnumerable<string> Problems() => !string.IsNullOrEmpty(Resource) && double.IsFinite(Min) && Min >= 0 ? [] : ["A cargo objective is out of range."];
}

/// <summary>So much of a body's surface known of one kind (SCANsat's coverage), as a percentage.</summary>
public sealed record Coverage(string Body, Observation.DataKind Kind, double Percent) : Condition
{
    public override bool Latches => true;
    public override bool Met(in Scene scene) => Share(scene) * 100 >= Percent - 1e-9;
    public override IEnumerable<string> Bodies() => [Body];
    public override string Describe() => $"Map {Percent:0}% of {(Body == Scene.HomeToken ? "home" : Body)} ({Name(Kind)})";
    public override string Note(in Scene scene) => scene.State is null ? "" : $"{Share(scene) * 100:0.#}%";
    public override IEnumerable<string> Problems() => Percent is > 0 and <= 100 && Kind != Observation.DataKind.None ? [] : ["A coverage objective is out of range."];
    private double Share(in Scene scene) => scene.State?.Knowledge.Coverage(scene.Resolve(Body), Kind) ?? 0;
    private static string Name(Observation.DataKind kind) => kind switch
    {
        Observation.DataKind.AltimetryLo => "low-resolution altimetry", Observation.DataKind.AltimetryHi => "high-resolution altimetry",
        Observation.DataKind.VisualLo => "low-resolution imaging", Observation.DataKind.VisualHi => "high-resolution imaging",
        Observation.DataKind.Biome => "biomes", Observation.DataKind.Anomaly => "anomalies", Observation.DataKind.AnomalyDetail => "anomaly detail",
        Observation.DataKind.ResourceLo => "low-resolution resources", Observation.DataKind.ResourceHi => "high-resolution resources", _ => kind.ToString()
    };
}

/// <summary>These crew back at the space center (recovered). <c>OfTarget</c>: whoever is aboard the target when the contract is taken.</summary>
public sealed record CrewHome(IReadOnlyList<string>? Names = null, bool OfTarget = false) : Condition
{
    public override bool Latches => true;
    public override bool Met(in Scene scene) => Names is { Count: > 0 } names && scene.State is { } state
        && names.All(n => state.Crew.Find(n) is { Status: global::Campaign.Core.Crew.RosterStatus.Available });
    public override string Describe() => Names is { Count: > 0 } names ? "Bring home " + string.Join(", ", names) : "Bring the crew home";
}

/// <summary>
/// How far a contract has come: the objectives that stay met ("path", or "path@vessel" inside a
/// <see cref="SameVessel"/>; "$path" for a reward paid), and since when each running duration has held.
/// A path is the objective's place in the goal: "" the goal, "0/2" the third part of its first part.
/// </summary>
public sealed record ContractProgress(ImmutableSortedSet<string> Done, ImmutableSortedDictionary<string, double> Since)
{
    public static readonly ContractProgress None = new(ImmutableSortedSet.Create<string>(StringComparer.Ordinal),
        ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal));

    /// <summary>Without what one vessel did, once it is gone.</summary>
    public ContractProgress Without(string vessel)
    {
        string tail = "@" + vessel;
        return new(Done.Except(Done.Where(k => k.EndsWith(tail, StringComparison.Ordinal))),
            Since.RemoveRange(Since.Keys.Where(k => k.EndsWith(tail, StringComparison.Ordinal))));
    }
}

/// <summary>One objective as it stands, for whoever shows the contract.</summary>
public readonly record struct ObjectiveStatus(string Path, int Depth, Objective Objective, bool Met, double HeldSeconds, string Note = "");

/// <summary>Judges a goal against a scene. Pure: returns what is met, the progress to keep and the rewards newly due.</summary>
public static class Objectives
{
    /// <summary>The objective and every one inside it, outermost first.</summary>
    public static IEnumerable<Objective> Walk(Objective objective) =>
        objective is Group group ? group.Parts.SelectMany(Walk).Prepend(objective) : [objective];

    /// <summary><c>Defined</c>: vessels that met a <see cref="SameVessel"/> group with a name to remember them by.</summary>
    public sealed record Verdict(bool Complete, ContractProgress Progress, IReadOnlyList<Objective> Rewarded, IReadOnlyList<ObjectiveStatus> Status,
        IReadOnlyList<(string Name, string Vessel)> Defined);

    public static Verdict Judge(Objective goal, in Scene scene, ContractProgress progress)
    {
        var work = new Work(progress.Done.ToBuilder(), progress.Since.ToBuilder());
        bool complete = Judge(goal, "", "", 0, scene, work);
        return new(complete, new(work.Done.ToImmutable(), work.Since.ToImmutable()), work.Rewarded, work.Status, work.Defined);
    }

    private sealed record Work(ImmutableSortedSet<string>.Builder Done, ImmutableSortedDictionary<string, double>.Builder Since)
    {
        public List<Objective> Rewarded { get; } = [];
        public List<ObjectiveStatus> Status { get; } = [];
        public List<(string, string)> Defined { get; } = [];
    }

    /// <param name="scope">The vessel whose doings count here, inside a <see cref="SameVessel"/>; empty outside one.</param>
    private static bool Judge(Objective objective, string path, string scope, int depth, in Scene scene, Work work)
    {
        // What happens once (science, a flag) is kept for the contract, whichever vessel is looked at.
        string key = Key(path, objective.Latches ? "" : scope);
        int row = work.Status.Count;
        work.Status.Add(default);
        bool met = work.Done.Contains(key) || objective switch
        {
            Group group => Judge(group, path, scope, depth, scene, work),
            Condition condition => condition.Met(scene),
            _ => false
        };
        Settle(objective, path, key, depth, met, 0, row, work, objective.Note(scene));
        return met;
    }

    private static bool Judge(Group group, string path, string scope, int depth, Scene scene, Work work)
    {
        if (group is SameVessel same)
        {
            // A group for one vessel keeps its progress under that vessel; any other vessel seen meets none of it.
            scope = same.Vessel ?? scene.Vessel?.Vessel ?? "";
            if (same.Vessel is { } only && scene.Vessel is { } seen && !seen.Is(only)) scene = scene with { Vessel = null };
        }
        bool all = Parts(group, path, scope, depth, scene, work);
        if (all && group is SameVessel { Define: { } name } && scene.Vessel is { } vessel) work.Defined.Add((name, vessel.Vessel));
        return all;
    }

    private static bool Parts(Group group, string path, string scope, int depth, in Scene scene, Work work)
    {
        int met = 0, required = 0;
        bool prior = true;
        for (int i = 0; i < group.Parts.Count; i++)
        {
            var part = group.Parts[i];
            string at = path.Length == 0 ? i.ToString() : path + "/" + i;
            bool ok;
            if (part is Duration duration) ok = Hold(duration, at, Key(at, scope), depth + 1, prior, scene.Vessel is null, scene.Now, work);
            else if (part.InSequence && !prior)
            {
                // Not its turn yet: only what it already kept counts.
                ok = work.Done.Contains(Key(at, part.Latches ? "" : scope));
                work.Status.Add(new(at, depth + 1, part, ok, 0));
            }
            else ok = Judge(part, at, scope, depth + 1, scene, work);
            if (part.Optional) continue;
            required++;
            if (ok) met++;
            prior &= ok;
        }
        return met >= group.Needed(required);
    }

    /// <param name="blind">The scene shows no vessel (science, a flag, time alone): it cannot break a hold, only see it through.</param>
    private static bool Hold(Duration duration, string path, string key, int depth, bool holding, bool blind, double now, Work work)
    {
        int row = work.Status.Count;
        work.Status.Add(default);
        bool met = work.Done.Contains(key);
        double held = 0;
        if (!met && holding)
        {
            if (!work.Since.TryGetValue(key, out double since)) work.Since[key] = since = now;
            held = Math.Max(now - since, 0);
            met = held >= duration.Seconds;
        }
        if (met || !holding && !blind) work.Since.Remove(key);
        Settle(duration with { Sticky = true }, path, key, depth, met, held, row, work, "");
        return met;
    }

    private static void Settle(Objective objective, string path, string key, int depth, bool met, double held, int row, Work work, string note)
    {
        work.Status[row] = new(path, depth, objective, met, held, note);
        if (!met) return;
        if (objective.Sticky || objective.Latches) work.Done.Add(key);
        if (objective.Reward is not null && work.Done.Add("$" + path)) work.Rewarded.Add(objective);
    }

    private static string Key(string path, string scope) => scope.Length == 0 ? path : path + "@" + scope;
}
