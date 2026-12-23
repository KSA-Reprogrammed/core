using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Reaction wheels for ported KSP parts. The game turns a vehicle with thrusters and gimballed engines only; a
/// KSP pod, probe core or wheel part twists the vehicle from inside, for electricity, and every KSP design counts
/// on it. Which part twists how hard comes from the port (<c>ported/&lt;mod&gt;/wheels.json</c>, written by
/// tools/port_ksp_parts.py from KSP's ModuleReactionWheel).
/// <para>
/// The wheels obey the game's own flight computer: its attitude modes, its navball targets and the player's keys.
/// About an axis where they are stronger than the vehicle's thrusters they take the steering over: the thrusters
/// are not asked to turn the vehicle there (they still move it sideways), so no propellant is spent on what the
/// wheels do for electricity, and the vehicle turns as briskly as the wheels can stop it again rather than at the
/// computer's rate limit, a few degrees a second meant to spare propellant. Where thrusters are the stronger, or
/// a gimballed engine is steering, the wheels only help, at the computer's pace. Each time the computer runs, the torque the wheels give is worked out from the attitude error
/// the computer has just measured; the physics then applies that torque as a pure couple, and the batteries pay
/// for it. Without power, without control of the vehicle, or in time warp, the wheels give nothing.
/// </para>
/// <para>
/// Torque is counted about the vehicle's own axes (roll about the stack) whichever way a part is turned: KSP
/// wheels are as strong about every axis, so this only matters for parts nobody ships.
/// </para>
/// </summary>
internal static class ReactionWheels
{
    private sealed record Wheel(double[] Torque, double Watts);

    /// <summary>The wheels of one vehicle: what they can do together, and what the flight computer last asked.</summary>
    private sealed class Fit
    {
        internal int PartCount;
        internal Part[] Carriers = [];
        internal double[] Watts = [];
        /// <summary>Most torque about the vehicle's X (roll), Y and Z, N·m.</summary>
        internal double3 Limit;
        /// <summary>Torque asked for, about the same axes; held until the computer runs again.</summary>
        internal double3 Torque;
        /// <summary>Share of full power that torque takes, 0 to 1.</summary>
        internal double Effort;
        /// <summary>What else turns the vehicle, as an acceleration about each of the computer's control axes:
        /// drag, a thrust off centre, the ground it stands on. Measured, so that the wheels can cancel it.</summary>
        internal readonly double[] Outside = new double[3];
        /// <summary>For that measure: the turning rate at the computer's last run, the acceleration the wheels
        /// gave since, and whether both are of that last run.</summary>
        internal readonly double[] Was = new double[3], Gave = new double[3];
        internal readonly bool[] Fresh = new bool[3];

        internal void Forget()
        {
            Array.Clear(Outside);
            Array.Clear(Fresh);
        }
        internal bool Powered = true;
    }

    // The wheels' torque is set each time the flight computer runs and held until it runs again: ten times a
    // second unless the player's settings say otherwise. Everything the wheels do is paced on that beat, so that a
    // held torque never carries the vehicle past what was asked: a rate error is answered over three beats (0.3 s
    // at least), and the last of an angle error is closed at the same unhurried tempo.
    private const double Tempo = 0.3, BeatsPerTempo = 3;
    // Further out the vehicle comes in on the braking curve the wheels can hold with this share of their torque,
    // the rest being kept to correct with.
    private const double BrakingShare = 0.6;
    // Steering alone, the wheels turn at the rate a second of their full torque gives, a radian a second at most.
    private const double SpinUp = 1.0, Brisk = 1.0;
    // Within these the wheels rest (0.03 degrees; a turn in a month), so a settled vehicle can go on rails.
    private const double RestAngle = 5e-4, RestRate = 2e-6;
    // Above this simulation speed the game locks the player's controls out for time warp. The wheels rest too: a
    // vehicle they kept steering could not go on rails, and the warp would crawl.
    private const double WarpLockout = 30;

