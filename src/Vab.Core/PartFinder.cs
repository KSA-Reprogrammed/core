using System.Globalization;

namespace Vab.Core;

public enum PartSort { Default, Name, Mass, Size, Cost, Tech, Mod }

/// <summary>What the player asked the part list to show.</summary>
public sealed record PartQuery
{
    public string Text { get; init; } = "";
    public string Subcategory { get; init; } = "";
    /// <summary>Any of these sizes; none means every size.</summary>
    public IReadOnlySet<string> Sizes { get; init; } = new HashSet<string>();
    public string Mod { get; init; } = "";
    public bool FavouritesOnly { get; init; }
    public PartSort Sort { get; init; }
    public bool Descending { get; init; }

    /// <summary>True when anything but the order narrows the list.</summary>
    public bool Narrows => Text.Trim().Length > 0 || Subcategory.Length > 0 || Sizes.Count > 0 || Mod.Length > 0 || FavouritesOnly;
}

/// <summary>What a set of parts offers to filter by, each with how many parts have it.</summary>
public sealed record PartFacets(IReadOnlyList<(string Name, int Count)> Subcategories, IReadOnlyList<(string Name, int Count)> Sizes,
    IReadOnlyList<(string Name, int Count)> Mods);

/// <summary>Search, filters and order of the editor's part list. Pure: no game types.</summary>
public static class PartFinder
{
    /// <summary>
    /// The parts a query shows, as positions in <paramref name="parts"/>, in the order to show them.
    /// With search text and no chosen order, the best matches come first; otherwise parts keep the order given.
    /// </summary>
    public static List<int> Find(IReadOnlyList<PartInfo> parts, PartQuery query, IReadOnlySet<string> favourites)
    {
        string[] words = Words(query.Text);
        var found = new List<(int Position, int Rank)>();
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (query.FavouritesOnly && !favourites.Contains(part.Id)) continue;
            if (query.Subcategory.Length > 0 && !Same(part.Subcategory, query.Subcategory)) continue;
            if (query.Mod.Length > 0 && !Same(part.Mod, query.Mod)) continue;
            if (query.Sizes.Count > 0 && !part.Sizes.Any(query.Sizes.Contains)) continue;
            int rank = 0;
            bool matches = true;
            foreach (string word in words)
            {
                int best = Rank(part, word);
                if (best < 0) { matches = false; break; }
                rank += best;
            }
            if (matches) found.Add((i, rank));
        }

        Comparison<(int Position, int Rank)> order = query.Sort switch
        {
            PartSort.Name => (a, b) => string.Compare(parts[a.Position].Title, parts[b.Position].Title, StringComparison.OrdinalIgnoreCase),
            PartSort.Mass => (a, b) => parts[a.Position].MassKg.CompareTo(parts[b.Position].MassKg),
            PartSort.Size => (a, b) => SizeOrder(parts[a.Position]).CompareTo(SizeOrder(parts[b.Position])),
            PartSort.Cost => (a, b) => parts[a.Position].Cost.CompareTo(parts[b.Position].Cost),
            PartSort.Tech => (a, b) => parts[a.Position].TechCost.CompareTo(parts[b.Position].TechCost),
            PartSort.Mod => (a, b) => string.Compare(parts[a.Position].Mod, parts[b.Position].Mod, StringComparison.OrdinalIgnoreCase),
            _ => words.Length > 0 ? (a, b) => a.Rank.CompareTo(b.Rank) : (_, _) => 0,
        };
        int direction = query.Descending && query.Sort != PartSort.Default ? -1 : 1;
        // Equal parts keep the order they came in, whichever way the list runs.
        found.Sort((a, b) => order(a, b) is var c and not 0 ? c * direction : a.Position.CompareTo(b.Position));
        return found.ConvertAll(f => f.Position);
    }

    /// <summary>
    /// The parts to show (positions in <paramref name="parts"/>, as <see cref="Find"/> gives them) gathered by
    /// sub-category: groups in the sub-categories' own order, the parts of each in the order given. Parts filed
    /// under nothing come last, under an empty name.
    /// </summary>
    public static List<(string Name, List<int> Positions)> Groups(IReadOnlyList<PartInfo> parts, IEnumerable<int> positions)
    {
        var groups = new Dictionary<string, (int Place, List<int> Positions)>(StringComparer.OrdinalIgnoreCase);
        foreach (int position in positions)
        {
            var part = parts[position];
            int place = part.Subcategory.Length == 0 ? int.MaxValue : part.SubcategoryOrder;
            if (!groups.TryGetValue(part.Subcategory, out var group)) groups[part.Subcategory] = group = (place, []);
            else if (place < group.Place) groups[part.Subcategory] = group = (place, group.Positions);
            group.Positions.Add(position);
        }
        return [.. groups.OrderBy(g => g.Value.Place).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Value.Positions))];
    }

    /// <summary>What these parts can be narrowed by. Sub-categories in their own order, sizes from small to large with
    /// shapes after, mods by name.</summary>
    public static PartFacets Facets(IEnumerable<PartInfo> parts)
    {
        var subcategories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var places = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sizes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var mods = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            if (part.Subcategory.Length > 0)
            {
                subcategories[part.Subcategory] = subcategories.GetValueOrDefault(part.Subcategory) + 1;
                places[part.Subcategory] = Math.Min(places.GetValueOrDefault(part.Subcategory, int.MaxValue), part.SubcategoryOrder);
            }
            if (part.Mod.Length > 0) mods[part.Mod] = mods.GetValueOrDefault(part.Mod) + 1;
            foreach (string size in part.Sizes.Distinct(StringComparer.OrdinalIgnoreCase)) sizes[size] = sizes.GetValueOrDefault(size) + 1;
        }
        static IReadOnlyList<(string, int)> Listed(Dictionary<string, int> counts, Func<string, IComparable> key) =>
            counts.OrderBy(c => key(c.Key)).ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => (c.Key, c.Value)).ToList();
        return new(Listed(subcategories, name => places[name]), Listed(sizes, name => SizeOrder(name)), Listed(mods, name => name.ToLowerInvariant()));
    }

    /// <summary>Where a size stands from small to large: diameters by their metres, shapes ("Mk2", "Surface") after them.</summary>
    public static double SizeOrder(string size) =>
        double.TryParse(size.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double metres) ? metres : double.MaxValue;

    private static double SizeOrder(PartInfo part) => part.Sizes.Count == 0 ? double.MaxValue : part.Sizes.Min(SizeOrder);

    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>How well one typed word fits a part: 0 starts a word of its title, 1 is in its title, 2 in what it is filed
    /// under, 3 only in its description; -1 not at all.</summary>
    private static int Rank(PartInfo part, string word)
    {
        int at = part.Title.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        while (at > 0 && char.IsLetterOrDigit(part.Title[at - 1])) at = part.Title.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase);
        if (at >= 0) return 0;
        if (part.Title.Contains(word, StringComparison.OrdinalIgnoreCase)) return 1;
        if (part.Tags.Any(tag => tag.Contains(word, StringComparison.OrdinalIgnoreCase)) || Has(part.Subcategory) || Has(part.Manufacturer)
            || Has(part.Mod) || Has(part.Id) || part.Sizes.Any(Has) || Has(part.Tech)) return 2;
        return Has(part.Description) ? 3 : -1;

        bool Has(string text) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
    }
}
