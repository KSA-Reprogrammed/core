using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using Campaign.Core.Physics;
using HarmonyLib;
using KSA;
using KSA.Aero;

namespace Campaign.Ksa.Physics;

/// <summary>
/// KSP's lift on ported fins and wings, under KSP aerodynamics (<see cref="PhysicsProfile.KspAero"/>). The game's
/// aerodynamics is a supersonic inclination law, weak at the small angles a rocket flies at below Mach 1, so fins hardly
/// steady it off the pad. Each lifting surface a shelf's <c>fins.json</c> lists (tools/port_ksp_fins.py) is added to the
/// game's aerodynamic loads as KSP has it: dynamic pressure × lift multiplier × coefficient × lift(|sine of the angle of
/// attack|), along its lift axis, at the middle of its part. KSP fades that lift with Mach (liftMach). Here only a fin
/// ahead of the centre of mass, which turns the nose out of the wind, fades so; one behind it steadies the rocket at
/// full strength at every speed, more than KSP's, so that a finned rocket is harder to turn over. It joins the game's
/// stiffness and damping bounds too, so the game's own torque limiting keeps it steady at any step. Only that lift: control
/// surfaces do not deflect and drag stays the game's. One file, to go the day the game lifts on its own.
/// </summary>
internal static class PassiveFins
{
    private const string FileName = "fins.json";

    /// <summary>One file's shape: KSP's lift multiplier (kN per Pa), its lift curve and its fade with Mach as [x, y, in, out] keys,
    /// and by part id its surfaces.
    /// An export from before the fade was read has no LiftMach: full lift at every speed.</summary>
    private sealed record Shelf(double LiftMultiplier, double[][] Lift, double[][]? LiftMach, Dictionary<string, Surface[]> Parts);
    private sealed record Surface(double Coeff, double[] Normal);

    private sealed class Law
    {
        internal readonly double[][] Lift, LiftMach;
        /// <summary>Newtons per pascal of dynamic pressure, for a unit coefficient.</summary>
        internal readonly float Strength;
        /// <summary>Bounds on how fast the lift changes with the angle and with the turn rate, as the game's panels give theirs.</summary>
        internal readonly float Stiffness, Damping;

        internal Law(Shelf shelf)
        {
            if (!(shelf.LiftMultiplier > 0) || !Keys(shelf.Lift) || shelf.LiftMach is not null && !Keys(shelf.LiftMach))
                throw new InvalidDataException("needs LiftMultiplier, and Lift and LiftMach curves of [x, y, in, out] keys");
            (Lift, LiftMach, Strength) = (shelf.Lift, shelf.LiftMach ?? [[0, 1, 0, 0]], (float)(shelf.LiftMultiplier * 1000));
            Stiffness = (float)Lift.Max(k => Math.Max(Math.Abs(k[2]), Math.Abs(k[3])));
            Damping = Stiffness + 2 * (float)Lift.Max(k => Math.Abs(k[1]));
        }

        private static bool Keys(double[][]? keys) => keys is { Length: > 0 } && keys.All(k => k is { Length: 4 } && k.All(double.IsFinite));
    }

    private readonly record struct Fin(Vector3 Center, Vector3 Normal, float Strength, Law Law);
    private sealed record Fit(int Parts, Fin[] Fins);

    private static readonly Dictionary<string, (Surface[] Surfaces, Law Law)> Lifting = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<PartTree, Fit> Fits = new();
    /// <summary>The parts of the vehicle whose motion this thread is working out.</summary>
    [ThreadStatic] private static PartTree? vehicle;

