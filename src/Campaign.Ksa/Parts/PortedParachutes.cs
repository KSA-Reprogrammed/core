using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Parachutes of ported KSP parts open as KSP's do: once armed, as soon as the canopy and its lines would stand it.
/// <para>
/// The game adds a g limit: an armed canopy stays shut while its opening would pull harder than that on the
/// vehicle, 20 g unless the player sets another in the editor. Its own capsules come down behind a drogue and
/// never meet it. A KSP pod falls on its one main canopy, and passes that limit by a hair: a little less drag (a
/// slimmer stack, a pod falling nose first) and the canopy stays shut all the way to the ground. A part cannot say
/// its g limit in XML, so it is set here: off for every ported parachute, which the editor's G-Limit slider can
/// still change.
/// </para>
/// </summary>
internal static class PortedParachutes
{
    [ThreadStatic] private static bool inVacuum;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Parachute), nameof(Parachute.CreateComponents)),
            postfix: new HarmonyMethod(typeof(PortedParachutes), nameof(AfterCreate)));
        // What the editor shows as the part's default, and what a save compares with to know a setting was changed.
        harmony.Patch(AccessTools.Method(typeof(Parachute), nameof(Parachute.GetAuthoredTuning)),
            postfix: new HarmonyMethod(typeof(PortedParachutes), nameof(AfterAuthored)));
        // Never auto-deploy an armed canopy in vacuum (zero air density gives zero dynamic pressure, which would
        // otherwise pass the safety check at or below DeployAltitudeM, or anywhere when DeployAltitudeM is 0).
        harmony.Patch(AccessTools.Method(typeof(Parachute), nameof(Parachute.UpdateModules)),
            prefix: new HarmonyMethod(typeof(PortedParachutes), nameof(BeforeUpdate)),
            finalizer: new HarmonyMethod(typeof(PortedParachutes), nameof(AfterUpdate)));
        harmony.Patch(AccessTools.Method(typeof(ParachutePhysics), nameof(ParachutePhysics.ShouldAutoDeploy)),
            postfix: new HarmonyMethod(typeof(PortedParachutes), nameof(AfterShouldAutoDeploy)));
    }

    private static bool Ported(PartTemplate template) => template.Id.StartsWith("Ksp_", StringComparison.Ordinal);

    private static void BeforeUpdate(in ModuleUpdateContext context) =>
        inVacuum = context.States.Environment.AtmosphericDensity <= 0f;

    private static Exception? AfterUpdate(Exception? __exception)
    {
        inVacuum = false;
        return __exception;
    }

    private static void AfterShouldAutoDeploy(ref bool __result)
    {
        if (inVacuum) __result = false;
    }

    private static void AfterCreate(Part part, PartTemplate template)
    {
        if (!Ported(template)) return;
        foreach (Parachute parachute in part.Modules.Get<Parachute>()) parachute.Tuning.GLimit = 0;
    }

    private static void AfterAuthored(Parachute __instance, ref ChuteTuning __result)
    {
        if (Ported(__instance.Parent.Template)) __result.GLimit = 0;
    }
}
