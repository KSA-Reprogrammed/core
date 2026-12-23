// Fork (KSA Reprogrammed): the title screen left alone becomes a film of the system. An idle demo
// scene, smoothly zooming out and going to other planets, cinematic.
//
// The menu's scene is the game itself (the universe loaded and paused, the camera placed by MenuScene), so the film
// is only the camera going places. Left alone for a while (menu.json, TourAfterSeconds; 0 for never), the menu
// fades and the camera draws back from the home world until all of it is in view, the kittens drifting off. Then it
// visits the other worlds, nearest first, each with one of several moves (Moves): an arc round the lit side, a skim
// over the limb, out of the night with the sun coming round the edge, over the pole, drawing away, the world crossing
// the picture. Its name stands at the foot of the screen. Between two worlds the picture goes through black, as they
// are too far apart to fly between and the game needs a moment to bring a world's surface in. The mouse, moved,
// brings the menu back: from the home world by flying back in, from elsewhere through black.
//
// The camera never stops (a shot that stops before its fade looks dead): every move runs at a steady
// pace and keeps going under the black, and the home world keeps drifting once the camera has drawn back.
//
// The same camera answers the hold on QUIT (MenuLook.Quitting): it falls away from the world, faster and faster,
// while black closes in from the top and the foot of the screen.

using Brutal.ImGuiApi;
using Brutal.Logging;
using Brutal.Numerics;
using KSA;

namespace KSAMainMenu;

internal static class Tour
{
    /// Where the camera is to be this frame, in the terms MenuScene places it by.
    internal struct Shot
    {
        public Celestial Body;
        /// Angle at the body from the sun to the camera, how far the camera leans to the north, its height over the
        /// surface in radii, how far below the picture's middle the body sits and how far to its side (degrees).
        public double SunAngleDeg, Tilt, AltitudeRadii, BelowDeg, AsideDeg;
        /// A shot from the ground (MenuScene picks the spot and stands the crew in it): which visit it is, and how
        /// far along it, 0 to 1 and on past.
        public bool Ground;
        public int Stop, Take;
        public double Along;
    }

    /// In one of the Programmes, in place of a move: a shot from the body's ground, of one of these kinds (MenuScene.Takes).
    public const int Vista = -1, Close = -2, Far = -3, Chase = -4, Skim = -5, Crane = -6, Circle = -7, Hero = -8, Dusk = -9, Swim = -10, Jet = -11,
        Land = -12, Sunset = -13, Lander = -14, Aerial = -15, Descent = -16, Ascent = -17, Watch = -18;

    /// The worlds to visit and the move for each, from orbit and from the ground, by the home world they are of; round
    /// any other home, the nearest first.
    internal static readonly Dictionary<string, (string Body, int Move)[]> Programmes = new()
    {
        ["Kerbin"] = new[]
        {
            ("Mun", 0), ("Mun", Descent), ("Mun", Close), ("Minmus", Jet), ("Minmus", Circle), ("Duna", 2), ("Duna", Skim), ("Duna", Dusk), ("Ike", Hero),
            ("Eve", 4), ("Eve", Far), ("Gilly", 1), ("Jool", 5), ("Laythe", Vista), ("Vall", Crane), ("Tylo", Chase),
            ("Dres", Lander), ("Moho", Sunset), ("Eeloo", Ascent), ("Kerbin", Aerial), ("Kerbin", Watch),
        },
    };

    /// A move of the camera round a world: each figure from its first value to its second over a visit, and on past it.
    private readonly record struct Move(double Sun0, double Sun1, double Tilt0, double Tilt1, double Alt0, double Alt1, double Below0, double Below1, double Aside0, double Aside1);

    private static readonly Move[] Moves =
    {
        new(44, 62, 0.14, 0.14, 2.9, 1.9, 2, 2, 9, 9),          // an arc round the lit side, coming closer
        new(70, 98, 0.30, 0.30, 0.46, 0.40, 39, 44, 0, 0),      // low over the limb, the ground running under
        new(154, 126, 0.05, 0.12, 1.7, 1.5, 3, 3, -8, -3),      // out of the night: the sun coming round the edge
        new(34, 58, 1.5, 1.15, 2.3, 1.8, 0, 0, 0, 6),           // over the pole
        new(58, 50, 0.20, 0.26, 0.9, 3.4, 16, 2, 0, -10),       // drawing away
        new(60, 67, -0.2, -0.2, 2.6, 2.4, 4, 4, -22, 20),       // the world crossing the picture
    };

