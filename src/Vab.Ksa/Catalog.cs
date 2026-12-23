using System.Globalization;
using KSA;
using Vab.Core;

namespace Vab.Ksa;

/// <summary>
/// What is known about every part: read from the part-info.json files there are (<see cref="ModFolders.PartInfo"/>), and for a part none of them describes, worked out from the game's own data.
/// </summary>
internal static class Catalog
{
    private static readonly Dictionary<string, PartInfo> Known = new(StringComparer.Ordinal);
    private static readonly Dictionary<PartTemplate, PartInfo> ByTemplate = [];

    internal static int Described => Known.Count;
    internal static int Files { get; private set; }

    internal static void Load()
    {
        foreach (string file in ModFolders.PartInfo())
        {
            var parts = PartInfo.Read(File.ReadAllText(file), out string error);
            if (error.Length > 0) Log.Error($"{file} is not a part-info file: {error}");
            foreach (var part in parts) Known[part.Id] = part;
            Files++;
        }
    }

    internal static PartInfo Of(PartTemplate template)
    {
        if (ByTemplate.TryGetValue(template, out var info)) return info;
        string title = template.DisplayName is { Length: > 0 } name ? name : template.Id;
        // The sizes the game itself gives a part count where a file names none (and for every part without a file).
        string[] diameters = [.. template.Diameters.Select(d => ((double)d).ToString("0.##", CultureInfo.InvariantCulture) + " m").Distinct()];
        if (Known.TryGetValue(template.Id, out var known))
            info = known with { Title = known.Title.Length > 0 ? known.Title : title, Sizes = known.Sizes.Count > 0 ? known.Sizes : diameters };
        else if (template.HasVariants && template.VariantHead != template && Known.TryGetValue(template.VariantHead.Id, out var head))
            info = head with { Id = template.Id, Title = title, Sizes = diameters.Length > 0 ? diameters : head.Sizes };
        else
            info = new PartInfo { Id = template.Id, Title = title, Mod = template.Mod?.Name is { Length: > 0 } mod && mod != "Core" ? mod : "KSA", Sizes = diameters };
        return ByTemplate[template] = info;
    }
}
