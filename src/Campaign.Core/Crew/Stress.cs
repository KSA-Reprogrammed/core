using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core.Crew;

/// <summary>
/// Kerbalism's stress, from its own file (content/crew/stress.json): the install's "stress" rule and comforts.
/// <c>PerSecond</c> is the rise in ideal quarters (1 is a breakdown); living space below <c>SpacePerCrew</c> m3 a
/// head, missing comforts and unpressurized quarters multiply it. <c>BreakdownsPerYear</c> is the save's breakdown
/// rate (0: only the threshold one). Take the file out and nobody is stressed.
/// </summary>
public sealed record StressSettings(
    double PerSecond, double Variance, double Warning, double Danger, double Breakdown, double ExperienceBonus,
    double SpacePerCrew, double LeastSpace, double Unpressurized, double PressurizedShare,
    double ComfortBase, IReadOnlyDictionary<string, double> Comforts,
    double BreakdownsPerYear, double YearSeconds, double BreakdownReputation, double ValveLoss)
{
    public static readonly StressSettings None = new(0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, new Dictionary<string, double>(), 0, 1, 0, 0);

    [JsonIgnore] public bool Enabled => PerSecond > 0;

    /// <summary>Throws <see cref="ContentException"/> when the text is not stress settings this version can use.</summary>
    public static StressSettings Load(string json)
    {
        StressSettings? settings;
        try { settings = JsonSerializer.Deserialize<StressSettings>(json, CampaignContent.JsonOptions); }
        catch (JsonException e) { throw new ContentException("Stress settings are not valid JSON for this version: " + e.Message); }
        if (settings is null) throw new ContentException("Stress settings are empty.");
        if (settings.Problems().FirstOrDefault() is { } problem) throw new ContentException("Stress settings: " + problem);
        return settings;
    }

    public IEnumerable<string> Problems()
    {
        static bool Amount(double x) => double.IsFinite(x) && x >= 0;
        if (!(PerSecond > 0) || !double.IsFinite(PerSecond)) yield return "needs a rise per second above 0.";
        if (Variance is < 0 or >= 1) yield return "variance runs from 0 to under 1.";
        if (!(Warning > 0 && Danger > Warning && Breakdown > Danger) || !double.IsFinite(Breakdown)) yield return "thresholds must rise: warning, danger, breakdown.";
        if (!(SpacePerCrew > 0) || LeastSpace is <= 0 or > 1) yield return "living space needs room a head above 0 and a floor from 0 to 1.";
        if (!(Unpressurized >= 1) || PressurizedShare is < 0 or > 1) yield return "the unpressurized factor is 1 or more, the pressurized share 0 to 1.";
        if (ComfortBase is <= 0 or > 1 || Comforts.Values.Any(v => !Amount(v))) yield return "comforts need a base from 0 to 1 and amounts.";
        if (!Amount(ExperienceBonus) || !Amount(BreakdownsPerYear) || !(YearSeconds > 0) || !Amount(BreakdownReputation) || ValveLoss is < 0 or > 1)
            yield return "experience bonus, breakdowns a year, year, reputation and valve loss must be amounts (loss 0 to 1).";
    }
}

/// <summary>
/// A crew member's stress: <c>Level</c> (Kerbalism's "problem"; warning, danger and breakdown thresholds),
/// <c>Hazard</c> run up towards the next breakdown, <c>Breakdowns</c> had, and the universe time it holds for.
/// </summary>
public sealed record StressState(double Level, double Hazard, int Breakdowns, double At);

/// <summary>
/// Where a crew lives, as stress sees it: heads, habitable m3, the share of it pressurized, landed, linked home,
/// and the comforts its parts give (Kerbalism's names: "exercise", "panorama", "plants", "firm-ground" ...).
/// </summary>
public sealed record Quarters(int Crew, double Volume, double Pressurized, bool Landed, bool Linked, IReadOnlyCollection<string> Comforts);

/// <summary>What sets one crew member apart: courage and stupidity (0 to 1), and experience level (0 for none).</summary>
public readonly record struct Temper(double Courage, double Stupidity, int Level);

public enum StressEvent { Warning, Danger, Breakdown }

/// <summary>Something stress did, and when.</summary>
public readonly record struct StressHappening(double At, StressEvent Kind);

/// <summary>
/// Kerbalism's stress rule (Profile/Rule.cs, Modifiers.cs, Comfort.cs), solved exactly over any span. Within a span
/// the rate is steady, so the level rises in a straight line and the breakdown hazard is integrated in closed form:
/// one long warp step gives what many short ones would. Breakdowns are not dice thrown each step (Kerbalism's
/// chance then depends on the step) but a hazard run up to a threshold drawn from the name: same odds, same story
/// on every replay, and known in advance so warp can stop on one.
/// </summary>
public static class StressRules
{
    public const string FirmGround = "firm-ground", NotAlone = "not-alone", CallHome = "call-home";

