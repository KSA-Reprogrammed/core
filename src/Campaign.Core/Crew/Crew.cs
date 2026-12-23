using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core.Crew;

public enum Gender { Male, Female }

/// <summary>Where a crew member is: at the space center, aboard a vessel, dead, or lost and perhaps to come back.</summary>
public enum RosterStatus { Available, Assigned, Dead, Missing }

/// <summary>
/// One thing a crew member did on a flight, as a KSP save lists it: what (<c>Flight</c>, <c>Suborbit</c>,
/// <c>Orbit</c>, <c>Flyby</c>, <c>Escape</c>, <c>Land</c>, <c>PlantFlag</c>, <c>Recover</c>, <c>Die</c>,
/// <c>Spawn</c>, <c>Training1</c>…) and at which body. The kinds are names, not a list: what each is worth is the
/// settings' business.
/// </summary>
public sealed record LogEntry(int Flight, string Type, string Body = "");

/// <summary>
/// A crew member or an applicant. Courage and stupidity run from 0 to 1. <c>Until</c> is when an applicant leaves
/// the list, or when one gone missing is given up or found. <c>Career</c> is what past flights are remembered for
/// and <c>Flight</c> what the one under way has done so far; experience is counted from the first.
/// </summary>
public sealed record Kerbal(string Name, Gender Gender, string Trait, double Courage, double Stupidity, bool Badass = false, bool Veteran = false)
{
    /// <summary>On the payroll; an applicant otherwise.</summary>
    public bool Hired { get; init; }
    public RosterStatus Status { get; init; }
    public double Until { get; init; }
    /// <summary>The vessel an assigned one is aboard.</summary>
    public string? Vessel { get; init; }
    public ImmutableArray<LogEntry> Career { get; init; } = [];
    public ImmutableArray<LogEntry> Flight { get; init; } = [];

    /// <summary>Counts against the Astronaut Complex's room: hired and not dead.</summary>
    [JsonIgnore] public bool Active => Hired && Status != RosterStatus.Dead;
}

/// <summary>Everyone the space center knows of. <c>Drawn</c> counts the applicant lists made, so each is its own draw.</summary>
public sealed record CrewRoster(ImmutableArray<Kerbal> Members, bool Mustered = false, int Drawn = 0)
{
    public static readonly CrewRoster Empty = new([]);

    public Kerbal? Find(string name)
    {
        foreach (var k in Members) if (k.Name == name) return k;
        return null;
    }

    public CrewRoster With(Kerbal changed) => this with { Members = Members.Replace(Find(changed.Name)!, changed) };
    public CrewRoster Each(Func<Kerbal, Kerbal> change) => this with { Members = [.. Members.Select(change)] };
}

/// <summary>
/// A profession and the skills it brings (KSP1's effect names: <c>AutopilotSkill</c>, <c>RepairSkill</c>…). What a
/// skill does at each level is for the system that reads it (<see cref="CrewRules.SkillLevel"/>).
/// </summary>
public sealed record TraitDefinition(string Id, string Title, string Description = "", IReadOnlyList<string>? Skills = null);

/// <summary>KSP1's price of the next recruit: <c>round(Base + Scale × ln(PerCrew × active + Offset))</c>.</summary>
public sealed record HireCost(double Base, double Scale, double PerCrew, double Offset)
{
    public double For(int active) => Math.Round(Base + Scale * Math.Log(PerCrew * active + Offset));
}

/// <summary>
/// The applicants' list: about <c>Target</c> names, fewer or more by the two margins; each stays some whole days
/// between the two bounds, and the list is made up again when any has left. One name in <c>SpecialNameOneIn</c> is
/// from the special lists.
/// </summary>
public sealed record ApplicantPolicy(int Target, int Fewer, int More, int LeastDays, int MostDays, double DaySeconds, int SpecialNameOneIn);

/// <summary>
/// First names to draw applicants from (the special lists may be absent) and, where a game's own crew comes with them,
/// its veterans' names, in the settings' order, and its last name.
/// </summary>
public sealed record CrewNames(IReadOnlyList<string> Male, IReadOnlyList<string> Female,
    IReadOnlyList<string>? SpecialMale = null, IReadOnlyList<string>? SpecialFemale = null,
    IReadOnlyList<string>? Veterans = null, string? LastName = null);

