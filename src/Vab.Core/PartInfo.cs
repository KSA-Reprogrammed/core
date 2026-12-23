using System.Text.Json;

namespace Vab.Core;

/// <summary>
/// What the editor can say about a part and find it by. The game itself only knows a part's name and what its
/// modules do; the rest comes from part-info.json files that mods ship (for ported KSP parts,
/// tools/port_ksp_parts.py writes them), or is worked out from the game's own data for parts without one.
/// </summary>
public sealed record PartInfo
{
    public required string Id { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    /// <summary>Where the part comes from, for people: "Squad", "Bluedog DB", "KSA".</summary>
    public string Mod { get; init; } = "";
    /// <summary>A finer sort within the editor's category ("Relay", "Dish"), or empty.</summary>
    public string Subcategory { get; init; } = "";
    /// <summary>Where the sub-category stands among the others: lower comes first.</summary>
    public int SubcategoryOrder { get; init; }
    /// <summary>What it attaches to: diameters as "1 m", shapes as "Mk2", "Surface".</summary>
    public IReadOnlyList<string> Sizes { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public double MassKg { get; init; }
    public double Cost { get; init; }
    /// <summary>The tech node that unlocks it, by title, and that node's science cost (how late it comes).</summary>
    public string Tech { get; init; } = "";
    public double TechCost { get; init; }
    /// <summary>Further lines for the part's card, each a name and a value.</summary>
    public IReadOnlyList<string[]> Stats { get; init; } = [];

    /// <summary>Reads one part-info.json: a list of parts. A file that cannot be read is no parts, with the reason.</summary>
    public static IReadOnlyList<PartInfo> Read(string json, out string error)
    {
        error = "";
        try
        {
            return JsonSerializer.Deserialize<List<PartInfo>>(json)?.Where(p => p is { Id.Length: > 0 }).ToList() ?? [];
        }
        catch (JsonException e)
        {
            error = e.Message;
            return [];
        }
    }
}
