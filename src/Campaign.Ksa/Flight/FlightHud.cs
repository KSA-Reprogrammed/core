using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Flight;

/// <summary>
/// The flight UI's looks on the shared switch: KSP's and ZTheme's
/// (<see cref="FlightKspSkin"/>, from the flight folder's ui / ui-ztheme), or KSA's own HUD ("KSA":
/// named apart from the other screens' "Ours", so turning one of those to our look leaves flight on KSP's). While a KSP look
/// shows, KSA's gauge canvases it stands for are neither drawn nor laid out, and a right-clicked part opens KSP's part
/// action window instead of KSA's popup; the rest of KSA's UI stays (the menu bar, burn planning, radiation and
/// what mods hang there, such as the flight computer mod's tools). Inert when the flight folder is absent.
/// </summary>
internal static class FlightHud
{
    /// <summary>KSA's gauge canvases (Content/Core/Gauges.xml ids) the KSP look replaces.</summary>
    private static readonly HashSet<string> Replaced = new(StringComparer.Ordinal)
        { "Navball", "Altitude", "Telemetry", "GameTime", "Sequence", "CrewPortraits", "Resources", "PitchYawRoll", "AutopilotSettings", "KittenFlightControl", "EngineControl" };

    internal static KspLooks<ILook>? Looks;
    private static bool covering;

    /// <summary>Whether the KSP look drew flight's screen last frame.</summary>
    internal static bool Covering => covering;

    internal static void Install(Harmony harmony, string directory)
    {
        string folder = Path.Combine(directory, "flight");
        Looks = new KspLooks<ILook>(new FlightKspSkin(KspTheme.Stock, folder), new FlightKspSkin(KspTheme.ZTheme, folder), new NamedLook("KSA", () => true));
        harmony.Patch(AccessTools.Method(typeof(GaugeCanvas), nameof(GaugeCanvas.OnDrawUi)), prefix: new HarmonyMethod(typeof(FlightHud), nameof(CanvasUi)));
        harmony.Patch(AccessTools.Method(typeof(GaugeCanvas), nameof(GaugeCanvas.Render)), prefix: new HarmonyMethod(typeof(FlightHud), nameof(CanvasRender)));
        harmony.Patch(AccessTools.Method(typeof(Part), nameof(Part.OnDrawUi)), prefix: new HarmonyMethod(typeof(FlightHud), nameof(PartUi)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.OnMouseButton)), prefix: new HarmonyMethod(typeof(FlightHud), nameof(MouseButton)));
        Portraits.Install(harmony, directory);
    }

    // Vehicle.OnMouseButton takes a right click (released, not after a drag) on a part as PartClicked; one off the
    // parts and off the UI closes the KSP look's unpinned part windows, as in KSP.
    private static void MouseButton(Vehicle __instance, GlfwMouseButton button, GlfwButtonAction action)
    {
        if (covering && button == GlfwMouseButton.Number2 && action == GlfwButtonAction.Release && __instance.Highlighted is null
            && !ImGui.GetIO().WantCaptureMouse && !Program.InputViewport.GetActiveController().IsMouseDrag() && Looks?.Current is FlightKspSkin skin)
            skin.Deselect();
    }

    private static bool CanvasUi(GaugeCanvas __instance) => !(covering && Replaced.Contains(__instance.Id));

    private static bool CanvasRender(GaugeCanvas __instance) => !(covering && Replaced.Contains(__instance.Id));

    // Part.OnDrawUi opens KSA's popup on PartClicked: taken first for KSP's window (the part's modules still draw).
    private static void PartUi(Part __instance, Vehicle? vehicle, IGameViewport inViewport)
    {
        if (!covering || !__instance.PartClicked || !inViewport.IsMain() || vehicle is null) return;
        __instance.PartClicked = false;
        if (Looks?.Current is FlightKspSkin skin) skin.Open(__instance, vehicle);
    }

    /// <summary>One frame; KSA's canvases come back the frame after the KSP look stops drawing (out of flight, under a menu).</summary>
    internal static void Draw(bool shown = true) => covering = shown && Looks?.Current is FlightKspSkin skin && skin.Draw();
}
