using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Campaign.Core.Physics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// The air of a ported KSP body, as KSP has it. KSP draws each atmosphere's pressure and temperature against
/// altitude by hand and takes density from the two; the game computes pressure from gravity and a temperature
/// profile (hydrostatic), which no profile makes equal to curves that are not. So a body listed in a mod's
/// KspAtmospheres.json (tools/make_kerbol_atmospheres.py) answers with its KSP curves instead: the same pressure,
/// temperature and density at every altitude, and the same height the atmosphere ends at. Drag, heating,
/// parachutes, engine thrust and the altitude of a stable orbit are then KSP's.
/// <para>Without this patch such a body keeps what its XML gives: KSP's sea level and temperatures, the game's physics.</para>
/// <para>A body of a resized system copy (<see cref="Physics.SystemScaler"/>) gets its own air squeezed instead: the
/// conditions its full-size atmosphere has at altitude / scale, eased to nothing at the new top.</para>
/// </summary>
internal static class KspAtmospheres
{
    private const string FileName = "KspAtmospheres.json";
    private const double GasConstant = 8.31446;   // J/(mol K)
    private static readonly FieldInfo HeightField = AccessTools.Field(typeof(PhysicalAtmosphere), nameof(PhysicalAtmosphere.Height))
        ?? throw new MissingFieldException(typeof(PhysicalAtmosphere).FullName, nameof(PhysicalAtmosphere.Height));

