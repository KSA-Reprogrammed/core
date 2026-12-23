using System.Globalization;
using System.Text.Json;
using Brutal.ImGuiApi;
using Core;
using KSA;

namespace Campaign.Ksa.UI.PartTips;

/// <summary>
/// What a tip can say about a part: its picture and the figures the game itself gives for it (mass, volume, power,
/// thrust: the lines of the editor's own tip), and what a part-info.json says of it (the rest).
/// </summary>
internal sealed record PartFacts(string Id, string Title, string Description, string Manufacturer, string Mod, double Cost,
    IReadOnlyList<string> Sizes, IReadOnlyList<(string Name, string Value)> Figures, IReadOnlyList<(string Name, string Value)> Stats, ImTextureRef? Picture)
{
    internal string Price => Cost <= 0 ? "" : Cost.ToString("#,0", CultureInfo.InvariantCulture);
    internal string Source => Manufacturer.Length > 0 && Manufacturer != Mod ? Manufacturer : Mod;
}

/// <summary>One look of the part tip. A look is added to <see cref="PartTip.Looks"/>; taking one out leaves the others.</summary>
internal interface IPartTip
{
    string Name { get; }
    /// <summary>What it draws with is there.</summary>
    bool Ready { get; }
    /// <summary>Draws the tip for a part beside a point, kept inside a screen of a width and height (all in the paint's units).</summary>
    void Draw(Paint p, PartFacts part, float x, float y, float width, float height);
}

/// <summary>
/// The tip over a part, wherever the campaign's screens list parts. A screen asks for it by the name of the look it
/// wants (<see cref="Show"/>) and draws it last (<see cref="Draw"/>); a look that is not ready gives way to the first
/// that is.
/// </summary>
internal static class PartTip
{
    internal static readonly IPartTip[] Looks = [new PartTipOurs(), new PartTipKsp(), new PartTipKsp("ZTheme", "ui-ztheme")];

    private static readonly Dictionary<string, PartFacts> Known = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, PartTemplate?> Templates = new(StringComparer.Ordinal);
    private static Dictionary<string, Described>? described;
    private static (string Part, string Look)? asked;
    /// <summary>Builds a part to read its figures, as the editor does for its own tip.</summary>
    private static readonly PartArchetypes Archetypes = new();

    /// <summary>A part as a part-info.json describes it (the editor mod reads the same files).</summary>
    private sealed record Described(string Id, string Title = "", string Description = "", string Manufacturer = "", string Mod = "",
        double MassKg = 0, double Cost = 0, string[]? Sizes = null, string[][]? Stats = null);

    /// <summary>A tip was asked for and is not drawn yet.</summary>
    internal static bool Asked => asked is not null;

    /// <summary>Asks for a part's tip this frame, in a look by its name.</summary>
    internal static void Show(string partId, string look) => asked = (partId, look);

