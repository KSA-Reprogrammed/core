using System.Text.Json;

namespace Vab.Core;

/// <summary>What the editor remembers between sessions: favourite parts, the parts used last, the chosen order.</summary>
public sealed class VabState
{
    public const int RecentCount = 12;

    public HashSet<string> Favourites { get; init; } = [];
    /// <summary>Most recent first.</summary>
    public List<string> Recent { get; init; } = [];
    public PartSort Sort { get; set; }
    public bool Descending { get; set; }
    /// <summary>Side of a part's thumbnail, in pixels before the game's interface scale.</summary>
    public int ThumbnailSize { get; set; } = 96;
    public int Columns { get; set; } = 4;
    /// <summary>Where the part list stands across the screen: 0 at the left edge, 1 against the middle; negative
    /// lets the editor choose (the left edge, moved in on screens wider than 21:9).</summary>
    public double Place { get; set; } = -1;
    /// <summary>The look of the editor's part list, by its name; the first there is when empty or unknown.</summary>
    public string Look { get; set; } = "";
    /// <summary>A craft's description, by its name: KSP keeps one in the craft file, KSA's vehicles have none.</summary>
    public Dictionary<string, string> Descriptions { get; init; } = [];
    /// <summary>Sub-categories folded shut.</summary>
    public HashSet<string> Folded { get; init; } = [];

    /// <summary>Returns whether the part is a favourite now.</summary>
    public bool ToggleFavourite(string id)
    {
        if (Favourites.Remove(id)) return false;
        Favourites.Add(id);
        return true;
    }

    public void Used(string id)
    {
        Recent.Remove(id);
        Recent.Insert(0, id);
        if (Recent.Count > RecentCount) Recent.RemoveRange(RecentCount, Recent.Count - RecentCount);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>A file that is missing or damaged is a fresh start, never an error for the player.</summary>
    public static VabState FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<VabState>(json, Options) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
}