    private static readonly ConditionalWeakTable<PhysicalAtmosphere, IAir> Bodies = new();
    /// <summary>Each body's atmosphere as last built at full size.</summary>
    private static readonly Dictionary<string, PhysicalAtmosphere> FullSize = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Squeezed> Stretches = new(StringComparer.Ordinal);
    private static Dictionary<string, Curves>? tables;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(PhysicalAtmosphereReference), nameof(PhysicalAtmosphereReference.Create)),
            postfix: new HarmonyMethod(typeof(KspAtmospheres), nameof(AfterCreate)));
        harmony.Patch(AccessTools.Method(typeof(PhysicalAtmosphere), nameof(PhysicalAtmosphere.ComputeConditionsAtAltitude)),
            prefix: new HarmonyMethod(typeof(KspAtmospheres), nameof(BeforeConditions)));
    }

    /// <summary>
    /// Squeezes a body's air by <paramref name="scale"/> the next time it is built, ending at <paramref name="top"/>
    /// or at the scaled height of its full-size air. Returns where it ends, or null for a body without air.
    /// </summary>
    internal static double? Stretch(CelestialTemplate body, double scale, double? top)
    {
        if (!FullSize.TryGetValue(body.Id, out var air)) return null;
        var squeezed = new Squeezed(air, scale, ScaleMath.StretchedTopAltitude(air.Height, scale, body.MeanRadius, top));
        Stretches[body.Id] = squeezed;
        return squeezed.Depth;
    }

    internal static void Unstretch() => Stretches.Clear();

    internal static void Unstretch(string bodyId) => Stretches.Remove(bodyId);

    private static void AfterCreate(CelestialTemplate body, PhysicalAtmosphere __result)
    {
        if (Stretches.TryGetValue(body.Id, out var squeezed))
        {
            Attach(__result, body.Id, squeezed, $"its air squeezed x{squeezed.Scale:F2}");
            return;
        }
        FullSize[body.Id] = __result;
        tables ??= Load();
        if (tables.TryGetValue(body.Id, out var curves)) Attach(__result, body.Id, curves, "KSP's atmosphere");
    }

    private static void Attach(PhysicalAtmosphere air, string bodyId, IAir model, string what)
    {
        Bodies.AddOrUpdate(air, model);
        // The height the game found is its own model's; every reader of it (orbit or flight, the camera) gets ours.
        HeightField.SetValue(air, model.Depth);
        // Read back through the game's own calls, so the line shows what a vessel gets.
        Log.Info($"{bodyId}: {what}, {air.ComputePressureAtAltitude(0) / 1000:F2} kPa, {air.ComputeTemperatureAtAltitude(0):F1} K and {air.ComputeDensityAtAltitude(0):F4} kg/m3 at sea level, {air.ComputeDensityAtAltitude(10000):E3} kg/m3 at 10 km, {air.ComputeDensityAtAltitude(30000):E3} at 30 km, ends at {air.Height / 1000:F0} km.");
    }

    private static bool BeforeConditions(PhysicalAtmosphere __instance, double altitude, ref AtmosphericConditions __result)
    {
        if (!Bodies.TryGetValue(__instance, out var model)) return true;
        __result = model.At(altitude);
        return false;
    }

    /// <summary>Every enabled mod's table, by body. A later mod's entry for a body replaces an earlier one's.</summary>
    private static Dictionary<string, Curves> Load()
    {
        var found = new Dictionary<string, Curves>();
        foreach (var entry in ModLibrary.Manifest?.Mods ?? [])
        {
            string? folder = ModLibrary.Find(entry.Id)?.DirectoryPath;
            if (string.IsNullOrEmpty(folder)) continue;
            string file = Path.Combine(folder, FileName);
            if (!File.Exists(file)) continue;
            try
            {
                var bodies = JsonSerializer.Deserialize<Dictionary<string, CurvesData>>(File.ReadAllText(file))!;
                foreach (var (id, data) in bodies) found[id] = new Curves(data);
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or NullReferenceException or IOException)
            {
                Log.Error($"{file} is not readable ({e.Message}); its bodies keep the game's own atmosphere.");
            }
        }
        return found;
    }

    private interface IAir
    {
        double Depth { get; }
        AtmosphericConditions At(double altitude);
    }

    /// <summary>A full-size atmosphere read at altitude / scale, thinning smoothly to nothing at its new top.</summary>
    private sealed class Squeezed(PhysicalAtmosphere air, double scale, double depth) : IAir
    {
        private readonly double topTemperature = air.ComputeConditionsAtAltitude(depth / scale).Temperature;
        public double Scale { get; } = scale;
        public double Depth { get; } = depth;

        public AtmosphericConditions At(double altitude)
        {
            if (altitude >= Depth) return new AtmosphericConditions(0, topTemperature, 0);
            var full = air.ComputeConditionsAtAltitude(altitude / Scale);
            double share = ScaleMath.SmoothTopTaper(altitude, Depth);
            return share >= 1 ? full : new AtmosphericConditions(full.Pressure * share, full.Temperature, full.Density * share);
        }
    }

    /// <summary>The file's shape. A key is [altitude m, value, tangent in, tangent out], as KSP's curves have them.</summary>
    private sealed record CurvesData(double DepthM, double MolarMassKg, double[][] PressureKPa, double[][] TemperatureK);

    private sealed class Curves : IAir
    {
        public double Depth { get; }
        private readonly double molarMass, seaPressure, scaleHeight, topTemperature;
        private readonly double[][] pressure, temperature;

        internal Curves(CurvesData data)
        {
            if (data.PressureKPa is not { Length: > 1 } || data.TemperatureK is not { Length: > 1 } || !(data.DepthM > 0) || !(data.MolarMassKg > 0)
                || data.PressureKPa.Concat(data.TemperatureK).Any(key => key is not { Length: 4 })
                || data.TemperatureK.Any(key => !(key[1] > 0)))
                throw new InvalidDataException("a body needs DepthM, MolarMassKg and two curves of [altitude, value, in, out] keys with positive temperatures");
            (Depth, molarMass, pressure, temperature) = (data.DepthM, data.MolarMassKg, data.PressureKPa, data.TemperatureK);
            seaPressure = pressure[0][1] * 1000;
            // Below sea level, where KSP holds its sea level value: pressure goes on rising at its sea level rate.
            scaleHeight = pressure[0][3] < 0 && pressure[0][1] > 0 ? -pressure[0][1] / pressure[0][3] : double.PositiveInfinity;
            topTemperature = Hermite.Evaluate(temperature, Depth);
        }

        public AtmosphericConditions At(double altitude)
        {
            if (altitude >= Depth) return new AtmosphericConditions(0, topTemperature, 0);
            double kelvin = Math.Max(Hermite.Evaluate(temperature, altitude), 1e-3);
            double pascal = altitude < 0 ? seaPressure * Math.Exp(-altitude / scaleHeight) : Math.Max(Hermite.Evaluate(pressure, altitude) * 1000, 0);
            return new AtmosphericConditions(pascal, kelvin, pascal * molarMass / (GasConstant * kelvin));
        }
    }
}
