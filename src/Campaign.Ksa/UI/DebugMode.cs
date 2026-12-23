using System.Reflection;
using System.Reflection.Emit;
using Brutal.ImGuiApi;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The developer extras, off for players: the game's log lines over the picture, and the campaign's debug window
/// (UI.CampaignWindow). Toggles in our own tab of the game's top bar, Reprogrammed; Alt+F12 turns them all on, or all off
/// when one is on. All on from the start when KSA_DEBUG is set.
/// </summary>
internal static class DebugMode
{
    internal static bool LogOnScreen = Environment.GetEnvironmentVariable("KSA_DEBUG") is { Length: > 0 } and not "0";
    internal static bool CampaignWindow = LogOnScreen;

    private static bool Any => LogOnScreen || CampaignWindow;

    internal static void Install(Harmony harmony)
    {
        // The game turns its log lines on over the picture as loading ends (ConsoleWindow.EnableMessageFading, the last call
        // of Program's constructor): set as wanted before its first frame. Off, new lines go to the console only (its key).
        harmony.Patch(AccessTools.Method(typeof(App), nameof(App.Run)), prefix: new HarmonyMethod(typeof(DebugMode), nameof(ApplyLog)));
        harmony.Patch(AccessTools.Method(typeof(Program), nameof(Program.DrawMenuBar)), transpiler: new HarmonyMethod(typeof(DebugMode), nameof(AfterGameMenus)));
    }

    // Our tab where the game takes mods' menus: just after its own, before its version at the bar's right end. A call after
    // Program.DrawProgramMenusHook, not a patch on it: it is empty and may be inlined. KSAMainMenu's Game tab goes there too.
    private static IEnumerable<CodeInstruction> AfterGameMenus(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo hook = AccessTools.Method(typeof(Program), nameof(Program.DrawProgramMenusHook));
        bool hooked = false;
        foreach (CodeInstruction ci in instructions)
        {
            yield return ci;
            if (!ci.Calls(hook)) continue;
            yield return new CodeInstruction(OpCodes.Ldarg_1);  // the viewport
            yield return CodeInstruction.Call(typeof(DebugMode), nameof(Menu));
            hooked = true;
        }
        if (!hooked) Log.Error("Program.DrawMenuBar no longer calls DrawProgramMenusHook: no Reprogrammed tab.");
    }

    private static void ApplyLog()
    {
        if (LogOnScreen) Program.ConsoleWindow.EnableMessageFading();
        else Program.ConsoleWindow.DisableMessageFading();
    }

    private static void SetAll(bool on)
    {
        LogOnScreen = CampaignWindow = on;
        ApplyLog();
    }

    /// <summary>Each frame, under a main menu too.</summary>
    internal static void Keys()
    {
        var io = ImGui.GetIO();
        if (!io.WantTextInput && io.KeyAlt && ImGui.IsKeyPressed(ImGuiKey.F12, false)) SetAll(!Any);
    }

    private static void Menu(IGameViewport viewport)
    {
        if (!ImGuiHelper.BeginMenu("Reprogrammed"u8)) return;
        ((IGameViewportLifecycle)viewport).SetMenuBarInUse(inValue: true);  // the bar stays while the pointer is in here
        if (ImGui.MenuItem("Debug Mode"u8, "Alt+F12"u8, Any)) SetAll(!Any);
        ImGui.Separator();
        if (ImGuiHelper.DrawMenuItem("Show Log On Screen"u8, ref LogOnScreen)) ApplyLog();
        ImGuiHelper.DrawMenuItem("Show Science Campaign"u8, ref CampaignWindow);
        ImGui.EndMenu();
    }
}
