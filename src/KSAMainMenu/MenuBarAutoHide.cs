// KSA's top menu bar stays hidden and slides out only when the cursor reaches the top edge (or Alt is held), in every
// scene, so that the bar does not cover the game UI. The game already has the logic behind its "Auto-Hide Menu
// Bar" setting; this turns it on for good, drops the game's "never in free camera" rule (the space center and menu
// use that camera, so the bar could not be reached there) and adds the slide. Remove this file and its line in
// Mod.cs to get the game's own behaviour back.

using System.Reflection.Emit;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KSAMainMenu;

internal static class MenuBarAutoHide
{
    private const float SlideSeconds = 0.12f;
    private const float EdgePixels = 1f;
    private static float _shown;
    private static int _frame;

    public static void Patch(Harmony h) =>
        h.Patch(AccessTools.Method(typeof(Program), nameof(Program.DrawMenuBar)),
            transpiler: new HarmonyMethod(typeof(MenuBarAutoHide), nameof(Transpile)));

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var setting = AccessTools.Method(typeof(GameSettings), nameof(GameSettings.DoAutoHideMenuBar));
        var slide = AccessTools.Method(typeof(MenuBarAutoHide), nameof(Slide));
        var mouse = AccessTools.Method(typeof(ImGui), nameof(ImGui.GetMousePos));
        int settings = 0, positions = 0, mice = 0;
        foreach (CodeInstruction ci in instructions)
        {
            if (ci.Calls(setting))
            {
                // First use: hide unless the cursor is at the top. Second: the free-camera rule, switched off.
                ci.opcode = settings++ == 0 ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0;
                ci.operand = null;
            }
            else if (ci.Calls(mouse))
            {
                ci.operand = AccessTools.Method(typeof(MenuBarAutoHide), nameof(Mouse));
                mice++;
            }
            yield return ci;
            if (ci.opcode == OpCodes.Callvirt && ci.operand is System.Reflection.MethodInfo { Name: "get_Position" })
            {
                yield return new CodeInstruction(OpCodes.Call, slide);
                positions++;
            }
        }
        if (settings != 2 || positions != 1 || mice != 1)
            throw new InvalidOperationException($"Program.DrawMenuBar changed shape (setting x{settings}, position x{positions}, mouse x{mice}).");
    }

    /// <summary>The cursor as the game's test wants it: measured from the top of the game's window, not of the
    /// screen (a windowed game never showed its bar), and far below when it is outside the game (it always did).</summary>
    private static float2 Mouse()
    {
        float2 at = ImGui.GetMousePos();
        float y = at.Y - ImGui.GetMainViewport().Pos.Y;
        // Out only at the very edge (so it does not open when reaching for UI near the top); once out, it
        // stays while the cursor is on it (the game's own test).
        bool isOut = ImGui.GetFrameCount() - _frame <= 1;
        return new float2(at.X, at.Y < -1e30f || y < 0f || (!isOut && y > EdgePixels) ? float.MaxValue : y);
    }

    /// <summary>The bar's place this frame: above the screen when it has just appeared, then down into view.</summary>
    private static float2 Slide(float2 position)
    {
        int frame = ImGui.GetFrameCount();
        if (frame != _frame)
        {
            _shown = frame - _frame > 1 ? 0f : MathF.Min(1f, _shown + ImGui.GetIO().DeltaTime / SlideSeconds);
            _frame = frame;
        }
        float eased = 1f - (1f - _shown) * (1f - _shown);
        return new float2(position.X, position.Y - (1f - eased) * ImGui.GetFrameHeight());
    }
}