    /// <summary>Kerbalism's living space: habitable m3 a head against the ideal, from the floor to 1.</summary>
    public static double LivingSpace(StressSettings s, Quarters q) => Math.Clamp(q.Volume / Math.Max(1, q.Crew) / s.SpacePerCrew, s.LeastSpace, 1);

    /// <summary>The comforts in force: the parts' own, firm ground when landed, company, a link home.</summary>
    public static IEnumerable<string> ComfortsOf(Quarters q)
    {
        var all = new SortedSet<string>(q.Comforts, StringComparer.Ordinal);
        if (q.Landed) all.Add(FirmGround);
        if (q.Crew > 1) all.Add(NotAlone);
        if (q.Linked) all.Add(CallHome);
        return all;
    }

    /// <summary>Kerbalism's comfort factor: the base and each comfort in force, at most 1.</summary>
    public static double Comfort(StressSettings s, Quarters q) =>
        Math.Clamp(s.ComfortBase + ComfortsOf(q).Sum(c => s.Comforts.GetValueOrDefault(c)), s.ComfortBase, 1);

    /// <summary>How much faster than ideal these quarters stress anyone: pressure, living space and comfort.</summary>
    public static double Factor(StressSettings s, Quarters q) =>
        (q.Pressurized >= s.PressurizedShare ? 1 : s.Unpressurized) / (LivingSpace(s, q) * Comfort(s, q));

    /// <summary>Level a second for this crew member in these quarters.</summary>
    public static double Rate(StressSettings s, Quarters q, Temper t) =>
        s.PerSecond * Factor(s, q) * (1 + s.Variance * Individual(t)) / (1 + s.ExperienceBonus * Math.Max(0, t.Level));

    /// <summary>
    /// Kerbalism's per-kerbal constant for this rule, -1 to 1: its FNV-1a hash of the rule's name, courage and
    /// stupidity (Rule.BaseVariance), so two with the same temper take stress alike.
    /// </summary>
    public static double Individual(Temper t) =>
        Hash32("stress" + ((float)t.Courage).ToString("G7", CultureInfo.InvariantCulture) + ((float)t.Stupidity).ToString("G7", CultureInfo.InvariantCulture))
        / (double)uint.MaxValue * 2 - 1;

    /// <summary>Kerbalism's breakdown chance (Rule.cs) as a hazard a second: the yearly rate, by stress up to the warning level, and by stupidity.</summary>
    public static double Hazard(StressSettings s, double level, double stupidity) =>
        HazardScale(s, stupidity) * Math.Clamp(level / s.Warning, 0, 1);

    private static double HazardScale(StressSettings s, double stupidity) => s.BreakdownsPerYear / s.YearSeconds * (stupidity * 0.6 + 0.4);

    /// <summary>The hazard at which this crew member's next breakdown comes: an exponential draw from the name and the breakdowns so far.</summary>
    public static double Draw(string name, int breakdowns) => -Math.Log(1 - Hash32(name + "#" + breakdowns.ToString(CultureInfo.InvariantCulture)) / 4294967296.0);

    /// <summary>
    /// Stress brought up to <paramref name="until"/> at a steady <paramref name="rate"/>. A breakdown sets the level
    /// back as Kerbalism does: to between warning and danger at the threshold, a little up from a chance one.
    /// What happened on the way goes to <paramref name="happened"/>.
    /// </summary>
    public static StressState Advance(StressSettings s, StressState state, double rate, double stupidity, string name, double until,
        List<StressHappening>? happened = null)
    {
        double t = state.At, level = state.Level, hazard = state.Hazard;
        int count = state.Breakdowns;
        double scale = HazardScale(s, stupidity);
        for (int guard = 0; t < until && guard < 256; guard++)
        {
            double span = until - t;
            double next = level < s.Warning ? s.Warning : level < s.Danger ? s.Danger : s.Breakdown;
            double toNext = level >= next ? 0 : rate > 0 ? (next - level) / rate : double.PositiveInfinity;
            double segment = Math.Min(span, toNext);
            double toChance = TimeToHazard(level, rate, s.Warning, scale, Draw(name, count) - hazard);
            if (toChance <= segment)
            {
                t += toChance;
                level = level + rate * toChance + s.Warning * 0.05;
                (hazard, count) = (0, count + 1);
                happened?.Add(new(t, StressEvent.Breakdown));
                continue;
            }
            hazard += HazardOver(level, rate, s.Warning, scale, segment);
            level += rate * segment;
            t += segment;
            if (toNext > span) break;
            if (next == s.Breakdown)
            {
                (level, hazard, count) = ((s.Warning + s.Danger) / 2, 0, count + 1);
                happened?.Add(new(t, StressEvent.Breakdown));
            }
            else happened?.Add(new(t, next == s.Warning ? StressEvent.Warning : StressEvent.Danger));
        }
        return new(level, hazard, count, Math.Max(state.At, until));
    }