    /// <summary>Draws the tip asked for since the last call, beside the pointer.</summary>
    internal static void Draw(Paint p, float width, float height)
    {
        if (asked is not var (part, name)) return;
        asked = null;
        var look = Looks.FirstOrDefault(l => l.Ready && l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Looks.FirstOrDefault(l => l.Ready);
        if (look is null) return;
        var face = Paint.Face;
        try { look.Draw(p, Facts(part), p.MouseX, p.MouseY, width, height); }
        finally { Paint.Face = face; }
    }

    internal static PartFacts Facts(string partId)
    {
        // The picture is asked for anew each time: the game frees every part's on closing its editor, and one kept
        // from before is then a freed handle, which crashes the game where it next draws.
        if (Known.TryGetValue(partId, out var facts)) return facts with { Picture = Picture(Templates[partId]) };
        described ??= Read();
        var template = Templates[partId] = CampaignRuntime.FindPart(partId);
        var own = described.GetValueOrDefault(partId);
        var head = template is { HasVariants: true } && template.VariantHead != template ? described.GetValueOrDefault(template.VariantHead.Id) : null;
        var said = own ?? head ?? new Described(partId);
        var figures = template is null ? [] : Figures(template);
        if (own is { MassKg: > 0 } && !figures.Exists(f => f.Name == "Mass"))
            figures.Insert(0, ("Mass", own.MassKg >= 1000 ? (own.MassKg / 1000).ToString("0.###", CultureInfo.InvariantCulture) + " t" : own.MassKg.ToString("0.#", CultureInfo.InvariantCulture) + " kg"));
        else if (own is null && said.MassKg > 0 && !figures.Exists(f => f.Name == "Mass"))
            figures.Insert(0, ("Mass", said.MassKg >= 1000 ? (said.MassKg / 1000).ToString("0.###", CultureInfo.InvariantCulture) + " t" : said.MassKg.ToString("0.#", CultureInfo.InvariantCulture) + " kg"));
        string title = own is { Title.Length: > 0 } ? own.Title
            : template is { DisplayName.Length: > 0 } ? template.DisplayName
            : said.Title.Length > 0 ? said.Title : TechGraph.Title(partId);
        string[] diameters = template is null ? [] : [.. template.Diameters.Select(d => ((double)d).ToString("0.##", CultureInfo.InvariantCulture) + " m").Distinct()];
        IReadOnlyList<string> sizes = own is { Sizes.Length: > 0 } ? own.Sizes : diameters.Length > 0 ? diameters : said.Sizes ?? [];
        var stats = (said.Stats ?? []).Where(s => s.Length == 2).Select(s => (s[0], s[1])).ToList();
        if (Crew.Autopilot.Says(partId) is { } holds) stats.Add(("SAS", holds));
        if (template is { HasVariants: true }) stats.Add(("Variant", $"{template.VariantIndex + 1}/{template.Variants.Count}"));
        return Known[partId] = new PartFacts(partId, title, said.Description, said.Manufacturer,
            said.Mod.Length > 0 ? said.Mod : "KSA", said.Cost, sizes, figures, stats, Picture(template));
    }

    private static ImTextureRef? Picture(PartTemplate? template) => template?.Thumbnail?.GetOrCreateImGuiTexture(Program.LinearClampedSampler);

    /// <summary>The game's own lines for a part ("Mass: 1.2 t"), each as a name and a value; none when it cannot build the part.</summary>
    private static List<(string Name, string Value)> Figures(PartTemplate template)
    {
        var figures = new List<(string Name, string Value)>();
        try
        {
            Span<char> buffer = stackalloc char[1024];
            var written = new SpanBuilder(buffer);
            Archetypes.AppendTooltip(template, ref written);
            foreach (string line in written.Written.ToString().Split('\n').Skip(1))
                if (line.IndexOf(':') is > 0 and var colon) figures.Add((line[..colon], line[(colon + 1)..].Trim()));
        }
        catch (Exception e) { Log.Error($"no figures for part {template.Id}: {e.Message}"); }
        finally { Archetypes.Clear(); }
        return figures;
    }

    /// <summary>Every part-info.json there is; one that cannot be read is passed over, with the reason.</summary>
    private static Dictionary<string, Described> Read()
    {
        var found = new Dictionary<string, Described>(StringComparer.Ordinal);
        foreach (string file in ModFolders.PartInfo())
            try
            {
                foreach (var part in JsonSerializer.Deserialize<List<Described>>(File.ReadAllText(file)) ?? [])
                    if (part is { Id.Length: > 0 }) found[part.Id] = part;
            }
            catch (Exception e) when (e is JsonException or IOException) { Log.Error($"{file} is not a part-info file: {e.Message}"); }
        return found;
    }

    /// <summary>Where a tip of a size goes: right of a point and a little above it, moved to stay on the screen.</summary>
    internal static (float X, float Y) Beside(float x, float y, float w, float h, float width, float height) =>
        (x + 18 + w > width ? MathF.Max(0, x - 18 - w) : x + 18, Math.Clamp(y - 20, 0, MathF.Max(0, height - h)));
}
