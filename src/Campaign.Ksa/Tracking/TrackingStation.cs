using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Ksa.UI;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Tracking;

/// <summary>
/// The Tracking Station, as KSP's: the game's own map with, beside it, every vessel there is, sorted out by kind.
/// One picked is what the map turns about; it can be flown, recovered where it stands on the home body, or
/// terminated anywhere else. The space center opens it by setting <see cref="Visible"/>, which it finds by name.
/// The map is the game's (its own camera, so the space center's stays where it was); leaving the map leaves here.
/// </summary>
internal static partial class TrackingStation
{
    internal static bool Visible;

    private enum Kind { Ships, Probes, Eva, Debris }

    private const float Width = 500;
    private static readonly bool[] shown = [true, true, true, false];   // as KSP: everything but debris
    internal static bool open;
    /// <summary>The vessel picked, if any.</summary>
    internal static Vehicle? chosen;
    private static float scroll;
    private static double clickedAt = -1;
    internal static readonly List<Vehicle> listed = [];
    private static readonly int[] counts = new int[4];

    // The way from the space center's view out to the map and back: 0 at the main camera's place, 1 on the map.
    private const double TripSeconds = 3.0;
    internal static double trip = 1.0;
    private static bool logged = true, hidUi;

    /// <summary>Every frame, interface drawn or not: a way out cut short (the map left with the game's key) ends here.</summary>
    internal static void OnFrame()
    {
        if (hidUi && Program.IsLoaded && Program.GetCameraMode() != CameraMode.Map) Close();
    }
    internal static bool leaving;

    internal static void Install(Harmony harmony, string directory)
    {
        LoadStock(directory);
        // The KSP looks hide the game's own map panel and menu bar; the look can change while the game runs.
        harmony.Patch(AccessTools.Method(typeof(MapController), nameof(MapController.OnDrawUi)),
            prefix: new HarmonyMethod(typeof(TrackingStation), nameof(ShowNativeMapPanel)));
        harmony.Patch(AccessTools.Method(typeof(Program), nameof(Program.DrawMenuBar)),
            prefix: new HarmonyMethod(typeof(TrackingStation), nameof(ShowNativeMenu)));
        harmony.Patch(AccessTools.Method(typeof(MapController), nameof(MapController.OnFrame)),
            postfix: new HarmonyMethod(typeof(TrackingStation), nameof(AfterMapFrame)));
        // The station's map has no grid: the game's grid pass is passed over while it is open.
        harmony.Patch(AccessTools.Method(typeof(GridPass), nameof(GridPass.Run)),
            prefix: new HarmonyMethod(typeof(TrackingStation), nameof(BeforeGrid)));
        if (AccessTools.Method(AccessTools.TypeByName("KSA.Rendering.Rings.Rendering.PlanetaryRingsRenderData"), "UpdateData") is { } rings)
            harmony.Patch(rings, prefix: new HarmonyMethod(typeof(TrackingStation), nameof(BeforeRings)));
        else Log.Error("tracking station: this game version has no PlanetaryRingsRenderData.UpdateData; a bad camera place can stop the game.");
        harmony.Patch(AccessTools.Method(typeof(Camera), nameof(Camera.ClampCamera)),
            postfix: new HarmonyMethod(typeof(TrackingStation), nameof(AfterClamp)));
    }

    private static bool ShowNativeMenu(IGameViewport viewport) => !open || stock is null || !ReferenceEquals(viewport, Program.MainViewport);
    // Every look of the station has its own panel where the game's map window is.
    private static bool ShowNativeMapPanel(MapController __instance, IGameViewport inViewport) =>
        !open || !ReferenceEquals(inViewport, Program.MainViewport) || (__instance.VehicleControlToggle && __instance.PreviouslyControlledVehicle == null);

    private static bool BeforeGrid() => !open;

    private static int ringsLogged, clampsLogged;
    private static double3 lastPut;

