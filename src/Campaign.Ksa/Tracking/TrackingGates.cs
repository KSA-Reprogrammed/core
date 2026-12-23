using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Tracking;

/// <summary>
/// What the tracking station's level allows in flight and on the map, as KSP's (<see cref="CampaignRules.PatchesAhead"/>):
/// how many changes of orbit ahead a trajectory is drawn, whether a burn can be planned at all, and whether asteroids
/// and comets are shown. Trajectories are worked out in full all the same (the game flies by them): only what is
/// drawn stops short.
/// </summary>
internal static class TrackingGates
{
    // Read where trajectories are worked out, off the main thread: set once a step, on it.
    private static volatile int patches = int.MaxValue;
    internal static int Ahead => patches;
    private static bool? objectsShown;
    private static CelestialSystem? objectsOf;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(FlightPlan), nameof(FlightPlan.ComputeCompleteTrajectory)),
            postfix: new HarmonyMethod(typeof(TrackingGates), nameof(AfterTrajectory)));
        harmony.Patch(AccessTools.Method(typeof(FlightComputer), nameof(FlightComputer.AddBurn)),
            prefix: new HarmonyMethod(typeof(TrackingGates), nameof(BeforeBurn)));
        harmony.Patch(AccessTools.Method(typeof(BurnContextMenu), nameof(BurnContextMenu.CanCreateBurnOn)),
            prefix: new HarmonyMethod(typeof(TrackingGates), nameof(BeforeCanBurn)));
    }

    /// <summary>Main thread, after each simulation step: the limits as the career has them now.</summary>
    internal static void Tick()
    {
        bool objects = true;
        int ahead = int.MaxValue;
        if (CampaignRuntime.State is { } state)
        {
            double limit = CampaignRules.PatchesAhead(state, CampaignRuntime.Content);
            if (!double.IsInfinity(limit)) ahead = (int)limit;
            objects = CampaignRules.SpaceObjects(state, CampaignRuntime.Content);
        }
        patches = ahead;
        // Asteroids and comets: their orbits and names, shown or not, set when that changes (or the system does).
        if (Universe.CurrentSystem is not { } system || (objectsShown == objects && ReferenceEquals(objectsOf, system))) return;
        // Nothing was hidden yet and nothing is to be: what the player set is left alone.
        if (objectsShown is not null || !objects)
            foreach (MinorBody body in system.All.OfType<MinorBody>()) body.ShowOrbit = objects;
        (objectsShown, objectsOf) = (objects, system);
    }

    // A trajectory has its patches: those past the limit are not drawn. With no limit nothing is touched.
    private static void AfterTrajectory(FlightPlan __instance)
    {
        int ahead = patches;
        if (ahead == int.MaxValue) return;
        var all = __instance.Patches;
        for (int i = 0; i < all.Count; i++) all[i].HidePatch = i > ahead;
    }

    private static bool BeforeCanBurn(ref bool __result) => patches > 0 || (__result = false);

    private static bool BeforeBurn()
    {
        if (patches > 0) return true;
        TimedAlert.Create("Planning a burn needs a better tracking station", new Brutal.Numerics.byte4(255, 170, 60, 255), 4.0);
        return false;
    }
}
