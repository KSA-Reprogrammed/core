using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Symmetric3x3 = BepuUtilities.Symmetric3x3;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Wheels that roll, for ported KSP rover wheels and landing gear. The game has no wheel: nothing in it turns on
/// the ground, and every collider rubs the ground alike. So a ported wheel has no collider at all, and this file
/// carries the vehicle instead: each wheel is a spring along its travel, pushing up from the ground under it, with
/// a tyre that grips sideways, rolls freely along, and is driven, steered and braked as KSP's modules say
/// (<c>ported/&lt;mod&gt;/tyres.json</c>, written by tools/port_ksp_parts.py).
/// <para>
/// The way of doing it is KSACars' (LaurensDeV, MIT): the push of all wheels is worked out just before the game
/// prepares a vehicle's physics step, from where the vehicle is and how it moves then. Unlike there it is not given
/// as a change of velocity: it is added to the forces the game sums for the step (gravity, thrust, the air), so
/// that a vehicle at rest on its springs is at rest, and not thrown up and pulled down every step. Only where that
/// sum cannot be reached is the vehicle's velocity changed. The ground is the body's height field, and on a
/// launch pad the pad's own colliders, read as that mod reads them (the part of this file marked so is adapted
/// from it, copyright (c) 2026 KSACars, MIT licence).
/// </para>
/// <para>
/// Driving is on the keys that pitch and yaw the vehicle in hand: pitch down drives ahead, pitch up back, yaw
/// steers; the Brakes action group (B, held) brakes each wheel whose brake is in it, as in KSP. Ahead is where the nose points when it lies
/// along the ground, and where pitching down would tip it when it stands. A driven wheel holds the vehicle when
/// no key is down; a free one rolls. Under time warp the springs rest: the vehicle settles on its hull, and is
/// lifted again after.
/// </para>
/// <para>
/// The motors draw their watts from the circuit while they drive, by how hard the key asks, and stop without.
/// Steering is one turn for the whole vehicle: every steered wheel points round the same centre, as tightly as
/// its lock allows and, at speed, no tighter than the tyres hold or the inside wheels stay down; motors and
/// brakes likewise push no harder than keeps it off its tail and its nose. A vehicle that has stood still a second is parked: put to
/// rest as the game rests what lies on the ground, where it stands on its springs, until a key wakes it.
/// A bogey's wheels are sprung as one in their midst, and each is seen to turn about its own middle; those of a
/// retractable gear once it is down. What carries a wheel is seen to move with it, as KSP's own modules say it
/// does: the suspension up and down, the steering round, links and dampers swinging between them. A landing leg
/// is the same thing with a foot for a wheel: on a firmer spring, and holding the ground every way.
/// </para>
/// </summary>
internal static class Tyres
{
    /// <summary>A wheel, in its part's frame: its middle as modelled, the way it travels, its axle; metres; the
    /// motor's newtons at the tyre by metres a second, and the watts it draws flat out; degrees of steering lock;
    /// newtons of braking.</summary>
    private sealed record Wheel(double[] Centre, double[] Down, double[] Axle, double Radius, double Travel, double[][]? Motor, double Watts, double Steer,
        double Brake, bool Deploys, Joint[] Joints, Move[] Moves, bool Foot = false, double? Drawn = null)
    {
        /// <summary>The share of its travel it is pressed in by the vehicle standing still.</summary>
        internal double Sag => Foot ? Firm : Tyres.Sag;

        /// <summary>How far down its travel the model has it.</summary>
        internal double Modelled => Drawn ?? (1 - Sag) * Travel;
    }

    /// <summary>What moves with the wheel, as KSP's modules have it, in the part's frame with the wheel down and at
    /// rest. Spring: goes up and down the travel with the wheel. Steer: turns about its pivot as the wheel is
    /// steered. Spin: turns about its pivot as the wheel rolls. Look: swings about its pivot to stay aimed at a
    /// point (Target) that another joint carries (Rides), as a link or a damper's two halves do. Copy: is carried
    /// by what it hangs on, and turned as another joint is (Source). Parent is the joint it hangs on; -1 is none.</summary>
    private sealed record Joint(string Kind, int Parent, double[] Pivot, double[]? Target, int Rides, int Source);

    /// <summary>A sub-part, and the joint it rides on.</summary>
    private sealed record Move(string Key, int Joint);

    // A piece of a wheel as drawn: where it rests when this file leaves it alone, and where this file last put it.
    private sealed class Piece
    {
        internal required Part Part;
        internal required int Joint;
        internal double3 RestAt, PutAt;
        internal doubleQuat Rest, Put;
        internal bool Known;
    }

    private sealed class Corner
    {
        internal required Part Part;
        internal required Wheel Wheel;
        // For the eye: how far the wheel hangs down its travel, how far it has turned, how far it is steered.
        internal double Reach, Spin, Turn;
        // How far down its travel it is drawn, which follows; how fast it turns (radians a second), and whether
        // the ground is turning it.
        internal double Shown = double.NaN, Rate;
        internal bool Rolling;
        internal Piece[] Pieces = [];
        // Whether the wheel is there to stand on: always, but for a gear that is not down.
        internal bool Down;
        // What the ground last gave it, in newtons: up, sideways and along its way.
        internal double Load, Side, Drive;
        // How hard this grounded motorized wheel is asked to drive in the current step, from 0 to 1.
        internal double Effort;
    }

    private sealed class Rig
    {
        internal int PartCount = -1;
        internal Corner[] Corners = [];
        // How tightly it is being turned: one over the metres from its middle to the centre of the turn, left the positive way.
        internal double Bend;
        // What the wheels do to the vehicle in the step being worked out: newtons and newton metres about its
        // centre of mass, along its own axes.
        internal double3 Push, Twist;
        // Whether the batteries paid for the last driven step.
        internal bool Powered = true;
        // For how long it has stood still on its wheels with nobody driving, in seconds.
        internal double Still;
    }

