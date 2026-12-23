using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Campaign.Core.Colonies;

/// <summary>What each colonist uses up, kg a day, and how many hours without it kill.</summary>
public sealed record Need(string Resource, double PerDay, double DeadHours);

/// <summary>
/// A kind of building, as data. Amounts are kg, rates kg a day at full rate; <paramref name="Power"/> is what it
/// gives (above 0) or draws, in kW. <paramref name="Mined"/> names the output taken from the ground: the colony's
/// deposit of it (0 to 1) scales that output.
/// </summary>
public sealed record BuildingType(string Id, string Name, double BuildDays = 0, double Power = 0, int Housing = 0, string? Mined = null,
    IReadOnlyDictionary<string, double>? Cost = null, IReadOnlyDictionary<string, double>? Storage = null,
    IReadOnlyDictionary<string, double>? In = null, IReadOnlyDictionary<string, double>? Out = null,
    string? Model = null, double Footprint = 0, bool Level = false, bool LaunchSite = false, IReadOnlyList<BuildingVariant>? Variants = null)
{
    /// <summary>
    /// This kind as one of its variants: the variant's figures where it gives them, the kind's elsewhere. No such
    /// variant (or none asked for): the first, so a building saved before its kind had variants keeps a look.
    /// </summary>
    public BuildingType As(string? variant)
    {
        if (Variants is not { Count: > 0 }) return this;
        var v = Variants.FirstOrDefault(x => x.Id == variant) ?? Variants[0];
        return this with
        {
            Model = v.Model ?? Model, Footprint = v.Footprint ?? Footprint, BuildDays = v.BuildDays ?? BuildDays, Power = v.Power ?? Power,
            Housing = v.Housing ?? Housing, Cost = v.Cost ?? Cost, Storage = v.Storage ?? Storage, In = v.In ?? In, Out = v.Out ?? Out,
        };
    }
}

/// <summary>
/// One look a kind of building can be built in: its model and the ground it takes, and, where it gives them,
/// figures of its own in place of its kind's (null: the kind's). The player picks one when putting a building down.
/// </summary>
public sealed record BuildingVariant(string Id, string Name, string? Model = null, double? Footprint = null, double? BuildDays = null, double? Power = null,
    int? Housing = null, IReadOnlyDictionary<string, double>? Cost = null, IReadOnlyDictionary<string, double>? Storage = null,
    IReadOnlyDictionary<string, double>? In = null, IReadOnlyDictionary<string, double>? Out = null);

/// <summary>
/// What founding a colony takes: this many builders aboard the landed vessel, these materials from its tanks
/// (kg), this long to build the core, at a place within reach of the vessel (m). What is left of the materials
/// once the core is built is its kit: the first stock to build with (kg).
/// </summary>
public sealed record Founding(int Builders = 0, IReadOnlyDictionary<string, double>? Cost = null, double BuildDays = 0, double Reach = 1000,
    IReadOnlyDictionary<string, double>? Kit = null);

/// <summary>
/// The colony rules' data, from its own file (content/colonies/colonies.json). None: no colonies.
/// <see cref="Founding"/> absent: a colony is founded at once, by anyone, for nothing.
/// </summary>
public sealed record ColonySettings(double DaySeconds, string Core, IReadOnlyList<Need> Needs, IReadOnlyList<BuildingType> Buildings, Founding? Founding = null)
{
    public static readonly ColonySettings None = new(86400, "", [], []);

    [JsonIgnore] public bool Enabled => Buildings.Count > 0;

    public BuildingType? Find(string id) => Buildings.FirstOrDefault(b => b.Id == id);

    /// <summary>What a building of a colony is: its kind as the variant it was built in.</summary>
    public BuildingType? Kind(Building building) => Find(building.Type)?.As(building.Variant);

    /// <summary>Throws <see cref="ContentException"/> when the text is not colony settings this version can use.</summary>
    public static ColonySettings Load(string json)
    {
        ColonySettings? settings;
        try { settings = JsonSerializer.Deserialize<ColonySettings>(json, CampaignContent.JsonOptions); }
        catch (JsonException e) { throw new ContentException("Colony settings are not valid JSON for this version: " + e.Message); }
        if (settings is null) throw new ContentException("Colony settings are empty.");
        if (settings.Problems().FirstOrDefault() is { } problem) throw new ContentException("Colony settings: " + problem);
        return settings;
    }

    public IEnumerable<string> Problems()
    {
        static bool Amounts(IReadOnlyDictionary<string, double>? amounts) => amounts is null || amounts.All(a => a.Key.Length > 0 && double.IsFinite(a.Value) && a.Value >= 0);
        if (!(DaySeconds > 0)) yield return "a day needs a length.";
        if (Buildings.Select(b => b.Id).Distinct().Count() != Buildings.Count || Buildings.Any(b => string.IsNullOrWhiteSpace(b.Id) || string.IsNullOrWhiteSpace(b.Name)))
            yield return "each building needs its own id and a name.";
        if (Find(Core) is not { BuildDays: 0 }) yield return "the core must be one of the buildings, with no build time of its own (founding gives it).";
        foreach (var b in Buildings)
            if (!(b.BuildDays >= 0) || !double.IsFinite(b.Power) || b.Housing < 0 || !(b.Footprint >= 0) || !Amounts(b.Cost) || !Amounts(b.Storage) || !Amounts(b.In) || !Amounts(b.Out)
                || (b.Mined is not null && b.Out?.ContainsKey(b.Mined) != true))
                yield return $"building '{b.Id}' has a figure that cannot be.";
        foreach (var b in Buildings)
            if (b.Variants is { } variants && (variants.Select(v => v.Id).Distinct().Count() != variants.Count
                || variants.Any(v => string.IsNullOrWhiteSpace(v.Id) || string.IsNullOrWhiteSpace(v.Name) || variants.Select(v => b.As(v.Id)).Any(k => k.Footprint < 0 || k.BuildDays < 0
                    || k.Housing < 0 || !double.IsFinite(k.Power) || !Amounts(k.Cost) || !Amounts(k.Storage) || !Amounts(k.In) || !Amounts(k.Out)))))
                yield return $"building '{b.Id}' needs each variant with its own id, a name and figures that can be.";
        if (Founding is { } f && (f.Builders < 0 || !(f.BuildDays >= 0) || !(f.Reach >= 0) || !Amounts(f.Cost) || !Amounts(f.Kit))) yield return "founding has a figure that cannot be.";
        if (Needs.Any(n => n.Resource.Length == 0 || !(n.PerDay > 0) || !(n.DeadHours > 0)) || Needs.Select(n => n.Resource).Distinct().Count() != Needs.Count)
            yield return "each need wants a resource of its own, a rate and a time.";
    }
}

