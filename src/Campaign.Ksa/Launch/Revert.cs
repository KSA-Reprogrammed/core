using System.Diagnostics;
using System.Reflection.Emit;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Launch;

/// <summary>
/// KSP's Revert to Launch, on the game's own saves: the game is saved the moment a craft made for launch first stands
/// on its site, and the pause menu loads that save back until another craft is launched. What the flight cost and
/// earned goes with it, since a save carries the career (<see cref="SaveIntegration"/>).
/// </summary>
internal static class Revert
{
    internal const string SaveName = "Revert to Launch";

    private const double SettlesWithin = 30;

    // The root of the craft let off to become a vessel, and when: until it stands on its site and is saved.
    private static (Part Root, double Since)? awaited;
    private static (Guid Campaign, double Seconds, string Vessel)? saved;

    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(EscMenu), nameof(EscMenu.Draw)), transpiler: new HarmonyMethod(typeof(Revert), nameof(Transpile)));

    internal static bool Available => saved is not null && Program.Editor is null;

    internal static void Await(Part? root) => awaited = root is null ? null : (root, Universe.GetElapsedSeconds());

    /// <summary>Run once the step's commands are applied, so the launch is paid for in what is saved.</summary>
    internal static void Tick()
    {
        if (awaited is not { } craft || Program.Editor is not null) return;
        if (Universe.GetElapsedSeconds() > craft.Since + SettlesWithin) awaited = null;  // made in flight: no launch
        // The game's own HasLaunched is no help: it is set as soon as the craft drops the last centimetres onto its site.
        else if (Program.ControlledVehicle is { } vessel && vessel.Parts.Root == craft.Root && vessel.Situation.HasAnyContact())
        {
            awaited = null;
            Save(vessel);
        }
    }

    private static void Save(Vehicle vessel)
    {
        long start = Stopwatch.GetTimestamp();
        saved = UncompressedSave.Make(SaveName) is null ? null : (Campaign, Universe.GetElapsedSeconds(), vessel.Id);
        Log.Info($"revert: '{vessel.Id}' on its site, {(saved is null ? "not saved" : "saved")} in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms.");
    }

    private static Guid Campaign => CampaignRuntime.State?.CampaignId ?? default;

    /// <summary>Another game in place of this one: the launch is still behind it, or there is nothing to go back to.</summary>
    internal static void GameReplaced()
    {
        awaited = null;
        if (saved is { } launch && (launch.Campaign != Campaign || Universe.GetElapsedSeconds() < launch.Seconds)) saved = null;
    }

    internal static void Load() => GameSaves.LoadSaveGame(SaveName);

    // The pause menu: one more button in the height it works out, and ours at the top of those a flight has.
    // KSAMainMenu adds its own to the same count (EscMenuButton), before or after us.
    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int count = code.FindIndex(c => c.opcode == OpCodes.Ldc_I4_7 || c.opcode == OpCodes.Ldc_I4_8);
        int first = code.FindIndex(c => c.operand is "NEW VEHICLE");
        if (count < 0 || first < count)
        {
            Log.Error("revert: the pause menu has changed; it has no button there.");
            return code;
        }
        code.Insert(first, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Revert), nameof(Draw))).MoveLabelsFrom(code[first]));
        code.InsertRange(count + 1, [CodeInstruction.Call(typeof(Revert), nameof(Buttons)), new CodeInstruction(OpCodes.Add)]);
        return code;
    }

    private static int Buttons() => Available ? 1 : 0;

    private static void Draw()
    {
        if (!Available || saved is not { } launch) return;
        if (!ConsoleWidgets.Button("REVERT TO LAUNCH", new float2(ImGui.GetContentRegionAvail().X, 32f * GameSettings.GetInterfaceScale()))) return;
        var ago = TimeSpan.FromSeconds(Universe.GetElapsedSeconds() - launch.Seconds);
        ConfirmActionPopup.Create(Load, "REVERT TO LAUNCH",
            $"Go back to {launch.Vessel} on its launch site, {(ago.Days > 0 ? $"{ago.Days} d " : "")}{ago:hh\\:mm\\:ss} ago? Everything since then is undone.");
    }
}
