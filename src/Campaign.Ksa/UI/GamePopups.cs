using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>
/// KSA's own pop-ups that ask before a vessel or the game goes: recover (its RECOVER confirm, from the pause menu or the
/// vehicle list), abandon, quit. On a KSP look each is the dialog KSP raises for the same: the
/// tracking station's "Recover Vessel" and "Terminate Mission", the main menu's "Really Quit?" (Cancel first, as KSP's),
/// in KSP's words (popup/ui[-ztheme]/words.json, tools/port_ksp_popup_ui.py), drawn by <see cref="KspPopup"/>. A key
/// presses KSA's own button behind it, so what follows is the game's. On the shared look switch; on a KSP look KSA's
/// other confirms (saves, layouts) stay the game's. Ours: the game's console pop-up with two things cleaner: its
/// words wrapped from the left as AutoLoadPopup's (centred, the game's way breaks lines oddly), and the window as tall as they are, not a fifth of the screen with an empty band.
/// </summary>
internal static class GamePopups
{
    /// <summary>The mod's popup folder; each theme's pictures and words in its folder there (ui, ui-ztheme).</summary>
    private static string folder = "";
    internal static string Folder => folder;

    // As the flight's: KSP first.
    internal static readonly KspLooks<NamedLook> Looks = new(new NamedLook(KspTheme.Stock.Name, () => Words(KspTheme.Stock) != null),
        new NamedLook(KspTheme.ZTheme.Name, () => Words(KspTheme.ZTheme) != null), new NamedLook("Ours", () => true));

    /// <summary>KSP's dialog: its title, its message (none: ""), each option's words and the index of KSA's button it presses (-1: dismiss).</summary>
    private sealed record Ask(string Title, string Message, (string Word, int Press)[] Options);
    private static readonly Ask Recover = new("5050049", "481635", [("481636", 0), ("481637", -1)]);
    private static readonly Ask Terminate = new("5050048", "481625", [("481626", 0), ("481627", -1)]);
    private static readonly Ask Quit = new("191152", "", [("191154", -1), ("191158", 0)]);

    private static readonly AccessTools.FieldRef<ConfirmActionPopup, string> Title = AccessTools.FieldRefAccess<ConfirmActionPopup, string>("_title");
    private static readonly Dictionary<string, Dictionary<string, string>?> Said = new(StringComparer.Ordinal);

    internal static void Install(Harmony harmony, string directory)
    {
        folder = Path.Combine(directory, "popup");
        foreach (Type type in new[] { typeof(ConfirmActionPopup), typeof(AbandonPopup), typeof(ExitPopup) })
            harmony.Patch(AccessTools.Method(type, "OnDrawUi"), prefix: new HarmonyMethod(typeof(GamePopups), nameof(Before)),
                transpiler: new HarmonyMethod(typeof(GamePopups), nameof(Ours)));
    }

    // Swapped calls, not patched methods: Popup's sizing ones are small enough for the JIT to inline, past any patch.
    private static IEnumerable<CodeInstruction> Ours(IEnumerable<CodeInstruction> code) => code
        .MethodReplacer(AccessTools.Method(typeof(Popup), "CenteredWrappedText"), AccessTools.Method(typeof(GamePopups), nameof(Wrapped)))
        .MethodReplacer(AccessTools.Method(typeof(Popup), "BeginConsoleModal"), AccessTools.Method(typeof(GamePopups), nameof(Modal)));

    private static void Wrapped(ReadOnlySpan<char> text) => ImGui.TextWrapped(text.ToString());

    private static readonly AccessTools.FieldRef<Popup, float2> Measured = AccessTools.FieldRefAccess<Popup, float2>("_measuredBodyContent");