/// <summary>
/// The crew rules' data, from its own file: taken out, there is no crew system. Experience is KSP1's: for each body,
/// the best thing done there, worth the body's recovery value times the kind's factor (one table at home, one
/// away); <c>LevelExperience</c> is what each level asks for.
/// </summary>
public sealed record CrewSettings(
    IReadOnlyList<TraitDefinition> Traits, IReadOnlyList<Kerbal> Veterans, CrewNames Names, string LastName,
    HireCost Hire, ApplicantPolicy Applicants, IReadOnlyList<double> LevelExperience,
    IReadOnlyDictionary<string, double> HomeExperience, IReadOnlyDictionary<string, double> AwayExperience,
    double RecoveryReputation, double DeathReputation, double RespawnSeconds, bool MissingRespawn = true, bool ImmediateLevelUp = false)
{
    public static readonly CrewSettings None = new([], [], new([], []), "", new(0, 0, 0, 1), new(0, 0, 0, 0, 0, 1, 0), [],
        new Dictionary<string, double>(), new Dictionary<string, double>(), 0, 0, 0);

    [JsonIgnore] public bool Enabled => Traits.Count > 0;

    public string TitleOf(string trait) => Traits.FirstOrDefault(t => t.Id == trait)?.Title ?? trait;

    /// <summary>These settings with other names (a fuller list from elsewhere): first names, and the veterans' and the last name where it has them.</summary>
    public CrewSettings WithNames(CrewNames names) => this with
    {
        Names = names,
        LastName = names.LastName ?? LastName,
        Veterans = names.Veterans?.Count == Veterans.Count ? [.. Veterans.Zip(names.Veterans, (k, name) => k with { Name = name })] : Veterans,
    };

    /// <summary>Throws <see cref="ContentException"/> when the text is not crew settings this version can use.</summary>
    public static CrewSettings Load(string json)
    {
        CrewSettings? settings;
        try { settings = JsonSerializer.Deserialize<CrewSettings>(json, CampaignContent.JsonOptions); }
        catch (JsonException e) { throw new ContentException("Crew settings are not valid JSON for this version: " + e.Message); }
        if (settings is null) throw new ContentException("Crew settings are empty.");
        if (settings.Problems().FirstOrDefault() is { } problem) throw new ContentException("Crew settings: " + problem);
        return settings;
    }

    /// <summary>Throws <see cref="ContentException"/> when the text is not a list of names.</summary>
    public static CrewNames LoadNames(string json)
    {
        try
        {
            var names = JsonSerializer.Deserialize<CrewNames>(json, CampaignContent.JsonOptions);
            if (names is { Male.Count: > 0, Female.Count: > 0 }) return names;
        }
        catch (JsonException e) { throw new ContentException("Crew names are not valid JSON for this version: " + e.Message); }
        throw new ContentException("Crew names need both lists.");
    }

    public IEnumerable<string> Problems()
    {
        static bool Amount(double value) => double.IsFinite(value) && value >= 0;
        static bool Share(double value) => value is >= 0 and <= 1;
        if (Traits.Count == 0 || Traits.Any(t => string.IsNullOrWhiteSpace(t.Id)) || Traits.Select(t => t.Id).Distinct().Count() != Traits.Count)
            yield return "needs traits, each with its own id.";
        foreach (var v in Veterans)
            if (string.IsNullOrWhiteSpace(v.Name) || Traits.All(t => t.Id != v.Trait) || !Share(v.Courage) || !Share(v.Stupidity))
                yield return $"veteran '{v.Name}' needs a name, a known trait, and courage and stupidity from 0 to 1.";
        if (Veterans.Select(v => v.Name).Distinct().Count() != Veterans.Count) yield return "two veterans share a name.";
        if (Names.Male.Count == 0 || Names.Female.Count == 0) yield return "needs first names of both kinds.";
        if (!Amount(Hire.Base) || !Amount(Hire.Scale) || !Amount(Hire.PerCrew) || !(Hire.Offset > 0)) yield return "the hire cost needs amounts, and an offset above zero.";
        if (Applicants is not { Target: > 0, Fewer: >= 0, More: >= 0, LeastDays: > 0, DaySeconds: > 0, SpecialNameOneIn: >= 0 }
            || Applicants.Fewer >= Applicants.Target || Applicants.MostDays < Applicants.LeastDays)
            yield return "the applicants' list needs a size above its lower margin and a stay of a day or more.";
        if (LevelExperience.Count == 0 || LevelExperience.Any(x => !(x > 0)) || LevelExperience.Zip(LevelExperience.Skip(1)).Any(p => p.Second <= p.First))
            yield return "levels need rising experience.";
        if (HomeExperience.Values.Concat(AwayExperience.Values).Any(x => !Amount(x))) yield return "an experience factor is not an amount.";
        if (!Amount(RecoveryReputation) || !Amount(DeathReputation) || !Amount(RespawnSeconds)) yield return "reputation and the respawn time are amounts.";
    }
}
