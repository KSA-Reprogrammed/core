using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The game empties a radiation belt below a mirror altitude of 200 to 600 km, Earth's atmospheric loss, whatever the
/// body. Around Kerbol's small bodies that is most of the field: Kerbalism's belts (tools/port_kerbol.py)
/// sit 0.3 to 1 radii up, 180 km over Kerbin's surface, 30 km over Moho's. Here the loss band is taken at the same
/// share of the body's radius as Earth's (3 to 9 %): Earth is unchanged, Kerbin's belts start some 20 km up.
/// The radius is passed from the field sample to the belt sum, both on the same thread.
/// </summary>
internal static class BeltLoss
{
    private const double EarthRadius = 6_371_000;
    [ThreadStatic] private static double radius;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Radiation), nameof(Radiation.SampleField)), prefix: new HarmonyMethod(typeof(BeltLoss), nameof(BeforeSample)));
        harmony.Patch(AccessTools.Method(typeof(Radiation), nameof(Radiation.ComputeBeltDoseRate)), prefix: new HarmonyMethod(typeof(BeltLoss), nameof(BeforeBelts)));
    }

    private static void BeforeSample(double bodyRadius) => radius = bodyRadius;

    private static void BeforeBelts(ref double mirrorAltitude)
    {
        if (radius > 0) mirrorAltitude *= EarthRadius / radius;
        radius = 0;
    }
}
