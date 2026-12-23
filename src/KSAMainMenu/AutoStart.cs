// Fork (KSA Reprogrammed): a game KSA opens straight into: a toggle on the New Game screen starts this save the next
// time the game starts.
//
// The New Game screen has the switch. The game's first save is then named in menu.json (AutoStartSave); at the
// next launch the menu skips the world question, loads that world and the save, and never shows. KSA's saves are
// separate folders with names of the player's choosing, so "this game" has to be followed: while the game running
// is that one (started with the switch on, or loaded from the save named), every save made of it takes the name's
// place. Loading another game ends the following; the save named stays the one opened.
//
// The way back to the menu: the pause menu's MAIN MENU, Shift held while KSA loads, or Menu Options.
//
// The menu also suggests it after the same game has been loaded from the menu three launches in a row: a popup of
// the game's own kind (AutoLoadPopup, lighter than a whole screen of the menu) asks whether to load it
// automatically, with "don't ask again". The game is followed through its saves the same way (StreakSave), and one
// launch counts once.

using Brutal.ImGuiApi;
using Brutal.Logging;
using HarmonyLib;
using KSA;

namespace KSAMainMenu;

internal static class AutoStart
{
    /// The game running is the one KSA opens with.
    public static bool Ours;
    // The game running is the one whose opens are counted; this launch has had its count.
    private static bool _counted, _streakOurs;

    /// <summary>
    /// The player opens this save from the menu. True when the menu should first ask whether KSA is to open
    /// straight into it from now on: the third launch running that this game is the one opened.
    /// </summary>
    public static bool Offer(SaveInfo save)
    {
        MenuSettings s = MenuConfig.Settings;
        if (_counted)
            return false;
        _counted = true;
        s.StreakCount = s.StreakSave == save.Id ? s.StreakCount + 1 : 1;
        s.StreakSave = save.Id;
        bool ask = s.StreakCount >= 3 && !s.NoAutoStartOffer && s.AutoStartSave != save.Id;
        if (ask)
            s.StreakCount = 0;   // "not now" is asked again after three more
        MenuConfig.Save();
        return ask;
    }

    /// A new game starts: its saves are the ones counted from the next launch on.
    public static void NewGame(bool opensByItself)
    {
        (Ours, _counted, _streakOurs) = (opensByItself, true, true);
        MenuConfig.Settings.StreakCount = 0;
    }

    public static void Patch(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Make)),
            postfix: new HarmonyMethod(typeof(AutoStart), nameof(AfterMake)));
        h.Patch(AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Overwrite)),
            postfix: new HarmonyMethod(typeof(AutoStart), nameof(AfterOverwrite)));
        h.Patch(AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Load)),
            postfix: new HarmonyMethod(typeof(AutoStart), nameof(AfterLoad)));
    }

    /// The save to open with, if one is named and still there.
    public static SaveInfo? Save()
    {
        string id = MenuConfig.Settings.AutoStartSave;
        if (id.Length == 0)
            return null;
        try
        {
            return SaveFolder.Exists(id) ? SaveFolder.All().FirstOrDefault(s => s.Id == id) : null;
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] the save to open with: {ex.Message}");
            return null;
        }
    }

    private static void Name(string? id)
    {
        if (string.IsNullOrEmpty(id))
            return;
        MenuSettings s = MenuConfig.Settings;
        bool opened = Ours && s.AutoStartSave != id, counted = _streakOurs && s.StreakSave != id;
        if (opened)
            s.AutoStartSave = id;
        if (counted)
            s.StreakSave = id;
        if (opened || counted)
            MenuConfig.Save();
        if (opened)
            DefaultCategory.Log.Info($"[KSAMainMenu] auto-load now '{id}'");
    }

    private static void AfterMake(GameSave? __result) => Name(__result?.Id);

    private static void AfterOverwrite(UncompressedSave __instance) => Name(__instance.Id);

    private static void AfterLoad(UncompressedSave __instance) =>
        (Ours, _streakOurs) = (__instance.Id == MenuConfig.Settings.AutoStartSave, __instance.Id == MenuConfig.Settings.StreakSave);
}

/// "Load this save automatically?", asked before a save loads; it loads whatever the answer.
internal sealed class AutoLoadPopup : Popup
{
    private static readonly PopupButton<AutoLoadPopup>[] Buttons =
    {
        CreateButton<AutoLoadPopup>("YES", p => p.Answer(yes: true), PopupButtonKind.Primary),
        CreateButton<AutoLoadPopup>("NO", p => p.Answer()),
        CreateButton<AutoLoadPopup>("DON'T ASK AGAIN", p => p.Answer(never: true)),
    };

    private readonly SaveInfo _save;
    private readonly Action _then;

    private AutoLoadPopup(SaveInfo save, Action then) => (_save, _then) = (save, then);

    public static void Ask(SaveInfo save, Action then) => _ = new AutoLoadPopup(save, then);

    private void Answer(bool yes = false, bool never = false)
    {
        Active = false;
        if (yes)
            MenuConfig.Settings.AutoStartSave = _save.Id;
        if (never)
            MenuConfig.Settings.NoAutoStartOffer = true;
        if (yes || never)
            MenuConfig.Save();
        _then();
    }

    protected override void OnDrawUi()
    {
        if (!BeginConsoleModal(WindowId, "AUTO-LOAD THIS SAVE?", DEFAULT_SIZE_UV))
            return;
        ConsoleStyle.BeginBody();
        ConsoleStyle.PushWidgetStyle();
        // from the left: centred, the game's way, breaks these lines in odd places
        ImGui.TextWrapped($"You have loaded '{_save.Name}' three launches in a row.");
        ImGui.Spacing();
        ImGui.TextWrapped("Load it automatically when KSA starts, skipping the main menu?");
        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, ConsoleStyle.TextMuted);
        ImGui.TextWrapped("You can turn this off in Menu Options.");
        ImGui.PopStyleColor();
        EndConsoleBody();
        DrawConsoleButtonRow(this, Buttons);
        EndConsoleModal();
    }
}