    private static readonly Dictionary<string, Wheel> Wheels = [];
    private static readonly ConditionalWeakTable<PartTree, Fit> Fits = [];
    /// <summary>The working wheels of the vehicle whose flight computer is running on this thread, if it has any.</summary>
    [ThreadStatic] private static Fit? steering;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        foreach (string file in Directory.GetFiles(ported, "wheels.json", SearchOption.AllDirectories))
            foreach (var (part, wheel) in JsonSerializer.Deserialize<Dictionary<string, Wheel>>(File.ReadAllText(file)) ?? [])
                if (wheel.Torque is { Length: 3 }) Wheels[part] = wheel;
        if (Wheels.Count == 0) return;

        harmony.Patch(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer"),
            prefix: new HarmonyMethod(typeof(ReactionWheels), nameof(BeforeFlightComputer)),
            postfix: new HarmonyMethod(typeof(ReactionWheels), nameof(AfterFlightComputer)));
        harmony.Patch(AccessTools.Method(typeof(FlightComputer), "SelectJetsToFire"),
            prefix: new HarmonyMethod(typeof(ReactionWheels), nameof(BeforeJets)));
        harmony.Patch(AccessTools.Method(typeof(PhysicsStates), nameof(PhysicsStates.ComputeDerivatives),
                [typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                 typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                 typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree)]),
            postfix: new HarmonyMethod(typeof(ReactionWheels), nameof(AfterDerivatives)));
        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)),
            postfix: new HarmonyMethod(typeof(ReactionWheels), nameof(AfterModules)));
        Log.Info($"reaction wheels: {Wheels.Count} ported part(s) carry one.");
    }

    /// <summary>Most torque a vehicle's wheels give about its X (roll), Y and Z, N·m; zero without wheels.</summary>
    internal static double3 Limit(Vehicle vehicle) => Fits.TryGetValue(vehicle.Parts, out var fit) ? fit.Limit : double3.Zero;

    /// <summary>About each of the flight computer's control axes, whether the wheels turn the vehicle at least as hard
    /// as its thrusters, so that the thrusters are left out of turning it there.</summary>
    internal static (bool X, bool Y, bool Z) Lead(Vehicle vehicle)
    {
        var computer = vehicle.FlightComputer;
        var reach = Limit(vehicle).Transform(computer.Ctrl2Asmb.Inverse());
        var thrusters = computer.RcsTorqueAuthority;
        return (Leads(computer, double3.UnitX, reach.X, thrusters.X), Leads(computer, double3.UnitY, reach.Y, thrusters.Y),
            Leads(computer, double3.UnitZ, reach.Z, thrusters.Z));
    }

    /// <summary>Torque the wheels are giving, about the same axes.</summary>
    internal static double3 Torque(Vehicle vehicle) =>
        Fits.TryGetValue(vehicle.Parts, out var fit) && fit.Powered ? fit.Torque : double3.Zero;

    /// <summary>Main thread: watts the vehicle's reaction wheels are currently drawing, and a part on their circuit.</summary>
    internal static (double Watts, Part? Carrier) ActiveDemand(Vehicle vehicle)
    {
        if (!Fits.TryGetValue(vehicle.Parts, out var fit) || fit.Carriers.Length == 0 || !fit.Powered || fit.Effort <= 0)
            return (0, null);
        double watts = 0;
        for (int i = 0; i < fit.Watts.Length; i++) watts += fit.Watts[i] * fit.Effort;
        return watts > 0 ? (watts, fit.Carriers[0]) : (0, null);
    }

    /// <summary>Main thread, between simulation steps: counts the wheels of every vehicle whose parts changed.</summary>
    internal static void Refresh()
    {
        if (Wheels.Count == 0 || Universe.CurrentSystem is not { } system) return;
        foreach (var body in system.All.AsSpan())
        {
            if (body is not Vehicle vehicle || vehicle.Parts is not { Root: not null } tree) continue;
            if (Fits.TryGetValue(tree, out var known) && known.PartCount == tree.Count) continue;
            var carriers = new List<Part>();
            var watts = new List<double>();
            var limit = double3.Zero;
            var parts = new PartTreeIterator(tree.Root);
            while (parts.GetNextNode() is { } part)
            {
                if (!Wheels.TryGetValue(part.Template.Id, out var wheel)) continue;
                carriers.Add(part);
                watts.Add(wheel.Watts);
                limit += new double3(wheel.Torque[0], wheel.Torque[1], wheel.Torque[2]);
            }
            Fits.AddOrUpdate(tree, new Fit { PartCount = tree.Count, Carriers = [.. carriers], Watts = [.. watts], Limit = limit });
        }
    }

    // Worker thread of the vehicle's physics, around one run of its flight computer.
    private static void BeforeFlightComputer(VehicleUpdateState vehicleState)
    {
        var vehicle = vehicleState.ReadOnlyVehicle;
        steering = Fits.TryGetValue(vehicle.Parts, out var fit) && fit.Carriers.Length > 0 && fit.Powered && vehicle.IsControllable
            && Universe.GetSimulationSpeed() <= WarpLockout ? fit : null;
    }

    // The computer is about to choose the thrusters to fire. About the axes the wheels lead, it is not to turn the
    // vehicle with them, whether to follow a target or on the player's keys.
    private static void BeforeJets(FlightComputer __instance, ref float3 rotationalImpulseCmd, ref ThrusterMapFlags directCmd)
    {
        if (steering is not { } fit) return;
        var reach = fit.Limit.Transform(__instance.Ctrl2Asmb.Inverse());
        if (Leads(__instance, double3.UnitX, reach.X, __instance.RcsTorqueAuthority.X))
        {
            rotationalImpulseCmd.X = 0;
            directCmd &= ~(ThrusterMapFlags.RollRight | ThrusterMapFlags.RollLeft);
        }
        if (Leads(__instance, double3.UnitY, reach.Y, __instance.RcsTorqueAuthority.Y))
        {
            rotationalImpulseCmd.Y = 0;
            directCmd &= ~(ThrusterMapFlags.PitchUp | ThrusterMapFlags.PitchDown);
        }
        if (Leads(__instance, double3.UnitZ, reach.Z, __instance.RcsTorqueAuthority.Z))
        {
            rotationalImpulseCmd.Z = 0;
            directCmd &= ~(ThrusterMapFlags.YawRight | ThrusterMapFlags.YawLeft);
        }
    }

    /// <summary>The vehicle's resistance to turning about an axis of the computer's control frame, kg·m².</summary>
    private static double Inertia(FlightComputer computer, double3 axis)
    {
        var along = axis.Transform(computer.Ctrl2Asmb);
        return Math.Max(double3.Dot(along, along.Transform(in computer.TotalMassPropsBody.Inertia)), 1e-3);
    }

    /// <summary>The wheels turn the vehicle about this control axis at least as hard as its thrusters do.</summary>
    private static bool Leads(FlightComputer computer, double3 axis, double reach, float thrusters) =>
        reach != 0 && Math.Abs(reach) / Inertia(computer, axis) >= thrusters;

    // The computer has measured the attitude error and commanded the game's own actuators; the wheels add theirs.
    private static void AfterFlightComputer(VehicleUpdateState vehicleState)
    {
        if (!Fits.TryGetValue(vehicleState.ReadOnlyVehicle.Parts, out var fit) || fit.Carriers.Length == 0) return;
        var torque = double3.Zero;
        double visit = double.PositiveInfinity;
        if (steering == fit)
            torque = Steer(vehicleState.FlightComputer, vehicleState.FlightComputerNavigation.BodyRates, vehicleState.ManualControlInputs.ThrusterCommandFlags, fit, ref visit);
        else
            fit.Forget();
        steering = null;
        fit.Torque = torque;
        fit.Effort = (Share(torque.X, fit.Limit.X) + Share(torque.Y, fit.Limit.Y) + Share(torque.Z, fit.Limit.Z)) / 3;
        ref var output = ref vehicleState.FlightComputerOutput;
        // A vehicle with nothing commanded may be put on rails, where nothing turns it.
        if (fit.Effort > 0) output.AnyActuatorCommanded = true;
        if (double.IsFinite(visit)) output.RequestWakeup(visit, PhysicsStepLimit.FlightComputerMisc);
    }

    private static double Share(double torque, double limit) => limit > 0 ? Math.Abs(torque) / limit : 0;

    /// <summary>The torque the wheels give now, about the vehicle's axes, and when the computer should look again.</summary>
    private static double3 Steer(FlightComputer computer, double3 bodyRates, ThrusterMapFlags keys, Fit fit, ref double visit)
    {
        // The computer steers in its control frame, a quarter-turn arrangement of the vehicle's axes.
        var toVehicle = computer.Ctrl2Asmb;
        var toControl = toVehicle.Inverse();
        var reach = fit.Limit.Transform(toControl);
        var drift = computer.AngularAccelerationBody.Transform(toControl);
        var turning = bodyRates.Transform(toControl);
        double since = computer.ControlDeltaTime;
        bool holding = computer.AttitudeMode == FlightComputerAttitudeMode.Auto;
        double beat = 1 / Math.Clamp(GameSettings.Current.Simulation.MaxFlightComputerRate, 0.1, 50);
        double tempo = Math.Max(Tempo, BeatsPerTempo * beat);
        double soonest = visit;
        var command = new double3(
            Axis(0, double3.UnitX, turning.X, computer.ErrorAngles.X, computer.ErrorRates.X, drift.X, Math.Abs(reach.X), computer.RcsTorqueAuthority.X, computer.TvcTorqueAuthority.X, ThrusterMapFlags.RollRight, ThrusterMapFlags.RollLeft),
            Axis(1, double3.UnitY, turning.Y, computer.ErrorAngles.Y, computer.ErrorRates.Y, drift.Y, Math.Abs(reach.Y), computer.RcsTorqueAuthority.Y, computer.TvcTorqueAuthority.Y, ThrusterMapFlags.PitchUp, ThrusterMapFlags.PitchDown),
            Axis(2, double3.UnitZ, turning.Z, computer.ErrorAngles.Z, computer.ErrorRates.Z, drift.Z, Math.Abs(reach.Z), computer.RcsTorqueAuthority.Z, computer.TvcTorqueAuthority.Z, ThrusterMapFlags.YawRight, ThrusterMapFlags.YawLeft));
        visit = soonest;
        return command.Transform(toVehicle);

        double Axis(int index, double3 axis, double now, double angle, double rate, double disturbed, double most, float thrusters, float gimbals, ThrusterMapFlags more, ThrusterMapFlags less)
        {
            ref double outside = ref fit.Outside[index];
            if (most <= 0) return 0;
            if (!holding)
            {
                outside = 0;
                fit.Fresh[index] = false;
                // By hand, as KSP with its stability assist off: a key twists with all the wheels have, and
                // letting go leaves the vehicle turning.
                bool up = (keys & more) != 0, down = (keys & less) != 0;
                if (up == down) return 0;
                soonest = Math.Min(soonest, beat);
                return up ? most : -most;
            }
            double inertia = Inertia(computer, axis), authority = most / inertia;
            // The computer's own actuators steer about this axis too: stronger thrusters, or a gimballed engine.
            // There the wheels keep to the computer's pace; where they lead, to their own.
            bool shared = gimbals > 0 || !Leads(computer, axis, most, thrusters);
            double pace = shared ? computer.RateLimit : Math.Max(computer.RateLimit, Math.Min(authority * SpinUp, Brisk));

            // The way in: how fast the vehicle should be closing on the target from this far out, and the
            // acceleration that keeps it on that course. Far out it cruises at the pace; closer it brakes steadily,
            // as hard as the wheels can with a margin; the last of it eases in, ever slower. (A key held in this
            // mode is already in the errors: the computer makes it a rate to keep.)
            double far = Math.Abs(angle), side = Math.Sign(angle);
            double easing = far / tempo, braking = Math.Sqrt(2 * BrakingShare * authority * far);
            double closing = Math.Min(Math.Min(easing, braking), pace), course;
            if (closing == easing) course = -rate / tempo;
            else if (closing == braking) course = side * BrakingShare * authority * Math.Clamp(-side * rate / Math.Max(braking, 1e-9), 0, 1);
            else course = 0;
            double excess = rate + side * closing;

            // What else is turning the vehicle, or holding it: whatever its rate changed by since the last beat
            // beyond what the wheels gave. A free turn takes a fraction of the wheels' torque; a vehicle standing
            // on the ground, dragged by the air or pushed by an engine off its centre takes what that takes, and
            // this is how the wheels come to give it. Where the computer's own actuators steer, that is their job.
            if (shared) outside = 0;
            else if (fit.Fresh[index] && since > 0 && since < 3 * beat)
                outside = Math.Clamp(outside + Math.Min(since / tempo, 1) * ((now - fit.Was[index]) / since - fit.Gave[index] - outside), -authority, authority);
            fit.Was[index] = now;
            fit.Fresh[index] = !shared;

            if (far < RestAngle && Math.Abs(rate) < RestRate && Math.Abs(outside) < 0.002 * authority)
            {
                outside = 0;
                fit.Fresh[index] = false;
                // At rest. The computer looks again when the vehicle would have drifted out of that rest, by the
                // rate it has and whatever is pushing it; never, if nothing is.
                double room = RestAngle - far, drifting = Math.Abs(rate) + Math.Sqrt(rate * rate + 2 * Math.Abs(disturbed) * room);
                if (drifting > 1e-12) soonest = Math.Min(soonest, Math.Max(2 * room / drifting, beat));
                return 0;
            }
            soonest = Math.Min(soonest, beat);
            double torque = Math.Clamp((course - excess / tempo - outside) * inertia, -most, most);
            fit.Gave[index] = torque / inertia;
            return torque;
        }
    }

    // Worker thread, any number of times per physics step: the wheels' torque joins the forces on the vehicle.
    private static void AfterDerivatives(ref Disturbances __result, PartTree parts)
    {
        if (parts is null || !Fits.TryGetValue(parts, out var fit) || !fit.Powered || fit.Effort <= 0) return;
        __result.AddPureTorqueBody(fit.Torque);
    }

    // Worker thread, once per step of the vehicle's modules: the batteries pay for the torque given during the step.
    private static void AfterModules(VehicleUpdateState __instance, SimStep step)
    {
        if (!Fits.TryGetValue(__instance.ReadOnlyVehicle.Parts, out var fit) || fit.Carriers.Length == 0 || step.DeltaTime <= 0) return;
        if (fit.Effort <= 0)
        {
            // Resting wheels draw nothing; wheels that stopped for want of power start again once there is some.
            if (!fit.Powered) fit.Powered = fit.Carriers.Any(part => NativeCircuit.Draw(part, __instance.UpdateData.Updaters, 1e-3) > 0);
            return;
        }
        bool paid = true;
        for (int i = 0; i < fit.Carriers.Length; i++)
        {
            double due = fit.Watts[i] * fit.Effort * step.DeltaTime;
            paid &= due <= 0 || NativeCircuit.Draw(fit.Carriers[i], __instance.UpdateData.Updaters, due) >= 0.5 * due;
        }
        fit.Powered = paid;
    }
}