/// <summary>
/// A building of a colony: its kind, when it is (or was) finished, in universe seconds, and where it stands, in
/// metres east and north of the core (0, 0 for one that takes no ground of its own); the variant of its kind it was
/// built in (null: its kind's first).
/// </summary>
public sealed record Building(string Type, double Ready, double East = 0, double North = 0, string? Variant = null);

/// <summary>A line of a colony's story.</summary>
public sealed record LogLine(double At, string Text);

/// <summary>
/// A colony. Its stocks are exact at <paramref name="Clock"/>; between events everything moves at steady rates, so
/// it is brought up to date by sums, not by ticking (<see cref="ColonyRules.Advance"/>). Its colonists are the crew
/// members berthed there (<see cref="Berth"/>): the roster is the only list of them.
/// </summary>
/// <param name="Deposits">How rich the ground is here in what can be mined, 0 to 1 a resource.</param>
/// <param name="Deprived">Seconds the colonists have gone short of each need, running.</param>
public sealed record Colony(string Id, string Name, string Body, double Latitude, double Longitude, double Founded, double Clock,
    ImmutableArray<Building> Buildings, ImmutableSortedDictionary<string, double> Stocks, ImmutableSortedDictionary<string, double> Deposits,
    ImmutableSortedDictionary<string, double> Deprived, ImmutableArray<LogLine> Log)
{
    /// <summary>The most lines of its story a colony keeps.</summary>
    public const int LongestLog = 60;

    /// <summary>What a crew member's vessel reads while living at a colony: this, then the colony's id.</summary>
    public const string Berths = "colony:";

    /// <summary>What a crew member's vessel reads while living here.</summary>
    [JsonIgnore] public string Berth => Berths + Id;

    public double Stock(string resource) => Stocks.GetValueOrDefault(resource);

    public Colony Note(double at, string text) => this with { Log = [.. Log.TakeLast(LongestLog - 1), new LogLine(at, text)] };
}

/// <summary>The colonies of a campaign, oldest first.</summary>
public sealed record ColonyBook(ImmutableArray<Colony> Colonies)
{
    /// <summary>The most colonies a campaign keeps.</summary>
    public const int Most = 32;

    public static readonly ColonyBook Empty = new([]);

    public Colony? Find(string id) => Colonies.FirstOrDefault(c => c.Id == id);

    public ColonyBook With(Colony colony) => new(Find(colony.Id) is { } old ? Colonies.Replace(old, colony) : Colonies.Add(colony));
}

/// <summary>The colonies' place in a save: one element, absent while there is none.</summary>
public static class ColonySave
{
    public static JsonElement? Encode(ColonyBook book) =>
        book.Colonies.IsDefaultOrEmpty ? null : JsonSerializer.SerializeToElement(book, CampaignContent.JsonOptions);

    /// <summary>Throws <see cref="SaveException"/> when the element is not colonies this version can read.</summary>
    public static ColonyBook Decode(JsonElement? element)
    {
        if (element is not { ValueKind: not JsonValueKind.Null } json) return ColonyBook.Empty;
        ColonyBook book;
        try { book = json.Deserialize<ColonyBook>(CampaignContent.JsonOptions) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new SaveException("The save's colonies cannot be read: " + e.Message); }

        static bool Amounts(ImmutableSortedDictionary<string, double>? amounts) => amounts is not null && amounts.All(a => a.Key.Length > 0 && double.IsFinite(a.Value) && a.Value >= 0);
        bool sound = !book.Colonies.IsDefault && book.Colonies.Length <= ColonyBook.Most
            && book.Colonies.All(c => c is { Id.Length: > 0, Name: not null, Body.Length: > 0, Buildings.IsDefault: false, Log.IsDefault: false }
                && c.Latitude is >= -90 and <= 90 && c.Longitude is >= -180 and <= 180 && double.IsFinite(c.Founded) && double.IsFinite(c.Clock)
                && Amounts(c.Stocks) && Amounts(c.Deposits) && Amounts(c.Deprived) && c.Log.Length <= Colony.LongestLog
                && c.Buildings.All(b => b is { Type.Length: > 0 } && double.IsFinite(b.Ready) && double.IsFinite(b.East) && double.IsFinite(b.North)) && c.Log.All(l => l is { Text: not null } && double.IsFinite(l.At)))
            && book.Colonies.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() == book.Colonies.Length;
        if (!sound) throw new SaveException("The save's colonies are damaged.");
        return book;
    }
}
