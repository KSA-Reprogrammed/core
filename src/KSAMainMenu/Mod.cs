// KSAMainMenu: a kitten main menu for KSA.
//
// Our own riff on KSP/KSP2's menu: KSA's own kitten-based menu looking down on the home world with three kittens
// floating in space, and a proper settings menu, save and load menu and so on.
//
// KSA has no menu state: it loads one universe per launch (the system is chosen before any content loads) and then
// the sim runs. So the menu opens over the freshly loaded universe, paused, with the camera parked over the home world
// and three render-only kittens in front of it. Switching system is KSA's own swap in play (WorldSwap); the one restart
// left, for a world too big for video memory, the menu does itself (KSA's own can't relaunch under StarMap). Absorbs
// KSASaveLauncher (start-up save list).

using Brutal.Logging;
using HarmonyLib;

namespace KSAMainMenu;

public sealed class Mod
{
    internal const string HarmonyId = "KsaReprogrammed.Menu";
    private Harmony? _harmony;

    public void BeforeMain()
    {
        Restarter.StartDirectory = Directory.GetCurrentDirectory();
        MenuConfig.Load();
        _harmony = new Harmony(HarmonyId);
        TryPatch(() => Startup.Patch(_harmony), "start-up system choice");
        TryPatch(() => Restarter.Patch(_harmony), "restart under StarMap");
        TryPatch(() => WorldSwap.Patch(_harmony), "worlds swapped in play");
        TryPatch(() => AutoStart.Patch(_harmony), "the game opened by itself follows its saves");
        TryPatch(() => MenuScene.Patch(_harmony), "menu scene");
        TryPatch(() => EscMenuButton.Patch(_harmony), "pause menu button");
        TryPatch(() => MenuBar.Patch(_harmony), "top-bar Game menu");
        TryPatch(() => MenuBarAutoHide.Patch(_harmony), "top bar hidden until the cursor reaches the top");
        TryPatch(() => Logo.Patch(_harmony), "logo fonts");
        TryPatch(() => LoadingScreen.Patch(_harmony), "loading screen");
    }

    public void Unload()
    {
        _harmony?.UnpatchAll(HarmonyId);
        _harmony = null;
    }

    private static void TryPatch(Action patch, string what)
    {
        try
        {
            patch();
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] {what} not installed: {ex}");
        }
    }
}