    // Each frame the game keeps its camera out of the ground of the body near it (Camera.ClampCamera), after this
    // class has placed the map's camera. Where that body gives no ground height that is a number, the camera is put
    // nowhere: it is put back where this class had it, and the log says which body.
    private static void AfterClamp(Camera __instance)
    {
        if (!open || (hop < 0.0 && trip >= 1.0 && !leaving) || !ReferenceEquals(__instance, Program.MainViewport.MapCamera)) return;
        double3 at = __instance.PositionEcl;
        if (double.IsFinite(at.X + at.Y + at.Z)) return;
        if (clampsLogged++ < 5)
        {
            __instance.PositionEcl = lastPut;
            var near = Program.FindNearbyCelestial(__instance);
            Log.Error($"tracking station: the game's keeping the camera out of the ground put it nowhere, near {near?.Id ?? "no body"} (radius {near?.MeanRadius ?? 0:R}); put back. Hop {hop:R}, trip {trip:R}.");
        }
        __instance.PositionEcl = lastPut;
    }

    // The game's drawing of a body's rings stops the whole game when where the body or the sun is from the camera
    // is not a number. Such a frame's ring data is left as it was instead, and the log says what the camera and
    // the map were at (the first few times).
    private static bool BeforeRings(double3 ringEgoPosition, double3 sunPosition, Celestial celestial)
    {
        if (double.IsFinite(ringEgoPosition.X + ringEgoPosition.Y + ringEgoPosition.Z + sunPosition.X + sunPosition.Y + sunPosition.Z)) return true;
        if (ringsLogged++ < 5)
        {
            var game = Program.MainViewport;
            Camera camera = game.GetCamera();
            var map = Program.GetMapController();
            double3 at = camera.PositionEcl, own = camera.PositionCce, body = celestial.GetPositionEcl();
            double3 about = camera.Following?.GetPositionEcl() ?? double3.Zero;
            Log.Error($"tracking station: rings of {celestial.Id} not drawn, a place is not a number. Camera {(ReferenceEquals(camera, game.MapCamera) ? "map" : "main")} "
                + $"following {camera.Following?.Id ?? "nothing"} at ({about.X:R}, {about.Y:R}, {about.Z:R}), itself at ({at.X:R}, {at.Y:R}, {at.Z:R}), from it ({own.X:R}, {own.Y:R}, {own.Z:R}); "
                + $"body at ({body.X:R}, {body.Y:R}, {body.Z:R}); open {open}, trip {trip:R}, leaving {leaving}, hop {hop:R}, chained {chained} by {chain:R}; "
                + $"map scope {map.Scope:R}, glide {map.AnimationProgress:R}, slid ({map.PositionOffsetFollowing.X:R}, {map.PositionOffsetFollowing.Y:R}, {map.PositionOffsetFollowing.Z:R}), "
                + $"angles {map.OrbitView.Azimuth:R} {map.OrbitView.Elevation:R}, frame time {Program.GetPlayerDeltaTime():R}.");
        }
        return false;
    }

    /// <summary>0 to 1, starting and ending at rest (no jolt in speed or in its change).</summary>
    private static double Ease(double t) => t * t * t * (t * (t * 6.0 - 15.0) + 10.0);

    /// <summary>The side of what it follows the map's camera stands on at two angles.</summary>
    private static double3 MapSide(double azimuth, double elevation)
    {
        var (look, across) = MapController.AxesOf(azimuth, elevation);
        return double3.UnitZ.Transform(Camera.LookAtRotation(look, double3.Cross(across, look).Normalized()));
    }

    internal static bool AtSpaceCenter(IGameViewport game) => game.BaseCamera.Following?.GetType().Name == "KscSite";

