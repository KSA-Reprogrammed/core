using System.Text.Json;

namespace KsaShared;

/// <summary>
/// A theme a screen's KSP look is drawn in. Each is a sibling folder of the screen's own pictures, made by the screen's
/// port tool: "ui" holds KSP's pictures, "ui-ztheme" the same pictures as the install's ZTheme repaints them (the tool's
/// --ztheme, tools/ztheme.py) with the colours HUDReplacer sets in colors.json. ZTheme moves nothing: the layout, the
/// slicing and the words stay KSP's, so a themed look is the KSP look pointed at another folder.
/// </summary>
internal sealed class KspTheme
{
    internal static readonly KspTheme Stock = new("KSP", "ui"), ZTheme = new("ZTheme", "ui-ztheme");

    private static readonly Dictionary<string, Dictionary<string, float[]>> Colours = new(StringComparer.OrdinalIgnoreCase);

    private KspTheme(string name, string folder) => (Name, Folder) = (name, folder);

    /// <summary>What the look switch shows, and what KSA_LOOK may name.</summary>
    internal string Name { get; }

    /// <summary>The folder's name beside the screen's others: "ui", "ui-ztheme".</summary>
    internal string Folder { get; }

    /// <summary>This theme's folder of a screen whose folders are in <paramref name="screen"/> (the mod's launch folder, say).</summary>
    internal string In(string screen) => Path.Combine(screen, Folder);

    /// <summary>
    /// A colour the theme set in <paramref name="folder"/> (colors.json, by HUDReplacerRecolor's name, such as
    /// "tumblerColorPositive"), as <see cref="Paint"/> packs it; <paramref name="fallback"/> when it sets none.
    /// </summary>
    internal static uint Colour(string folder, string name, uint fallback)
    {
        if (!Colours.TryGetValue(folder, out var set))
        {
            set = new Dictionary<string, float[]>(StringComparer.Ordinal);
            try
            {
                string file = Path.Combine(folder, "colors.json");
                if (File.Exists(file)) set = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(file)) ?? set;
            }
            catch (Exception e) when (e is IOException or JsonException) { /* A missing or malformed file leaves the defaults. */ }
            Colours[folder] = set;
        }
        if (!set.TryGetValue(name, out float[]? c) || c.Length < 3) return fallback;
        static uint Byte(float v) => (uint)MathF.Round(Math.Clamp(v, 0, 1) * 255);
        return Byte(c.Length > 3 ? c[3] : 1) << 24 | Byte(c[2]) << 16 | Byte(c[1]) << 8 | Byte(c[0]);
    }
}

/// <summary>A look of a screen: the name its switch shows, and whether it is installed.</summary>
internal interface ILook
{
    string Name { get; }
    bool Ready { get; }
}

/// <summary>
/// The looks of one screen and the one it shows. The player's turn on any screen is every screen's choice: each
/// opens next on the look of that name when it has it ready. Before any turn: KSA_LOOK, else "auto": ZTheme when it is
/// installed, else KSP's look, else the screen's first. A look not ready is passed over.
/// </summary>
internal sealed class KspLooks<T> where T : class, ILook
{
    private readonly T[] all;
    private int at, seen = -1;

    internal KspLooks(params T[] all) => this.all = all;

    /// <summary>The look to draw now.</summary>
    internal T Current
    {
        get
        {
            if (seen != KspLooks.Turns)
            {
                seen = KspLooks.Turns;
                // No turn yet, or none since a reset: the look this screen starts on, its first when none is named.
                bool fresh = seen == KspLooks.Since;
                at = Find(KspLooks.Chosen) ?? (fresh ? 0 : at);
            }
            if (!all[at].Ready) at = Next();
            return all[at];
        }
    }

    /// <summary>The name of the look a turn goes to; null when there is no other ready.</summary>
    internal string? Other => Next() is var next && next != at ? all[next].Name : null;

    /// <summary>On to the next ready look, here and, from now on, on every screen that has it.</summary>
    internal void Turn()
    {
        at = Next();
        KspLooks.Chosen = all[at].Name;
        seen = ++KspLooks.Turns;
    }

    // "auto": the richest KSP look installed, ZTheme before KSP's own (ZTheme's tick at the export decides which is).
    private int? Find(string name) => KspLooks.IsAuto(name) ? Named(KspTheme.ZTheme.Name) ?? Named(KspTheme.Stock.Name) : Named(name);

    private int? Named(string name)
    {
        int found = Array.FindIndex(all, l => l.Ready && l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return found < 0 ? null : found;
    }

    private int Next()
    {
        for (int step = 1; step <= all.Length; step++)
            if (all[(at + step) % all.Length].Ready) return (at + step) % all.Length;
        return at;
    }
}

/// <summary>The look the player turned to last, shared by every screen of the mod (each mod keeps its own).</summary>
internal static class KspLooks
{
    private static readonly string Asked = Environment.GetEnvironmentVariable("KSA_LOOK") is { Length: > 0 } look ? look : "auto";
    internal static string Chosen = Asked;
    internal static int Turns;
    /// <summary>The turn count at the last <see cref="Reset"/>: a screen that saw no turn since is on the look it starts on.</summary>
    internal static int Since;

    /// <summary>Every screen back on the look it starts on, as if no one had turned any.</summary>
    internal static void Reset() => (Chosen, Since) = (Asked, ++Turns);

    /// <summary>Whether <paramref name="name"/> asks for no look in particular but the best one ready ("auto").</summary>
    internal static bool IsAuto(string name) => name.Equals("auto", StringComparison.OrdinalIgnoreCase);
}
