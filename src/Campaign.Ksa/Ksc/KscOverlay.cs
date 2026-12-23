using Brutal.Numerics;

namespace Campaign.Ksa.Ksc;

/// <summary>
/// The space center's overlay as KSP1 draws it, for its KSP looks (KSP's pictures, or ZTheme's): the top bar with the
/// clock, the time warp and the exit; the funds, reputation and science widgets; the building picker down the left;
/// the tip of the building under the pointer; the facility menu a right click opens over a building. Laid out as
/// KSP lays it out (tools/port_ksp_ksc_ui.py: the mod's ksc/ui, ksc/ui-ztheme); see <see cref="KscKspSkin"/>.
/// The space center (the editor mod) owns the buildings, the camera and the clicks in the world: it asks
/// <see cref="Shown"/> each frame, leaves its own window and marks out and calls <see cref="Draw"/> with its buildings
/// (found by name, as the career's other screens are). Without this mod it keeps a window of its own.
/// </summary>
public static class KscOverlay
{
    private static readonly KspLooks<KscKspSkin> Looks = new(new KscKspSkin(KspTheme.Stock), new KscKspSkin(KspTheme.ZTheme));

    /// <summary>The mod's ksc folder, where each theme's layout and pictures are (ui, ui-ztheme).</summary>
    internal static string Folder { get; set; } = "";

    /// <summary>This mod draws the space center's overlay: the space center leaves its own window and marks to it.</summary>
    public static bool Shown() => true;

    /// <summary>A facility menu is open: as KSP's input lock, a click on a building does nothing until it is closed.</summary>
    public static bool Busy() => Looks.Current.Menu != null;

    /// <summary>The look a turn goes to (for the space center's own window), or null.</summary>
    public static string? Other() => Looks.Other;

    public static void Turn() => Looks.Turn();

    /// <summary>
    /// Draws the overlay this frame. <paramref name="ids"/>: the space center's buildings; <paramref name="facts"/>: a
    /// building's level (from 1), its highest, what its next costs (not a number: nothing to pay), what it allows now
    /// and at the next; <paramref name="place"/>: where on the screen (pixels) a point so many metres over it is, null when
    /// behind the camera; <paramref name="pointed"/>: the building under the pointer in the world; <paramref name="opened"/>:
    /// the one right-clicked this frame; <paramref name="covered"/>: a building's screen is open. The building the picker
    /// points at comes back, for the space center to light; null when none.
    /// </summary>
    public static string? Draw(IReadOnlyList<string> ids, Func<string, (int Level, int Top, double Cost, string Now, string Next)> facts,
        Func<string, float, float2?> place, string? pointed, string? opened, bool covered, Action<string> enter, Action<string> upgrade, Action leave) =>
        Looks.Current.Draw(new KscView(ids, facts, place, pointed, opened, covered, enter, upgrade, leave));
}

/// <summary>What the space center hands the overlay for a frame (<see cref="KscOverlay.Draw"/>).</summary>
internal sealed record KscView(IReadOnlyList<string> Ids, Func<string, (int Level, int Top, double Cost, string Now, string Next)> Facts,
    Func<string, float, float2?> Place, string? Pointed, string? Opened, bool Covered, Action<string> Enter, Action<string> Upgrade, Action Leave);
