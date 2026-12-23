using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Campaign.Core.Physics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Physics;

/// <summary>
/// KSP's stability assist in the air, for profiles with <see cref="PhysicsProfile.KspAero"/>. With no target set, the
/// game's flight computer only stops the vehicle turning: a steady push of the air, which it answers with a steady
/// small turn, walks the nose out of the wind until the engine can hold it no more. KSP's holds the heading the player
/// left. So once the keys are let go, the heading the vehicle can stop at is given to the computer as a custom target
/// for the length of the computer's run: the game's own tracking then does the holding, and everything that reads the
/// computer still finds it in the mode the player chose.
/// </summary>
internal static class HeadingHold
{
    /// <summary>rad/s: turning faster than this the vehicle tumbles, and is slowed before a heading is taken.</summary>
    private const double Tumbling = 1;
    /// <summary>Seconds of turning the heading is put ahead by, at most.</summary>
    private const double LongestStop = 0.5;

    private sealed class Heading
    {
        internal bool Held;
        internal VehicleReferenceFrame Frame;
        internal doubleQuat Body2Frame;
    }

    private static readonly ConditionalWeakTable<PartTree, Heading> Headings = new();

    internal static void Install(Harmony harmony)
    {
        // After the pilot's and probe's SAS levels have had their say (Crew.Autopilot), around the wheels' reading of the errors.
        harmony.Patch(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer"),
            prefix: new HarmonyMethod(typeof(HeadingHold), nameof(Before)) { priority = Priority.Low },
            finalizer: new HarmonyMethod(typeof(HeadingHold), nameof(After)));
        harmony.Patch(AccessTools.Method(typeof(FlightComputer), "UpdateAttitudeTrackError"),
            postfix: new HarmonyMethod(typeof(HeadingHold), nameof(OnTarget)));
    }

    // Exactly on its target, as a vehicle is when the heading it has is taken, the game's error is not a number one time
    // in ten (the root of a rounding below zero), and stops the vehicle's physics for as long as the target stands.
    private static void OnTarget(FlightComputer __instance)
    {
        if (__instance.ErrorAngles.IsNaN()) __instance.ErrorAngles = Brutal.Numerics.float3.Zero;
    }

    // Worker thread of the vehicle's physics.
    private static void Before(VehicleUpdateState vehicleState, out FlightComputerRollMode? __state)
    {
        __state = null;
        var computer = vehicleState.FlightComputer;
        ref var nav = ref vehicleState.FlightComputerNavigation;
        var heading = Headings.GetOrCreateValue(vehicleState.ReadOnlyVehicle.Parts);
        if (!PhysicsRuntime.Active.KspAero || computer.AttitudeMode != FlightComputerAttitudeMode.Auto
            || computer.AttitudeTrackTarget != FlightComputerAttitudeTrackTarget.None || !computer.CustomAttitudeTarget.IsNearlyZero()
            || (vehicleState.ManualControlInputs.ThrusterCommandFlags & ThrusterMapFlagsEx.AllRotation) != 0
            || vehicleState.GetReadOnlyEnvironment().AtmosphericDensity <= 0 || vehicleState.GetReadOnlyProps().Situation.HasTerrainContact()
            || computer.AttitudeFrame.GetFrame2Cci(in nav, computer.Burn) is not { } frame2Cci)
        {
            heading.Held = false;
            return;
        }
        if (!heading.Held || heading.Frame != computer.AttitudeFrame)
        {
            double turning = nav.BodyRates.Length();
            heading.Held = turning < Tumbling;
            if (!heading.Held) return;
            heading.Frame = computer.AttitudeFrame;
            heading.Body2Frame = doubleQuat.Concatenate(nav.Body2Cci, frame2Cci.Inverse());
            double authority = Math.Min(computer.TvcTorqueAuthority.Y, computer.TvcTorqueAuthority.Z);
            if (authority > 0 && turning > 1e-6)
                heading.Body2Frame = doubleQuat.Concatenate(QuaternionEx.CreateFromAxisAngle(nav.BodyRates / turning,
                    turning * Math.Min(turning / authority, LongestStop)), heading.Body2Frame);
        }
        __state = computer.RollMode;
        computer.RollMode = FlightComputerRollMode.Decoupled;
        computer.AttitudeTrackTarget = FlightComputerAttitudeTrackTarget.Custom;
        computer.CustomAttitudeTarget = computer.AttitudeFrame.QuaternionToEulerAngles(doubleQuat.Concatenate(computer.Ctrl2Asmb, heading.Body2Frame));
    }

    private static void After(VehicleUpdateState vehicleState, FlightComputerRollMode? __state)
    {
        if (__state is not { } roll) return;
        var computer = vehicleState.FlightComputer;
        computer.RollMode = roll;
        computer.AttitudeTrackTarget = FlightComputerAttitudeTrackTarget.None;
        computer.CustomAttitudeTarget = double3.Zero;
    }
}