    // The share of its travel a wheel is pressed in by the vehicle standing still, and how hard the spring is damped
    // (1 would just not swing).
    private const double Sag = 0.4, Damping = 0.9;
    // The same share for the foot of a landing leg, which is there to stand on.
    private const double Firm = 0.2;
    // Where along a tyre, in radii fore and aft of its middle, the ground is also looked for; how fast a wheel let
    // go by the ground is seen to come down its travel (m/s), and in how many seconds one in the air loses its turning.
    private static readonly double[] Tread = [-0.9, -0.5, 0.5, 0.9];
    private const double Extend = 1.5, Coast = 4;
    // No spring pushes its wheel into leaving the ground faster than this (m/s). The least a wheel's spring is made
    // for, as a share of what each would bear were the weight spread evenly.
    private const double Rebound = 1.0, Lightest = 0.25;
    // Rubber on ground; the share of its sideways slip a tyre stops in a step; what rolling costs, as a share of the load.
    private const double Grip = 1.0, Settle = 0.7, Rolling = 0.03;
    // The share of what the tyres would hold, or of what would lift the inside wheels, that the steering asks of a turn.
    private const double Cornering = 0.6;
    // The share of what would tip the vehicle over a corner that turning and pushing may take between them.
    private const double Together = 0.8;
    // Minimum longitudinal lever-arm share of Grip so an off-centre CoM never locks out drive or brakes.
    private const double MinTip = 0.25;
    // Let go of, a driven wheel brakes with this share of its load, until under this speed (m/s), where it holds with all it has.
    private const double Easing = 0.35, Slow = 0.5;
    // Steps longer than this (time warp) are not sprung; further than this above the ground no wheel is looked at.
    private const double LongestStep = 0.1, NearGround = 30;
    // What the game itself takes for lying still (its own measure of a vehicle's motion over the ground).
    private const float RestEnergy = 0.005f;

