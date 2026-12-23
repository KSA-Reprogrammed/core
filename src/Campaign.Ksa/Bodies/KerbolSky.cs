using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>The Kerbol system's sky goes without the game's Milky Way pass, which draws green squares over it. Until its cause is found.</summary>
internal static class KerbolSky
{
    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(MilkyWayRenderer), nameof(MilkyWayRenderer.RenderMilkyWay)), prefix: new HarmonyMethod(typeof(KerbolSky), nameof(Drawn)));

    private static bool Drawn() => Universe.CurrentSystem?.Id != "Kerbol";
}