    // The map has just put its camera where it shows from. On the way out or back, the camera is instead somewhere
    // between the main camera's place over the space center and there: its height above the home body goes by
    // ratio (each moment so many times higher), its heading and its look turn from the one to the other.
    private static void AfterMapFrame(MapController __instance)
    {
        if (!open) return;
        var game = Program.MainViewport;
        Camera map = __instance.Camera, main = game.BaseCamera;
        if (!ReferenceEquals(map, game.MapCamera)) return;
        // The space center's camera goes on being moved while the map is up (the game only moves the camera of the
        // view shown): a glide to a building still under way ends where it should, and the way back lands on it.
        if (AtSpaceCenter(game)) game.OrbitController.OnFrame(game, Math.Clamp(Program.GetPlayerDeltaTime(), 0.0, 0.1));
        if (hop >= 0.0)
        {
            Home(map);
            return;
        }
        if (trip >= 1.0 && !leaving) return;
        if ( Universe.CurrentSystem?.HomeBody is not IFollowable home) return;
        trip = Math.Clamp(trip + (leaving ? -1 : 1) * Math.Clamp(Program.GetPlayerDeltaTime(), 0.0, 0.1) / TripSeconds, 0.0, 1.0);
        if (leaving && trip <= 0.0)
        {
            Close();
            return;
        }
        // On the way there is only the view: the game's interface (its map window with it) is back on arrival.
        if (trip < 1.0 && Program.DrawUI) (Program.DrawUI, hidUi) = (false, true);
        else if (trip >= 1.0 && hidUi) (Program.DrawUI, hidUi) = (true, false);
        double3 centre = home.GetPositionEcl(), to = map.PositionEcl - centre;
        if (!logged)
        {
            logged = true;
            double3 from = main.PositionEcl - centre;
            Log.Info($"tracking station: way out from {from.Length() - home.MeanRadius:F0} m to {(to.Length() - home.MeanRadius) / 1000:F0} km, {Math.Acos(Math.Clamp(double3.Dot(from.Normalized(), to.Normalized()), -1, 1)) * 180 / Math.PI:F1} deg apart.");
        }
        if (!Way(main, home, to, map.GetUpEcl(), out double3 at, out doubleQuat turned)) return;
        Put(map, centre, at, turned, $"way {(leaving ? "back" : "out")} at {trip:F4}, chained {chained} by {chain:R}, view {to.Length():R} m off");
    }

    /// <summary>
    /// Puts the map's camera somewhere, if that is somewhere: a place or a turn that is not a number (the game
    /// stops on one, in its drawing of rings) is not handed on. The station is closed instead, and the log says
    /// what the way was at.
    /// </summary>
    private static bool Put(Camera map, double3 centre, double3 at, doubleQuat turned, string what)
    {
        double3 ahead = double3.UnitZ.Transform(turned);
        if (double.IsFinite(at.X + at.Y + at.Z + ahead.X + ahead.Y + ahead.Z) && !ahead.IsNearlyZero())
        {
            map.PositionEcl = lastPut = centre + at;
            map.LocalRotation = turned;
            return true;
        }
        Log.Error($"tracking station: no such camera place ({at.X:R}, {at.Y:R}, {at.Z:R}) or turn ({ahead.X:R}, {ahead.Y:R}, {ahead.Z:R}); {what}. Closed.");
        Close();
        return false;
    }

