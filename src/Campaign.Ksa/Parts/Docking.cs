using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KSA;
using Deployment = KSA.KeyframeAnimationModule.DeploymentState;

namespace Campaign.Ksa;

/// <summary>
/// KSP's docking on the game's own docking ports. The game docks two ports that hit each other hard enough (50 J of
/// closing energy, within 0.5 m and 10 degrees), merges the two vehicles with the second turned to one fixed roll,
/// and splits them again with a push. KSP's ports instead draw each other in from half a metre, take each other
/// gently (6 cm, 3.6 degrees, under 0.3 m/s), keep the roll they met at, only take a port of a matching size, a
/// shielded port only with its shield open, and do not take each other again until a metre apart after undocking.
/// <para>
/// This keeps the game's docking (its merge, undock, hatches, docking camera, crew zones and save) and puts KSP's
/// rules in front of it. The pull is not KSP's spring, which overshoots and lets the ports clatter into place: it
/// brings the two ports together on a course, as fast as the ports' strength allows and never faster than a
/// capture can take, and turns them into line at the same time, with equal and opposite forces on both vehicles.
/// Who stays: the heavier vehicle takes the lighter in, as the game does. Each port's rules come from the port
/// (<c>ported/&lt;mod&gt;/docking.json</c>, tools/port_ksp_parts.py); any other port, the game's own included,
/// follows KSP's defaults.
/// </para>
/// Not as KSP: capture counts its 6 cm from where the game's contact holds two touching ports (up to 10 cm more);
/// no docking of two ports of the same vehicle (the game's vehicles are trees), no rotating of a docked port, the
/// shield is not locked while docked; crew cross only through an open hatch (the game's rule). Main thread, except
/// the forces, which the physics reads. Proof: <c>docking</c>.
/// </summary>
internal static class Docking
{
    /// <summary>A port's KSP rules (ModuleDockingNode): sizes it takes, gender, roll snap in degrees, ranges in m,
    /// forces in KSP's kN, torques in kN·m, push in kN for one physics frame, shield.</summary>
    internal sealed record Rules(string[] Types, bool Gendered = false, bool Female = true, double Snap = 0,
        double AcquireRange = 0.5, double AcquireMinFwdDot = 0.7, double AcquireForce = 2, double AcquireTorque = 2,
        double AcquireTorqueRoll = 0, double CaptureRange = 0.06, double CaptureMinFwdDot = 0.998,
        double CaptureMinRollDot = -1, double CaptureMaxRvel = 0.3, double ReEngage = 1, double Ejection = 10, bool Shielded = false);

    private static readonly Rules Default = new(["size1"]);
    private static readonly Dictionary<string, Rules> ByPart = [];

    /// <summary>What the physics adds to a vehicle while ports pull: force and torque about its centre, body axes.</summary>
    private sealed record Pull(double3 Force, double3 Torque);
    private static readonly ConditionalWeakTable<PartTree, Pull> Pulls = [];
    private static readonly List<PartTree> Pulled = [];

    /// <summary>Ports undocked from each other: not taken again until they are further apart than their rules say.</summary>
    private static readonly List<(DockingPort A, DockingPort B)> Parted = [];
    /// <summary>Ports whose capture is asked for, until the game has merged them.</summary>
    // Ports whose dock was asked of the game, and when (universe seconds). The game can decline (a shield closed in
    // between, say): the asking lapses, or the two would never pull or take hold again.
    private static readonly Dictionary<DockingPort, double> Asked = [];
    private const double AskedLapse = 2;
    private static readonly List<DockingPort> Lapsed = [];
    private static readonly Dictionary<Vehicle, (double3 Force, double3 Torque)> Forces = [];
    private static readonly HashSet<(Vehicle, Vehicle)> Seen = [];

    // The course in: closing at most at this speed (under KSP's 0.3 m/s capture limit), slower within a second of
    // the port; turning at most this fast, into line within half a second; a velocity error answered in a quarter.
    private const double Closing = 0.2, ClosingTime = 1.0, Turning = 0.3, TurningTime = 0.5, Answer = 0.25;
    // Two hulls touching are held this far apart by the game's contact, about 6 cm for two Clamp-O-Trons, about 11
    // for two shielded ports: KSP's capture range is counted from there. (The game's own latch takes ports 0.5 m apart.)
    private const double Contact = 0.1;
    // Steps are kept this short while ports pull, so a force held over a step stays true to the course.
    private const double PullStep = 0.05;
    // Above this simulation speed the game locks controls out for warp: no pulling, no capture.
    private const double WarpLockout = 30;

