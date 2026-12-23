using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace RealAtmospheres;

/// <summary>
/// Stars and the Milky Way fade while something bright is in view, as an eye or a camera stops down for it. The game
/// draws them at one brightness whatever is on screen; KSP dims its skybox when the Sun nears the view
/// and Distant Object Enhancement adds lit planets by their angular size and phase.
///
/// Here, per camera and frame: the Sun counts by how much of its disc is on screen or within 10 degrees of the edge,
/// less the part a body hides (a lens of the two discs, so it fades as the Sun sinks behind a limb); the bodies count
/// by the share of the screen their sunlit ground covers, each point weighted by how squarely the Sun strikes it,
/// measured with a jittered grid of rays through the actual frustum (exact for a planet that fills half the sky or sits
/// at a corner, where an angular-size rule is not). The fade follows the larger of the two, quickly down and slowly
/// back up, and reaches the shaders through the camera block's spare word (pad0, a float's bits; zero, as the game
/// leaves it, means no fade), which the patched Star.frag and MilkyWay.frag multiply by.
/// </summary>
internal static class StarGlare
{
    private const int Columns = 24, Rows = 14;
    private const double EdgeMargin = 10.0 * Math.PI / 180.0;
    private const double FadeDownSeconds = 0.2, FadeUpSeconds = 1.0;

    /// <summary>Testing: false writes no fade (the stock look), for before/after pictures in one run.</summary>
    public static bool Enabled = true;
    /// <summary>Per shader slot: the fade aimed at (0 none, 1 gone), the fade drawn, and its two inputs.</summary>
    public static float[] Target = new float[8], Dim = new float[8], Lit = new float[8], Sun = new float[8];

    private static FieldInfo? _cameraData;
    private static nint _padOffset;
    private static long[] _lastTick = new long[8];
    private static int _frame;
    private static readonly List<(double3 Centre, double Radius)> Candidates = new();

    /// <summary>The shader edits: both multiply their output by one minus the fade.</summary>
    public static Payloads.Site[] ShaderSites() => new Payloads.Site[]
    {
        new("Star.frag", "    outColor = vec4(inColor.rgb * brightness, 1.0f);",
            "    outColor = vec4(inColor.rgb * brightness * (1.0 - intBitsToFloat(global.camera.pad0)), 1.0f); // PATCHED (RealAtmospheres: stars dimmed by glare)"),
        new("MilkyWay.frag", "    outColor = vec4(result, 1.0);",
            "    outColor = vec4(result * (1.0 - intBitsToFloat(global.camera.pad0)), 1.0); // PATCHED (RealAtmospheres: stars dimmed by glare)"),
    };

    /// <summary>The per-frame fade. Returns null, or why it was skipped (the shaders then read zero: no fade).</summary>
    public static string? Install(Harmony harmony)
    {
        MethodInfo? update = AccessTools.Method(typeof(Program), "UpdateShaderData", new[] { typeof(double), typeof(IViewport) });
        _cameraData = AccessTools.Field(typeof(Program), "_cameraData");
        if (update == null || _cameraData?.FieldType != typeof(UboCameraData[]))
            return "Program.UpdateShaderData or Program._cameraData not found";
        if (AccessTools.Field(typeof(UboCameraData), "_padding2") is not { } pad || pad.FieldType != typeof(int))
            return "UboCameraData._padding2 not found";
        _padOffset = Marshal.OffsetOf<UboCameraData>(pad.Name);
        harmony.Patch(update, postfix: new HarmonyMethod(typeof(StarGlare), nameof(Postfix)));
        return null;
    }

    public static void Postfix(IViewport viewport)
    {
        try
        {
            if (_cameraData!.GetValue(null) is not UboCameraData[] cameras) return;
            int slot = viewport.ShaderSlot;
            if ((uint)slot >= (uint)cameras.Length) return;
            if (slot >= Dim.Length) Grow(cameras.Length);

            long now = Stopwatch.GetTimestamp();
            double dt = _lastTick[slot] == 0 ? 0 : Math.Min((now - _lastTick[slot]) / (double)Stopwatch.Frequency, 0.25);
            _lastTick[slot] = now;

            float target = 0;
            if (Enabled && Universe.WorldSun is { } star && Universe.CurrentSystem is { } system)
            {
                Measure(viewport.GetCamera(), star, system, out double lit, out double sun);
                Lit[slot] = (float)lit;
                Sun[slot] = (float)sun;
                double from = Math.Log(Math.Max(Settings.GlareLitFrom, 1e-9)), full = Math.Log(Math.Max(Settings.GlareLitFull, Settings.GlareLitFrom * 1.01));
                target = (float)Math.Max(sun, SmoothStep(from, full, Math.Log(Math.Max(lit, 1e-9))));
            }
            Target[slot] = target;
            float dim = Dim[slot];
            double tau = target > dim ? FadeDownSeconds : FadeUpSeconds;
            dim = dt <= 0 || !Enabled ? target : dim + (target - dim) * (float)(1 - Math.Exp(-dt / tau));
            Dim[slot] = dim;

            ref UboCameraData camera = ref cameras[slot];
            Unsafe.WriteUnaligned(ref Unsafe.AddByteOffset(ref Unsafe.As<UboCameraData, byte>(ref camera), _padOffset), Math.Clamp(dim, 0f, 1f));
        }
        catch
        {
            // A frame without the fade rather than a broken frame.
        }
    }

