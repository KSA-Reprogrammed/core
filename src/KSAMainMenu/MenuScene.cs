// The 3D scene behind the menu: the home world seen from orbit and three kittens floating in front of the camera.
//
// - Camera: a prefix on Camera.OnFrame (after the camera controller ran, before the view matrices are built) parks the
//   main camera over the home body's day side and pitches it up so the planet fills the lower part of the screen, like
//   KSP's title screen. Sim time is frozen while the menu is open (so a new game starts at t=0); a slow drift around the
//   planet stands in for its rotation.
// - Kittens: KittenRenderable is self-contained (no Vehicle, nothing in the universe, nothing saved). KSA draws EVA
//   kittens right after SuperMeshRenderSystem.ClearBuckets for the viewport, so ours go in a postfix there. Their
//   animation time is scaled by the sim speed, which is 0 while paused, so the speed fields read 1 just for our call.
// - HUD: while the menu is open KSA runs in its own hidden-UI state for whole frames (see the HUD section); the menu,
//   KSA's settings window and its popups are drawn from a DrawFps postfix, which runs either way.

using Brutal.Logging;
using Brutal.Numerics;
using HarmonyLib;
using Core;
using KSA;
using KSA.Rendering.Lighting;
using RenderCore;
using RenderCore.Animation;

namespace KSAMainMenu;

internal static class MenuScene
{
    public static bool Active;

    private static readonly AccessTools.FieldRef<double> SimSpeedField = AccessTools.StaticFieldRefAccess<double>(AccessTools.Field(typeof(Universe), "_simulationSpeed"));
    private static readonly AccessTools.FieldRef<double> AchievedField = AccessTools.StaticFieldRefAccess<double>(AccessTools.Field(typeof(Universe), "_achievedSpeedFraction"));

    private sealed class Kitten
    {
        public required KittenRenderable Renderable;
        public required KittenPlacement Place;
        public double Phase;
        public double3 TumbleAxisCam;   // in camera axes (right, up, back)
    }

    private static readonly List<Kitten> _kittens = new();
    private static double _clock;
    private static double3 _camFwd, _camUp, _camRight;
    private static bool _cameraValid;
    private static bool _kittenFailed;