    private static readonly Dictionary<string, Wheel> Wheels = [];
    private static readonly ConditionalWeakTable<PartTree, Rig> Rigs = [];
    // Vehicles standing or rolling on their wheels: kept under full physics, and their wheels posed.
    private static readonly ConcurrentDictionary<Vehicle, byte> OnWheels = new();
    // A driver other than the keys (the proofs): what to hold down for a vehicle.
    private static readonly ConcurrentDictionary<Vehicle, (double Throttle, double Steer, bool Brake)> Held = new();
    private static bool _complained, _summed;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        foreach (string file in Directory.GetFiles(ported, "tyres.json", SearchOption.AllDirectories))
            foreach (var (part, wheel) in JsonSerializer.Deserialize<Dictionary<string, Wheel>>(File.ReadAllText(file)) ?? [])
                Wheels[part] = wheel;
        if (Wheels.Count == 0) return;
        harmony.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.PrepareWorker), [typeof(SimStep)]),
            prefix: new HarmonyMethod(typeof(Tyres), nameof(BeforePrepare)));
        // The game takes a vehicle that touches nothing and fires nothing off its physics, onto its orbit: one
        // standing on springs touches nothing. This is the one question it asks per vehicle before doing so.
        harmony.Patch(AccessTools.Method(typeof(PhysicsBubble), "KittenWantsWake"), postfix: new HarmonyMethod(typeof(Tyres), nameof(AfterWantsWake)));
        harmony.Patch(AccessTools.Method(typeof(VehicleUpdateState), nameof(VehicleUpdateState.UpdateModules)), postfix: new HarmonyMethod(typeof(Tyres), nameof(AfterModules)));
        try
        {
            harmony.Patch(typeof(PhysicsStates).GetMethods().Single(method => method.Name == nameof(PhysicsStates.ComputeDerivatives) && method.IsStatic),
                postfix: new HarmonyMethod(typeof(Tyres), nameof(AfterDerivatives)));
            _summed = true;
        }
        catch (Exception e)
        {
            Log.Error("tyres: the game's sum of forces could not be reached; wheels push by changing the vehicle's velocity instead. " + e.Message);
        }
        Log.Info($"tyres: {Wheels.Count} ported part(s) roll on wheels.");
    }

    /// <summary>What a vehicle's wheels are doing, for whoever asks: how many there are, and how many carry it.</summary>
    internal static (int Wheels, int Grounded) Read(Vehicle vehicle)
    {
        if (!Rigs.TryGetValue(vehicle.Parts, out var rig)) return (0, 0);
        return (rig.Corners.Length, rig.Corners.Count(corner => corner.Reach < corner.Wheel.Travel - 1e-4));
    }

    /// <summary>Drives a vehicle as the keys would: ahead or back, and steered left or right, each from -1 to 1, the brake on or off; nothing gives it back to the keys.</summary>
    internal static void Hold(Vehicle vehicle, (double Throttle, double Steer)? keys, bool brake = false)
    {
        if (keys is { } held) Held[vehicle] = (held.Throttle, held.Steer, brake);
        else Held.TryRemove(vehicle, out _);
    }

    /// <summary>What a kind of part gives the action groups: a brake (a wheel's, not a foot's), a gear or leg that folds.</summary>
    internal static (bool Brakes, bool Gear) Kit(string part) => Wheels.TryGetValue(part, out var wheel) ? (!wheel.Foot && wheel.Brake > 0, wheel.Deploys) : (false, false);

    /// <summary>A kind of part that rolls on a wheel (not a landing leg's foot): what makes a rover.</summary>
    internal static bool IsWheel(string part) => Wheels.TryGetValue(part, out var wheel) && !wheel.Foot;

    /// <summary>Where the wheel of a kind of part is, in the part's frame, at the top of its travel; its middle, for a part that has none.</summary>
    internal static double3 Hub(string part) => Wheels.TryGetValue(part, out var wheel) ? new double3(wheel.Centre[0], wheel.Centre[1], wheel.Centre[2]) : double3.Zero;

    /// <summary>How many wheels of a vehicle are drawn turning, and how many of them are now turned from where they rest.</summary>
    internal static (int Wheels, int Turned) Drawn(Vehicle vehicle)
    {
        if (!Rigs.TryGetValue(vehicle.Parts, out var rig)) return (0, 0);
        var wheels = rig.Corners.SelectMany(corner => corner.Pieces.Where(piece => corner.Wheel.Joints[piece.Joint].Kind == "Spin").GroupBy(piece => piece.Joint)).ToArray();
        return (wheels.Length, wheels.Count(wheel => wheel.Any(piece => piece.Known && piece.Part.Asmb2ParentAsmb != piece.Rest)));
    }

    /// <summary>For the eye: how fast the fastest wheel of a vehicle is turning (radians a second), and how far the
    /// one furthest behind is drawn short of where its spring has it (metres).</summary>
    internal static (double Turning, double Behind) Seen(Vehicle vehicle) => Rigs.TryGetValue(vehicle.Parts, out var rig) && rig.Corners.Length > 0
        ? (rig.Corners.Max(corner => Math.Abs(corner.Rate)), rig.Corners.Max(corner => corner.Reach - corner.Shown)) : (0, 0);

    /// <summary>How many pieces of a vehicle's wheels and of what carries them are drawn moving, and how many of them are now away from where they rest.</summary>
    internal static (int Pieces, int Away) Carried(Vehicle vehicle)
    {
        if (!Rigs.TryGetValue(vehicle.Parts, out var rig)) return (0, 0);
        var pieces = rig.Corners.SelectMany(corner => corner.Pieces).ToArray();
        return (pieces.Length, pieces.Count(piece => piece.Known && (piece.Part.Asmb2ParentAsmb != piece.Rest || piece.Part.PositionParentAsmb != piece.RestAt)));
    }

    /// <summary>What the ground last gave each wheel of a vehicle, in newtons: up, sideways, along its way.</summary>
    internal static double[][] Forces(Vehicle vehicle) =>
        Rigs.TryGetValue(vehicle.Parts, out var rig) ? [.. rig.Corners.Select(corner => new[] { Math.Round(corner.Load), Math.Round(corner.Side), Math.Round(corner.Drive) })] : [];

    /// <summary>How far each wheel of a vehicle hangs down its travel, in metres.</summary>
    internal static double[] Reaches(Vehicle vehicle) => Rigs.TryGetValue(vehicle.Parts, out var rig) ? [.. rig.Corners.Select(corner => Math.Round(corner.Reach, 4))] : [];

    /// <summary>Clears transient vehicle tracking on save load or new star system.</summary>
    internal static void Reset()
    {
        OnWheels.Clear();
        Held.Clear();
        _complained = false;
    }

    private static void AfterWantsWake(VehicleUpdateState __0, ref bool __result)
    {
        var craft = __0.ReadOnlyVehicle;
        if (craft.IsDisposed || craft.System != Universe.CurrentSystem) { OnWheels.TryRemove(craft, out _); return; }
        if (!__result && OnWheels.ContainsKey(craft)) __result = true;
    }

    // On a physics worker, wherever the game sums what acts on a vehicle: its wheels are among it.
    private static void AfterDerivatives(PartTree? parts, ref Disturbances __result)
    {
        if (parts is null || !Rigs.TryGetValue(parts, out var rig) || (rig.Push == double3.Zero && rig.Twist == double3.Zero)) return;
        __result.AddForceBody(double3.Zero, rig.Push);
        __result.AddPureTorqueBody(rig.Twist);
    }

    // On the vehicle's worker, once per step of its modules: the batteries pay for grounded wheels that are driving.
    // Motors that went unpaid stop, and start again once there is something to draw.
    private static void AfterModules(VehicleUpdateState __instance, SimStep step)
    {
        if (__instance.ReadOnlyVehicle.Parts is not { } tree || !Rigs.TryGetValue(tree, out var rig) || step.DeltaTime <= 0) return;
        if (__instance.GetReadOnlyStates().Props.Situation.IsOnRails())
        {
            foreach (var corner in rig.Corners) corner.Effort = 0;
            return;
        }
        var updaters = __instance.UpdateData.Updaters;
        bool driving = false;
        foreach (var corner in rig.Corners)
            if (corner.Rolling && corner.Effort > 0 && corner.Wheel.Motor is not null && corner.Wheel.Watts > 0) { driving = true; break; }
        if (!driving)
        {
            if (!rig.Powered) rig.Powered = rig.Corners.Any(corner => corner.Wheel.Watts > 0 && NativeCircuit.Draw(corner.Part, updaters, 1e-3) > 0);
            return;
        }
        bool paid = true;
        foreach (var corner in rig.Corners)
        {
            double due = !corner.Rolling || corner.Effort <= 0 || corner.Wheel.Motor is null ? 0 : corner.Wheel.Watts * corner.Effort * step.DeltaTime;
            paid &= due <= 0 || NativeCircuit.Draw(corner.Part, updaters, due) >= 0.5 * due;
        }
        rig.Powered = paid;
    }

    // On a physics worker, before the game prepares this vehicle's step. Nothing may get out of here.
    private static void BeforePrepare(Vehicle __instance, SimStep simStep)
    {
        try
        {
            if (__instance.IsDisposed || __instance.System != Universe.CurrentSystem)
            {
                OnWheels.TryRemove(__instance, out _);
                Held.TryRemove(__instance, out _);
                return;
            }
            if (!Step(__instance, simStep.DeltaTime)) OnWheels.TryRemove(__instance, out _);
        }
        catch (Exception e)
        {
            if (!_complained) Log.Error("tyres: a step failed, wheels may not carry: " + e);
            _complained = true;
        }
    }

    private static bool Step(Vehicle craft, double dt)
    {
        if (craft.Parts is not { Root: not null } tree) return false;
        var rig = Rigs.GetValue(tree, static _ => new Rig());
        if (rig.PartCount != tree.Count) Survey(rig, tree);
        rig.Push = rig.Twist = double3.Zero;
        foreach (var corner in rig.Corners) (corner.Rolling, corner.Effort) = (false, 0);
        if (rig.Corners.Length == 0 || dt <= 0 || dt > LongestStep || craft.Parent is not Celestial body) return false;

        double throttle = 0, steer = 0;
        bool brake = false;
        if (Held.TryGetValue(craft, out var held)) (throttle, steer, brake) = held;
        else if (ReferenceEquals(craft, Program.ControlledVehicle))
        {
            var keys = craft.GetThrusterFlags();
            throttle = (keys.HasFlag(ThrusterMapFlags.PitchDown) ? 1 : 0) - (keys.HasFlag(ThrusterMapFlags.PitchUp) ? 1 : 0);
            steer = (keys.HasFlag(ThrusterMapFlags.YawLeft) ? 1 : 0) - (keys.HasFlag(ThrusterMapFlags.YawRight) ? 1 : 0);
        }
        var situation = craft.Situation;
        bool railed = situation.IsOnRails();
        bool lowered = false;
        foreach (var corner in rig.Corners)
        {
            bool down = !corner.Wheel.Deploys || PartAnimations.DeploymentOf(corner.Part) == KeyframeAnimationModule.DeploymentState.Deployed;
            lowered |= down && !corner.Down;
            corner.Down = down;
        }
        // Asleep on the ground with nobody driving, or coasting on an orbit: left alone, but for a gear that has
        // just come down under it, which takes its weight.
        if (railed && ((throttle == 0 && steer == 0 && !lowered) || !situation.HasAnyContact())) return false;

        var states = craft.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in states.Origin, in states.Kinematic, out var place, out var velocityGround, out var toGround);
        double height = place.Length();
        if (!(height > 0) || height - body.MeanRadius - body.GetTerrainHeightFromDirCcf(place / height, accurate: true) > NearGround + 2 * craft.Props.BoundingSphereRadiusBody)
            return false;

        // Everything below is in the vehicle's own frame, from its centre of mass.
        var toVehicle = toGround.Inverse();
        var toPhysics = states.Kinematic.Body2Phys;
        var spin = states.Kinematic.AngularVelocityPhys.Transform(toPhysics.Inverse());
        var velocity = velocityGround.Transform(toVehicle);
        var middle = craft.CenterOfMassAsmb;
        var centre = new double3(middle.X, middle.Y, middle.Z);
        double mass = craft.TotalMass, gravity = craft.Orbit.Parent.Mu / (height * height);
        var pads = Pads.On(body);

        // Where each wheel hangs from, and the ground under it.
        var corners = rig.Corners;
        int count = corners.Length, standing = 0;
        Span<double3> tops = stackalloc double3[count], downs = stackalloc double3[count], axles = stackalloc double3[count], grounds = stackalloc double3[count];
        Span<bool> there = stackalloc bool[count];
        var up = double3.Zero;
        for (int i = 0; i < count; i++)
        {
            var (part, wheel) = (corners[i].Part, corners[i].Wheel);
            double sunk = wheel.Travel - corners[i].Reach;
            corners[i].Reach = wheel.Travel;
            if (!corners[i].Down) continue;
            var turn = part.Asmb2VehicleAsmb;
            downs[i] = new double3(wheel.Down[0], wheel.Down[1], wheel.Down[2]).Transform(turn);
            axles[i] = new double3(wheel.Axle[0], wheel.Axle[1], wheel.Axle[2]).Transform(turn);
            // The wheel is modelled where it stands under the vehicle's weight: its travel reaches above and below that.
            tops[i] = part.PositionVehicleAsmb + new double3(wheel.Centre[0], wheel.Centre[1], wheel.Centre[2]).Transform(turn) - centre
                - (1 - wheel.Sag) * wheel.Travel * downs[i];
            var low = tops[i] + wheel.Travel * downs[i];
            var at = place + low.Transform(toGround);
            double far = at.Length();
            var plumb = at / far;
            double over = far - body.MeanRadius - body.GetTerrainHeightFromDirCcf(plumb, accurate: true);
            if (pads.TryHeightOver(at, out double overPad)) over = Math.Min(over, overPad);
            // A wheel is round: it meets the edge of a step before its middle is over it, and climbs it as it rolls
            // on, where a point under the axle would jump up it. Fore and aft of its middle the tyre is that much
            // higher. What stands higher than the axle is a wall, not ground.
            var fore = double3.Cross(axles[i], downs[i]);
            foreach (double off in wheel.Foot ? [] : Tread)
                if (pads.TryHeightOver(place + (low + off * wheel.Radius * fore).Transform(toGround), out overPad) && overPad + sunk > 0)
                    over = Math.Min(over, overPad + wheel.Radius * (1 - Math.Sqrt(1 - off * off)));
            if (!double.IsFinite(over)) continue;
            var straightUp = plumb.Transform(toVehicle);
            grounds[i] = low - over * straightUp;
            up += straightUp;
            there[i] = true;
            standing++;
        }
        if (standing == 0) return false;
        up = up.Normalized();

        // The lie of the ground: one plane's tilt through what is under all the wheels, where three or more say.
        var lie = double3.Zero;
        var among = double3.Zero;
        for (int i = 0; i < count; i++)
            if (there[i]) among += grounds[i] / standing;
        for (int i = 0; i < count; i++)
            for (int j = i + 1; j < count && there[i]; j++)
            {
                if (!there[j]) continue;
                var across = double3.Cross(grounds[i] - among, grounds[j] - among);
                lie += double3.Dot(across, up) < 0 ? -across : across;
            }
        lie = standing >= 3 && lie.Length() > 1e-6 && double3.Dot(lie.Normalized(), up) > 0.5 ? lie.Normalized() : up;

        // Ahead: where the nose points when it lies along the ground; where pitching down tips it when it stands.
        var control = craft.FlightComputer.Ctrl2Asmb;
        var nose = double3.UnitX.Transform(control);
        var ahead = Math.Abs(double3.Dot(nose, lie)) < 0.7 ? nose : double3.UnitZ.Transform(control);
        ahead = (ahead - double3.Dot(ahead, lie) * lie).Normalized();
        var port = double3.Cross(lie, ahead);
        // The turn: every steered wheel points round one centre, abreast of the wheels that do not steer, or of the
        // middle of the wheelbase where all do. Its tightest is what the lock allows; at speed, what the tyres hold
        // and what keeps the inside wheels down. The wheels follow the keys in a moment, not at once.
        double first = double.MaxValue, last = double.MinValue, wide = 0, fixedAt = 0, lockMost = 0;
        double tipFirst = double.MaxValue, tipLast = double.MinValue;
        int fixedCount = 0;
        for (int i = 0; i < count; i++)
        {
            if (!there[i]) continue;
            double along = double3.Dot(tops[i], ahead);
            double groundAlong = double3.Dot(grounds[i], ahead);
            (first, last, wide) = (Math.Min(first, along), Math.Max(last, along), Math.Max(wide, Math.Abs(double3.Dot(tops[i], port))));
            (tipFirst, tipLast) = (Math.Min(tipFirst, groundAlong), Math.Max(tipLast, groundAlong));
            if (corners[i].Wheel.Steer > 0) lockMost = Math.Max(lockMost, corners[i].Wheel.Steer * Math.PI / 180);
            else (fixedAt, fixedCount) = (fixedAt + along, fixedCount + 1);
        }
        double abreast = fixedCount > 0 ? fixedAt / fixedCount : (first + last) / 2;
        double length = Math.Max(last - abreast, abreast - first), speed = double3.Dot(velocity, ahead);
        double high = Math.Max(-double3.Dot(among, lie), 0.05);
        double holds = Cornering * gravity * Math.Min(Grip, Math.Max(wide, 0.05) / high);
        if (lockMost <= 0 || length < 0.05) rig.Bend = 0;
        else
        {
            // The inside wheels turn the most: the lock is theirs to reach.
            double tightest = length / Math.Tan(Math.Min(lockMost, 1.5)) + wide;
            double most = 1 / Math.Max(tightest, holds > 1e-6 ? speed * speed / holds : tightest);
            rig.Bend += Math.Clamp(steer / tightest - rig.Bend, -3 * dt / tightest, 3 * dt / tightest);
            rig.Bend = Math.Clamp(rig.Bend, -most, most);
        }

        double share = mass / standing;
        // What each wheel bears of the vehicle standing still: the weight is spread over the wheels as it lies over
        // them (evenly where they stand in one line, or are fewer than three), and each wheel's spring is made for
        // what it bears, as KSP's are. So a vehicle stands level whose weight is not in the midst of its wheels, an
        // aeroplane on its nose wheel and its two mains; with one spring for all it would sit down on the heavy end.
        Span<double> bears = stackalloc double[count];
        {
            var east = (ahead - double3.Dot(ahead, up) * up).Normalized();
            var north = double3.Cross(up, east);
            double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            for (int i = 0; i < count; i++)
            {
                if (!there[i]) continue;
                double x = double3.Dot(grounds[i], east), y = double3.Dot(grounds[i], north);
                (sx, sy, sxx, sxy, syy) = (sx + x, sy + y, sxx + x * x, sxy + x * y, syy + y * y);
            }
            double spread = standing * (sxx * syy - sxy * sxy) - sx * (sx * syy - sxy * sy) + sy * (sx * sxy - sxx * sy);
            bool plane = standing >= 3 && spread > 1e-6 * standing * (sxx + syy) * (sxx + syy);
            double level = plane ? (sxx * syy - sxy * sxy) / spread : 1.0 / standing;
            double fore = plane ? -(sx * syy - sxy * sy) / spread : 0, side = plane ? (sx * sxy - sxx * sy) / spread : 0;
            for (int i = 0; i < count; i++)
                if (there[i])
                    bears[i] = mass * Math.Max(level + fore * double3.Dot(grounds[i], east) + side * double3.Dot(grounds[i], north), Lightest / standing);
        }
        // Along its way a tyre pushes no harder than keeps the wheels at the other end on the ground, ahead (the
        // motors, which would rear the vehicle up) or back (the brakes, which would put it on its nose): the same
        // share of what would tip it as the steering takes of what would go over the side, less what a turn in
        // hand is already taking (a vehicle goes over a corner by the sum of the two).
        double cornering = holds > 1e-6 ? Math.Min(speed * speed * Math.Abs(rig.Bend) / holds, 1) : 0;
        double spare = Math.Max(Math.Min(Cornering, Together - Cornering * cornering), 0);
        double forth = share * spare * gravity * Math.Clamp(-tipFirst / high, MinTip, Grip);
        double back = share * spare * gravity * Math.Clamp(tipLast / high, MinTip, Grip);
        // What the weight will add to the vehicle's speed over the ground in this step: a tyre that holds, holds against that too.
        var falling = -gravity * dt * up;
        var push = double3.Zero;
        var twist = double3.Zero;
        bool carried = false;
        // How readily the vehicle turns about its middle when twisted there, for what a push at a tyre has to move.
        Symmetric3x3.Invert(craft.TotalMassPropsBody.Inertia, out var loose);
        double3 Turned(double3 by) => new(loose.XX * by.X + loose.YX * by.Y + loose.ZX * by.Z, loose.YX * by.X + loose.YY * by.Y + loose.ZY * by.Z,
            loose.ZX * by.X + loose.ZY * by.Y + loose.ZZ * by.Z);
        for (int i = 0; i < count; i++)
        {
            if (!there[i]) continue;
            var (corner, wheel, down) = (corners[i], corners[i].Wheel, downs[i]);
            double towards = double3.Dot(down, lie);
            if (towards > -0.3) continue;  // A wheel lying on its side, or on its back.
            double reach = double3.Dot(grounds[i] - tops[i], lie) / towards - wheel.Radius;
            if (reach >= wheel.Travel) continue;  // In the air.
            carried = true;
            corner.Reach = Math.Max(reach, 0);
            var touch = tops[i] + (reach + wheel.Radius) * down;
            var moving = velocity + double3.Cross(spin, touch);

            // The spring and its damper, taken as they will be at the end of the step, the vehicle's weight pulling
            // on it meanwhile: stiff springs and long steps then settle instead of swinging up, and at the same
            // height however long the steps are. Past the end of its travel a wheel is on its stop.
            double pressed = wheel.Travel - reach, borne = bears[i];
            double stiff = borne * gravity / (wheel.Sag * wheel.Travel), damp = 2 * Damping * Math.Sqrt(stiff * borne);
            double leaving = double3.Dot(moving + falling, lie);
            double load = (stiff * pressed - (damp + stiff * dt) * leaving) / (1 + (damp * dt + stiff * dt * dt) / borne);
            if (reach < 0) load += 4 * stiff * -reach;
            load = Math.Clamp(load, 0, 8 * Math.Max(borne, share) * gravity);
            // A spring pressed far in (a gear let down under a vehicle lying on the ground, a hard landing) lifts
            // the vehicle; it does not throw it: in no step, however long, does it speed its wheel's leaving the
            // ground past that.
            load = Math.Min(load, borne * Math.Max(Rebound - leaving, 0) / dt);

            // The tyre: steered about the ground's own up, the front wheels one way and the rear the other.
            var along = double3.Cross(axles[i], lie);
            if (along.Length() < 0.3) continue;
            along = along.Normalized();
            if (double3.Dot(along, ahead) < 0) along = -along;
            double full = wheel.Steer * Math.PI / 180;
            corner.Turn = wheel.Steer <= 0 || rig.Bend == 0 ? 0
                : Math.Clamp(Math.Atan((double3.Dot(tops[i], ahead) - abreast) * rig.Bend / (1 - double3.Dot(tops[i], port) * rig.Bend)), -full, full);
            var (sin, cos) = Math.SinCos(corner.Turn);
            along = cos * along + sin * double3.Cross(lie, along);
            var left = double3.Cross(lie, along);
            double rolling = double3.Dot(moving, along), slipping = double3.Dot(moving, left), hold = share / dt, grip = Grip * load;
            // What stops a tyre's slip in a step is its share of what a push there has to move: the whole vehicle
            // through its middle, less the further off, where it also turns it. (Each wheel taking a full share
            // of the mass, a light vehicle on wheels set wide is turned too far each step, back and forth, and
            // has no grip left for anything else.) The pull of the weight down a slope is held in full.
            double Heft(double3 way)
            {
                var twisting = double3.Cross(touch, way);
                return 1 / (1 / mass + double3.Dot(twisting, Turned(twisting))) / (standing * dt);
            }
            double aside = Heft(left), onward = Heft(along);
            double sideways = Math.Clamp(-(Settle * slipping * aside + double3.Dot(falling, left) * hold), -grip, grip);
            double driven;
            if (wheel.Foot)  // Nothing rolls: it holds along as it does aside.
                driven = Math.Clamp(-(Settle * rolling * onward + double3.Dot(falling, along) * hold), -grip, grip);
            else if ((brake || ActionGroups.Groups.Braking(corner.Part)) && wheel.Brake > 0)
                driven = Math.Clamp(-(Settle * rolling * onward + double3.Dot(falling, along) * hold), -wheel.Brake, wheel.Brake);
            else if (wheel.Motor is { } motor && throttle != 0)
            {
                // A motor without power gives nothing, and lets the wheel roll.
                driven = (rig.Powered ? throttle * Force(motor, throttle * rolling) : 0) - Math.Sign(rolling) * Math.Min(Rolling * load, Math.Abs(rolling) * onward);
                corner.Effort = Math.Abs(throttle);
            }
            else
            {
                // Nobody driving: a driven wheel slows the vehicle gently, and holds it hard once it is slow, on a slope
                // too; a free one rolls, for what rolling costs.
                double most = wheel.Motor is null ? Rolling * load : Math.Max(Math.Abs(rolling) < Slow ? wheel.Brake : Math.Min(wheel.Brake, Easing * load), Rolling * load);
                double wanted = wheel.Motor is null ? -rolling * onward : -(Settle * rolling * onward + double3.Dot(falling, along) * hold);
                driven = Math.Clamp(wanted, -most, most);
            }
            // Held still it holds with all it has; rolling or driven, with no more than keeps it on its wheels.
            if (!wheel.Foot && (throttle != 0 || Math.Abs(rolling) >= Slow)) driven = Math.Clamp(driven, -back, forth);
            double room = Math.Sqrt(Math.Max(grip * grip - sideways * sideways, 0));
            driven = Math.Clamp(driven, -room, room);
            (corner.Rate, corner.Rolling) = (double3.Dot(left, axles[i]) * rolling / wheel.Radius, true);
            corner.Spin += corner.Rate * dt;

            (corner.Load, corner.Side, corner.Drive) = (load, sideways, driven);
            var force = load * lie + sideways * left + driven * along;
            push += force;
            twist += double3.Cross(touch, force);
        }
        if (!carried) return true;  // Near the ground, wheels down: stays awake to land on them.

        if (_summed) (rig.Push, rig.Twist) = (push, twist);
        else
        {
            states.Kinematic.VelocityPhys += (push * dt / mass).Transform(toPhysics);
            states.Kinematic.AngularVelocityPhys += Turned(twist * dt).Transform(toPhysics);
        }
        if (railed) craft.TakeOffRails();
        OnWheels[craft] = 0;

        // Parked. The game puts to rest what lies still on the ground; what stands on springs touches nothing, and
        // is kept awake here. So a vehicle that has stood still a second with nobody driving is put to rest here, as
        // the game would: landed where it stands, until a key wakes it. Left awake it would be taken for a thing in
        // flight the moment the player looked away, and put on an orbit through the ground.
        rig.Still = throttle == 0 && steer == 0 && !railed && states.ComputeSurfaceSleepEnergy() <= RestEnergy ? rig.Still + dt : 0;
        if (rig.Still >= 1)
        {
            rig.Still = 0;
            rig.Push = rig.Twist = double3.Zero;
            states.Props.Situation = Situation.Landed;
            states.StopRelativeToSurface();
            return false;
        }
        return true;
    }

    // What the motor gives at this speed (m/s, in the way it is asked to drive): between the points of KSP's curve.
    private static double Force(double[][] motor, double speed)
    {
        speed = Math.Max(speed, 0);
        for (int i = 1; i < motor.Length; i++)
            if (speed <= motor[i][0])
                return motor[i - 1][1] + (motor[i][1] - motor[i - 1][1]) * (speed - motor[i - 1][0]) / Math.Max(motor[i][0] - motor[i - 1][0], 1e-9);
        return motor.Length > 0 ? motor[^1][1] : 0;
    }

    private static void Survey(Rig rig, PartTree tree)
    {
        var corners = new List<Corner>();
        foreach (var part in tree.Parts)
        {
            if (part.IsSubPart || !Wheels.TryGetValue(part.Template.Id, out var wheel)) continue;
            var pieces = new List<Piece>();
            foreach (var piece in part.SubParts)
                if (wheel.Moves.FirstOrDefault(move => move.Key == piece.Id) is { } move && move.Joint >= 0 && move.Joint < wheel.Joints.Length)
                    pieces.Add(new Piece { Part = piece, Joint = move.Joint });
            corners.Add(new Corner { Part = part, Wheel = wheel, Reach = wheel.Travel, Pieces = [.. pieces] });
        }
        rig.Corners = [.. corners];
        rig.PartCount = tree.Count;
    }

    /// <summary>Every frame, once the game has drawn its windows and before it draws the world: the wheels of what stands on them are put where the springs have them, turned and steered, with
    /// all that carries them: the suspension, the steering, the links and dampers between.</summary>
    internal static void Pose()
    {
        Colonies.SiteStatics.SyncSnapshot();
        var current = Universe.CurrentSystem;
        if (!Held.IsEmpty)
            foreach (var craft in Held.Keys)
                if (craft.IsDisposed || craft.System != current) Held.TryRemove(craft, out _);
        double frame = Math.Clamp(ImGui.GetIO().DeltaTime, 0, LongestStep);
        foreach (var craft in OnWheels.Keys)
        {
            if (craft.IsDisposed || craft.System != current || craft.Parts is not { } tree || !Rigs.TryGetValue(tree, out var rig))
            {
                OnWheels.TryRemove(craft, out _);
                continue;
            }
            foreach (var corner in rig.Corners)
            {
                // Off the ground a wheel turns on, ever slower, unless braked.
                if (!corner.Rolling)
                {
                    corner.Rate = ActionGroups.Groups.Braking(corner.Part) && corner.Wheel.Brake > 0 ? 0 : corner.Rate * Math.Exp(-frame / Coast);
                    corner.Spin += corner.Rate * frame;
                }
                // Pressed in, it is where the ground has it; let go (the edge of a step, a jump) it comes down, it is not at once there.
                corner.Shown = !(corner.Reach > corner.Shown) ? corner.Reach : Math.Min(corner.Reach, corner.Shown + Extend * frame);
                if (corner.Pieces.Length > 0 && corner.Down) Carry(corner);  // A gear on its way up or down is the game's to move.
            }
        }
    }

    // Puts the pieces of one wheel, and of what carries it, where they now are.
    private static void Carry(Corner corner)
    {
        var wheel = corner.Wheel;
        var down = new double3(wheel.Down[0], wheel.Down[1], wheel.Down[2]);
        var rolled = doubleQuat.CreateFromAxisAngle(new double3(wheel.Axle[0], wheel.Axle[1], wheel.Axle[2]), corner.Spin);
        var steered = doubleQuat.CreateFromAxisAngle(-down, corner.Turn);
        var sprung = (corner.Shown - wheel.Modelled) * down;

        // Each joint, from where it stands with the wheel at rest to where it is now: a turn, then a shift,
        // in the part's frame. They come in an order that has what a joint hangs on or looks at before it.
        var joints = wheel.Joints;
        Span<doubleQuat> turns = stackalloc doubleQuat[joints.Length];
        Span<double3> shifts = stackalloc double3[joints.Length];
        for (int j = 0; j < joints.Length; j++)
        {
            var joint = joints[j];
            var (above, carried) = joint.Parent >= 0 ? (turns[joint.Parent], shifts[joint.Parent]) : (doubleQuat.Identity, double3.Zero);
            var pivot = new double3(joint.Pivot[0], joint.Pivot[1], joint.Pivot[2]);
            var now = pivot.Transform(above) + carried;
            switch (joint.Kind)
            {
                case "Spring":  // Along the travel, with the wheel.
                    (turns[j], shifts[j]) = (above, sprung.Transform(above) + carried);
                    break;
                case "Steer" or "Spin":  // About its own pivot; a wheel within a wheel turns with it, not twice.
                    var own = joint.Kind == "Steer" ? steered : joint.Parent >= 0 && joints[joint.Parent].Kind == "Spin" ? doubleQuat.Identity : rolled;
                    (turns[j], shifts[j]) = (own.Concatenate(above), (pivot - pivot.Transform(own)).Transform(above) + carried);
                    break;
                case "Look" when joint.Target is { } at:  // Swung about its pivot to keep aiming at what it is linked to.
                    var target = new double3(at[0], at[1], at[2]);
                    var aimed = joint.Rides >= 0 ? target.Transform(turns[joint.Rides]) + shifts[joint.Rides] : target;
                    var swing = Arc((target - pivot).Transform(above), aimed - now);
                    (turns[j], shifts[j]) = (above.Concatenate(swing), (carried - now).Transform(swing) + now);
                    break;
                case "Copy":  // Carried by what it hangs on, turned as something else is.
                    var like = joint.Source >= 0 ? turns[joint.Source] : doubleQuat.Identity;
                    (turns[j], shifts[j]) = (like, now - pivot.Transform(like));
                    break;
                default:
                    (turns[j], shifts[j]) = (above, carried);
                    break;
            }
        }

        foreach (var piece in corner.Pieces)
        {
            var part = piece.Part;
            // Where it rests: as its part has it, for a wheel that is always down; for a gear, wherever the
            // game's animation last left it, which is anything this file did not write itself.
            if (!wheel.Deploys) (piece.RestAt, piece.Rest) = (part.PositionParentAsmbSafe, part.Asmb2ParentAsmbSafe);
            else if (!piece.Known || part.PositionParentAsmb != piece.PutAt || part.Asmb2ParentAsmb != piece.Put)
                (piece.RestAt, piece.Rest) = (part.PositionParentAsmb, part.Asmb2ParentAsmb);
            piece.Known = true;
            part.Asmb2ParentAsmb = piece.Rest.Concatenate(turns[piece.Joint]);
            part.PositionParentAsmb = piece.RestAt.Transform(turns[piece.Joint]) + shifts[piece.Joint];
            part.ResetCachedPosMatrixValues();
            (piece.PutAt, piece.Put) = (part.PositionParentAsmb, part.Asmb2ParentAsmb);
        }
    }

    // The shortest turn that swings one direction onto another.
    private static doubleQuat Arc(double3 from, double3 to)
    {
        var about = double3.Cross(from, to);
        double sine = about.Length();
        return sine < 1e-12 ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(about / sine, Math.Atan2(sine, double3.Dot(from, to)));
    }

    // ---- Launch pads. Adapted from KSACars (https://github.com/LaurensDeV/KSACars), copyright (c) 2026 KSACars, MIT licence.

    /// <summary>The launch pads of a body as the colliders the game stands on each: the height field knows nothing
    /// of a pad, so a wheel over one is otherwise sprung against the ground it is built on.</summary>
    private sealed class Pads
    {
        private readonly record struct Solid(double3 Centre, double3 X, double3 Y, double3 Z, double3 Half, bool Round);
        private readonly record struct Pad(double3 Origin, double3 Up, double3 East, double3 North, Solid[] Solids, double Radius);
        private sealed record CacheEntry(int LocationsCount, int DeckHash, int StaticsVersion, Pads Pads);
        private sealed class Cache
        {
            internal volatile CacheEntry Entry = new(-1, 0, -1, Empty);
        }

        // Default proximity for a compact pad; wider statics (such as runways) use their own footprint radius.
        private const double Range = 300, Step = 0.5, Reach = 30;
        private static readonly Pads Empty = new([]);
        // Weak: a star system swapped out in play takes its bodies, and their pads, with it.
        private static readonly ConditionalWeakTable<Celestial, Cache> Known = new();
        private readonly Pad[] _all;

        private Pads(Pad[] all) => _all = all;

        internal static Pads On(Celestial body)
        {
            var cache = Known.GetValue(body, static _ => new Cache());
            var (pieces, staticsVersion) = Colonies.SiteStatics.Snapshot();
            int locationsCount = body.BodyTemplate?.Locations.Count ?? 0;
            int deckHash = DeckStamp(body);
            var entry = cache.Entry;
            if (entry.LocationsCount == locationsCount && entry.DeckHash == deckHash && entry.StaticsVersion == staticsVersion)
                return entry.Pads;
            lock (cache)
            {
                entry = cache.Entry;
                if (entry.LocationsCount == locationsCount && entry.DeckHash == deckHash && entry.StaticsVersion == staticsVersion)
                    return entry.Pads;
                Pads built;
                try
                {
                    built = Read(body, pieces);
                }
                catch (Exception e)
                {
                    Log.Error($"tyres: the launch pads of {body.Id} could not be read, wheels will not find them: {e.Message}");
                    built = Empty;
                }
                cache.Entry = new CacheEntry(locationsCount, deckHash, staticsVersion, built);
                return built;
            }
        }

        private static int DeckStamp(Celestial body)
        {
            if (body.BodyTemplate is not { } template) return 0;
            var hash = new HashCode();
            foreach (var location in template.Locations)
                if (location is LandmarkReference { IsLaunchPad: true } landmark)
                    hash.Add(landmark.GetStaticObject());
            return hash.ToHashCode();
        }

        /// <summary>How far a point is above the pad or runway static under it; negative inside one.</summary>
        internal bool TryHeightOver(double3 at, out double metres)
        {
            metres = double.PositiveInfinity;
            bool hit = false;
            foreach (var pad in _all)
            {
                var offset = at - pad.Origin;
                if (double3.Dot(offset, offset) > pad.Radius * pad.Radius) continue;
                var from = new double3(double3.Dot(offset, pad.Up) + Step, double3.Dot(offset, pad.East), double3.Dot(offset, pad.North));
                if (!TryDrop(pad.Solids, from, out double drop)) continue;
                metres = Math.Min(metres, drop - Step);
                hit = true;
            }
            if (!hit) metres = 0;
            return hit;
        }

        // How far straight down (the pad's own -X) from a point the first of its solids is met.
        private static bool TryDrop(Solid[] solids, double3 from, out double metres)
        {
            metres = Reach;
            bool met = false;
            foreach (var solid in solids)
            {
                var offset = from - solid.Centre;
                var o = new double3(double3.Dot(offset, solid.X), double3.Dot(offset, solid.Y), double3.Dot(offset, solid.Z));
                var d = new double3(-solid.X.X, -solid.Y.X, -solid.Z.X);
                double enter = 0, leave = metres;
                bool through = solid.Round
                    ? Slab(o.Y, d.Y, solid.Half.Y, ref enter, ref leave) && Disc(o, d, solid.Half.X, ref enter, ref leave)
                    : Slab(o.X, d.X, solid.Half.X, ref enter, ref leave) && Slab(o.Y, d.Y, solid.Half.Y, ref enter, ref leave) && Slab(o.Z, d.Z, solid.Half.Z, ref enter, ref leave);
                if (!through) continue;
                metres = enter;
                met = true;
            }
            return met;
        }

        private static bool Slab(double o, double d, double half, ref double enter, ref double leave)
        {
            if (Math.Abs(d) < 1e-12) return Math.Abs(o) <= half;
            double a = (-half - o) / d, b = (half - o) / d;
            enter = Math.Max(enter, Math.Min(a, b));
            leave = Math.Min(leave, Math.Max(a, b));
            return enter <= leave;
        }

        private static bool Disc(double3 o, double3 d, double radius, ref double enter, ref double leave)
        {
            double a = d.X * d.X + d.Z * d.Z, b = o.X * d.X + o.Z * d.Z, c = o.X * o.X + o.Z * o.Z - radius * radius;
            if (a < 1e-12) return c <= 0;
            double inside = b * b - a * c;
            if (inside < 0) return false;
            double root = Math.Sqrt(inside);
            enter = Math.Max(enter, (-b - root) / a);
            leave = Math.Min(leave, (-b + root) / a);
            return enter <= leave;
        }

        // Each pad as the game poses its collider: on the terrain at the landmark, lifted by the static object's
        // ground offset, with +X up, +Y east and +Z north. Also includes SiteStatics pieces placed on this body
        // (such as ported runways and colony statics).
        private static Pads Read(Celestial body, Colonies.SiteStatics.Piece[] statics)
        {
            var pads = new List<Pad>();
            if (body.BodyTemplate is { } template)
                foreach (var location in template.Locations)
                {
                    if (location is not LandmarkReference { IsLaunchPad: true } landmark || landmark.GetStaticObject() is not { } pad) continue;
                    var solids = new List<Solid>();
                    Add(solids, pad.Template.Colliders, double3.Zero, doubleQuat.Identity);
                    foreach (var instance in pad.Template.SubObjectInstances)
                        if (instance.Value is { } sub)
                            Add(solids, sub.Colliders, instance.Transform?.PositionValue ?? double3.Zero, instance.Transform?.RotationValue ?? doubleQuat.Identity);
                    if (solids.Count == 0) continue;
                    landmark.GetAxesCcf(out var up, out var east, out var north);
                    double radius = Math.Max(Range, pad.FootprintRadius + 50);
                    pads.Add(new Pad(up * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(up) + pad.GroundOffset), up, east, north, [.. solids], radius));
                }
            foreach (var piece in statics)
            {
                if (piece.Body != body || StaticObject.Find(piece.Id) is not { } model) continue;
                var solids = new List<Solid>();
                Add(solids, model.Template.Colliders, double3.Zero, doubleQuat.Identity);
                foreach (var instance in model.Template.SubObjectInstances)
                    if (instance.Value is { } sub)
                        Add(solids, sub.Colliders, instance.Transform?.PositionValue ?? double3.Zero, instance.Transform?.RotationValue ?? doubleQuat.Identity);
                if (solids.Count == 0)
                {
                    bool runway = piece.Id.Contains("Runway", StringComparison.OrdinalIgnoreCase);
                    if (!runway && !(model.SurfaceHeight > 0)) continue;
                    double along = Math.Max(model.FootprintRadius, 20);
                    double across = runway ? Math.Min(along, 110) : along;
                    solids.Add(new Solid(new double3(model.SurfaceHeight - 1, 0, 0), double3.UnitX, double3.UnitY, double3.UnitZ,
                        new double3(1, along, across), Round: false));
                }
                double3 up = piece.UpCcf.Normalized(), east = piece.AlongCcf.Normalized(), north = double3.Cross(up, east);
                double radius = Math.Max(Range, model.FootprintRadius + 50);
                pads.Add(new Pad(piece.PositionCcf, up, east, north, [.. solids], radius));
            }
            Log.Info($"tyres: {body.Id} has {pads.Count} pad/static surface(s) wheels can stand on.");
            return new Pads([.. pads]);
        }

        private static void Add(List<Solid> solids, List<ColliderModule.Template> colliders, double3 position, doubleQuat turn)
        {
            foreach (var group in colliders)
                foreach (var collider in group.Colliders)
                {
                    double3 half;
                    bool round = collider is CylinderColliderTemplate;
                    if (collider is BoxColliderTemplate box) half = new double3((double)box.LengthX, (double)box.LengthY, (double)box.LengthZ) * 0.5;
                    else if (collider is CylinderColliderTemplate cylinder) half = new double3((double)cylinder.Radius, (double)cylinder.LengthY * 0.5, 0);
                    else continue;
                    var own = QuaternionEx.CreateFromXyzRadians(collider.Collider2Asmb.ToDouble3());
                    var at = collider.LocationAsmb.ToDouble3() + collider.ShapeOffsetCollider.Transform(own);
                    solids.Add(new Solid(position + at.Transform(turn), double3.UnitX.Transform(own).Transform(turn), double3.UnitY.Transform(own).Transform(turn),
                        double3.UnitZ.Transform(own).Transform(turn), half, round));
                }
        }
    }
}
