using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The game keeps each part's place in its vehicle once worked out, and forgets it when the part moves; but a moved
/// part forgets only its own place, not its sub-parts'. A sub-part whose place was read while its part still stood
/// where it was made (at the vehicle's origin, before being put in place) keeps that place: a gimballed engine
/// whose nozzle sub-part also draws the swinging bell has it read that early, and its flame then starts where the
/// engine was made, metres up the stack from the bell. Here a part that moves forgets its sub-parts' places too.
/// </summary>
internal static class SubPartPoses
{
    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(Part), nameof(Part.ResetCachedPosMatrixValues)),
            postfix: new HarmonyMethod(typeof(SubPartPoses), nameof(AfterReset)));

    private static void AfterReset(Part __instance)
    {
        foreach (var sub in __instance.SubParts) sub.ResetCachedPosMatrixValues();
    }
}