    /// <summary>
    /// Where the camera is and how it is turned, <see cref="trip"/> of the way from the main camera's place over the
    /// space center (0) to the map's view of the home body (1), that view at <paramref name="to"/> from the body's
    /// middle with <paramref name="up"/> the top of its picture. False when there is no saying.
    /// </summary>
    private static bool Way(Camera main, IFollowable home, double3 to, double3 up, out double3 at, out doubleQuat turned)
    {
        // Coming on from the way home from another view, the way down does not set off from rest but at the speed
        // that one came in with (chain, as a share of this way's mean speed), which it holds a moment before it
        // slows; it comes to rest at the space center as ever. With none carried over this is the very same way.
        double s = 1.0 - trip, radius = home.MeanRadius;
        double e = chained ? 1.0 - (chain * (s - s * s * s * s * (2.5 - 3.0 * s + s * s)) + (1.0 - chain / 2.0) * Ease(s)) : Ease(trip);
        double3 from = main.PositionEcl - home.GetPositionEcl();
        at = to;
        turned = doubleQuat.Identity;
        double low = Math.Max(from.Length() - radius, 10.0), high = Math.Max(to.Length() - radius, 10.0);
        // Height goes by ratio; the lean over to the map's side goes with the height itself, so near the ground the
        // camera climbs straight up from the site and only leans over once it is high.
        double height = Math.Exp(Math.Log(low) + (Math.Log(high) - Math.Log(low)) * e);
        double3 site = from.Normalized();
        double3 heading = double3.Lerp(site, to.Normalized(), Math.Clamp((height - low) / Math.Max(high - low, 1.0), 0.0, 1.0)).NormalizeOrZero();
        if (heading.IsNearlyZero()) return false;
        at = heading * (radius + height);
        // It looks back at the site, the point looked at sinking from the site's ground to the body's middle, the
        // top of the picture where the map has it: one tilt down from the space center's view, no roll on the way.
        double3 aim = (site * (radius * (1.0 - e)) - at).Normalized();
        doubleQuat back = Camera.LookAtRotation(aim, up);
        turned = doubleQuat.Slerp(Camera.LookAtRotation(main.GetForwardEcl(), main.GetUpEcl()), back, Ease(Math.Min(1.0, trip / 0.8)));
        return true;
    }

    // Leaving with the map anywhere but at a usual view of the home body (on another body or a vessel, slid aside,
    // round the far side): the camera first goes home, to the view of the home body from straight over the space
    // center, and the way down from there is the one it always is. -1 when not under way, else how far, 0 to 1.
    //
    // It is one move of the map itself, not a flight: the camera keeps looking at a point, which goes in a straight
    // line from what was shown to the home body's middle, while it draws back from that point and then closes on it
    // again (the pace is van Wijk and Nuij's "smooth and efficient zooming and panning": the point goes as fast as
    // their camera would be far from it). Theirs draws back until both ends are in the picture, which a map needs
    // and space does not: nothing streaks past out there, and seen from a far body it is a long way back out of
    // the system. This one draws back only a few times its distance (BackFrom), enough for what was shown to be
    // small before it slides away, then rides with the point, and is let out to the home body from far enough
    // (BackTo) for that to grow from a dot in the middle of the picture. The camera's turn goes straight from the
    // one it had to the one it ends with, and where it stands follows from that turn: it never has to turn round
    // to face anywhere, and there is no "top of the picture" to flip over. The turning is done while the home body
    // is still a dot; it arrives straight over the space center, so the way down has no going round the body to do.
    private const double Rho = 1.4142135623730951;   // the pace: how soon the point looked at sets off
    private const double BackFrom = 4.0, BackTo = 60.0;
    private const double Carry = 1.25;               // the speed kept through the join, as a share of the way down's mean
    internal static double hop = -1.0;
    private static double hopSeconds, hopReach, hopNear, hopBend, hopLength, hopIn, chain;
    private static bool chained, hopPlanned;
    private static double3 hopPivot;
    private static doubleQuat hopTurn;

    /// <summary>The map's angles for the home body seen from the space center's side of it, at the game's usual tilt.</summary>
    private static void Over(MapController map, IGameViewport game, IFollowable home)
    {
        From(map, (game.BaseCamera.PositionEcl - home.GetPositionEcl()).Normalized());
        map.OrbitView.Elevation = -Math.PI / 4.0;
    }

    /// <summary>The map's angles for what it follows seen from a given side (a direction from its middle).</summary>
    private static void From(MapController map, double3 side)
    {
        map.PositionOffsetFollowing = double3.Zero;
        // Which way its two angles turn is asked of the map's own arithmetic (MapSide), not supposed.
        double3 ahead = MapSide(0, 0), aside = MapSide(Math.PI / 2, 0), above = MapSide(0, Math.PI / 2);
        map.OrbitView.Azimuth = Math.Atan2(double3.Dot(side, aside), double3.Dot(side, ahead));
        map.OrbitView.Elevation = Math.Asin(Math.Clamp(double3.Dot(side, above), -1.0, 1.0));
    }

