using System.Diagnostics;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Tracking;

/// <summary>
/// Which bodies' orbit lines the map draws, by what it is turned about and how far out it is, each line fading in
/// and out instead of popping. A line shows while its orbit is a readable size on screen: an orbit far wider than
/// the view fades out (the planets' from close to Kerbin), one shrunk to a dot fades out (the moons' from far out).
/// The orbits of what circles the body in focus stay however close the view. Orbits elsewhere (another planet's
/// moons) are not drawn. A body a vessel has for target always has its line. Asteroids and comets, vessels'
/// trajectories and every view but the map are left to the game; so is everything with the game's "orbit lines
/// always" setting on. Takes nothing else with it if removed.
/// </summary>
internal static class OrbitLines
{
    // An orbit's radius over the half height of the view at the focus: under Dot..Small it fades to nothing,
    // over Wide..Vast likewise.
    private const double Dot = 0.015, Small = 0.03, Wide = 15, Vast = 30;
    private const double FadeSeconds = 0.3;   // a line's whole way in or out when the focus changes

    private sealed class Shown { internal float Value = -1; internal long At; }
    private static readonly ConditionalWeakTable<Celestial, Shown> shown = new();
    [ThreadStatic] private static float fade;   // of the body whose line is being drawn; 0 outside of that

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Astronomical), nameof(Astronomical.ShouldDrawLines), [typeof(Astronomical), typeof(IViewport), typeof(Orbit)]),
            prefix: new HarmonyMethod(typeof(OrbitLines), nameof(BeforeShouldDraw)));
        harmony.Patch(AccessTools.Method(typeof(Celestial), nameof(Celestial.AddLineInstances)),
            prefix: new HarmonyMethod(typeof(OrbitLines), nameof(BeforeLine)), finalizer: new HarmonyMethod(typeof(OrbitLines), nameof(AfterLine)));
        harmony.Patch(AccessTools.Method(typeof(Orbit), "SubmitLine"), prefix: new HarmonyMethod(typeof(OrbitLines), nameof(BeforeSubmit)));
    }

    private static bool Ours(Astronomical body, IViewport viewport) =>
        viewport.Mode == CameraMode.Map && body is Celestial and not MinorBody && !GameSettings.ShowOrbitLinesAlways();

    private static bool BeforeShouldDraw(Astronomical astronomical, IViewport inViewport, ref bool __result)
    {
        if (!Ours(astronomical, inViewport)) return true;
        __result = Opacity((Celestial)astronomical, inViewport.GetCamera()) > 0;
        return false;
    }

    private static void BeforeLine(Celestial __instance, IViewport inViewport)
    {
        if (Ours(__instance, inViewport)) fade = Opacity(__instance, inViewport.GetCamera());
    }

    private static void AfterLine() => fade = 0;

    private static void BeforeSubmit(Span<byte4> colors)
    {
        if (fade is <= 0 or >= 1) return;
        for (int i = 0; i < colors.Length; i++) colors[i].A = (byte)(colors[i].A * fade);
    }

    /// <summary>How much of a body's orbit line shows now, 0 to 1: <see cref="Wanted"/>, eased over time.</summary>
    internal static float Opacity(Celestial body, Camera camera)
    {
        float wanted = (float)Wanted(body, camera);
        var state = shown.GetOrCreateValue(body);
        long now = Stopwatch.GetTimestamp();
        // The game asks from several threads: another one can have been here since "now".
        float step = MathF.Max(0, (float)(Stopwatch.GetElapsedTime(state.At, now).TotalSeconds / FadeSeconds));
        // Not drawn for a while (the map was shut): no fade from what it was then.
        state.Value = state.Value < 0 || step > 3 ? wanted : state.Value + Math.Clamp(wanted - state.Value, -step, step);
        state.At = now;
        return state.Value;
    }

    /// <summary>How much of a body's orbit line the view calls for, 0 to 1.</summary>
    internal static double Wanted(Celestial body, Camera camera)
    {
        var focus = camera.Following;
        if (focus is null) return 1;
        if (body.TargetOfControlledVehicle || (focus is Vehicle { Target: { } target } && ReferenceEquals(target, body))) return 1;
        // Its orbit is about the focus (a moon of it) or about something the focus is under (the focus itself,
        // its sisters, its parents and theirs).
        IParentBody parent = body.Parent;
        bool about = ReferenceEquals(parent, focus), near = about;
        for (var up = focus as IOrbiter; !near && up is not null; up = up.Parent as IOrbiter) near = ReferenceEquals(up.Parent, parent);
        if (!near) return 0;
        double view = Math.Tan(camera.GetFieldOfView() * 0.5) * (camera.PositionEcl - focus.GetPositionEcl()).Length();
        double radius = body.Orbit.IsBound() ? body.Orbit.Apoapsis : Math.Max(body.Orbit.Periapsis, parent.SphereOfInfluence);
        double size = radius / Math.Max(view, 1);
        return Smooth((size - Dot) / (Small - Dot)) * (about ? 1 : 1 - Smooth((size - Wide) / (Vast - Wide)));
    }

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