    // How long the draw-back from the home world takes and how long the camera then stays; a visit; the black between.
    // (the ground of a world takes the game longer to bring in than its globe: GroundHold)
    // A visit: a move round a world, or a shot from its ground, which says how long it is (MenuScene.Takes).
    private const double OrbitSeconds = 16;
    internal static double VisitSeconds => OnGround ? MenuScene.Seconds(-1 - _moves![_stop - 1]) : OrbitSeconds;
    private const double PullSeconds = 20, HomeStaySeconds = 7, BlackIn = 0.45, BlackHold = 0.2, BlackOut = 0.6;
    // (short fades between shots; between two shots of one world, quicker still)
    private const double SameIn = 0.25, SameOut = 0.35;
    // the black held while the ground comes in: at least this (a new world; the same one), at most GroundCap
    private const double GroundFloor = 0.5, SameFloor = 0.15, GroundCap = 3.5;
    private const double WideAltitudeRadii = 2.7;

    // -1: no film. 0: the home world, drawing back. From 1: a visit to _stops[_stop - 1].
    internal static int _stop = -1;
    private static int _lap;
    // _drift: seconds of slow travel round the home world, on top of the draw-back, so the picture never stands still.
    internal static double _idle, _time, _black;
    private static double _pull, _drift, _held, _menu = 1, _caption;
    internal static int _cutTo = -2;
    internal static bool _leaving;
    private static bool _returned, _dipSame;
    internal static List<Celestial> _stops = new();
    internal static string _name = "";

    public static bool Running => _stop >= 0;
    private static List<int>? _moves;

    /// How much of the menu shows: 1, and less while the film runs.
    public static float MenuFade => (float)(_menu * _menu * (3 - 2 * _menu));
    /// How far the kittens have drifted off, 0 to 1, and whether they are out of the picture altogether.
    public static double KittensAway => Math.Max(_pull * _pull * (3 - 2 * _pull), MenuLook.Quitting * MenuLook.Quitting);
    public static bool KittensGone => _stop > 0 || _leaving;
    private static bool OnGround => _stop > 0 && _moves != null && _stop <= _moves.Count && _moves[_stop - 1] < 0;

    public static void Reset()
    {
        (_stop, _idle, _pull, _time, _drift, _black, _menu, _cutTo, _leaving, _returned) = (-1, 0, 0, 0, 0, 0, 1, -2, false, false);
    }

    /// <summary>
    /// A frame of the film's bookkeeping, from the menu's own frame. `touched`: the player did something;
    /// `allowed`: the title screen itself is up, nothing over it.
    /// </summary>
    public static void Tick(double dt, bool touched, bool allowed, Celestial? home)
    {
        dt = Math.Clamp(dt, 0, 0.1);
        double after = MenuConfig.Settings.TourAfterSeconds;
        if (touched || !allowed || home == null)
        {
            _idle = 0;
            if (_stop > 0 && !_leaving)
            {
                // far from home: back through black
                _leaving = true;
                _cutTo = -2;
            }
            else if (_stop == 0)
                _stop = -1;   // at home: the camera flies back in by itself (_pull, _drift)
        }
        else if (!Running && !_leaving && after > 0 && (_idle += dt) >= after)
            Begin(home);

        if (_leaving)
        {
            if ((_black += dt / 0.3) >= 1)
            {
                _black = 1;
                Follow(home);
                (_stop, _pull, _drift, _leaving, _held) = (-1, 0, 0, false, 0);
            }
        }
        else if (_cutTo > -2)
        {
            // to another world: black, the cut behind it, a moment for the game to bring the world in, and back
            if (_black < 1)
                _black = Math.Min(1, _black + dt / (SameBody(_stop, _cutTo) ? SameIn : BlackIn));
            else if (_held == 0)
            {
                _dipSame = SameBody(_stop, _cutTo);
                if (!_dipSame)
                    _caption = 0;   // a new world: its name comes in fresh, after the black
                _stop = _cutTo;
                _time = 0;
                if (_stop == 0)
                    (_returned, _drift, _lap) = (true, 0, _lap + 1);
                Celestial? body = _stop == 0 ? home : _stops[_stop - 1];
                Follow(body);
                _name = _stop == 0 ? "" : Name(body);
                _held = 1e-6;
            }
            else if ((_held += dt) >= (OnGround ? (_dipSame ? SameFloor : GroundFloor) : BlackHold) && (!OnGround || _held >= GroundCap || GroundReady(dt)))
                (_cutTo, _held, _readyFor) = (-2, 0, 0);
        }
        else
            _black = Math.Max(0, _black - dt / (Running ? (_dipSame ? SameOut : BlackOut) : 0.6));

        if (Running && !_leaving)
        {
            // the clock of the move runs under the black too: the camera is already on its way when the picture comes
            _time += dt;
            if (_stop == 0)
            {
                _pull = Math.Min(1, _pull + dt / PullSeconds);
                _drift += dt * (_returned ? 1 : Math.Min(1, _time / 5));
                if (_cutTo == -2 && _time >= (_returned ? VisitSeconds : PullSeconds + HomeStaySeconds) && _stops.Count > 0)
                    _cutTo = 1;
            }
            else if (OnGround && _cutTo > -2 && _held > 0)
                _time = 0;   // the ground comes in under the black: the shot starts as the picture does
            else if (_cutTo == -2 && _time >= VisitSeconds)
                _cutTo = _stop < _stops.Count ? _stop + 1 : 0;
        }
        if (!Running)
        {
            _pull = Math.Max(0, _pull - dt / 1.8);
            _drift -= _drift * Math.Min(1, dt * 2.2);
        }
        _menu = Math.Clamp(_menu + dt * (Running ? -1 / 1.6 : 1 / 0.5), 0, 1);
        // (up until the film moves to another world, going down into the black with the picture then, and up through
        // the cuts between shots of the same world)
        bool named = _stop > 0 && !_leaving && (_cutTo == -2
            ? _time > 1.2 || _dipSame
            : _held > 0 ? _dipSame : SameBody(_stop, _cutTo));
        _caption = Math.Clamp(_caption + dt * (named ? 1 / 1.2 : -1 / 0.8), 0, 1);
    }