    /// <summary>
    /// The station is left: back to the space center the way the camera came (by way of the view from over the
    /// space center first, when the map is not at a usual view of the home body), or as the player has chosen
    /// otherwise (Transit); from anywhere else than the space center, at once.
    /// </summary>
    internal static void Leave(IGameViewport game)
    {
        Transit how = CampaignRuntime.TrackingTransition;
        if (!AtSpaceCenter(game) || how == Transit.None) Shut(game);
        else if (how == Transit.Fade)
        {
            Dark();
            veilShuts = true;
        }
        else if (Universe.CurrentSystem?.HomeBody is IFollowable home && !Usual(game, home))
        {
            if (how == Transit.Teleport) Jump(game, home);
            else Hop(game, home);
        }
        else leaving = true;
    }

    /// <summary>
    /// The map at a view of the home body the way down can set off from as it is: on it, looking at its middle, from
    /// within 60 degrees of the space center's side (the way down goes round the body as it loses height, which
    /// from further round is a spin, and from straight opposite has no saying which way).
    /// </summary>
    private static bool Usual(IGameViewport game, IFollowable home)
    {
        Camera map = game.MapCamera;
        if (!ReferenceEquals(map.Following, home)) return false;
        double3 centre = home.GetPositionEcl(), to = (map.PositionEcl - centre).Normalized();
        return double3.Dot(to, (game.BaseCamera.PositionEcl - centre).Normalized()) > 0.5 && double3.Dot(map.GetForwardEcl(), -to) > 0.999;
    }

    /// <summary>Sets the map's camera off for home: the map is turned to the home body, its camera kept where it was.</summary>
    private static void Hop(IGameViewport game, IFollowable home)
    {
        var map = Program.GetMapController();
        Camera camera = game.MapCamera;
        double3 centre = home.GetPositionEcl(), from = camera.PositionEcl - centre;
        hopTurn = Camera.LookAtRotation(camera.GetForwardEcl(), camera.GetUpEcl());
        // What it looks at: the point ahead of it as far off as what the map shows is (that thing itself, unless
        // the map was slid aside).
        hopNear = Math.Max(((camera.Following?.GetPositionEcl() ?? centre) - camera.PositionEcl).Length(), 1.0);
        hopPivot = from - double3.UnitZ.Transform(hopTurn) * hopNear;
        camera.SetFollow(home, tidalLocking: false, changeControl: false, alert: false);
        map.LastFollowing = home;   // or the map takes it for a new thing to look at and puts its usual angles back
        // The map's own view of the home body is set to where this way ends: straight over the space center.
        From(map, (game.BaseCamera.PositionEcl - centre).Normalized());
        map.Scope = home.MeanRadius * 8.0;
        // The picture under way is made from this camera, which following the body has just dropped next to it.
        camera.PositionEcl = centre + from;
        camera.LocalRotation = hopTurn;
        camera.OnFrame(0.0);
        (Program.DrawUI, hidUi) = (false, true);
        chosen = null;
        (hop, hopPlanned) = (0.0, false);
        Log.Info($"tracking station: way home from {from.Length() / 1e6:F0} Mm off, looking {hopNear / 1e6:F1} Mm ahead.");
    }

    /// <summary>
    /// A place on the way home (from the home body's middle), kept out of every body: one the way would go through
    /// (what was shown, when the home body is straight behind it) is gone round at 1.3 of its radius instead.
    /// </summary>
    private static double3 Clear(double3 centre, double3 at)
    {
        if (Universe.CurrentSystem is not { } system) return at;
        foreach (Celestial body in system.All.OfType<Celestial>())
        {
            double3 off = centre + at - body.GetPositionEcl();
            double far = off.Length(), least = body.MeanRadius * 1.3;
            if (far < least && far > 1.0) at += off * (least / far - 1.0);
        }
        return at;
    }

