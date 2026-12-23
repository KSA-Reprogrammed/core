using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// A minimised game goes on. A minimised window has no size; the game makes itself a swapchain of no size for it
/// and stops ("Viewport dimensions must both be positive") when it rebuilds its renderer to match: minimising the
/// game ends it, and what was not saved is lost. So before a rebuild, while the window is minimised, the game
/// waits until it is brought back; or, told not to wait, puts it back itself, behind whatever is in front and without
/// taking the keyboard. Then a new swapchain, for the window as it
/// is again, in place of the one of no size the renderer holds for current.
/// </summary>
internal static class MinimisedWindow
{
    private const int ShowNoActivate = 4;

    private delegate bool EachWindow(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EachWindow each, IntPtr state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);

    private static MethodInfo? pollEvents;
    /// <summary>Off where nobody is there to bring the window back.</summary>
    internal static bool Waits = true;

    internal static void Install(Harmony harmony)
    {
        // The game's own event pump, found by name: its windowing library is not one this mod references.
        pollEvents = AccessTools.Field(typeof(Program), "_window")?.FieldType.Assembly.GetTypes()
            .FirstOrDefault(type => type.Name == "Glfw")?.GetMethod("PollEvents", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        if (pollEvents is null) Log.Error("the game's event pump was not found: a minimised game is put back at once instead of waiting.");
        harmony.Patch(AccessTools.Method(typeof(Program), nameof(Program.RebuildRenderer)),
            prefix: new HarmonyMethod(typeof(MinimisedWindow), nameof(BeforeRebuild)));
    }

    private static void BeforeRebuild()
    {
        // The renderer is rebuilt on the thread that owns the game's windows (the process's "main window" is not
        // one of them: that is the loader's console).
        if (!Minimised(restore: false)) return;
        if (!Waits || pollEvents is null)
            Minimised(restore: true);   // same thread: a window has its size back when ShowWindow returns
        else
            while (Minimised(restore: false))
            {
                pollEvents.Invoke(null, null);
                Thread.Sleep(50);
            }
        Traverse.Create(typeof(Program)).Field("_renderer").Method("Rebuild", GameSettings.GetPresentMode()).GetValue();
        Log.Info("the game's window was minimised: its renderer is rebuilt for the window as it is again.");
    }

    private static bool Minimised(bool restore)
    {
        bool any = false;
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            if (IsIconic(window))
            {
                any = true;
                if (restore) ShowWindow(window, ShowNoActivate);
            }
            return true;
        }, IntPtr.Zero);
        return any;
    }
}