    internal static void Begin(Celestial home)
    {
        try
        {
            double3 from = home.GetPositionEcl();
            var worlds = new List<Celestial>();
            // a world the game has no picture of yet is a blank ball (Mercury, 2026.11): not one to show
            var all = new List<Celestial>();
            foreach (Celestial c in Universe.CurrentSystem!.All.OfType<Celestial>())
                all.Add(c);
            foreach (Celestial c in all)
                if (c != home && c.MeanRadius >= 150_000 && c.BodyTemplate?.DiffuseReference != null)
                    worlds.Add(c);
            _stops = worlds.OrderBy(c => (c.GetPositionEcl() - from).Length()).Take(16).ToList();
            _moves = null;
            if (Programmes.TryGetValue(home.Id, out var programme))
            {
                // a programme names its worlds: the small ones and the home world too
                var chosen = programme.Select(p => (Body: all.FirstOrDefault(c => c.Id == p.Body), p.Move)).Where(p => p.Body != null).ToList();
                // (a world in another's shadow has no day to stand in: Vall behind Jool)
                chosen.RemoveAll(p => p.Move < 0 && MenuScene.Eclipsed(p.Body!));
                (_stops, _moves) = (chosen.Select(p => p.Body!).ToList(), chosen.Select(p => p.Move).ToList());
            }
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] the film's worlds: {ex.Message}");
            _stops = new List<Celestial>();
        }
        (_stop, _time, _cutTo, _returned) = (0, 0, -2, false);
    }

    private static bool SameBody(int a, int b) =>
        a > 0 && b > 0 && a <= _stops.Count && b <= _stops.Count && _stops[a - 1] == _stops[b - 1];

    // The ground in: the near world's streamed maps at the detail wanted, none on the way, and its ground clutter
    // made, for a quarter of a second (as the tour scenario of the campaign mod waits for them).
    private static double _readyFor;

    private static bool GroundReady(double dt)
    {
        bool ready;
        try
        {
            var renderer = Program.GetPlanetRenderer();
            ready = renderer == null || Program.GetNearbyCelestial() is not Celestial body
                || (StreamerIdle(renderer.TextureStreamer, body) && ClutterIdle(renderer.GroundClutterRenderer, body));
        }
        catch (Exception)
        {
            ready = true;   // a signal this build no longer has: the floor and the cap decide
        }
        _readyFor = ready ? _readyFor + dt : 0;
        return _readyFor >= 0.25;
    }

    private static bool StreamerIdle(object? streamer, Celestial body)
    {
        if (streamer == null || HarmonyLib.AccessTools.Field(streamer.GetType(), "_entries")?.GetValue(streamer) is not System.Collections.IDictionary entries || !entries.Contains(body))
            return true;
        object entry = entries[body]!;
        foreach (string name in new[] { "Height", "Diffuse", "Normal" })
        {
            object? map = HarmonyLib.AccessTools.Field(entry.GetType(), name)?.GetValue(entry);
            if (map == null)
                continue;
            Type type = map.GetType();
            if (HarmonyLib.AccessTools.Field(type, "InFlight")?.GetValue(map) != null)
                return false;
            bool blocked = HarmonyLib.AccessTools.Field(type, "BlockedByBudget")?.GetValue(map) is true;
            if (!blocked && HarmonyLib.AccessTools.Field(type, "ResidentBaseMip")?.GetValue(map) is int resident
                && HarmonyLib.AccessTools.Field(type, "TargetMip")?.GetValue(map) is int target && resident > target)
                return false;
        }
        return true;
    }

    private static bool ClutterIdle(GroundClutterRenderer? clutter, Celestial body)
    {
        if (clutter == null || !clutter.PlanetEcotypeRenderData.TryGetValue(body.Hash, out var ecotypes))
            return true;
        var pending = HarmonyLib.AccessTools.Field(typeof(ClutterEcotypeRenderData), "_cellsPendingRegeneration");
        foreach (var ecotype in ecotypes)
        {
            if (ecotype == null)
                continue;
            if (pending?.GetValue(ecotype) is System.Collections.ICollection { Count: > 0 })
                return false;
            foreach (var cells in ecotype.CellsToRegenerate)
                if (cells.Count > 0)
                    return false;
            // (cells not made yet: their rocks' shadows flash black on the ground meanwhile)
            foreach (var cells in ecotype.CellsToGenerate)
                if (cells.Count > 0)
                    return false;
        }
        return true;
    }

    private static string Name(Celestial? body)
    {
        try
        {
            return (body?.Id ?? "").ToUpperInvariant();
        }
        catch
        {
            return "";
        }
    }

    private static void Follow(Celestial? body)
    {
        try
        {
            // (not again for a world already followed: SetFollow puts the camera two and a half radii out for a moment,
            // and the ground is then built anew, holes flashing in it for seconds on a small world)
            if (body != null && Program.GetCamera().Following != body)
                Program.GetCamera().SetFollow(body, tidalLocking: false, changeControl: false, alert: false);
        }
        catch (Exception ex)
        {
            DefaultCategory.Log.Warning($"[KSAMainMenu] the film's camera: {ex.Message}");
        }
    }

    /// Where the camera is to be now. `clock`: seconds the menu has been up, for the slow drift round the home world.
    public static Shot Now(Celestial home, MenuSettings s, double clock)
    {
        if (_stop > 0 && _stop <= _stops.Count)
        {
            // a visit: one of the moves, the next world another, mirrored every other time; at a steady pace, and on
            // past its end while the black comes
            Celestial body = _stops[_stop - 1];
            if (OnGround)
                return new Shot { Body = body, Ground = true, Take = -1 - _moves![_stop - 1], Stop = _stop + 1000 * _lap, Along = _time / VisitSeconds };
            Move m =Moves[(_moves != null ? _moves[_stop - 1] : _stop - 1 + _lap * 5) % Moves.Length];
            double along = _time / VisitSeconds;
            int turn = (_stop + _lap) % 2 == 0 ? 1 : -1;
            double altitude = Math.Exp(Math.Log(m.Alt0) + (Math.Log(m.Alt1) - Math.Log(m.Alt0)) * along);
            // a giant fills the picture from further out (its rings and moons with it)
            if (body.MeanRadius > 20_000_000 && altitude > 1)
                altitude *= 1.45;
            return new Shot
            {
                Body = body,
                SunAngleDeg = turn * (m.Sun0 + (m.Sun1 - m.Sun0) * along),
                Tilt = m.Tilt0 + (m.Tilt1 - m.Tilt0) * along,
                AltitudeRadii = altitude,
                BelowDeg = m.Below0 + (m.Below1 - m.Below0) * along,
                AsideDeg = turn * (m.Aside0 + (m.Aside1 - m.Aside0) * along),
            };
        }
        // the home world: as the menu has it, drawn back from there as the film starts and then drifting on round it;
        // and falling away under the hold on QUIT
        double e = _pull * _pull * (3 - 2 * _pull), quit = MenuLook.Quitting * MenuLook.Quitting;
        double wide = Math.Exp(Math.Log(Math.Max(s.AltitudeRadii, 0.01)) * (1 - e) + Math.Log(WideAltitudeRadii) * e);
        return new Shot
        {
            Body = home,
            SunAngleDeg = s.SunAngleDeg + s.DriftDegPerMin * clock / 60.0 - 14 * e - 0.5 * _drift,
            Tilt = 0.25 - 0.1 * e + 0.004 * _drift,
            AltitudeRadii = wide * Math.Exp(0.007 * _drift + 1.5 * quit),
            BelowDeg = (s.PlanetBelowDeg * (1 - e) + 3 * e) * (1 - 0.55 * quit),
            AsideDeg = -7 * e,
        };
    }

    /// The black between two worlds, the name of the one in view, and the black that closes on a hold on QUIT; under
    /// everything else the menu draws.
    public static void Draw(ImDrawListPtr dl, ImGuiViewportPtr vp, float u)
    {
        // the whole screen: the window's own clip leaves its border out, a line of stars at the top and the foot
        float2 min = vp.Pos, max = vp.Pos + vp.Size;
        dl.PushClipRect(in min, in max, false);
        // the name first: the black between shots covers it as it covers the picture; it stays open (line and all)
        // from one shot of a world to the next of the same world, and closes only when the film moves to another
        if (_caption > 0 && _name.Length > 0)
        {
            float a = (float)(_caption * _caption * (3 - 2 * _caption));
            var at = new float2(vp.Pos.X + 70f * u, vp.Pos.Y + vp.Size.Y - 150f * u);
            Logo.PushTitleFont(64f * u);
            float2 size = ImGui.CalcTextSize(_name);
            // a shade behind the name, for when the world itself is under it (a low pass over a lit limb)
            uint shade = ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, 0.5f * a)), clear = ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, 0f));
            dl.AddRectFilledMultiColor(new float2(min.X, at.Y - 26f * u), new float2(at.X + size.X + 380f * u, at.Y + size.Y + 34f * u), shade, clear, clear, shade);
            dl.AddText(at + new float2(0f, 3f * u), ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, 0.6f * a)), _name);
            dl.AddText(at, ImGui.ColorConvertFloat4ToU32(new float4(1f, 1f, 1f, 0.92f * a)), _name);
            ImGui.PopFont();
            // the logo's flare under the name, growing out as the name comes
            float y = at.Y + size.Y + 8f * u, reach = (size.X + 260f * u) * a;
            uint amber = ImGui.ColorConvertFloat4ToU32(new float4(MenuLook.Amber.X, MenuLook.Amber.Y, MenuLook.Amber.Z, a));
            uint none = ImGui.ColorConvertFloat4ToU32(new float4(MenuLook.Amber.X, MenuLook.Amber.Y, MenuLook.Amber.Z, 0f));
            dl.AddRectFilledMultiColor(new float2(at.X - 30f * u, y - 1f * u), new float2(at.X + reach, y + 1f * u), amber, none, none, amber);
        }
        if (_black > 0)
        {
            double b = _black * _black * (3 - 2 * _black);
            dl.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, (float)b)));
        }
        float q = MenuLook.Quitting;
        if (q > 0f)
        {
            // dusk over the whole picture, and two shutters that meet in the middle, a red line on the edge of each
            float e = q * q * (3f - 2f * q), bar = vp.Size.Y / 2f * e;
            dl.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(new float4(0f, 0f, 0f, 0.5f * q)));
            dl.AddRectFilled(min, new float2(max.X, min.Y + bar), 0xFF000000);
            dl.AddRectFilled(new float2(min.X, max.Y - bar), max, 0xFF000000);
            uint edge = ImGui.ColorConvertFloat4ToU32(new float4(MenuLook.Red.X, MenuLook.Red.Y, MenuLook.Red.Z, 0.8f * MathF.Min(1f, q * 4f) * (1f - e)));
            dl.AddRectFilled(new float2(min.X, min.Y + bar - 1.5f * u), new float2(max.X, min.Y + bar), edge);
            dl.AddRectFilled(new float2(min.X, max.Y - bar), new float2(max.X, max.Y - bar + 1.5f * u), edge);
        }
        dl.PopClipRect();
    }
}