    /// <summary>The angle between two turns.</summary>
    private static double Apart(doubleQuat a, doubleQuat b)
    {
        double sum = double3.Dot(double3.UnitX.Transform(a), double3.UnitX.Transform(b)) + double3.Dot(double3.UnitY.Transform(a), double3.UnitY.Transform(b))
            + double3.Dot(double3.UnitZ.Transform(a), double3.UnitZ.Transform(b));
        return Math.Acos(Math.Clamp((sum - 1.0) / 2.0, -1.0, 1.0));
    }

    /// <summary>
    /// One frame of the way home, the map having just put its camera at its view of the home body from over the
    /// space center: where the camera is to end, <paramref name="map"/> saying where that is.
    /// </summary>
    private static void Home(Camera map)
    {
        if (Universe.CurrentSystem?.HomeBody is not IFollowable home)
        {
            hop = -1.0;
            return;
        }
        double3 centre = home.GetPositionEcl(), view = map.PositionEcl - centre;
        double near = Math.Max(view.Length(), 1.0);
        doubleQuat homeward = Camera.LookAtRotation(-view, map.GetUpEcl());
        if (!hopPlanned)
        {
            hopPlanned = true;
            // The way, measured as the picture changes (a doubling of the distance and a slide of the picture's
            // width count alike): from looking at a point hopNear off to looking at one "near" off, hopReach apart.
            hopReach = hopPivot.Length();
            double closing;
            if (hopReach < 1e-6 * Math.Max(hopNear, near))
            {
                // The same point looked at: only nearer or further.
                hopBend = double.NaN;
                hopLength = Math.Abs(Math.Log(near / hopNear)) / Rho;
                closing = near < hopNear ? 1.0 : 0.0;
            }
            else
            {
                double across = Rho * Rho * hopReach, squares = near * near - hopNear * hopNear;
                hopBend = -Math.Asinh((squares + across * across) / (2.0 * hopNear * across));
                double last = -Math.Asinh((squares - across * across) / (2.0 * near * across));
                hopLength = (last - hopBend) / Rho;
                closing = Math.Tanh(last);   // how much of its going is closing in, at the end
            }
            // Longer for a longer way and for more turning (never faster than a sixth of a turn a second at most).
            double turning = Apart(hopTurn, homeward);
            hopSeconds = Math.Clamp(Math.Max(1.0 + 0.2 * hopLength, turning / (27.0 * Math.PI / 180.0)), 2.5, 6.5);
            // No stop at the home view: this way comes in at the speed the way down sets off with, a share (Carry)
            // of that one's mean speed, where it is closing in at all (and as near that as keeps it going one way).
            double radius = home.MeanRadius, high = Math.Max(near - radius, 10.0);
            double low = Math.Max((Program.MainViewport.BaseCamera.PositionEcl - centre).Length() - radius, 10.0);
            double need = closing > 1e-3 && hopLength > 1e-6
                ? Carry * high * Math.Log(high / low) / TripSeconds / (near * Rho * closing) * hopSeconds / hopLength : 0.0;
            hopIn = Math.Min(need, 1.8);
            chain = need > 0.0 ? Carry * hopIn / need : 0.0;
            Log.Info($"tracking station: way home {hopLength:F1} long in {hopSeconds:F1} s, turning {turning * 180.0 / Math.PI:F0} deg, coming in at {hopIn:F2}, carried {chain:F2}.");
        }
        hop = Math.Min(1.0, hop + Math.Clamp(Program.GetPlayerDeltaTime(), 0.0, 0.1) / hopSeconds);
        // Along the way: from rest, gathering and losing speed with no jolt, to the speed carried over at the end.
        double x = hop, gone = (hopIn * x * x * x * x * (2.5 - 3.0 * x + x * x) + (1.0 - hopIn / 2.0) * Ease(x)) * hopLength;
        double share, off;
        if (hop >= 1.0) (share, off) = (1.0, near);
        else if (double.IsNaN(hopBend)) (share, off) = (x, hopNear * Math.Exp((near < hopNear ? -Rho : Rho) * gone));
        else
        {
            double c = Math.Cosh(Rho * gone + hopBend);
            off = hopNear * Math.Cosh(hopBend) / c;
            share = Math.Clamp(hopNear * Math.Sinh(Rho * gone) / (Rho * Rho * c) / hopReach, 0.0, 1.0);
        }
        // The point looked at comes to rest on the home body's middle (from near by it would else still be sliding
        // there on arrival, and the way down, which goes straight down, would start with a jolt sideways).
        share = 1.0 - (1.0 - share) * (1.0 - Ease(Math.Clamp((hop - 0.7) / 0.3, 0.0, 1.0)));
        // How far from that point the camera stands: as far as the pace has it while that is near what it set off
        // at or what it ends at, and beyond a few times those ever less of it (never held still: the home body
        // would stop growing for a moment on the way in).
        double held = hopNear + (near - hopNear) * share;
        double room = (BackFrom - 1.0) * hopNear + ((BackTo - 1.0) * near - (BackFrom - 1.0) * hopNear) * share;
        double stood = held + room * Math.Asinh((off - held) / room);
        // The turning is over while the home body is still small in the picture.
        doubleQuat turned = doubleQuat.Slerp(hopTurn, homeward, Ease(Math.Min(1.0, hop / 0.85)));
        double3 at = Clear(centre, hopPivot * (1.0 - share) + double3.UnitZ.Transform(turned) * stood);
        if (!Put(map, centre, at, turned, $"way home at {hop:F4}: {gone:R} of {hopLength:R}, bend {hopBend:R}, reach {hopReach:R} m, from {hopNear:R} to {near:R} m off, coming in at {hopIn:R}")) return;
        if (hop >= 1.0) (hop, leaving, chained) = (-1.0, true, true);
    }