    /// <summary>
    /// Popup.BeginConsoleModal as tall as the words (KSA keeps its authored height as the least): measured by the
    /// pop-up the frame before (the first frame, no room for them yet).
    /// </summary>
    private static bool Modal(Popup popup, ReadOnlySpan<char> id, ReadOnlySpan<char> title, float2 sizeUv, bool hasFooter)
    {
        float wide = ScreenReference.UvToPixels(sizeUv).X * GameSettings.GetInterfaceScale();
        float tall = ConsoleStyle.TitlebarHeight + (hasFooter ? ConsoleStyle.FooterHeight : 0) + ConsoleStyle.ContentPaddingPx * 2 + Measured(popup).Y;
        return ConsoleStyle.BeginModal(id, title, new float2(wide, tall), hasFooter, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar);
    }

    private static Dictionary<string, string>? Words(KspTheme theme)
    {
        string file = Path.Combine(theme.In(folder), "words.json");
        if (Said.TryGetValue(file, out var words)) return words;
        try { words = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) : null; }
        catch (Exception e) when (e is IOException or JsonException) { Log.Error($"popups: {file}: {e.Message}"); }
        return Said[file] = words;
    }

    private static (ImTextureRef, float, float)? Sprite(string folder, string name)
    {
        return ImageTexture.Of(Path.Combine(folder, name + ".png")) is { } p ? (p.Handle, p.Width, p.Height) : null;
    }

    private static bool Before(Popup __instance)
    {
        Ask? ask = __instance switch
        {
            ConfirmActionPopup confirm when Title(confirm) == "RECOVER" => Recover,
            AbandonPopup => Terminate,
            ExitPopup => Quit,
            _ => null,
        };
        KspTheme theme = Looks.Current.Name == KspTheme.ZTheme.Name ? KspTheme.ZTheme : KspTheme.Stock;
        if (ask is null || Looks.Current.Name == "Ours" || Words(theme) is not { } words) return true;
        Draw(__instance, ask, theme.In(folder), words);
        return false;
    }

    /// <summary>
    /// KSP's pop-up where KSA's own would be, in a window over the whole screen kept in front: nothing behind takes a
    /// click. Not an ImGui modal: that dims the screen, and KSP's pop-up does not (the pause menu hides while one is up).
    /// </summary>
    private static void Draw(Popup popup, Ask ask, string pictures, Dictionary<string, string> words)
    {
        var view = ImGui.GetMainViewport();
        int clicked = -1;
        float unit = ImGuiHelper.InterfaceScale;
        ImGui.SetNextWindowFocus();
        using (var sheet = new Sheet("##KspPopup" + RuntimeHelpers.GetHashCode(popup), view.Pos, view.Size, unit, Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings))
            if (sheet.Open)
            {
                float width = view.Size.X / unit, height = view.Size.Y / unit;
                ImGui.SetNextItemAllowOverlap();
                sheet.Paint.Hit("##KspPopupBlock", 0, 0, width, height);
                string Word(string key) => key.Length == 0 ? "" : words.GetValueOrDefault(key, "");
                // KspPopup measures its words in the face it is given: KSP's.
                Paint.Face = Faces.KspNoto;
                try { clicked = KspPopup.Draw(sheet.Paint, name => Sprite(pictures, name), width, height, Word(ask.Title), Word(ask.Message), [.. ask.Options.Select(o => Word(o.Word))]); }
                finally { Paint.Face = null; }
            }
        if (clicked >= 0) Press(popup, ask.Options[clicked].Press);
    }

    /// <summary>Presses the pop-up's own button <paramref name="index"/> (its ButtonMatrix), or dismisses it (-1).</summary>
    private static void Press(Popup popup, int index)
    {
        if (index < 0 || AccessTools.Field(popup.GetType(), "ButtonMatrix")?.GetValue(null) is not Array buttons || index >= buttons.Length
            || buttons.GetValue(index) is not { } button || AccessTools.Field(button.GetType(), "_action")?.GetValue(button) is not Delegate action)
        {
            if (index >= 0) Log.Error($"popups: no button {index} on {popup.GetType().Name}; dismissed");
            popup.Active = false;
            return;
        }
        action.DynamicInvoke(popup);
    }
}