    /// <summary>
    /// <paramref name="lit"/>: the share of the screen on sunlit ground, by the cosine of the Sun's angle there.
    /// <paramref name="sun"/>: the Sun's glare, 1 with its disc on screen, 0 from 10 degrees outside, times the share
    /// of its disc no body hides.
    /// </summary>
    private static void Measure(Camera camera, StellarBody star, CelestialSystem system, out double lit, out double sun)
    {
        double3 forward = camera.GetForwardEcl(), right = camera.GetRightEcl(), up = camera.GetUpEcl();
        double tanY = Math.Tan(camera.GetFieldOfView() * 0.5), tanX = tanY * camera.AspectRatio;
        double halfY = Math.Atan(tanY), halfX = Math.Atan(tanX);
        double cosCone = Math.Cos(Math.Atan(Math.Sqrt(tanX * tanX + tanY * tanY)));

        double3 sunAt = camera.GetPositionEgo(star);
        double sunDistance = sunAt.Length();
        double3 toSun = sunAt / sunDistance;
        double sunRadius = Math.Asin(Math.Min(star.MeanRadius / sunDistance, 1.0));

        // The Sun: how far its disc is outside the screen, along whichever axis it is further out.
        double z = double3.Dot(toSun, forward);
        double outside = Math.Max(Math.Atan2(Math.Abs(double3.Dot(toSun, right)), z) - halfX,
            Math.Atan2(Math.Abs(double3.Dot(toSun, up)), z) - halfY) - sunRadius;
        sun = 1.0 - SmoothStep(0.0, EdgeMargin, outside);

        Candidates.Clear();
        foreach (Celestial body in system.All.OfType<Celestial>())
        {
            double3 at = camera.GetPositionEgo(body);
            double distance = at.Length(), radius = body.MeanRadius;
            if (distance <= radius) continue;   // inside it: the terrain's own business
            double angular = Math.Asin(radius / distance);
            if (sun > 0 && distance < sunDistance)
            {
                double between = Math.Acos(Math.Clamp(double3.Dot(at / distance, toSun), -1.0, 1.0));
                sun *= 1.0 - Overlap(sunRadius, angular, between) / (Math.PI * sunRadius * sunRadius);
            }
            // Any part of its disc inside the cone round the screen's corners.
            if (Math.Acos(Math.Clamp(double3.Dot(at / distance, forward), -1.0, 1.0)) < Math.Acos(cosCone) + angular)
                Candidates.Add((at, radius));
        }

        lit = 0;
        if (Candidates.Count == 0) return;
        // A grid of rays, jittered within its cells frame by frame (R2 sequence), so that what the grid misses one
        // frame it catches the next and the smoothing averages it.
        _frame++;
        double jx = (0.5 + _frame * 0.7548776662466927) % 1.0, jy = (0.5 + _frame * 0.5698402909980532) % 1.0;
        double sum = 0;
        for (int row = 0; row < Rows; row++)
        for (int column = 0; column < Columns; column++)
        {
            double x = ((column + jx) / Columns * 2 - 1) * tanX, y = ((row + jy) / Rows * 2 - 1) * tanY;
            double3 ray = (forward + right * x + up * y).Normalized();
            double nearest = double.PositiveInfinity;
            double3 normal = default;
            foreach (var (centre, radius) in Candidates)
            {
                double along = double3.Dot(centre, ray);
                if (along <= 0) continue;
                double miss = (centre - ray * along).LengthSquared(), r2 = radius * radius;
                if (miss >= r2) continue;
                double t = along - Math.Sqrt(r2 - miss);
                if (t >= nearest) continue;
                nearest = t;
                normal = (ray * t - centre) / radius;
            }
            if (nearest < double.PositiveInfinity)
                sum += Math.Max(double3.Dot(normal, (sunAt - (ray * nearest)).Normalized()), 0.0);
        }
        lit = sum / (Rows * Columns);
    }

    /// <summary>The area two discs of angular radii <paramref name="a"/> and <paramref name="b"/>, centres
    /// <paramref name="d"/> apart, have in common (flat-sky; the Sun's disc is small).</summary>
    private static double Overlap(double a, double b, double d)
    {
        if (d >= a + b) return 0;
        double small = Math.Min(a, b);
        if (d <= Math.Abs(a - b)) return Math.PI * small * small;
        double alpha = Math.Acos(Math.Clamp((d * d + a * a - b * b) / (2 * d * a), -1.0, 1.0));
        double beta = Math.Acos(Math.Clamp((d * d + b * b - a * a) / (2 * d * b), -1.0, 1.0));
        return a * a * (alpha - Math.Sin(2 * alpha) / 2) + b * b * (beta - Math.Sin(2 * beta) / 2);
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3 - 2 * t);
    }

    private static void Grow(int length)
    {
        Array.Resize(ref Target, length);
        Array.Resize(ref Dim, length);
        Array.Resize(ref Lit, length);
        Array.Resize(ref Sun, length);
        Array.Resize(ref _lastTick, length);
    }
}
