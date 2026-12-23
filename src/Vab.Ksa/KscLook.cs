using Brutal.Numerics;
using KSA;
using System.Reflection;

namespace Vab.Ksa;

/// <summary>
/// The space center's KSP looks (KSP's pictures, or ZTheme's), drawn by the science mod (Campaign.Ksa.Ksc.KscOverlay,
/// found by name as <see cref="KscCareer"/> finds the career). Without that mod, or with one that has none, the space
/// center keeps its own window and marks.
/// </summary>
internal static class KscLook
{
    private static bool sought;
    private static Func<bool>? shown, busy;
    private static Func<string?>? other;
    private static Action? turn;
    private static Func<IReadOnlyList<string>, Func<string, (int, int, double, string, string)>, Func<string, float, float2?>, string?, string?, bool,
        Action<string>, Action<string>, Action, string?>? draw;

    private static bool Found
    {
        get
        {
            if (sought) return draw != null;
            sought = true;
            Type? overlay = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Campaign.Ksa")?.GetType("Campaign.Ksa.Ksc.KscOverlay");
            T? Bound<T>(string name) where T : Delegate =>
                overlay?.GetMethod(name, BindingFlags.Public | BindingFlags.Static) is { } method ? (T?)Delegate.CreateDelegate(typeof(T), method, throwOnBindFailure: false) : null;
            (shown, busy, other, turn) = (Bound<Func<bool>>("Shown"), Bound<Func<bool>>("Busy"), Bound<Func<string?>>("Other"), Bound<Action>("Turn"));
            draw = Bound<Func<IReadOnlyList<string>, Func<string, (int, int, double, string, string)>, Func<string, float, float2?>, string?, string?, bool,
                Action<string>, Action<string>, Action, string?>>("Draw");
            if (overlay != null && (draw == null || shown == null || busy == null || other == null || turn == null))
            {
                draw = null;
                Log.Error("space center: the science mod's overlay is not the one this mod knows; the space center keeps its own window.");
            }
            return draw != null;
        }
    }

    /// <summary>A KSP look is on: its overlay stands for the space center's window and marks.</summary>
    internal static bool Shown => Found && shown!();

    /// <summary>KSP's facility menu is open: clicks on buildings wait, as KSP's input lock.</summary>
    internal static bool Busy => Found && busy!();

    /// <summary>The look a turn goes to, for the space center's own window; null when none.</summary>
    internal static string? Other => Found ? other!() : null;

    internal static void Turn()
    {
        if (Found) turn!();
    }

    /// <summary>The overlay for this frame (see Campaign.Ksa.Ksc.KscOverlay.Draw); the building its picker points at.</summary>
    internal static string? Draw(IReadOnlyList<string> ids, Func<string, (int, int, double, string, string)> facts, Func<string, float, float2?> place,
        string? pointed, string? opened, bool covered, Action<string> enter, Action<string> upgrade, Action leave) =>
        Found ? draw!(ids, facts, place, pointed, opened, covered, enter, upgrade, leave) : null;
}