    internal static void Draw()
    {
        Show();
        Veil();
    }

    private static void Show()
    {
        if (!Visible || !Program.IsLoaded || Program.Editor != null || Universe.CurrentSystem is not { } system)
        {
            if (open) Close();
            return;
        }
        var game = Program.MainViewport;
        if (!open)
        {
            // The map opens about the home body; from the space center, the camera travels out to it (or the
            // picture goes black first, or it is there at once: Transit).
            bool here = AtSpaceCenter(game);
            Transit how = CampaignRuntime.TrackingTransition;
            if (here && how == Transit.Fade && !Dark()) return;
            open = true;
            chosen = null;
            leaving = false;
            trip = here && how is Transit.Fly or Transit.Teleport ? 0.0 : 1.0;
            var map = Program.GetMapController();
            bool fresh = system.HomeBody is IFollowable home && !ReferenceEquals(map.LastFollowing, home);
            if (system.HomeBody is IFollowable body) game.MapCamera.SetFollow(body, tidalLocking: false, changeControl: false, alert: false);
            game.SetCameraMode(CameraMode.Map);
            // The game opens a body's map at half its sphere of influence; here, near enough to see what orbits low.
            if (fresh) map.Scope = system.HomeBody!.MeanRadius * 8.0;
            if (here && system.HomeBody is IFollowable under)
            {
                // The map looks at the home body from the space center's side of it, wherever the day has turned that
                // to, at the game's usual tilt: the way out climbs from the site and leans over to there
                // (set once the map is on: switching it on puts its angles back to the game's usual ones).
                Over(map, game, under);
                if (trip == 0.0)
                {
                    logged = false;
                    // The picture under way is drawn before the map next moves its camera, and following the body has
                    // just put that camera far out: it starts where the main camera is, with nothing of the interface.
                    game.MapCamera.PositionEcl = game.BaseCamera.PositionEcl;
                    game.MapCamera.LocalRotation = Camera.LookAtRotation(game.BaseCamera.GetForwardEcl(), game.BaseCamera.GetUpEcl());
                    (Program.DrawUI, hidUi) = (false, true);
                    // The game worked out each camera's view before the interface (here): this camera's is from when
                    // it last showed, so it is worked out again from where it has just been put.
                    game.MapCamera.OnFrame(0.0);
                }
                else Stand(map, game.MapCamera, under);
            }
        }
        else if (Program.GetCameraMode() != CameraMode.Map)
        {
            // The player left the map with the game's own key.
            Close();
            return;
        }
        // A vessel picked on the map itself is the one picked here; one that is gone is no longer.
        if (game.MapCamera.Following is Vehicle followed && !followed.IsDisposed) chosen = followed;
        else if (chosen is { IsDisposed: true }) chosen = null;

        // On the way out or back there is only the view.
        if (trip < 1.0 || leaving || hop >= 0.0) return;
        List(system);
        VesselPanel.Tick();
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        if (stock is not null)
        {
            DrawStock(system, game, unit);
            return;
        }
        // Down the left, where the game's own map window was.
        float height = view.WorkSize.Y / unit - 32;
        using var sheet = new Sheet("##TrackingStation", view.WorkPos + new float2(16 * unit, 16 * unit), new float2(Width * unit, height * unit), unit, Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        // The panel is the station's: one button under everything, so the map behind is not dragged through it.
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("panel", 0, 0, Width, height);
        Console(sheet.Paint, system, game, height);
    }

    private static void Close()
    {
        if (hidUi) (Program.DrawUI, hidUi) = (true, false);
        hop = -1.0;
        Visible = open = leaving = chained = false;
        trip = 1.0;
        chosen = null;
        if (Program.IsLoaded && Program.GetCameraMode() == CameraMode.Map) Program.MainViewport.SetCameraMode(CameraMode.Orbit);
    }

    private static Kind Of(Vehicle v) => v is KittenEva ? Kind.Eva : v.IsDebris ? Kind.Debris : v.Crew.Length > 0 ? Kind.Ships : Kind.Probes;

    /// <summary>The vessels there are, counted by kind, and those of the kinds shown listed in the game's own order.</summary>
    private static void List(CelestialSystem system)
    {
        listed.Clear();
        Array.Clear(counts);
        foreach (Vehicle v in system.All.OfType<Vehicle>())
        {
            if (v.IsDisposed) continue;
            Kind kind = Of(v);
            counts[(int)kind]++;
            if (shown[(int)kind]) listed.Add(v);
        }
    }

    /// <summary>As in KSP: standing or afloat on the home body.</summary>
    internal static bool Recoverable(CelestialSystem system, Vehicle v) => v.Situation.HasAnyContact() && ReferenceEquals(v.Parent, system.HomeBody);

    /// <summary>
    /// A vessel's end from here: recovered where that can be, else terminated, the game's own way of giving a vessel
    /// up (it is destroyed, and whoever is aboard with it). Either happens at the game's next safe point.
    /// </summary>
    internal static void End(CelestialSystem system, Vehicle v)
    {
        if (Recoverable(system, v)) v.Recover();
        else InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v });
        if (ReferenceEquals(chosen, v)) chosen = null;
    }

    /// <summary>The map turns about a vessel, at the game's own pace; nothing is put under the player's hand.</summary>
    internal static void Pick(IGameViewport game, Vehicle v)
    {
        chosen = v;
        if (ReferenceEquals(game.MapCamera.Following, v)) return;
        game.MapCamera.SetFollow(v, tidalLocking: false, changeControl: false, alert: false);
        Program.GetMapController().AnimateFocusChange = true;
    }

    /// <summary>Flies a vessel: out of the map, the camera and the controls to it, the space center left behind.</summary>
    internal static void Fly(IGameViewport game, Vehicle v)
    {
        Close();
        game.BaseCamera.SetFollow(v, tidalLocking: false);
        // The picture under way is made from this camera: placed about the vessel and its view worked out now, not
        // next frame (following a thing only drops the camera near it, with the view it had before).
        game.OrbitController.OnFrame(game, 0.0);
        game.BaseCamera.OnFrame(0.0);
    }

    private static string Far(double metres) => Math.Abs(metres) switch
    {
        < 1e4 => $"{metres:F0} m",
        < 1e7 => $"{metres / 1e3:F0} km",
        _ => $"{metres / 1e6:F1} Mm",
    };
}
