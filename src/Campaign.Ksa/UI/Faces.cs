using Brutal.ImGuiApi;
using Campaign.Ksa;
using HarmonyLib;
using KSA;

namespace KsaShared;

/// <summary>
/// The typefaces the mod's own printed things are set in, beside the game's font: a rubber stamp's (Bebas Neue,
/// SIL Open Font License, shipped in Fonts/) and a typewriter's (Courier New Bold, read from the player's own
/// Windows: not shipped). The game rebuilds its font atlas from nothing at start-up and whenever the font
/// settings change (FontManager.RegenerateFonts), so they are added again after each rebuild. One that cannot be
/// loaded is the game's font instead.
/// </summary>
internal static class Faces
{
    private static string modDirectory = "";
    private static ImFontPtr? stamp, typewriter, ksp, kspBold, kspNoto, kspNotoBold, kspNotoItalic;

    internal static ImFontPtr? Stamp => stamp;
    internal static ImFontPtr? Typewriter => typewriter;
    /// <summary>KSP1's own (Calibri and its bold, from KSP's files by tools/port_ksp_strategies_ui.py: local only), for the screens drawn as KSP's.</summary>
    internal static ImFontPtr? Ksp => ksp;
    internal static ImFontPtr? KspBold => kspBold;
    /// <summary>The face of KSP1's later dialogs (Noto Sans, by tools/port_ksp_science_ui.py: local only).</summary>
    internal static ImFontPtr? KspNoto => kspNoto;
    internal static ImFontPtr? KspNotoBold => kspNotoBold;
    internal static ImFontPtr? KspNotoItalic => kspNotoItalic;

    internal static void Install(Harmony harmony, string directory)
    {
        modDirectory = directory;
        harmony.Patch(AccessTools.Method(typeof(FontManager), nameof(FontManager.RegenerateFonts)),
            postfix: new HarmonyMethod(typeof(Faces), nameof(AfterRegenerateFonts)));
    }

    private static void AfterRegenerateFonts()
    {
        stamp = Load(Path.Combine(modDirectory, "Fonts", "BebasNeue-Regular.ttf"));
        typewriter = Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "courbd.ttf"));
        // Any KSP look brings them; the first there is.
        string? Ported(string file) => new[] { "strategies", "crew", "flagpole", "science", "launch" }.Select(f => Path.Combine(modDirectory, f, "ui", file)).FirstOrDefault(File.Exists);
        ksp = Ported("calibri.ttf") is { } regular ? Load(regular) : null;
        kspBold = Ported("calibrib.ttf") is { } bold ? Load(bold) : null;
        kspNoto = Ported("NotoSans-Regular.ttf") is { } noto ? Load(noto) : null;
        kspNotoBold = Ported("NotoSans-Bold.ttf") is { } notoBold ? Load(notoBold) : null;
        kspNotoItalic = Ported("NotoSans-Italic.ttf") is { } notoItalic ? Load(notoItalic) : null;
    }

    private static ImFontPtr? Load(string path)
    {
        try
        {
            if (File.Exists(path)) return FontManager.LoadFont(path, ImGui.GetIO().Fonts, 48f, pixelSnapH: false, fontDensity: 1f);
            Log.Info($"font not found, the game's own is used: {path}");
        }
        catch (Exception e) { Log.Error($"font {path} not loaded: {e.Message}"); }
        return null;
    }
}