    public static void Patch(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(Camera), nameof(Camera.OnFrame)),
            prefix: new HarmonyMethod(typeof(MenuScene), nameof(BeforeCameraFrame)));
        h.Patch(AccessTools.Method(typeof(SuperMeshRenderSystem), nameof(SuperMeshRenderSystem.ClearBuckets)),
            postfix: new HarmonyMethod(typeof(MenuScene), nameof(AfterClearBuckets)));
        // Fork (KSA Reprogrammed): the game's own sound mixing asks for the air pressure at the camera every frame, and
        // threw there (PhysicalAtmosphere.ComputeConditionsAtAltitude, index out of range) with the menu's camera at
        // Venus during the film of the system, which closed the game. With the menu up, that one call
        // failing is told once in the log and let go.
        h.Patch(AccessTools.Method(typeof(GameViewport), "HandleIvaAudioBlend"),
            finalizer: new HarmonyMethod(typeof(MenuScene), nameof(AfterIvaAudio)));
        // Fork: the lander of the ground shots, with the game's own vehicles' parts (before their lists are sent on).
        h.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.UpdateRenderData)),
            prefix: new HarmonyMethod(typeof(MenuScene), nameof(BeforeUniverseRenderData)));
        // Fork: the puffs of the crew's jetpacks, with the game's own test plumes (drawn just after, every frame).
        KsaShared.TessellationBudget.Install(h);
        h.Patch(AccessTools.Method(typeof(MilkyWayRenderer), nameof(MilkyWayRenderer.RenderMilkyWay)),
            prefix: new HarmonyMethod(typeof(MenuScene), nameof(BeforeMilkyWay)));
        h.Patch(AccessTools.Method(typeof(VolumetricExhaustRenderer), nameof(VolumetricExhaustRenderer.UpdateTestInstances)),
            postfix: new HarmonyMethod(typeof(MenuScene), nameof(AfterTestPlumes)));
        // Fork: the lights in the crew's helmets, with the game's own last lights of the frame (after this the list is sent).
        h.Patch(AccessTools.Method(typeof(CrewPortraitPanel), "SubmitFaceCamFillLights"),
            postfix: new HarmonyMethod(typeof(MenuScene), nameof(AfterFillLights)));
        // Fork: the universe is paused under the menu, and the sea with it: the waves take the menu's own clock. Otherwise the
        // oceans would stand still while the simulation is frozen.
        if (AccessTools.Method(typeof(KSA.Rendering.Water.Rendering.OceanFFT), "EvolveSpectrums") is { } evolve)
            h.Patch(evolve, transpiler: new HarmonyMethod(typeof(MenuScene), nameof(SeaClock)));
        // The menu draws from DrawFps, which KSA calls every frame even with its UI hidden (see the HUD notes below).
        h.Patch(AccessTools.Method(typeof(Program), "DrawFps"),
            postfix: new HarmonyMethod(typeof(MenuScene), nameof(AfterDrawFps)));
    }

    private static IEnumerable<CodeInstruction> SeaClock(IEnumerable<CodeInstruction> code)
    {
        var from = AccessTools.Method(typeof(Universe), nameof(Universe.GetElapsedSeconds));
        foreach (CodeInstruction instruction in code)
        {
            if (instruction.Calls(from))
                instruction.operand = AccessTools.Method(typeof(MenuScene), nameof(SeaSeconds));
            yield return instruction;
        }
    }

    public static double SeaSeconds() => Universe.GetElapsedSeconds() + (Active ? _clock : 0);

    private static bool _audioTold;

    private static Exception? AfterIvaAudio(Exception? __exception)
    {
        if (__exception == null || !Active)
            return __exception;
        if (!_audioTold)
        {
            _audioTold = true;
            try
            {
                Camera cam = Program.GetCamera();
                Celestial? near = cam.NearbyCelestial;
                double3 at = cam.PositionEcl;
                DefaultCategory.Log.Warning($"[KSAMainMenu] the game's sound mixing failed under the menu ({__exception.GetType().Name}); camera at " +
                                            $"({at.X:g6}, {at.Y:g6}, {at.Z:g6}), following {cam.Following?.Id ?? "nothing"}, near {near?.Id ?? "nothing"}" +
                                            (near != null ? $", {(near.GetPositionCce(at).Length() - near.MeanRadius) / 1000:g6} km up" : ""));
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] the game's sound mixing failed under the menu: {__exception.Message} ({ex.Message})");
            }
        }
        return null;
    }

    public static void Enter(bool fromGame = false)
    {
        Active = true;
        HideUi();
        _clock = 0;
        _cameraValid = false;
        Tour.Reset();   // fork
        try
        {
            if (HomeBody() is Celestial home)
            {
                Camera camera = Program.GetCamera();
                (_rising, _arrive) = (false, 1.0);
                if (fromGame)
                    RiseFrom(camera, home);
                Follow(camera, home);
            }
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] couldn't follow the home body: {ex.Message}");
        }
        if (MenuConfig.Settings.Kittens && _kittens.Count == 0 && !_kittenFailed)
            BuildKittens();
    }

    public static void Leave()
    {
        Active = false;
        RestoreUi();
        _cameraValid = false;
    }

    /// Per-frame bookkeeping from the UI pass.
    public static void Tick(double dt)
    {
        if (!Active)
            return;
        double before = _clock;
        _clock += dt;
        if (_rising && _riseSeconds > 0)
            _rise = Math.Min(1.0, _rise + Math.Clamp(dt, 0.0, 0.1) / _riseSeconds);
        else if (!_rising)
            _arrive = Math.Min(1.0, _arrive + Math.Clamp(dt, 0.0, 0.1) / KittensSeconds);
        Universe.SetSimulationSpeed(0.0, alert: false);
        EscMenu.Open = false;
        if (Program.DrawUI)       // the toggle-UI key while on the menu
            HideUi();
        if (before < 3.0 && _clock >= 3.0)
            LogView();
    }

    // Once per menu visit: where the planet and the kittens land on screen (NDC, x right / y up, -1..1 is on screen).
    private static void LogView()
    {
        try
        {
            Camera cam = Program.GetCamera();
            var parts = new List<string>
            {
                $"fov {cam.GetFieldOfView() * 180f / MathF.PI:F1} deg, {cam.FramebufferSize.X}x{cam.FramebufferSize.Y}, " +
                $"following {cam.Following?.Id ?? "nothing"}, kittens {_kittens.Count}{(_kittenFailed ? " (failed)" : "")}",
            };
            if (HomeBody() is Celestial home)
            {
                double3 ego = home.GetPositionEcl() - cam.PositionEcl;
                parts.Add($"{home.Id} centre at ndc {Fmt(cam.EgoToNdc(ego))}, {ego.Length() / 1000:F0} km away");
            }
            foreach (Kitten k in _kittens)
            {
                double3 pos = _camRight * k.Place.Right + _camUp * k.Place.Up + _camFwd * k.Place.Forward;
                parts.Add($"{k.Place.Character} at ndc {Fmt(cam.EgoToNdc(pos))}");
            }
            DefaultCategory.Log.Info("[KSAMainMenu] view: " + string.Join("; ", parts));
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] view log: {ex.Message}");
        }
    }

    private static string Fmt(float3 v) => $"({v.X:F2}, {v.Y:F2}, z {v.Z:F3})";

    private static Celestial? HomeBody() => Universe.CurrentSystem?.HomeBody as Celestial;

    private static void BuildKittens()
    {
        try
        {
            var rng = new Random(7);
            // Fork (KSA Reprogrammed): over Kerbin, with the Kerbals installed, they float there in the kittens' places
            string[]? kerbals = Kerbals ? new[] { "KerbalOrange", "KerbalFemale", "Kerbal", "KerbalFemaleOrange" } : null;
            int n = 0;
            foreach (KittenPlacement p in MenuConfig.Settings.KittenPlacements)
            {
                string id = kerbals?[n++ % kerbals.Length] ?? p.Character;
                double3 axis = double3.Normalize(new double3(rng.NextDouble() - 0.5, 1.0, rng.NextDouble() - 0.5));
                _kittens.Add(new Kitten
                {
                    Renderable = new KittenRenderable(id),
                    Place = p,
                    Phase = rng.NextDouble() * Math.Tau,
                    TumbleAxisCam = axis,
                });
            }
        }
        catch (Exception ex)
        {
            _kittenFailed = true;
            _kittens.Clear();
            DefaultCategory.Log.Warning($"[KSAMainMenu] no kittens: {ex}");
        }
    }

    // --- camera ----------------------------------------------------------------------------------------------------

    private static void BeforeCameraFrame(Camera __instance)
    {
        if (Menu.Holding)   // before this frame's HUD is drawn: nothing of the game's over the loading screen
            HideUi();
        if (!Active || !ViewportRegistry.IsMainCamera(__instance))
            return;
        try
        {
            CelestialSystem? sys = Universe.CurrentSystem;
            Celestial? home = HomeBody();
            StellarBody? sun = sys?.GetWorldSun();
            if (home == null || sun == null)
                return;
            MenuSettings s = MenuConfig.Settings;
            // Fork (KSA Reprogrammed): where the film of the system has the camera (Tour); with no film, upstream's view.
            Tour.Shot shot = Tour.Now(home, s, _clock);
            double3 c = shot.Body.GetPositionEcl();
            double3 toSun = double3.Normalize(sun.GetPositionEcl() - c);
            _onGround = shot.Ground;
            if (shot.Ground)
            {
                GroundCamera(__instance, shot, c, toSun);
                Rise(__instance, shot.Body);
                return;
            }
            double3 north = double3.UnitZ;
            if (double3.Cross(north, toSun).Length() < 0.1)
                north = double3.UnitY;
            double3 east = double3.Normalize(double3.Cross(north, toSun));
            double a = shot.SunAngleDeg * Math.PI / 180.0;
            double3 dir = double3.Normalize(toSun * Math.Cos(a) + east * Math.Sin(a) + north * shot.Tilt);
            double3 p = c + dir * shot.Body.MeanRadius * (1.0 + shot.AltitudeRadii);

            double3 toC = double3.Normalize(c - p);
            double3 right = double3.Normalize(double3.Cross(toC, north));
            double3 up0 = double3.Cross(right, toC);
            double b = shot.BelowDeg * Math.PI / 180.0, aside = shot.AsideDeg * Math.PI / 180.0;
            double3 fwd = double3.Normalize(toC * Math.Cos(b) + up0 * Math.Sin(b));
            fwd = double3.Normalize(fwd * Math.Cos(aside) + right * Math.Sin(aside));
            right = double3.Normalize(double3.Cross(fwd, up0));
            double3 up = double3.Normalize(double3.Cross(right, fwd));

            __instance.PositionEcl = p;
            __instance.LocalRotation = Camera.LookAtRotation(fwd, up);
            _camFwd = fwd;
            _camUp = up;
            _camRight = right;
            _cameraValid = true;
            Rise(__instance, shot.Body);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] menu camera: {ex.Message}");
            _cameraValid = false;
        }
    }

    // --- the way up from a game --------------------------------------------------------------------------------------
    //
    // Fork (KSA Reprogrammed): opened over a game (the pause menu's MAIN MENU), the menu's camera does not cut to its own
    // view: it sets off from where the game's camera was and travels there. The same
    // holds from the space center to the main menu: the camera stops at the menu's position, then the menu fades in and
    // the kittens slide in smoothly. A path that turned about the space center swayed and tilted too much.
    //
    // So a plain drawing back: the height over the ground grows by the same share each moment (a zoom that looks
    // even), the camera goes round the world in step with the height it gains (a straight line, but for the world's
    // roundness: it never goes through it), and the view turns once, the short way, from the game's to the menu's.
    // Where it set off is kept as the world has it (turning with it), so nothing jumps should the world still turn.

    private static bool _rising;
    private static double _rise, _riseSeconds, _arrive = 1.0, _riseFov;
    private static Celestial? _riseBody;
    private static double3 _riseAt, _riseFwd, _riseUp;   // from the world's centre, in the world's own turning frame
    private static double _riseGround;                   // the ground under the start, from the world's centre
    private const double WordsSeconds = 0.6, KittensSeconds = 5.0;

    /// How far the menu's words have come in, 0 to 1, once its camera is up from the game it was opened over.
    public static double Arrived
    {
        get
        {
            double w = Math.Min(_arrive * KittensSeconds / WordsSeconds, 1.0);
            return w * w * (3.0 - 2.0 * w);
        }
    }

    /// How far off the kittens still are, 1 to 0, sliding in once the camera is there, each from just out of the
    /// picture: slowly, from the first moment, and slower still as they settle (slower, not
    /// delayed; not from far away, coming fast and stopping fast). And off again, gathering speed,
    /// as the menu goes (Leaving).
    private static double KittensOff => (1.0 - _arrive) * (1.0 - _arrive) + Leaving * Leaving * Leaving;

    /// How far gone the menu is, 0 to 1, on its way out to a game (Menu.Depart): its words fade, its kittens slide off.
    public static double Leaving;

    /// The camera follows that from now on, from where it is. The game's SetFollow puts it two and a half radii from
    /// what it follows at once, and the frame under way is then drawn from there: a frame of black sky, or of the
    /// ground from somewhere else (a black flash the instant of the click).
    internal static void Follow(Camera camera, IFollowable target)
    {
        double3 at = camera.PositionEcl;
        camera.SetFollow(target, tidalLocking: false, changeControl: false, alert: false);
        camera.PositionEcl = at;
    }

    private static void RiseFrom(Camera camera, Celestial body)
    {
        doubleQuat toFixed = body.GetCce2Ccf();
        double3 at = camera.PositionEcl - body.GetPositionEcl();
        if (at.Length() < 1.0)
            return;
        _riseAt = at.Transform(toFixed);
        _riseFwd = camera.GetForwardEcl().Transform(toFixed);
        _riseUp = camera.GetUpEcl().Transform(toFixed);
        _riseGround = (body.GetSurfacePositionEclFromDirCce(double3.Normalize(at)) - body.GetPositionEcl()).Length();
        _riseBody = body;
        _riseFov = camera.GetFieldOfView() * (180.0 / Math.PI);
        (_rise, _riseSeconds, _arrive, _rising) = (0.0, 0.0, 0.0, true);
    }

    /// The menu's camera as it has just been placed, moved back along the way from the game's view.
    private static void Rise(Camera cam, Celestial body)
    {
        if (!_rising)
            return;
        if (body != _riseBody || _rise >= 1.0)
        {
            cam.SetFieldOfView(GameSettings.Current.FieldOfView);
            _rising = false;
            return;
        }
        double3 c = body.GetPositionEcl();
        doubleQuat toEcl = body.GetCcf2Cce();
        double3 from = _riseAt.Transform(toEcl), to = cam.PositionEcl - c;
        double r0 = from.Length(), r1 = to.Length();
        double ground = Math.Min(_riseGround, Math.Min(r0, r1) - 10.0);
        double h0 = r0 - ground, h1 = r1 - ground;
        if (_riseSeconds <= 0)
        {
            _riseSeconds = Math.Clamp(1.5 + 0.7 * Math.Abs(Math.Log(h1 / h0)), 3.0, 8.0);
            DefaultCategory.Log.Info($"[KSAMainMenu] up from the game: from {h0 / 1000:F1} km to {h1 / 1000:F0} km over the ground, over {_riseSeconds:F1} s");
        }
        // eased both ends, and the turn below at the very same pace: one movement (a turn that set in
        // later read as going up a bit, then snapping round)
        double t = _rise, p = t * t * (3.0 - 2.0 * t);
        double h = h0 * Math.Pow(h1 / h0, p);
        double round = Math.Abs(h1 - h0) > 1.0 ? (h - h0) / (h1 - h0) : p;
        // One turn from the one view to the other, the short way (where it looks and its up each turned their own
        // way rolled the picture over mid-trip).
        cam.LocalRotation = TurnTo(Camera.LookAtRotation(_riseFwd.Transform(toEcl), _riseUp.Transform(toEcl)), cam.LocalRotation, p);
        cam.PositionEcl = c + Swing(from / r0, to / r1, round) * (ground + h);
        // Fork: from the game view's field of view (KSP1's at its space center) to the player's, in the same movement.
        cam.SetFieldOfView((float)(_riseFov + (GameSettings.Current.FieldOfView - _riseFov) * p));
    }

    /// From one turn to another the short way, a share of it.
    private static doubleQuat TurnTo(doubleQuat a, doubleQuat b, double t)
    {
        double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W, sign = dot < 0.0 ? -1.0 : 1.0;
        double angle = Math.Acos(Math.Min(1.0, Math.Abs(dot))), wa = 1.0 - t, wb = t;
        if (angle > 1e-4)
        {
            wa = Math.Sin(wa * angle) / Math.Sin(angle);
            wb = Math.Sin(wb * angle) / Math.Sin(angle);
        }
        wb *= sign;
        return new doubleQuat(a.X * wa + b.X * wb, a.Y * wa + b.Y * wb, a.Z * wa + b.Z * wb, a.W * wa + b.W * wb);
    }

    /// From one direction round to another, a share of the way (both of length 1).
    private static double3 Swing(double3 a, double3 b, double t)
    {
        double angle = Math.Acos(Math.Clamp(double3.Dot(a, b), -1.0, 1.0)), sin = Math.Sin(angle);
        if (sin < 1e-6)
            return double3.Dot(a, b) > 0 ? double3.Normalize(a + (b - a) * t) : t < 0.5 ? a : b;
        return (a * Math.Sin((1.0 - t) * angle) + b * Math.Sin(t * angle)) / sin;
    }

    // --- the ground --------------------------------------------------------------------------------------------------
    //
    // Fork (KSA Reprogrammed): a shot of the film from a world's ground (Tour.Shot), the crew standing in it.
    //
    // The spot: on the day side with the sun well up, as level as the candidates get, by the sea where there is one;
    // on a world with a big neighbour in its sky (the Mun's Kerbin, Laythe's Jool, Duna's Ike), where that neighbour
    // stands over the horizon, and the camera looks its way; else across the sunlight, which shows relief. The
    // camera stands at a Kerbal's height a few metres from the crew and slides past them, turning to keep them in
    // the picture. The universe is paused, so the world does not turn under any of it.

    /// A point of a shot: metres ahead of the spot, to its right, and up.
    private readonly record struct V(double Ahead, double Side, double Up)
    {
        public static V Lerp(V a, V b, double t) => new(a.Ahead + (b.Ahead - a.Ahead) * t, a.Side + (b.Side - a.Side) * t, a.Up + (b.Up - a.Up) * t);
    }

    private enum Act { Stand, Walk, Run, Swim, Jet }

    /// One of a shot's cast: which of the crew, where it starts, where it faces (degrees from ahead, to the right)
    /// and what it does: walking, running, swimming and drifting on its jetpack go the way it faces.
    private readonly record struct Actor(int Who, double Ahead, double Side, double Face, Act Act = Act.Stand, double Up = 0, Mood Mood = Mood.None, int Emote = 0);

    /// What shows on a face (the characters' own expression poses), and for one standing still, which of its idle
    /// turns it does a moment into the shot (1 to 7: the Kerbals' Idle A, B, C, D, F or E, G, I; they have no wave).
    private enum Mood { None, Happy, Awe, Scared, Sad, Angry }

    /// A kind of shot from the ground. Shots vary: close, far, moving Kerbals, still
    /// Kerbals, landers, some without Kerbals. The camera goes from Cam0 to Cam1 over the shot looking at Aim0 to Aim1, and
    /// `Arc` degrees round what it looks at.
    private sealed class Take
    {
        public V Cam0, Cam1, Aim0, Aim1;
        public double Arc;
        /// How long the shot lasts.
        public double Seconds = 16;
        /// The turn of `Arc` is done by this share of the shot, and from there the camera draws back to `Out` times
        /// as far from what it looks at, rising a little.
        public double ArcEnd = 1, Out = 1;
        /// The camera comes in on what it looks at (or draws away) by the same share of the way every second: from
        /// orbit to the ground in one move.
        public bool Zoom;
        /// Heights over the spot's own level, not over the ground under each point: from far, from up, in flight.
        public bool High;
        /// The sun low, and looked into.
        public bool Dusk;
        /// From a shore, out to sea.
        public bool Seaward;
        public Actor[] Cast = Array.Empty<Actor>();
        public V? Lander, Flag;
    }

    // In the order of Tour's names for them (Tour.Vista ...).
    private static readonly Take[] Takes =
    {
        // the crew before the view, the camera sliding past
        new() { Cam0 = new(0, -1.5, 1.15), Cam1 = new(0, 1.5, 1.4), Aim0 = new(6, 0, 0.75), Aim1 = new(6, 0, 0.75),
                Flag = new(6.6, 2.2, 0),
                Cast = new Actor[] { new(0, 5.2, -0.9, 150, Mood: Mood.Happy, Emote: 1), new(1, 6.0, 0.7, 12, Mood: Mood.Awe), new(2, 9.5, -10, 90, Act.Walk) } },
        // a face, close, the view behind it; the camera coming closer (the face turned to the sun's side, where the camera stands)
        new() { Seconds = 10, Cam0 = new(0.9, 1.4, 0.58), Cam1 = new(1.35, 1.05, 0.62), Aim0 = new(6, -2.6, 1.2), Aim1 = new(6, -2.2, 1.15),
                Cast = new Actor[] { new(0, 2.4, -0.2, 118, Mood: Mood.Happy, Emote: 2) } },
        // from far and from up: three in a line across the land, their lander behind them
        new() { High = true, Cam0 = new(-24, -7, 6.5), Cam1 = new(-20, 5, 4.5), Aim0 = new(0, -2, 1), Aim1 = new(0, 5, 1), Lander = new(7, -16, 0),
                Cast = new Actor[] { new(0, 0, -9, 90, Act.Walk), new(1, 0.4, -11.3, 90, Act.Walk), new(2, -0.3, -13.8, 90, Act.Walk) } },
        // behind one at a run, at its shoulder
        new() { Seconds = 11, Cam0 = new(-3.0, 1.2, 0.8), Cam1 = new(41.6, 0.9, 0.75), Aim0 = new(5, 0, 0.9), Aim1 = new(49, 0, 0.9),
                Cast = new Actor[] { new(0, 0, 0, 0, Act.Run, Mood: Mood.Scared) } },
        // nobody: low over the land, in flight
        new() { Seconds = 10, High = true, Cam0 = new(-120, 0, 13), Cam1 = new(120, 0, 9), Aim0 = new(60, 0, 3), Aim1 = new(420, 0, 0) },
        // from their feet up into the air: the two of them, the lander, then all the land round them
        new() { High = true, Cam0 = new(-4.5, 2.2, 0.5), Cam1 = new(-17, 7, 24), Aim0 = new(1, 0, 0.8), Aim1 = new(3, -0.5, 0.8), Lander = new(4.5, -2.5, 0), Flag = new(1.6, 1.9, 0),
                Cast = new Actor[] { new(0, 0, 0.8, 160, Mood: Mood.Happy, Emote: 3), new(1, 0.7, -0.9, 195, Mood: Mood.Awe, Emote: 4) } },
        // round two of them face to face, the lander behind
        new() { Arc = 70, Cam0 = new(-3.5, 3.5, 0.9), Cam1 = new(-3.5, 3.5, 0.9), Aim0 = new(0, 0, 0.6), Aim1 = new(0, 0, 0.6), Lander = new(6, -3.5, 0),
                Flag = new(0.9, 0, 0),
                Cast = new Actor[] { new(0, 0, -0.7, 90, Mood: Mood.Happy, Emote: 5), new(1, 0, 0.7, 270, Mood: Mood.Happy, Emote: 6) } },
        // from the ground up at one of them against the sky
        new() { Seconds = 10, Cam0 = new(-0.4, 0.1, 0.12), Cam1 = new(-0.2, 0.9, 0.12), Aim0 = new(1.5, 0, 0.62), Aim1 = new(1.5, 0, 0.62),
                Flag = new(2.3, -0.8, 0),
                Cast = new Actor[] { new(0, 1.5, 0, 150, Mood: Mood.Awe, Emote: 7) } },
        // two walking into a low sun, the camera behind them
        new() { Seconds = 12, Dusk = true, Cam0 = new(0, 0, 0.5), Cam1 = new(4.5, 1.5, 0.7), Aim0 = new(8, 0, 0.9), Aim1 = new(18, 0, 0.9),
                Cast = new Actor[] { new(0, 6, -0.6, 0, Act.Walk), new(1, 7.2, 0.7, 0, Act.Walk) } },
        // two swimming off the shore, the camera just over the water
        new() { Seaward = true, Cam0 = new(16, -3, 0.4), Cam1 = new(18, 3, 0.5), Aim0 = new(26, 0, 0.2), Aim1 = new(26, 0.5, 0.2),
                Cast = new Actor[] { new(0, 25, -1, 100, Act.Swim), new(1, 27.5, 2.5, 80, Act.Swim) } },
        // on their jetpacks over a small world, drifting by
        new() { Cam0 = new(0, -1, 0.6), Cam1 = new(0.8, 1, 0.9), Aim0 = new(4, -2.5, 1.5), Aim1 = new(3.2, 2.5, 1.7),
                Cast = new Actor[] { new(0, 4, -2.7, 100, Act.Jet, 1.4, Mood.Happy), new(1, 7, 1.5, 250, Act.Jet, 2.3, Mood.Scared) } },
        // nobody: the land from among its stones, the camera going forward and up
        new() { Seconds = 10, Cam0 = new(0, 0, 0.35), Cam1 = new(9, 0, 2.2), Aim0 = new(40, 0, 3), Aim1 = new(60, 0, 6) },
        // nobody: the sun going down
        new() { Seconds = 10, Dusk = true, Cam0 = new(0, -2, 1.2), Cam1 = new(0, 2, 1.6), Aim0 = new(30, 0, 4), Aim1 = new(30, 0, 4) },
        // a lander alone on the land, the camera round it from low
        new() { Seconds = 12, Arc = 40, Cam0 = new(-7.5, 5, 0.7), Cam1 = new(-6.5, 4, 1.1), Aim0 = new(0, 0, 1.6), Aim1 = new(0, 0, 1.6), Lander = new(0, 0, 0), Flag = new(-2.6, 2.4, 0) },
        // nobody: from the air, high over the land and fast
        new() { Seconds = 11, High = true, Cam0 = new(-1500, 0, 900), Cam1 = new(1500, 0, 700), Aim0 = new(500, 0, 0), Aim1 = new(3500, 0, 0) },
        // from orbit down to the two of them by their lander
        new() { Seconds = 16, High = true, Zoom = true, Cam0 = new(-150e3, 20e3, 220e3), Cam1 = new(-7, 2.5, 1.8), Aim0 = new(0, 0, 1.2), Aim1 = new(0, 0, 1.2), Lander = new(4, -2.5, 0), Flag = new(1.5, 2.0, 0),
                Cast = new Actor[] { new(0, 0, 0.8, 160, Mood: Mood.Happy, Emote: 1), new(1, 0.7, -0.9, 195, Mood: Mood.Happy, Emote: 5) } },
        // and from them up and away, until the world is a ball
        new() { Seconds = 12, High = true, Zoom = true, Cam0 = new(-6, 2, 1.5), Cam1 = new(-90e3, 30e3, 160e3), Aim0 = new(0, 0, 1.2), Aim1 = new(0, 0, 1.2), Lander = new(4, -2.5, 0), Flag = new(1.5, 2.0, 0),
                Cast = new Actor[] { new(0, 0, 0.8, 160, Mood: Mood.Happy, Emote: 1), new(1, 0.7, -0.9, 195, Mood: Mood.Happy, Emote: 5) } },
        // two of them watching the sun on the horizon, at the water's edge where there is a sea: their faces first,
        // then round behind them to the sun, and slowly back from there
        new() { Seconds = 22, Dusk = true, Arc = -125, ArcEnd = 0.5, Out = 2.4, Cam0 = new(-1.15, -2.3, 0.62), Cam1 = new(-1.15, -2.3, 0.8), Aim0 = new(0.1, 0.05, 0.6), Aim1 = new(0.1, 0.05, 0.8),
                Cast = new Actor[] { new(0, 0, -0.5, 0, Mood: Mood.Awe), new(1, 0.2, 0.6, 354, Mood: Mood.Happy) } },
    };

    internal static double Seconds(int take) => Takes[Math.Clamp(take, 0, Takes.Length - 1)].Seconds;

    private static readonly double[] Speeds = { 0, 0.8, 4.0, 0.6, 0.35 };   // by Act, m/s

    /// One of the crew: the game's character, its faces (one pose a mood, mixed in by weight) and its idle turn.
    private sealed class Member
    {
        public required KittenRenderable Renderable;
        public bool Female;
        public CatExpressionAnim?[] Faces = new CatExpressionAnim?[6];
        public ClipTurn? Turn;
    }

    /// A clip played over whatever the game chose for the body, round and round from the start of the shot: an idle
    /// turn (they start and end as the idle stance does), or the float of one on its jetpack. All the shot long, so
    /// that nothing of the game's own choosing cuts in (no animation cancelled for another).
    private sealed class ClipTurn : IAnimProcessor
    {
        public AnimationAssetRef? Clip;
        public float Time;
        public float Priority => 1000f;
        public bool ShouldUpdate { get; set; } = true;
        public bool CanCacheAnimation => false;

        public void UpdateLocalPose(float4x4 transform, Skeleton skeleton, Span<TransformTRS> localPose, float dt)
        {
            if (Clip != null && Clip.AnimLength > 0)
                Clip.AnimationData.Sample(Math.Max(Time, 0f) % Clip.AnimLength, localPose);
        }

        public void UpdateSkeleton(float4x4 transform, Skeleton skeleton, float dt)
        {
        }
    }

    private static readonly Dictionary<string, AnimationAssetRef?> _clips = new();

    private static AnimationAssetRef? Clip(string id)
    {
        if (!_clips.TryGetValue(id, out AnimationAssetRef? clip))
        {
            try
            {
                clip = Program.Instance.SuperMeshRenderSystem.AnimationClipSystem.GetOrLoad(new AssetName(id));
            }
            catch (Exception ex)
            {
                DefaultCategory.Log.Warning($"[KSAMainMenu] no clip {id}: {ex.Message}");
            }
            _clips[id] = clip;
        }
        return clip;
    }

    private static readonly List<Member> _crew = new();
    private static bool _onGround, _crewFailed;
    private static int _siteStop = -1;
    private static Celestial? _siteBody;
    private static Take _take = Takes[0];
    private static double3 _site, _siteAhead, _siteSide, _toSun;
    private static double _siteSea, _siteHeight, _shotTime, _mirror = 1, _shift;

    // A Kerbal's origin over its soles.
    private const double Soles = 0.0;
    private const double Speck = 2500;

    private static bool Kerbals => (HomeBody()?.Id == "Kerbin" || (Universe.CurrentSystem?.Id.StartsWith("Ksrss", StringComparison.OrdinalIgnoreCase) ?? false))
        && ModLibrary.TryGet<CharacterReference>("Kerbal", out _);

    private static void GroundCamera(Camera cam, Tour.Shot shot, double3 c, double3 toSun)
    {
        Celestial body = shot.Body;
        if (_siteStop != shot.Stop || _siteBody != body)
        {
            _take = Takes[Math.Clamp(shot.Take, 0, Takes.Length - 1)];
            PickSite(body, c, toSun, _take);
            (_siteStop, _siteBody) = (shot.Stop, body);
            _siteHeight = (Ground(body, _site, _siteSea) - c).Length() - body.MeanRadius;
            // The kinds of shot are written with the sun to the right of the way the camera looks: mirrored where it
            // is to the left, so the camera keeps to the lit side of the crew and the lander.
            _mirror = double3.Dot(toSun, _siteSide) >= 0 ? 1 : -1;
            _toSun = toSun;
            // out to sea: the shot starts where the water is deep enough to swim in
            // (and a shot into the sun from a shore, a few steps from the water)
            _shift = 0;
            if ((_take.Seaward || _take.Dusk) && !double.IsNegativeInfinity(_siteSea))
                for (double d = 1; d < (_take.Seaward ? 800 : 150) && _shift == 0; d += _take.Seaward ? 5 : 1)
                    if ((body.GetSurfacePositionEclFromDirCce(double3.Normalize(_site * body.MeanRadius + _siteAhead * d)) - c).Length() - body.MeanRadius < _siteSea + (_take.Seaward ? -0.8 : 0.45))
                        _shift = _take.Seaward ? d - 20 : d - 1;   // (dry feet: the swell comes some way up a flat shore)
            DefaultCategory.Log.Info($"[KSAMainMenu] shot {shot.Take}: sun to the {(_mirror > 0 ? "right" : "left")}, shifted {_shift:F0} m");
            if (_crew.Count == 0 && !_crewFailed)
                BuildCrew();
        }
        _shotTime = shot.Along * Tour.VisitSeconds;
        V from = V.Lerp(_take.Cam0, _take.Cam1, shot.Along), at = V.Lerp(_take.Aim0, _take.Aim1, shot.Along);
        if (_take.Zoom)
        {
            // eased at both ends: from orbit the world comes on slowly at first (not fast at the start)
            double t = Math.Min(shot.Along, 1);
            t = t * t * (3 - 2 * t);
            at = V.Lerp(_take.Aim0, _take.Aim1, t);
            double3 a = new(_take.Cam0.Ahead - _take.Aim0.Ahead, _take.Cam0.Side - _take.Aim0.Side, _take.Cam0.Up - _take.Aim0.Up);
            double3 b = new(_take.Cam1.Ahead - _take.Aim1.Ahead, _take.Cam1.Side - _take.Aim1.Side, _take.Cam1.Up - _take.Aim1.Up);
            // (the line of sight turns late on the way down and early on the way up: from over the spot, level at the ground)
            double turn = a.Length() > b.Length() ? t * t : 1 - (1 - t) * (1 - t);
            double3 off = double3.Normalize(double3.Normalize(a) * (1 - turn) + double3.Normalize(b) * turn) * Math.Exp(Math.Log(a.Length()) * (1 - t) + Math.Log(b.Length()) * t);
            from = new V(at.Ahead + off.X, at.Side + off.Y, at.Up + off.Z);
        }
        if (_take.Arc != 0)
        {
            double u = _take.ArcEnd < 1 ? Math.Clamp(shot.Along / _take.ArcEnd, 0, 1) : shot.Along;
            if (_take.ArcEnd < 1)
                u = u * u * (3 - 2 * u);
            double turn = _take.Arc * (u - 0.5) * Math.PI / 180, a = from.Ahead - at.Ahead, b = from.Side - at.Side;
            from = new V(at.Ahead + a * Math.Cos(turn) - b * Math.Sin(turn), at.Side + a * Math.Sin(turn) + b * Math.Cos(turn), from.Up);
        }
        if (_take.Out != 1)
        {
            double o = Math.Clamp((shot.Along - _take.ArcEnd) / (1 - _take.ArcEnd), 0, 1.15);
            o = (o * o * (3 - 2 * Math.Min(o, 1)) + o) / 2;
            double far = 1 + (_take.Out - 1) * o;
            from = new V(at.Ahead + (from.Ahead - at.Ahead) * far, at.Side + (from.Side - at.Side) * far, from.Up + 0.3 * (far - 1));
        }
        double3 up = _site;
        double3 p = Place(body, from, _take.High, 0.4), aim = Place(body, at, _take.High, -1e9);
        double3 fwd = double3.Normalize(aim - p);
        double3 right = double3.Normalize(double3.Cross(fwd, up));
        up = double3.Normalize(double3.Cross(right, fwd));
        cam.PositionEcl = p;
        cam.LocalRotation = Camera.LookAtRotation(fwd, up);
        (_camFwd, _camUp, _camRight, _cameraValid) = (fwd, up, right, true);
    }

    /// A point of the shot in the world: over the ground under it, or (`high`) over the spot's own level and no
    /// nearer the ground under it than `clear`.
    private static double3 Place(Celestial body, V v, bool high, double clear)
    {
        double3 dir = double3.Normalize(_site * (body.MeanRadius + _siteHeight) + _siteAhead * (v.Ahead + _shift) + _siteSide * (v.Side * _mirror));
        double3 c = body.GetPositionEcl(), ground = Ground(body, dir, _siteSea);
        if (!high)
            return ground + dir * v.Up;
        return c + dir * Math.Max(body.MeanRadius + _siteHeight + v.Up, (ground - c).Length() + clear);
    }

    private static double3 Ground(Celestial body, double3 dir, double sea)
    {
        double3 c = body.GetPositionEcl(), p = body.GetSurfacePositionEclFromDirCce(dir);
        double low = body.MeanRadius + sea;
        return (p - c).Length() < low ? c + dir * low : p;
    }

    /// Whether another world stands between this one and the sun, over any of its disc.
    internal static bool Eclipsed(Celestial body)
    {
        if (Universe.CurrentSystem?.GetWorldSun() is not StellarBody sun)
            return false;
        double3 at = body.GetPositionEcl(), toSun = double3.Normalize(sun.GetPositionEcl() - at);
        foreach (Celestial other in Universe.CurrentSystem.All.OfType<Celestial>())
        {
            if (other == body)
                continue;
            double3 d = other.GetPositionEcl() - at;
            double along = double3.Dot(d, toSun);
            if (along > 0 && (d - toSun * along).Length() < other.MeanRadius + body.MeanRadius)
            {
                DefaultCategory.Log.Info($"[KSAMainMenu] {body.Id} is in the shadow of {other.Id}: no shot from its ground");
                return true;
            }
        }
        return false;
    }

    private static double3 Level(double3 v, double3 up)
    {
        double3 h = v - up * double3.Dot(v, up);
        return h.Length() < 1e-6 ? double3.Normalize(double3.Cross(up, Math.Abs(up.Z) < 0.9 ? double3.UnitZ : double3.UnitX)) : double3.Normalize(h);
    }

    private static void PickSite(Celestial body, double3 c, double3 toSun, Take take)
    {
        double r = body.MeanRadius, rad = Math.PI / 180;
        _siteSea = body.GetOceanReference() is { } ocean ? (double)ocean.Level : double.NegativeInfinity;
        // the neighbour biggest in this world's sky, if it is big enough to be worth a look (half a degree across)
        double3 toNeighbour = default;
        double biggest = 0.0045;
        foreach (Celestial other in Universe.CurrentSystem!.All.OfType<Celestial>())
        {
            if (other == body)
                continue;
            double3 d = other.GetPositionEcl() - c;
            if (other.MeanRadius / d.Length() > biggest)
                (biggest, toNeighbour) = (other.MeanRadius / d.Length(), double3.Normalize(d));
        }
        bool neighbour = toNeighbour.Length() > 0.5 && !take.Dusk;

        double3 side = Level(double3.UnitZ, toSun), other2 = double3.Cross(toSun, side);
        double best = double.MaxValue;
        _site = double3.Normalize(toSun * Math.Cos(55 * rad) + side * Math.Sin(55 * rad));
        double[] rings = take.Dusk ? new double[] { 84, 80, 87, 76, 88 } : new double[] { 55, 45, 65, 35, 72 };
        var heights = new double[rings.Length, 36];
        var dirs = new double3[rings.Length, 36];
        double Sky(double3 dir)
        {
            if (!neighbour)
                return 0;
            double height = Math.Asin(Math.Clamp(double3.Dot(dir, toNeighbour), -1, 1)) / rad;
            return height < 5 ? 40 + (5 - height) : height > 14 ? height - 14 : 0;
        }
        for (int ring = 0; ring < rings.Length; ring++)
            for (int k = 0; k < 36; k++)
            {
                double tilt = rings[ring] * rad, around = k * 10 * rad;
                double3 dir = double3.Normalize(toSun * Math.Cos(tilt) + (side * Math.Cos(around) + other2 * Math.Sin(around)) * Math.Sin(tilt));
                double score = ring * 2.0;
                // the neighbour 5 to 14 degrees over the horizon: in the picture over the crew's heads
                score += Sky(dir);
                if (score >= best && double.IsNegativeInfinity(_siteSea))
                    continue;
                double h = (body.GetSurfacePositionEclFromDirCce(dir) - c).Length() - r;
                heights[ring, k] = h;
                dirs[ring, k] = dir;
                if (h < _siteSea + 4)
                    score += 200;                               // in the sea
                else if (!double.IsNegativeInfinity(_siteSea) && h > _siteSea + 300)
                    score += 6;                                 // far up from the shore
                if (score >= best)
                    continue;
                // how level: the ground 25 m off two ways
                double3 a = Level(toSun, dir), b = double3.Cross(dir, a);
                foreach (double3 off in new[] { a, b, -a })
                    score += 0.5 * Math.Abs((body.GetSurfacePositionEclFromDirCce(double3.Normalize(dir * r + off * 25)) - c).Length() - r - h);
                if (score < best)
                    (best, _site) = (score, dir);
            }
        // A world with a sea: its beach rather (inland the grass and the trees stand over a Kerbal's head). Between a
        // spot in the sea and its neighbour on land, the shore, a few metres over the water.
        double3 seaward = default;
        if (!double.IsNegativeInfinity(_siteSea))
        {
            var pairs = new List<(double Score, double3 Wet, double3 Dry)>();
            for (int ring = 0; ring < rings.Length; ring++)
                for (int k = 0; k < 36; k++)
                {
                    int next = (k + 1) % 36;
                    double3 a = dirs[ring, k], b = dirs[ring, next];
                    bool wetA = heights[ring, k] < _siteSea, wetB = heights[ring, next] < _siteSea;
                    if (wetA == wetB || a.Length() < 0.5 || b.Length() < 0.5)
                        continue;
                    double score = ring * 2.0 + Sky(double3.Normalize(a + b));
                    // out to sea, and the neighbour over the sea
                    if (take.Dusk)
                        score += 8 * (1 - double3.Dot(Level((wetA ? a : b) - (wetA ? b : a), a), Level(toSun, a)));
                    if (take.Seaward && neighbour)
                        score += 6 * (1 - double3.Dot(Level((wetA ? a : b) - (wetA ? b : a), a), Level(toNeighbour, a)));
                    pairs.Add(wetA ? (score, a, b) : (score, b, a));
                }
            // of the eight best placed, the most level
            double shore = double.MaxValue;
            foreach (var pair in pairs.OrderBy(q => q.Score).Take(8))
            {
                (double3 wet, double3 dry) = (pair.Wet, pair.Dry);
                for (int i = 0; i < 22; i++)
                {
                    double3 mid = double3.Normalize(wet + dry);
                    if ((body.GetSurfacePositionEclFromDirCce(mid) - c).Length() - r < _siteSea + 1.5)
                        wet = mid;
                    else
                        dry = mid;
                }
                double h = (body.GetSurfacePositionEclFromDirCce(dry) - c).Length() - r, score = pair.Score;
                double3 a = Level(pair.Wet - dry, dry), b = double3.Cross(dry, a);
                foreach (double3 off in new[] { b, -b, -a })
                    score += 0.5 * Math.Abs((body.GetSurfacePositionEclFromDirCce(double3.Normalize(dry * r + off * 25)) - c).Length() - r - h);
                if (score < shore)
                    (_site, best, shore, seaward) = (dry, score, score, a);
            }
        }
        // not into the sun (the crew would be shapes against the glare), and from a shore only for a neighbour that
        // fills the sky (Jool over Laythe): the Mun over Kerbin is a speck next to the sea
        if (double3.Dot(Level(toNeighbour, _site), Level(toSun, _site)) > 0.35 || (seaward.Length() > 0.5 && biggest < 0.05))
            neighbour = false;
        if (take.Dusk || (take.Seaward && seaward.Length() > 0.5))
        {
            // into the sun, a little to its side; or straight out to sea
            double3 into = take.Dusk ? Level(toSun, _site) : seaward;
            _siteAhead = take.Dusk ? double3.Normalize(into * Math.Cos(10 * rad) + double3.Cross(_site, into) * Math.Sin(10 * rad)) : into;
            _siteSide = double3.Normalize(double3.Cross(_siteAhead, _site));
            DefaultCategory.Log.Info($"[KSAMainMenu] ground shot on {body.Id}: {(take.Dusk ? "into the sun" : "out to sea")}, score {best:F1}");
            return;
        }
        bool toward = neighbour && Math.Asin(Math.Clamp(double3.Dot(_site, toNeighbour), -1, 1)) > 3 * rad;
        _siteAhead = toward ? Level(toNeighbour, _site)
            : seaward.Length() > 0.5 ? double3.Normalize(seaward * Math.Cos(50 * rad) + double3.Cross(_site, seaward) * Math.Sin(50 * rad))   // along the shore, the sea in the picture
            : double3.Normalize(double3.Cross(_site, Level(toSun, _site)));
        _siteSide = double3.Normalize(double3.Cross(_siteAhead, _site));
        DefaultCategory.Log.Info($"[KSAMainMenu] ground shot on {body.Id}: score {best:F1}, {((Ground(body, _site, _siteSea) - c).Length() - r):F0} m up" +
                                 (toward ? ", looking at its neighbour" : ""));
    }

    private static void BuildCrew()
    {
        try
        {
            string[] ids = Kerbals ? new[] { "KerbalOrange", "KerbalFemale", "Kerbal", "KerbalFemaleOrange" } : MenuConfig.Settings.KittenPlacements.Select(p => p.Character).ToArray();
            foreach (string id in ids)
            {
                var member = new Member { Renderable = new KittenRenderable(id), Female = id.Contains("Female") };
                _crew.Add(member);
                try
                {
                    // faces and idle turns: through the character's own animation list (nothing of the game's replaced)
                    if (AccessTools.Field(typeof(KittenRenderable), "_characterAvatar")?.GetValue(member.Renderable) is not CharacterAvatar avatar)
                        continue;
                    var e = avatar.Expressions;
                    var poses = new[] { null, e.Happy, e.Awe, e.Scared, e.Sad, e.Angry };
                    // (the game leaves a character unanimated beyond 45 m times this, and its unposed body shows
                    // giant and in a T: from orbit down to the crew it is all the way)
                    avatar.Core.CharacterModel.Priority = 1000f;
                    var processors = avatar.Core.CharacterModel.AnimProcessors;
                    if (Kerbals)
                        processors.Insert(0, member.Turn = new ClipTurn());
                    for (int mood = 1; mood < poses.Length; mood++)
                        if (poses[mood] is { Count: > 0 } list)
                            processors.Add(member.Faces[mood] = new CatExpressionAnim { CharacterAvatar = avatar, ExpressionAnim = list[0], ExpressionWeight = 0f, Priority = 1000f });
                }
                catch (Exception ex)
                {
                    DefaultCategory.Log.Warning($"[KSAMainMenu] no faces for {id}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            _crewFailed = true;
            _crew.Clear();
            DefaultCategory.Log.Warning($"[KSAMainMenu] no crew on the ground: {ex}");
        }
    }

    /// Where one of the cast stands this moment (from the camera) and its axes: +X where it faces, +Z down.
    private static void Pose(Celestial body, Actor k, double3 cam, out double3 pos, out double3 x, out double3 y, out double3 z)
    {
        double t = _shotTime, up = 0;
        double rad = k.Face * Math.PI / 180, gone = Speeds[(int)k.Act] * t;
        double3 face = _siteAhead * Math.Cos(rad) + _siteSide * (Math.Sin(rad) * _mirror);
        (x, z) = (face, -_site);
        double high = k.Up + (k.Act == Act.Jet ? 0.18 * Math.Sin(0.6 * t + k.Who * 2.0) : Soles);
        if (k.Act == Act.Swim)
        {
            // on its front in the water, the head forward
            double lean = 75 * Math.PI / 180;
            (x, z) = (face * Math.Cos(lean) - _site * Math.Sin(lean), -_site * Math.Cos(lean) - face * Math.Sin(lean));
        }
        y = double3.Cross(z, x);
        pos = Place(body, new V(k.Ahead + gone * Math.Cos(rad), k.Side + gone * Math.Sin(rad), high + up), false, 0) - cam;
    }

    private static void DrawCrew(IViewport viewport, double dt)
    {
        if (_siteBody is not Celestial body)
            return;
        double3 cam = Program.GetCamera().PositionEcl, up = _site;
        // from further than this the crew and their flag are less than a dot: not drawn (from orbit in Descent)
        if ((Place(body, new V(0, 0, 0), false, 0) - cam).Length() > Speck)
            return;
        if (_take.Flag is V flag)
            DrawFlag(viewport, Place(body, flag, false, 0) - cam, up);
        if (_crew.Count == 0)
            return;
        double t = _shotTime;
        float gravity = (float)(6.6743e-11 * body.Mass / (body.MeanRadius * body.MeanRadius));
        foreach (Actor k in _take.Cast)
        {
            Pose(body, k, cam, out double3 pos, out double3 x, out double3 y, out double3 z);
            var state = new LocomotionState { GravityMagnitude = gravity, UprightAlignment = 1f, SupportRatio = 1f, GroundSpeed = (float)Speeds[(int)k.Act] };
            state.Mode = k.Act switch { Act.Jet => LocomotionMode.Mmu, Act.Swim => LocomotionMode.Swimming, _ => LocomotionMode.Grounded };
            var inputs = new KittenAnimInputs { MoveHeld = k.Act is Act.Walk or Act.Run, SprintHeld = k.Act == Act.Run, RcsEnabled = k.Act == Act.Jet };
            doubleQuat body2Ecl = doubleQuat.CreateFromRotationMatrix(new double4x4(
                x.X, x.Y, x.Z, 0.0,
                y.X, y.Y, y.Z, 0.0,
                z.X, z.Y, z.Z, 0.0,
                0.0, 0.0, 0.0, 1.0));
            float4x4 m = float4x4.CreateFromQuaternion(floatQuat.Pack(body2Ecl)) * float4x4.CreateTranslation(float3.Pack(in pos));
            Member who = _crew[k.Who % _crew.Count];
            // its face comes over a second into the shot
            for (int mood = 1; mood < who.Faces.Length; mood++)
                if (who.Faces[mood] is { } face2)
                    face2.ExpressionWeight = mood == (int)k.Mood ? (float)Math.Clamp(t - 0.8, 0, 1) : 0f;
            if (who.Turn != null)
            {
                string kerbal = who.Female ? "KerbalFemaleAnim" : "KerbalAnim";
                who.Turn.Clip = k.Act == Act.Jet ? Clip(kerbal + "JpSuspendedGlb")
                    : k.Emote > 0 && k.Act == Act.Stand ? Clip(kerbal + "Idle" + (who.Female ? "ABCDEGI" : "ABCDFGI")[(k.Emote - 1) % 7] + "Glb") : null;
                who.Turn.Time = (float)t;
            }
            who.Renderable.UpdateRenderData(viewport, 0, dt, m, double3.Zero, double3.Zero, in state, in inputs);
        }
    }

    // A light in each helmet, on the face, as a Kerbal's helmet has: a face turned from the sun still shows. From the rim over the
    // visor and weak: ambient and soft rather than bright and close to the face, and from inside the helmet, as a real
    // light would be.
    private const double HeadHeight = 0.74, FaceForward = 0.4;

    private static void AfterFillLights()
    {
        if (!Active || !_cameraValid || Program.Editor != null)
            return;
        if (!_onGround)
        {
            // the title screen's: in each one's own frame (+X where it faces, -Z its head), as KittenMatrix places it
            if (Tour.KittensGone || _kittens.Count == 0)
                return;
            try
            {
                foreach (Kitten k in _kittens)
                {
                    float3 at = float3.Transform(new float3((float)FaceForward, 0f, -(float)HeadHeight), KittenMatrix(k));
                    Program.LightSystem.CreateLightInstance(Light.CreatePointLight(new double3(at.X, at.Y, at.Z), 1.0f, new float3(1f, 0.95f, 0.86f), 0.07f), Program.MainViewport);
                }
            }
            catch (Exception ex)
            {
                if (!_lightTold)
                    DefaultCategory.Log.Warning($"[KSAMainMenu] no helmet lights: {ex.Message}");
                _lightTold = true;
            }
            return;
        }
        if (_crew.Count == 0 || _siteBody is not Celestial body)
            return;
        try
        {
            double3 cam = Program.GetCamera().PositionEcl;
            foreach (Actor k in _take.Cast)
            {
                if (k.Act == Act.Swim)
                    continue;
                double rad = k.Face * Math.PI / 180, gone = Speeds[(int)k.Act] * _shotTime;
                double3 face = _siteAhead * Math.Cos(rad) + _siteSide * (Math.Sin(rad) * _mirror);
                double3 at = Place(body, new V(k.Ahead + gone * Math.Cos(rad), k.Side + gone * Math.Sin(rad), k.Up + HeadHeight), false, 0) + face * FaceForward - cam;
                Program.LightSystem.CreateLightInstance(Light.CreatePointLight(at, 1.0f, new float3(1f, 0.95f, 0.86f), 0.07f), Program.MainViewport);
            }
        }
        catch (Exception ex)
        {
            if (!_lightTold)
                DefaultCategory.Log.Warning($"[KSAMainMenu] no helmet lights: {ex.Message}");
            _lightTold = true;
        }
    }

    private static bool _lightTold;

    // The puffs of a jetpack: the game's own EVA thruster plume (MmuRcsVac) from the Kerbal jetpack's nozzles (where
    // KSP Characters puts them, in its CharacterManager.xml: metres in the character's frame, +X forward, +Y right,
    // +Z down), fired in short bursts as one does to keep station: a push forward, a lift, a nudge aside.
    private static readonly (float3 At, float3 Dir)[] Nozzles =
    {
        (new(-0.2661f, 0.1456f, -0.4621f), new(-0.9721f, 0.2268f, 0.0603f)),    // forward, high left
        (new(-0.2698f, -0.1472f, -0.4605f), new(-0.9923f, -0.1157f, 0.0436f)),  // forward, high right
        (new(-0.2126f, 0.0913f, -0.2235f), new(-0.0859f, 0.2744f, 0.9578f)),    // up, low left
        (new(-0.2126f, -0.0878f, -0.2235f), new(-0.1070f, -0.3358f, 0.9358f)),  // up, low right
        (new(-0.2186f, -0.1740f, -0.4600f), new(0.0193f, -0.9996f, -0.0218f)),  // to the right
        (new(-0.2204f, 0.1791f, -0.4599f), new(0.1232f, 0.9924f, 0.0038f)),     // to the left
    };

    // Which nozzles fire in each beat of a 2.4 s round, and when in the beat (from, to; seconds).
    private static readonly (int[] Which, double From, double To)[] Bursts =
    {
        (new[] { 0, 1 }, 0.0, 0.35), (new[] { 2, 3 }, 1.2, 1.4), (new[] { 4 }, 1.9, 2.05),
    };

    private static VolumetricExhaustTemplate? _plume;
    private static PlumeData _plumeData;
    private static GasProperties _gas;
    private static GasConditions _exhaustGas;
    private static readonly Dictionary<(int, int), VolumetricExhaustInstance> _puffs = new();
    private static bool _plumeFailed;
    private static ulong _plumeFrame = ulong.MaxValue;

    private static void AfterTestPlumes(VolumetricExhaustRenderer __instance)
    {
        if (!Active || !_onGround || !_cameraValid || _plumeFailed || Program.Editor != null || Program.FrameNumber == _plumeFrame)
            return;
        if (_siteBody is not Celestial body)
            return;
        _plumeFrame = Program.FrameNumber;
        try
        {
            if (_plume == null)
            {
                // MMH and NTO from 21 bar through a 3 cm bell of area ratio 50, as the game's EVA thrusters
                // (the game keeps its plumes in a list of its own, not in the mod library's lookup)
                var plumes = AccessTools.Field(typeof(ModLibrary), "AllExhaustTemplates")?.GetValue(null) as SerializedCollection<VolumetricExhaustTemplate>;
                _plume = plumes?.GetList().Find(t => t.Id == "MmuRcsVac") ?? throw new InvalidOperationException("no MmuRcsVac plume");
                _gas = new GasProperties { Gamma = 1.23f, SpecificGasConstant = 387f };
                var chamber = new GasConditions { Pressure = 21e5f, Temperature = 2900f };
                _exhaustGas = new GasConditions { Pressure = 2900f, Temperature = 850f };
                const float exit = 0.015f, ratio = 50f;
                _plumeData = RocketNozzle.ComputePlumeData(in _gas, in _exhaustGas, in chamber, chamber.Pressure, 2600f, 0f, exit, exit / MathF.Sqrt(ratio),
                    RocketDesign.SolveMachNumberFromAreaRatio(_gas, ratio), RocketNozzle.ComputeMinGasVisibilityDensity(_plume, exit));
            }
            // the universe is paused: the plumes keep the menu's own clock, and so does their shimmer
            AccessTools.Field(typeof(VolumetricExhaustRenderer), "_currentAnimationTime")?.SetValue(__instance, (float)(_clock % 10000.0));
            double3 cam = Program.GetCamera().PositionEcl;
            double dt = Program.GetPlayerDeltaTime(), now = 1.0 + _clock;
            for (int a = 0; a < _take.Cast.Length; a++)
            {
                Actor k = _take.Cast[a];
                if (k.Act != Act.Jet)
                    continue;
                Pose(body, k, cam, out double3 pos, out double3 x, out double3 y, out double3 z);
                double beat = (_shotTime + 0.9 * k.Who) % 2.4;
                for (int n = 0; n < Nozzles.Length; n++)
                {
                    bool on = Bursts.Any(b => b.Which.Contains(n) && beat >= b.From && beat < b.To);
                    if (!_puffs.TryGetValue((a, n), out VolumetricExhaustInstance? puff))
                        _puffs[(a, n)] = puff = new VolumetricExhaustInstance(_plume) { LastPlumeData = _plumeData };
                    (float3 at, float3 dir) = Nozzles[n];
                    double3 where = pos + x * at.X + y * at.Y + z * at.Z, way = double3.Normalize(x * dir.X + y * dir.Y + z * dir.Z);
                    float3 p = float3.Pack(in where), d = float3.Pack(in way);
                    puff.UpdateState(now, on, dt, in _gas, in _exhaustGas, 2600f, p, d, p, d, 0f, float3.Zero, 0f);
                    if (puff.IsLive)
                        __instance.AddInstance(puff, default(ExhaustBendTarget), in ExhaustAxialFade.NoFadeOut, in ExhaustDiamondFade.None);
                }
            }
        }
        catch (Exception ex)
        {
            _plumeFailed = true;
            DefaultCategory.Log.Warning($"[KSAMainMenu] no jetpack puffs: {ex}");
        }
    }

    // The flag: a pole and a cloth, the cloth with the picture of the agency's flag: the one
    // chosen last on the New Game screen, else KSP's own.
    // (src/Shared/FlagModel.cs, shared with the campaign mod's planted flags)
    private static readonly FlagModel _flag = new("KsaReprogrammedFlag", "KSAMainMenu", m => DefaultCategory.Log.Info("[KSAMainMenu] " + m));

    private static void DrawFlag(IViewport viewport, double3 pos, double3 up)
    {
        // the cloth across the camera's line
        if (_flag.Ready(FlagModel.Picture(Path.Combine(ModFolders.Content, "Flags"), MenuConfig.Settings.LastFlag)))
        {
            // the cloth across the line from where the camera stands nearest it in this shot, so the picture shows
            V f = _take.Flag ?? default, near = V.Lerp(_take.Cam0, _take.Cam1, 0.5);
            foreach (V v in new[] { _take.Cam0, _take.Cam1 })
                if (Math.Pow(v.Ahead - f.Ahead, 2) + Math.Pow(v.Side - f.Side, 2) + v.Up * v.Up < Math.Pow(near.Ahead - f.Ahead, 2) + Math.Pow(near.Side - f.Side, 2) + near.Up * near.Up)
                    near = v;
            double3 to = _siteAhead * (near.Ahead - f.Ahead) + _siteSide * ((near.Side - f.Side) * _mirror);
            // and turned halfway to the sun: the side in view lit (so the flags do not look dark in the shots)
            double3 face = Level(to, up) + Level(_toSun, up);
            face = face.Length() < 0.2 ? Level(to, up) : double3.Normalize(face);
            _flag.Draw(viewport, pos, up, double3.Normalize(double3.Cross(up, face)));
        }
    }

    // The lander: KSP's own Two-Stage Lander, of the ported parts (the campaign mod makes the
    // same blueprint a vehicle of the game's, CraftImport). Here it is only a tree of parts in memory, drawn where the
    // shot wants it: nothing in the universe, nothing saved.
    private sealed record Blueprint(string Name, Plan[] Parts);
    private sealed record Plan(string Part, double[] Position, double[] Rotation, int Parent, string? ParentJoint, string? Joint);

    private static PartTree? _lander;
    private static bool _landerFailed;
    // Its root over the ground it stands on (m), legs out.
    private const double LanderRoot = 2.3;

    private static void BuildLander()
    {
        try
        {
            string file = Path.Combine(ModFolders.Content, "crafts", "TwoStageLander.json");
            Blueprint blueprint = System.Text.Json.JsonSerializer.Deserialize<Blueprint>(File.ReadAllText(file)) ?? throw new InvalidDataException("empty");
            var parts = new Part[blueprint.Parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                Plan plan = blueprint.Parts[i];
                Part part = parts[i] = new Part(plan.Part, ModLibrary.Get<PartTemplate>(plan.Part));
                part.Asmb2ParentAsmb = part.Asmb2ParentAsmbSafe = new doubleQuat(plan.Rotation[0], plan.Rotation[1], plan.Rotation[2], plan.Rotation[3]);
                part.PositionParentAsmb = part.PositionParentAsmbSafe = new double3(plan.Position[0], plan.Position[1], plan.Position[2]);
                if (plan.Parent < 0)
                {
                    part.CreateOwnTree();
                    continue;
                }
                Part parent = parts[plan.Parent];
                bool joined = plan.ParentJoint is null
                    ? Part.Connection.ConnectSurfaceMount(part, parent)
                    : Part.Connection.Connect(parent.Connectors.First(c => c.Id == plan.ParentJoint), part.Connectors.First(c => c.Id == (plan.Joint ?? "")));
                if (!joined || !parent.AddChild(part, recomputeDerivedData: false))
                    throw new InvalidDataException($"part {i} ({plan.Part}) could not be joined");
            }
            PartTree tree = parts[0].Tree ?? throw new InvalidDataException("no root part");
            tree.ReinitializeDerivedValues();
            // legs out, ladder down, dish open: landed
            foreach (KeyframeAnimationModule module in tree.Modules.Get<KeyframeAnimationModule>())
                module.TimeGoal = module.Shared.Duration;
            KeyframeAnimationModule.EditorUpdateModules(tree, 1000);
            _lander = tree;
            DefaultCategory.Log.Info($"[KSAMainMenu] the lander: {parts.Length} parts");
        }
        catch (Exception ex)
        {
            _landerFailed = true;
            DefaultCategory.Log.Warning($"[KSAMainMenu] no lander: {ex}");
        }
    }

    private static void BeforeUniverseRenderData(IViewport viewport, int frameIndex)
    {
        if (!Active || !_onGround || !_cameraValid || _take.Lander is not V at || _siteBody is not Celestial body || Program.Editor != null || !viewport.IsMain())
            return;
        if (_lander == null && !_landerFailed)
            BuildLander();
        if (_lander == null || (Place(body, at, false, 0) - Program.GetCamera().PositionEcl).Length() > 3 * Speck)
            return;
        try
        {
            // the rocket's +X is its nose: up; it stands turned a little from the camera's line
            double3 x = _site, y = double3.Normalize(_siteAhead * 0.8 + _siteSide * (0.6 * _mirror)), z = double3.Cross(x, y);
            double3 pos = Place(body, at, false, 0) + x * LanderRoot - Program.GetCamera().PositionEcl;
            var m = new double4x4(
                x.X, x.Y, x.Z, 0.0,
                y.X, y.Y, y.Z, 0.0,
                z.X, z.Y, z.Z, 0.0,
                pos.X, pos.Y, pos.Z, 1.0);
            _lander.UpdateRenderData(in m, false, viewport, frameIndex);
        }
        catch (Exception ex)
        {
            _landerFailed = true;
            _lander = null;
            DefaultCategory.Log.Warning($"[KSAMainMenu] the lander stopped: {ex}");
        }
    }

    // --- kittens ---------------------------------------------------------------------------------------------------

    // No Milky Way behind a ground shot. On some frames of those the game's Milky Way pass puts out rubbish: blocks of
    // grey and green over the sky, and through the sky's light black patches in the shadows on the ground (seen on
    // Minmus, Duna and Gilly, like GPU artefacts). Left
    // out one thing at a time (crew, lander, flag, helmet lights, ground clutter), only this pass off ended it; why
    // it does so is not known. Nothing is lost: at a ground shot's exposure the Milky Way does not show.
    private static bool BeforeMilkyWay(IViewport viewport) => !(Active && _onGround && viewport.IsMain());

    private static void AfterClearBuckets(IViewport viewport)
    {
        if (!Active || !_cameraValid || Program.Editor != null || !viewport.IsMain())
            return;
        if (!_onGround && (_kittens.Count == 0 || Tour.KittensGone || _rising))
            return;
        ref double speed = ref SimSpeedField();
        ref double achieved = ref AchievedField();
        double oldSpeed = speed, oldAchieved = achieved;
        speed = 1.0;
        achieved = 1.0;
        try
        {
            double dt = Program.GetPlayerDeltaTime();
            if (_onGround)
                DrawCrew(viewport, dt);
            else foreach (Kitten k in _kittens)
                k.Renderable.UpdateRenderData(viewport, 0, dt, KittenMatrix(k), double3.Zero, double3.Zero,
                    default(LocomotionState), default(KittenAnimInputs));
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] kittens stopped: {ex}");
            _kittens.Clear();
            _kittenFailed = true;
        }
        finally
        {
            speed = oldSpeed;
            achieved = oldAchieved;
        }
    }

    private static float4x4 KittenMatrix(Kitten k)
    {
        KittenPlacement p = k.Place;
        double t = _clock;
        double3 pos = _camRight * p.Right + _camUp * p.Up + _camFwd * p.Forward;
        pos += _camUp * (p.Bob * Math.Sin(t * 0.7 + k.Phase)) + _camRight * (p.Bob * 0.6 * Math.Sin(t * 0.43 + k.Phase * 1.7));
        // fork: as the film starts the kittens drift off, each its own way, until they are specks
        double away = Tour.KittensAway;
        // up from a game, they slide in from just out of the picture on the right once the camera is there
        if (KittensOff > 0.0)
        {
            Camera cam = Program.GetCamera();
            double edge = p.Forward * Math.Tan(cam.GetFieldOfView() / 2.0) * cam.FramebufferSize.X / (double)Math.Max(cam.FramebufferSize.Y, 1);
            pos += _camRight * (Math.Max(edge - p.Right + 2.5, 4.0) * KittensOff);
        }
        pos += _camFwd * (away * away * 140.0) + _camRight * (away * (10.0 + 14.0 * Math.Sin(k.Phase))) + _camUp * (away * 9.0 * Math.Cos(k.Phase * 2.0));

        // Kitten body axes (KittenEva): +X is where it faces, +Z points down, +Y to its right. Start facing the camera,
        // head up; then the placement's yaw/pitch/roll; then a gentle wobble (so it never turns its back) and a slow
        // roll in the screen plane, which keeps the face in view while it turns head over heels.
        double3 x = -_camFwd, z = -_camUp;
        double3 y = double3.Cross(z, x);
        double wobbleYaw = 22.0 * Math.Sin(t * 0.31 + k.Phase) * k.TumbleAxisCam.Y;
        double wobblePitch = 14.0 * Math.Sin(t * 0.23 + k.Phase * 2.3) + 8.0 * k.TumbleAxisCam.X;
        Rotate(ref x, ref y, ref z, _camUp, p.Yaw + wobbleYaw);
        Rotate(ref x, ref y, ref z, _camRight, p.Pitch + wobblePitch);
        Rotate(ref x, ref y, ref z, _camFwd, p.Roll + p.SpinDegPerSec * t + k.Phase * 30.0);

        doubleQuat body2Ecl = doubleQuat.CreateFromRotationMatrix(new double4x4(
            x.X, x.Y, x.Z, 0.0,
            y.X, y.Y, y.Z, 0.0,
            z.X, z.Y, z.Z, 0.0,
            0.0, 0.0, 0.0, 1.0));
        return float4x4.CreateFromQuaternion(floatQuat.Pack(body2Ecl)) * float4x4.CreateTranslation(float3.Pack(in pos));
    }

    private static void Rotate(ref double3 x, ref double3 y, ref double3 z, double3 axis, double degrees)
    {
        if (degrees == 0)
            return;
        doubleQuat q = doubleQuat.CreateFromAxisAngle(axis, degrees * Math.PI / 180.0);
        x = x.Transform(q);
        y = y.Transform(q);
        z = z.Transform(q);
    }

    // --- HUD -------------------------------------------------------------------------------------------------------
    //
    // While the menu is open KSA runs in its own hidden-UI state (Program.DrawUI = false, what its toggle-UI key does)
    // for whole frames: no menu bar, gauges, labels, windows or orbit lines, and the same for other mods' StarMap GUI
    // hooks. It has to be whole frames: orbit lines are queued in OnPreRender and only cleared when drawn in
    // RenderGame, both gated by DrawUI, so hiding them for the render alone let the queue grow until it overflowed
    // (a crash after ~90 s on the menu). KSA's settings window and popups are drawn by us instead.

    private static bool _restoreUi;

    internal static void HideUi()
    {
        if (Program.DrawUI)
        {
            Program.DrawUI = false;
            _restoreUi = true;
        }
    }

    internal static void RestoreUi()
    {
        if (_restoreUi && !Program.DrawUI)
            Program.DrawUI = true;
        _restoreUi = false;
    }

    private static void AfterDrawFps()
    {
        if (!Program.IsLoaded)
            return;
        Menu.Frame(Program.GetPlayerDeltaTime());
        if (Active && !Program.DrawUI)
        {
            Popup.DrawAll();
            GameSettings.OnDrawUi(Program.GetCamera());
        }
    }
}