    /// <summary>When the next danger crossing or breakdown comes at this rate, universe seconds; infinity for never.</summary>
    public static double NextStop(StressSettings s, StressState state, double rate, double stupidity, string name)
    {
        double toDanger = state.Level < s.Danger && rate > 0 ? (s.Danger - state.Level) / rate : double.PositiveInfinity;
        double toBreakdown = rate > 0 ? Math.Max(0, (s.Breakdown - state.Level) / rate) : double.PositiveInfinity;
        double toChance = TimeToHazard(state.Level, rate, s.Warning, HazardScale(s, stupidity), Draw(name, state.Breakdowns) - state.Hazard);
        return state.At + Math.Min(Math.Min(toDanger, toBreakdown), toChance);
    }

    /// <summary>Hazard run up over <paramref name="seconds"/> from <paramref name="level"/> rising at <paramref name="rate"/>.</summary>
    internal static double HazardOver(double level, double rate, double warning, double scale, double seconds)
    {
        if (scale <= 0 || seconds <= 0) return 0;
        if (level >= warning) return scale * seconds;
        double below = rate > 0 ? (warning - level) / rate : double.PositiveInfinity;
        double t = Math.Min(seconds, below);
        return scale * ((level * t + rate * t * t / 2) / warning + Math.Max(0, seconds - below));
    }

    /// <summary>Seconds until <paramref name="need"/> more hazard is run up; infinity for never.</summary>
    internal static double TimeToHazard(double level, double rate, double warning, double scale, double need)
    {
        if (need <= 0) return 0;
        if (scale <= 0) return double.PositiveInfinity;
        if (level >= warning) return need / scale;
        double below = rate > 0 ? (warning - level) / rate : double.PositiveInfinity;
        double reached = double.IsPositiveInfinity(below) ? double.PositiveInfinity : HazardOver(level, rate, warning, scale, below);
        if (need > reached) return below + (need - reached) / scale;
        // Below the warning level the hazard grows as level t + rate t^2 / 2 (times scale / warning).
        double area = need * warning / scale;
        if (rate <= 0) return level > 0 ? area / level : double.PositiveInfinity;
        return (Math.Sqrt(level * level + 2 * rate * area) - level) / rate;
    }

    /// <summary>
    /// Kerbalism's "fat finger" breakdown: every drive of these parts loses what it holds. Counted as a reset of the
    /// drive, so a vessel step computed before it cannot bring the data back.
    /// </summary>
    public static CampaignState LoseData(CampaignState state, IEnumerable<PartKey> parts)
    {
        var equipment = state.Equipment.ToBuilder();
        foreach (var key in parts)
            if (equipment.TryGetValue(key, out var part) && part.HoldsData)
                equipment[key] = part with { Drive = part.Drive.Clear(), Analysed = part.Analysed.Clear(), DriveResets = part.DriveResets + 1 };
        return state with { Equipment = equipment.ToImmutable() };
    }

    /// <summary>Kerbalism's Lib.Hash32: 32-bit FNV-1a over the UTF-16 units.</summary>
    public static uint Hash32(string text)
    {
        uint h = 2166136261u;
        foreach (char c in text) h = (h ^ c) * 16777619u;
        return h;
    }
}

/// <summary>Stress in a save: one level per crew member under way, absent while nobody is stressed.</summary>
public static class StressSave
{
    public static JsonElement? Encode(ImmutableSortedDictionary<string, StressState> stress) =>
        stress.IsEmpty ? null : JsonSerializer.SerializeToElement(stress, CampaignContent.JsonOptions);

    /// <summary>Throws <see cref="SaveException"/> when the element is not stress this version can read.</summary>
    public static ImmutableSortedDictionary<string, StressState> Decode(JsonElement? element)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return Empty;
        Dictionary<string, StressState>? read;
        try { read = json.Deserialize<Dictionary<string, StressState>>(CampaignContent.JsonOptions); }
        catch (JsonException e) { throw new SaveException("The save's stress cannot be read: " + e.Message); }
        if (read is null || read.Any(p => p.Key.Length == 0 || p.Value is null || !(p.Value.Level >= 0) || !(p.Value.Hazard >= 0)
            || p.Value.Breakdowns < 0 || !double.IsFinite(p.Value.At) || !double.IsFinite(p.Value.Level) || !double.IsFinite(p.Value.Hazard)))
            throw new SaveException("The save's stress is damaged.");
        return Empty.AddRange(read);
    }

    public static readonly ImmutableSortedDictionary<string, StressState> Empty = ImmutableSortedDictionary.Create<string, StressState>(StringComparer.Ordinal);
}
