using System.Globalization;
using System.Text.Json;
using Brutal.ImGuiApi;
using HarmonyLib;
using KSA;

namespace Vab.Ksa.Looks;

/// <summary>
/// What the KSP looks draw with: KSP1's own pictures and typeface, where tools/port_ksp_editor_ui.py extracted
/// them (this mod's "editor/ui" folder; "editor/ui-ztheme" the same with ZTheme over them), and text set at KSP's
/// sizes. KSP gives a text's size as its em; its face (Noto Sans) is 1.362 em from ascender to descender.
/// </summary>
internal static class Ksp
{
    internal const float LineEm = 1.362f;

    /// <summary>What the windows of these looks are.</summary>
    internal const ImGuiWindowFlags Still = Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground;

    /// <summary>A picture and, in its own pixels, its size and the border kept whole when it is stretched as nine pieces.</summary>
    internal sealed record Sprite(ImTextureRef Handle, float Width, float Height, float Left, float Top, float Right, float Bottom);

    internal static ImFontPtr? Regular { get; private set; }
    internal static ImFontPtr? Bold { get; private set; }
    internal static ImFontPtr? Italic { get; private set; }

    private static readonly Dictionary<string, Sprite?> Sprites = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Dictionary<string, float[]>> Sheets = new(StringComparer.Ordinal);
    private static readonly KspTheme[] Themes = [KspTheme.Stock, KspTheme.ZTheme];
    private static string root = "", folder = "";

    /// <summary>The mod's "editor" folder: a theme's pictures are in its folder there.</summary>
    internal static string Root => root;

    /// <summary>A theme's pictures are there (tools/port_ksp_editor_ui.py, --ztheme for ZTheme's).</summary>
    internal static bool Has(KspTheme theme) => Sizes(theme.In(root)).Count > 0;

    /// <summary>Draws from then on with a theme's pictures and colours.</summary>
    internal static void Use(KspTheme theme) => folder = theme.In(root);

    /// <summary>A colour the theme in use sets in place of KSP's (HUDReplacer's name for it), else KSP's.</summary>
    internal static uint Colour(string name, uint stock) => KspTheme.Colour(folder, name, stock);

    private static Dictionary<string, float[]> Sizes(string directory)
    {
        if (Sheets.TryGetValue(directory, out var sheet)) return sheet;
        try { sheet = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(Path.Combine(directory, "sprites.json"))) ?? []; }
        catch (Exception e) when (e is IOException or JsonException) { sheet = []; }
        return Sheets[directory] = sheet;
    }

    internal static void Install(Harmony harmony, string directory)
    {
        root = directory;
        folder = KspTheme.Stock.In(root);
        if (!Themes.Any(Has)) return;
        harmony.Patch(AccessTools.Method(typeof(FontManager), nameof(FontManager.RegenerateFonts)), postfix: new HarmonyMethod(typeof(Ksp), nameof(AfterRegenerateFonts)));
    }

    private static void AfterRegenerateFonts()
    {
        Regular = Face("NotoSans-Regular.ttf");
        Bold = Face("NotoSans-Bold.ttf") ?? Regular;
        Italic = Face("NotoSans-Italic.ttf") ?? Regular;
    }

    private static ImFontPtr? Face(string file)
    {
        // The same typeface in every look: from the first folder that has it.
        string path = Themes.Select(t => Path.Combine(t.In(root), file)).FirstOrDefault(File.Exists) ?? "";
        try { return path.Length > 0 ? FontManager.LoadFont(path, ImGui.GetIO().Fonts, 48f, pixelSnapH: false, fontDensity: 1f) : null; }
        catch (Exception e)
        {
            Log.Error($"font {path} not loaded: {e.Message}");
            return null;
        }
    }

    internal static Sprite? Of(string name)
    {
        string path = Path.Combine(folder, name + ".png");
        if (Sprites.TryGetValue(path, out var sprite)) return sprite;
        sprite = Sizes(folder).TryGetValue(name, out float[]? s) && s.Length == 6 && ImageTexture.Of(path)?.Handle is { } handle
            ? new Sprite(handle, s[0], s[1], s[2], s[3], s[4], s[5]) : null;
        return Sprites[path] = sprite;
    }

    /// <summary>A picture stretched over a box.</summary>
    internal static void Image(Paint p, string name, float x, float y, float w, float h, uint tint = 0xFFFFFFFF)
    {
        if (Of(name) is { } sprite) p.Image(sprite.Handle, x, y, w, h, tint);
    }

    /// <summary>A picture stretched over a box as nine pieces, by its own border.</summary>
    internal static void Nine(Paint p, string name, float x, float y, float w, float h, uint tint = 0xFFFFFFFF)
    {
        if (Of(name) is { } s) p.Nine(s.Handle, x, y, w, h, s.Width, s.Height, s.Left, s.Top, s.Right, s.Bottom, tint);
    }

    /// <summary>Text at a size in KSP's terms, its line centred on a height. <paramref name="align"/> as <see cref="Paint.Text"/>.</summary>
    internal static void Mid(Paint p, float x, float y, float size, uint colour, string text, float align = 0)
    {
        if (text.Length > 0) p.Text(x, y - size * LineEm / 2, size * LineEm, colour, text, align);
    }

    /// <summary>What the shared KSP pieces (<see cref="KspWidgets"/>) draw with here.</summary>
    internal static (ImTextureRef Handle, float Width, float Height)? Picture(string name) => Of(name) is { } s ? (s.Handle, s.Width, s.Height) : null;

    /// <summary>KSP's tip for what the pointer is on, in front of everything.</summary>
    internal static void Tip(string text)
    {
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        var face = Paint.Face;
        Paint.Face = Bold;
        KspWidgets.Tip(new Paint(ImGui.GetForegroundDrawList(), view.Pos, unit, Sheet.FontRatio()), Picture, text, view.Size.X / unit);
        Paint.Face = face;
    }

    /// <summary>How wide text comes out at a size, in KSP pixels, in the face now set.</summary>
    internal static float Measure(float size, string text)
    {
        float unit = ImGuiHelper.InterfaceScale;
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), size * LineEm * unit / Sheet.FontRatio());
        float width = ImGui.CalcTextSize(text).X;
        ImGui.PopFont();
        return width / unit;
    }
}
