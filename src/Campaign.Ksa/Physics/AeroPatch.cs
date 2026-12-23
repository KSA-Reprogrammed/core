using System.Numerics;
using Brutal.Numerics;
using Campaign.Core.Physics;
using HarmonyLib;
using KSA;
using KSA.Aero;

namespace Campaign.Ksa.Physics;

/// <summary>
/// KSP-like air for profiles with <see cref="PhysicsProfile.KspAero"/>. The game's law holds Mach at 1.3 or more, so
/// below it a vehicle's drag is scaled by <see cref="ScaleMath.SubsonicDragShare"/>; its side force, which is what turns
/// a rocket over, by <see cref="ScaleMath.SideForceShare"/> at every speed, fading about as KSP's does, and by
/// <see cref="ScaleMath.SmallAngleShare"/> while it turns the nose out of the wind: what rights a vehicle stays whole.
/// The vehicle keeps its shapes, shielding and the law's own stability bounds.
/// </summary>
internal static class AeroPatch
{
    /// <summary>The Mach number of the vehicle whose loads this thread is working out, under KSP aerodynamics.</summary>
    [ThreadStatic] private static double? mach;

    internal static double? Mach => mach;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(PhysicsStates), "ComputeAerodynamicLoads"),
            prefix: new HarmonyMethod(typeof(AeroPatch), nameof(BeforeLoads)),
            finalizer: new HarmonyMethod(typeof(AeroPatch), nameof(AfterLoads)));
        harmony.Patch(AccessTools.Method(typeof(LocalInclinationLaw), nameof(LocalInclinationLaw.ComputeLoads)),
            postfix: new HarmonyMethod(typeof(AeroPatch), nameof(Scale)));
    }

    private static void BeforeLoads(in PhysicsEnvironment environment, double3 airVelocityBub) =>
        mach = PhysicsRuntime.Active.KspAero && environment.SpeedOfSound > 0 ? airVelocityBub.Length() / environment.SpeedOfSound : null;

    private static void AfterLoads() => mach = null;

    // Along the wind the loads are drag; across it, and turning the vehicle, they are its side force.
    private static void Scale(Vector3 flowDirectionAsmb, ref SurfaceLoads __result)
    {
        if (mach is not { } m) return;
        float drag = (float)ScaleMath.SubsonicDragShare(m), side = (float)ScaleMath.SideForceShare(m);
        var force = __result.ForcePerDynamicPressure;
        var along = Vector3.Dot(force, flowDirectionAsmb) * flowDirectionAsmb;
        // The vehicle's axis nearest the wind, as each of KSP's drag cubes has six faces: a moment about flow × axis opens the angle.
        var size = Vector3.Abs(flowDirectionAsmb);
        var axis = size.X >= size.Y && size.X >= size.Z ? Vector3.UnitX : size.Y >= size.Z ? Vector3.UnitY : Vector3.UnitZ;
        var opens = Vector3.Cross(flowDirectionAsmb, axis) * Vector3.Dot(flowDirectionAsmb, axis);
        float turn = Vector3.Dot(__result.MomentPerDynamicPressure, opens) > 0 ? side * (float)ScaleMath.SmallAngleShare(Vector3.Cross(flowDirectionAsmb, axis).Length()) : side;
        __result = new SurfaceLoads(drag * along + side * (force - along), __result.MomentPerDynamicPressure * turn,
            __result.MomentStiffnessBound * side, __result.MomentDampingBound * side);
    }
}
