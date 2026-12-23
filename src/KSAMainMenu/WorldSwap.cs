// Worlds swap in play: KSA switches star system when a save of another one loads (SaveSystemSwap), and the menu uses
// the same swap for a new game in another world, so no world change restarts KSA any more.
//
// Three hooks. A swap the menu asks for runs where KSA runs its own, at SaveSystemSwap.OnFrame. After any swap (the
// menu's, a load's, a multiplayer join's) the menu takes the new system as the one loaded. And when a system does not
// fit in video memory KSA restarts into it (SaveSystemRestart.RestartInto), from the game folder, where StarMap does not
// start: that restart is the menu's own (Restarter), with the save to load handed over as a launch request.

using Brutal.Logging;
using HarmonyLib;
using KSA;

namespace KSAMainMenu;

internal static class WorldSwap
{
    private static (SystemTemplate System, Action Apply, LaunchRequest Fallback)? _pending;
    private static (string System, Action Then)? _after;

    public static void Patch(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(SaveSystemSwap), nameof(SaveSystemSwap.OnFrame)),
            postfix: new HarmonyMethod(typeof(WorldSwap), nameof(AfterSwapPoint)));
        h.Patch(AccessTools.Method(typeof(Program), nameof(Program.SwapSystem)),
            postfix: new HarmonyMethod(typeof(WorldSwap), nameof(Swapped)));
        h.Patch(AccessTools.Method(typeof(SaveSystemRestart), nameof(SaveSystemRestart.RestartInto)),
            prefix: new HarmonyMethod(typeof(WorldSwap), nameof(BeforeRestartInto)));
    }

    /// Swap to `system` at the next frame's swap point, then `apply`. A system that does not fit in video memory is
    /// started by a restart carrying `fallback` instead.
    public static void Request(string system, Action apply, LaunchRequest fallback)
    {
        if (SystemLibrary.Find(system) is not { } template)
        {
            TimedAlert.Create($"{SaveFolder.SystemName(system)} is not installed.", Brutal.Numerics.Color.Red, 8.0);
            return;
        }
        _pending = (template, apply, fallback);
    }

    /// Loads the save `id` and runs `then` once it is in: at once when it loads into the running system, after the
    /// swap when its system is another one.
    public static void Load(string id, Action then)
    {
        string system = SaveFolder.All().FirstOrDefault(s => s.Id == id)?.System ?? "";
        bool swaps = system.Length > 0 && SaveSystemSwap.PlanLoad(system) == SaveLoadPlan.Swap;
        GameSaves.LoadSaveGame(id);
        if (swaps)
            _after = (system, then);
        else
            then();
    }

    private static void AfterSwapPoint()
    {
        if (_pending is { } pending)
        {
            _pending = null;
            if (Program.Instance.SwapSystem(pending.System) == SystemSwapResult.WontFit)
                Restarter.Relaunch(pending.Fallback);   // the old system is gone already: as KSA does, start again
            else
                pending.Apply();
        }
        if (_after is { } after && Universe.CurrentSystem?.Id == after.System)
        {
            _after = null;
            after.Then();
        }
    }

    private static void Swapped(SystemSwapResult __result)
    {
        if (__result == SystemSwapResult.Swapped)
            Menu.OnSwapped();
    }

    private static bool BeforeRestartInto(string saveName, string systemId)
    {
        DefaultCategory.Log.Info($"[KSAMainMenu] '{systemId}' does not fit in video memory beside what is loaded: restarting into it");
        Restarter.Relaunch(saveName.Length > 0
            ? new LaunchRequest { System = systemId, Action = "continue", Save = saveName }
            : new LaunchRequest { System = systemId, Action = "menu" });
        return false;
    }
}