    /// <summary>Docks made by capture since the game started, and how the last one met: gap (m), closing speed (m/s),
    /// misalignment (degrees). For the proofs.</summary>
    internal static int Captures;
    internal static (double Gap, double Speed, double Tilt) LastCapture;
    /// <summary>Port pairs pulling after the last step, and the closest any two pulling ports came since the start.</summary>
    internal static int Pairs;
    internal static double Closest = double.PositiveInfinity;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (Directory.Exists(ported))
            foreach (string file in Directory.GetFiles(ported, "docking.json", SearchOption.AllDirectories))
                foreach (var (part, rules) in JsonSerializer.Deserialize<Dictionary<string, Rules>>(File.ReadAllText(file)) ?? [])
                    ByPart[part] = rules with { Types = rules.Types is { Length: > 0 } ? rules.Types : Default.Types };

        harmony.Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.CreateComponents)),
            postfix: new HarmonyMethod(typeof(Docking), nameof(AfterCreate)));
        harmony.Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Dock)),
            prefix: new HarmonyMethod(typeof(Docking), nameof(BeforeDock)));
        harmony.Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Undock)),
            prefix: new HarmonyMethod(typeof(Docking), nameof(BeforeUndock)), postfix: new HarmonyMethod(typeof(Docking), nameof(AfterUndock)),
            finalizer: new HarmonyMethod(typeof(Docking), nameof(UndockFailed)));
        harmony.Patch(AccessTools.Method(typeof(Part.Connector), nameof(Part.Connector.ConnectAndMerge)),
            prefix: new HarmonyMethod(typeof(Docking), nameof(BeforeMerge)), transpiler: new HarmonyMethod(typeof(Docking), nameof(KeepRoll)),
            finalizer: new HarmonyMethod(typeof(Docking), nameof(AfterMerge)));
        harmony.Patch(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer"),
            postfix: new HarmonyMethod(typeof(Docking), nameof(AfterFlightComputer)));
        harmony.Patch(AccessTools.Method(typeof(PhysicsStates), nameof(PhysicsStates.ComputeDerivatives),
                [typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                 typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                 typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree)]),
            postfix: new HarmonyMethod(typeof(Docking), nameof(AfterDerivatives)));
        Log.Info($"docking: KSP's rules for {ByPart.Count} ported port(s), KSP's defaults for the rest.");
    }

    internal static Rules RulesOf(DockingPort port) =>
        ByPart.TryGetValue(port.Parent.FullPart.Template.Id, out var rules) ? rules : Default;

    /// <summary>KSP's matching: a shared node type (case and all), the same gender rule, the same roll snap.</summary>
    internal static bool Match(Rules a, Rules b) =>
        a.Types.Any(t => b.Types.Contains(t, StringComparer.Ordinal)) && a.Gendered == b.Gendered && (!a.Gendered || a.Female != b.Female)
        && a.Snap == b.Snap;

    /// <summary>Free to take another port: not docked, shield open, not just undocked from it.</summary>
    private static bool Ready(DockingPort port) =>
        !port.Docked && (!RulesOf(port).Shielded || PartAnimations.DeploymentOf(port.Parent.FullPart) is null or Deployment.Deployed);

    // A port is made: the game's contact latch is switched off (capture is this class's), and its push is KSP's.
    private static void AfterCreate(Part part)
    {
        foreach (var port in part.Modules.Get<DockingPort>())
        {
            port.LatchingKineticEnergy = float.PositiveInfinity;
            port.PushoffImpulse = (float)(10 * RulesOf(port).Ejection);
        }
    }

    // Every way the game docks (a capture, its menu's Dock within 2 m) goes through here: KSP's matching first.
    private static bool BeforeDock(DockingPort __instance, DockingPort otherVehicleDockingPort, ref Vehicle? __result, ref PoseChange consumedToCombined)
    {
        if (Match(RulesOf(__instance), RulesOf(otherVehicleDockingPort)) && Ready(__instance) && Ready(otherVehicleDockingPort)) return true;
        consumedToCombined = PoseChange.Identity;
        __result = null;
        return false;
    }

    private static void BeforeUndock(DockingPort __instance)
    {
        if (__instance.DockedToPart is not { } other) return;
        foreach (var port in other.SubtreeModules.Get<DockingPort>())
            if (port.Connector.Connection == __instance.Connector.Connection) Parted.Add((__instance, port));
    }

    private static void AfterUndock(Vehicle oldVehicle, Vehicle? __result) =>
        Log.Info(__result is null ? $"docking: {oldVehicle.Id} could not undock." : $"docking: {__result.Id} undocked from {oldVehicle.Id}.");

    private static Exception? UndockFailed(Exception? __exception)
    {
        if (__exception is not null) Log.Error("docking: undocking failed. " + __exception);
        return __exception;
    }

    /// <summary>Main thread, after each simulation step: pairs ports, sets their pull, asks for captures.</summary>
    internal static void Tick()
    {
        foreach (var tree in Pulled) Pulls.Remove(tree);
        Pulled.Clear();
        Pairs = 0;
        if (Universe.CurrentSystem is not { } system || !Program.IsLoaded || Universe.GetSimulationSpeed() > WarpLockout) return;
        Parted.RemoveAll(pair => pair.A.Parent.FullPart.Tree?.OwningVehicle is not { IsDisposed: false } a
            || pair.B.Parent.FullPart.Tree?.OwningVehicle is not { IsDisposed: false } b
            || (Where(a, pair.A).Position - Where(b, pair.B).Position).Length() > Math.Max(RulesOf(pair.A).ReEngage, RulesOf(pair.B).ReEngage));
        if (Asked.Count > 0)
        {
            double now = Universe.GetElapsedSeconds();
            foreach (var (port, at) in Asked)
                if (port.Docked || now - at > AskedLapse || now < at || port.Parent.FullPart.Tree?.OwningVehicle is not { IsDisposed: false }) Lapsed.Add(port);
            foreach (var port in Lapsed) Asked.Remove(port);
            Lapsed.Clear();
        }

        var forces = Forces;
        var seen = Seen;
        forces.Clear();
        seen.Clear();
        foreach (var body in system.All.AsSpan())
        {
            if (body is not Vehicle first || first is KittenEva || first.IsDisposed || first.Parts.DockingPorts.Modules.Length == 0) continue;
            foreach (var second in first.NearbyVehicles)
            {
                if (second == first || second is KittenEva || second.IsDisposed || second.Parts.DockingPorts.Modules.Length == 0) continue;
                var (one, two) = string.CompareOrdinal(first.Id, second.Id) < 0 ? (first, second) : (second, first);
                if (!seen.Add((one, two))) continue;
                foreach (var a in one.Parts.DockingPorts.Modules)
                    foreach (var b in two.Parts.DockingPorts.Modules)
                        Approach(one, a, two, b, forces);
            }
        }
        foreach (var (vehicle, (force, torque)) in forces)
        {
            var toBody = vehicle.Body2Cce.Inverse();
            Pulls.AddOrUpdate(vehicle.Parts, new Pull(force.Transform(toBody), torque.Transform(toBody)));
            Pulled.Add(vehicle.Parts);
        }
        if (forces.Count > 0) Universe.LimitNextStep(new UniverseTime(Universe.GetElapsedSeconds() + PullStep));
    }

    /// <summary>Where a port's face is and how it is turned, and how fast that point moves: frame of the parent body.</summary>
    private static (double3 Position, doubleQuat Turn, double3 Velocity, double3 Arm) Where(Vehicle vehicle, DockingPort port)
    {
        var arm = (port.Connector.PositionVehicleAsmb - vehicle.CenterOfMassAsmb).Transform(vehicle.Body2Cce);
        var spin = vehicle.BodyRates.Transform(vehicle.Body2Cce);
        return (vehicle.GetPositionCce() + arm, port.Connector.Asmb2VehicleAsmb.Concatenate(vehicle.Body2Cce),
            vehicle.GetVelocityCce() + double3.Cross(spin, arm), arm);
    }

    private static void Approach(Vehicle one, DockingPort a, Vehicle two, DockingPort b, Dictionary<Vehicle, (double3, double3)> forces)
    {
        if (!Ready(a) || !Ready(b) || Asked.ContainsKey(a) || Asked.ContainsKey(b)) return;
        Rules ra = RulesOf(a), rb = RulesOf(b);
        if (!Match(ra, rb)) return;
        foreach (var p in Parted)
            if (p.A == a && p.B == b || p.A == b && p.B == a) return;
        var (pa, qa, va, arma) = Where(one, a);
        var (pb, qb, vb, armb) = Where(two, b);
        var gap = pb - pa;
        double distance = gap.Length();
        var fa = double3.UnitX.Transform(qa);
        var fb = -double3.UnitX.Transform(qb);  // b's face, turned to look the way a's should
        double facing = double3.Dot(fa, fb);
        if (distance > Math.Max(ra.AcquireRange, rb.AcquireRange) || facing < Math.Max(ra.AcquireMinFwdDot, rb.AcquireMinFwdDot)) return;

        Pairs++;
        Closest = Math.Min(Closest, distance);
        var closing = vb - va;
        double roll = ra.Snap > 0 ? Roll(qa, qb, fa, ra.Snap) : 0;
        if (distance < Math.Max(ra.CaptureRange, rb.CaptureRange) + Contact && facing > Math.Max(ra.CaptureMinFwdDot, rb.CaptureMinFwdDot)
            && Math.Cos(roll) > Math.Max(ra.CaptureMinRollDot, rb.CaptureMinRollDot) && closing.Length() <= Math.Min(ra.CaptureMaxRvel, rb.CaptureMaxRvel))
        {
            // The heavier stays and takes the lighter in, as the game's own latch does.
            bool oneStays = one.TotalMass >= two.TotalMass;
            InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData
            {
                Vehicle = oneStays ? two : one, DockingPort = oneStays ? b : a,
                NearbyVehicle = oneStays ? one : two, NearbyDockingPort = oneStays ? a : b, Undock = false
            });
            Asked[a] = Asked[b] = Universe.GetElapsedSeconds();
            Captures++;
            LastCapture = (distance, closing.Length(), Math.Acos(Math.Clamp(facing, -1, 1)) * 180 / Math.PI);
            Log.Info($"docking: {one.Id} and {two.Id} taken at {distance * 100:F1} cm, {closing.Length():F3} m/s, {LastCapture.Tilt:F2} deg off line.");
            return;
        }

        // Together on a course: b's face comes to a's, never faster than the capture can take.
        double ma = one.TotalMass, mb = two.TotalMass, shared = ma * mb / (ma + mb);
        var wanted = -gap * Math.Min(1 / ClosingTime, Closing / Math.Max(distance, 1e-6));
        var force = Clamp((wanted - closing) * (shared / Answer), 500 * (ra.AcquireForce + rb.AcquireForce));
        // Into line: a's face turns towards b's, the two in opposite senses; roll is the player's, unless the ports
        // snap to a roll, as KSP's do only when they pull for it.
        var axis = double3.Cross(fa, fb);
        double off = Math.Atan2(axis.Length(), facing);
        var turn = axis.NormalizeOrZero() * Math.Min(off / TurningTime, Turning);
        if (ra.Snap > 0 && ra.AcquireTorqueRoll + rb.AcquireTorqueRoll > 0) turn += fa * Math.Clamp(roll / TurningTime, -Turning, Turning);
        var spin = one.BodyRates.Transform(one.Body2Cce) - two.BodyRates.Transform(two.Body2Cce);
        if (ra.Snap <= 0 || ra.AcquireTorqueRoll + rb.AcquireTorqueRoll <= 0) spin -= fa * double3.Dot(spin, fa);
        var about = (turn - spin).NormalizeOrZero();
        double ia = Inertia(one, about), ib = Inertia(two, about);
        var torque = Clamp((turn - spin) * (ia * ib / (ia + ib) / Answer), 500 * (ra.AcquireTorque + rb.AcquireTorque));

        Add(forces, one, -force, double3.Cross(arma, -force) + torque);
        Add(forces, two, force, double3.Cross(armb, force) - torque);
    }

    /// <summary>How far b's roll is from the nearest of a's snap angles about a's face, radians, signed.</summary>
    private static double Roll(doubleQuat qa, doubleQuat qb, double3 face, double snapDegrees)
    {
        // Lined up as the game merges them, b's frame is a's turned half a turn about the frame's Z.
        var ya = -double3.UnitY.Transform(qa);
        var yb = double3.UnitY.Transform(qb);
        double angle = Math.Atan2(double3.Dot(double3.Cross(ya, yb), face), double3.Dot(ya, yb));
        double snap = snapDegrees * Math.PI / 180;
        return angle - Math.Round(angle / snap) * snap;
    }

    private static double Inertia(Vehicle vehicle, double3 axisCce)
    {
        var along = axisCce.Transform(vehicle.Body2Cce.Inverse());
        return Math.Max(double3.Dot(along, along.Transform(in vehicle.TotalMassPropsBody.Inertia)), 1e-3);
    }

    private static double3 Clamp(double3 value, double most) => value.Length() > most ? value * (most / value.Length()) : value;

    private static void Add(Dictionary<Vehicle, (double3 Force, double3 Torque)> forces, Vehicle vehicle, double3 force, double3 torque)
    {
        var (f, t) = forces.GetValueOrDefault(vehicle);
        forces[vehicle] = (f + force, t + torque);
    }

    // Worker thread: a vehicle that ports pull is not put on rails, and its steps are kept short.
    private static void AfterFlightComputer(VehicleUpdateState vehicleState)
    {
        if (!Pulls.TryGetValue(vehicleState.ReadOnlyVehicle.Parts, out _)) return;
        ref var output = ref vehicleState.FlightComputerOutput;
        output.AnyActuatorCommanded = true;
        output.RequestWakeup(PullStep, PhysicsStepLimit.FlightComputerMisc);
    }

    // Worker thread, any number of times per physics step: the pull joins the forces on the vehicle.
    private static void AfterDerivatives(ref Disturbances __result, PartTree parts)
    {
        if (parts is null || !Pulls.TryGetValue(parts, out var pull)) return;
        __result.AddForceBody(double3.Zero, pull.Force);
        __result.AddPureTorqueBody(pull.Torque);
    }

    // The game merges two vehicles at their ports, the one taken in turned to a fixed roll. Docking, it is given the
    // roll they met at instead (to the nearest snap angle for ports that snap), with the two faces lined up.
    [ThreadStatic] private static doubleQuat? met;

    private static void BeforeMerge(Part.Connector __instance, Part.Connector otherConnector)
    {
        met = null;
        Part stays = __instance.Parent.FullPart, taken = otherConnector.Parent.FullPart;
        if (stays.Tree?.OwningVehicle is not { } keeper || taken.Tree?.OwningVehicle is not { } joiner || keeper == joiner
            || stays.SubtreeModules.Get<DockingPort>().Length == 0 || taken.SubtreeModules.Get<DockingPort>().Length == 0)
            return;

        // How the taken port's frame stands in the other vehicle now, then turned the least way to look into the
        // other port (and, for ports that snap, to the nearest snap angle).
        var face = otherConnector.Asmb2VehicleAsmb.Concatenate(joiner.Body2Cce).Concatenate(keeper.Body2Cce.Inverse());
        var into = -double3.UnitX.Transform(__instance.Asmb2VehicleAsmb);
        face = face.Concatenate(Between(double3.UnitX.Transform(face), into));
        double snap = RulesOf(stays.SubtreeModules.Get<DockingPort>()[0]).Snap;
        if (snap > 0)
            face = face.Concatenate(doubleQuat.CreateFromAxisAngle(-into, -Roll(__instance.Asmb2VehicleAsmb, face, -into, snap)));
        met = face.Concatenate(__instance.Asmb2VehicleAsmb.Inverse());
    }

    private static void AfterMerge() => met = null;

    private static doubleQuat Met(doubleQuat fixedRoll) => met ?? fixedRoll;

    // The merge makes its fixed roll in one place: what it made goes through Met.
    private static IEnumerable<CodeInstruction> KeepRoll(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var rolls = code.Where(c => c.operand is MethodInfo { Name: nameof(doubleQuat.CreateFromAxisAngle) }).ToList();
        if (rolls.Count == 1) code.Insert(code.IndexOf(rolls[0]) + 1, new(OpCodes.Call, AccessTools.Method(typeof(Docking), nameof(Met))));
        else Log.Error("docking: this game version merges vehicles another way, docked ones turn to its fixed roll.");
        return code;
    }

    /// <summary>The least turn that takes one unit direction onto another.</summary>
    private static doubleQuat Between(double3 from, double3 to)
    {
        var axis = double3.Cross(from, to);
        double sine = axis.Length(), cosine = double3.Dot(from, to);
        if (sine < 1e-12) return doubleQuat.Identity;  // already in line (never half a turn apart here: capture is within degrees)
        return doubleQuat.CreateFromAxisAngle(axis / sine, Math.Atan2(sine, cosine));
    }
}
