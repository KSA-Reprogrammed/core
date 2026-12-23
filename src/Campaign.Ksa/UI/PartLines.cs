using Brutal.ImGuiApi;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>
/// One line a system adds to a part's window: a key to press (<see cref="Act"/>), or a "Name: value" field. A
/// <c>Remote</c> key is for a kerbal on EVA beside the part: it works whether or not the part's vessel answers.
/// </summary>
internal readonly record struct PartLine(string Words, Action? Act = null, bool Enabled = true, bool Remote = false);

/// <summary>
/// Lines systems add to a part's window in flight, in whatever look shows: KSP's part action window (the KSP and
/// ZTheme looks, <see cref="Flight.FlightKspSkin"/>) or KSA's own popup and details window (our look), where they
/// come after the game's own items. A system registers one provider; a part it has nothing for gets no lines.
/// </summary>
internal static class PartLines
{
    private static readonly List<Func<Part, Vehicle, IEnumerable<PartLine>>> Providers = [];

    internal static void Add(Func<Part, Vehicle, IEnumerable<PartLine>> provider) => Providers.Add(provider);

    internal static IEnumerable<PartLine> Of(Part part, Vehicle vehicle) => Providers.SelectMany(p => p(part, vehicle));

    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(Part), "ShowContextMenu"), postfix: new HarmonyMethod(typeof(PartLines), nameof(AfterMenu)));

    // KSA's popup and details window list the part's items here; true closes the popup, as a game item does.
    private static void AfterMenu(Part __instance, Vehicle? vehicle, ref bool __result)
    {
        if (__result || vehicle is null || Providers.Count == 0) return;
        bool first = true;
        foreach (var line in Of(__instance, vehicle))
        {
            if (first) ImGui.Separator();
            first = false;
            if (line.Act is null) ImGui.Text(line.Words);
            else if (ImGui.MenuItem(line.Words, string.Empty, false, line.Enabled && (line.Remote || vehicle.IsControllable)))
            {
                line.Act();
                __result = true;
                return;
            }
        }
    }
}
