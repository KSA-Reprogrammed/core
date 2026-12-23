using System.Reflection;
using System.Reflection.Emit;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// Two of the game's own editor windows, where it draws them. Its resources panel stands beside the game's part
/// list, which this mod draws in its place: it is put beside this mod's list (<see cref="Game.ListRight"/>) once,
/// then stays where the player drags it (ImGui remembers). Its strip of new vehicle, switch vehicle, undo and redo
/// is out of sight in KSP's looks, whose top bar and keys do the same.
/// </summary>
internal static class GameWindows
{
    // The resources panel's flags as the game gives them.
    private const int Fixed = (int)(ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse
        | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing);
    private static readonly MethodInfo Place = AccessTools.Method(typeof(ImGui), nameof(ImGui.SetNextWindowPos), [typeof(float2).MakeByRefType(), typeof(ImGuiCond), typeof(float2?).MakeByRefType()])
        ?? throw new InvalidOperationException("this game version's ImGui has no SetNextWindowPos(in float2, ImGuiCond, in float2?).");

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(ResourcesPanel), nameof(ResourcesPanel.DrawEditor)), transpiler: new HarmonyMethod(typeof(GameWindows), nameof(Resources)));
        harmony.Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnDrawUi)), transpiler: new HarmonyMethod(typeof(GameWindows), nameof(Strip)));
    }

    private static IEnumerable<CodeInstruction> Resources(IEnumerable<CodeInstruction> code)
    {
        int placed = 0, flagged = 0;
        foreach (CodeInstruction one in code)
        {
            if (one.Calls(Place) && placed++ == 0) one.operand = AccessTools.Method(typeof(GameWindows), nameof(Once));
            else if (one.LoadsConstant(Fixed) && flagged++ == 0) one.operand = Fixed & ~(int)(ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
            yield return one;
        }
        if (placed == 0 || flagged == 0) throw new InvalidOperationException("this game version's resources panel is not the one this mod knows.");
    }

    private static IEnumerable<CodeInstruction> Strip(IEnumerable<CodeInstruction> code)
    {
        // The strip's window is the first placed after its "NEW VEHICLE" is measured.
        bool reached = false, done = false;
        foreach (CodeInstruction one in code)
        {
            if (one.opcode == OpCodes.Ldstr && one.operand is "NEW VEHICLE") reached = true;
            else if (reached && !done && one.Calls(Place)) (one.operand, done) = (AccessTools.Method(typeof(GameWindows), nameof(Away)), true);
            yield return one;
        }
        if (!done) throw new InvalidOperationException("this game version's editor strip is not the one this mod knows.");
    }

    // Where the game would put the panel: put there at first (ImGui's remembered place wins), and again when the list
    // beside it changes its width (another look, the action groups).
    private static float beside = float.NaN;

    private static void Once(in float2 at, ImGuiCond when, in float2? pivot)
    {
        ImGui.SetNextWindowPos(in at, float.IsNaN(beside) || MathF.Abs(at.X - beside) < 0.5f ? ImGuiCond.FirstUseEver : ImGuiCond.Always, in pivot);
        beside = at.X;
    }

    private static void Away(in float2 at, ImGuiCond when, in float2? pivot) =>
        ImGui.SetNextWindowPos(EditorLooks.Current is Looks.KspEditor ? new float2(at.X, -100000) : at, when, in pivot);
}