    internal static void Install(Harmony harmony, string modDirectory)
    {
        string ported = Path.Combine(modDirectory, "ported");
        if (!Directory.Exists(ported)) return;
        foreach (string file in Directory.GetFiles(ported, FileName, SearchOption.AllDirectories))
        {
            try
            {
                var shelf = JsonSerializer.Deserialize<Shelf>(File.ReadAllText(file)) ?? throw new InvalidDataException("empty");
                var law = new Law(shelf);
                foreach (var (part, surfaces) in shelf.Parts ?? [])
                {
                    if (surfaces is null || surfaces.Any(s => s is null || !(s.Coeff > 0) || s.Normal is not { Length: 3 }))
                        throw new InvalidDataException($"{part} needs surfaces of Coeff and a 3-number Normal");
                    Lifting[part] = (surfaces, law);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException)
            {
                Log.Error($"KSP lift: {file} is not readable ({e.Message}); its parts do not lift.");
            }
        }
        if (Lifting.Count == 0) return;

        harmony.Patch(AccessTools.Method(typeof(PhysicsStates), nameof(PhysicsStates.ComputeDerivatives),
                [typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                 typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                 typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree)]),
            prefix: new HarmonyMethod(typeof(PassiveFins), nameof(BeforeDerivatives)),
            finalizer: new HarmonyMethod(typeof(PassiveFins), nameof(AfterDerivatives)));
        // After the subsonic drag share is applied: KSP's lift is not the game's drag.
        harmony.Patch(AccessTools.Method(typeof(LocalInclinationLaw), nameof(LocalInclinationLaw.ComputeLoads)),
            postfix: new HarmonyMethod(typeof(PassiveFins), nameof(AddLift)) { priority = Priority.Low });
        Log.Info($"KSP lift: {Lifting.Count} ported part(s) with lifting surfaces.");
    }

    private static void BeforeDerivatives(PartTree? parts) => vehicle = parts;

    private static void AfterDerivatives() => vehicle = null;

    private static void AddLift(Vector3 flowDirectionAsmb, Vector3 rotationPerAirspeedAsmb, Vector3 momentPointAsmb, ref SurfaceLoads __result)
    {
        if (vehicle is not { } parts || AeroPatch.Mach is not { } mach) return;
        Vector3 force = default, moment = default;
        float stiffness = 0, damping = 0;
        foreach (var fin in FinsOf(parts))
        {
            // The air across this fin, as the game's panels take it: the vehicle's flow less its turning, in units of airspeed.
            var arm = fin.Center - momentPointAsmb;
            var flow = flowDirectionAsmb - Vector3.Cross(rotationPerAirspeedAsmb, arm);
            float pressure = flow.LengthSquared();
            if (!(pressure > 0)) continue;
            float sine = Vector3.Dot(flow, fin.Normal) / MathF.Sqrt(pressure);
            float strength = fin.Strength;
            if (Vector3.Dot(arm, flowDirectionAsmb) < 0) strength *= (float)Hermite.Evaluate(fin.Law.LiftMach, mach);
            var lift = fin.Normal * (MathF.Sign(sine) * strength * (float)Hermite.Evaluate(fin.Law.Lift, Math.Abs(sine)) * pressure);
            force += lift;
            moment += Vector3.Cross(arm, lift);
            float reach = arm.Length();
            stiffness += strength * fin.Law.Stiffness * reach;
            damping += strength * fin.Law.Damping * reach * reach;
        }
        __result = new SurfaceLoads(__result.ForcePerDynamicPressure + force, __result.MomentPerDynamicPressure + moment,
            __result.MomentStiffnessBound + stiffness, __result.MomentDampingBound + damping);
    }

    /// <summary>A vehicle's lifting surfaces: where each sits and the way it lifts, in the vehicle's assembly frame.</summary>
    internal static IEnumerable<(Vector3 Center, Vector3 Normal)> Surfaces(PartTree tree) => FinsOf(tree).Select(f => (f.Center, f.Normal));

    /// <summary>The vehicle's lifting surfaces, found again whenever its part count changes.</summary>
    private static Fin[] FinsOf(PartTree tree)
    {
        if (Fits.TryGetValue(tree, out var fit) && fit.Parts == tree.Count) return fit.Fins;
        var fins = new List<Fin>();
        if (tree.Root is { } root)
            for (var parts = new PartTreeIterator(root); parts.GetNextNode() is { } part;)
            {
                if (part.IsAttachedInternal || !Lifting.TryGetValue(part.Template.Id, out var lifting)) continue;
                var (low, high) = part.ComputeBoundingBoxVehicleAsmb();  // the kept box can be from before the part was placed
                var center = (0.5 * (low + high)).ToBepu();
                foreach (var surface in lifting.Surfaces)
                {
                    var normal = new double3(surface.Normal[0], surface.Normal[1], surface.Normal[2]).Transform(part.Asmb2VehicleAsmb).Normalized();
                    fins.Add(new Fin(center, normal.ToBepu(), (float)surface.Coeff * lifting.Law.Strength, lifting.Law));
                }
            }
        Fin[] found = [.. fins];
        Fits.AddOrUpdate(tree, new Fit(tree.Count, found));
        return found;
    }
}
