using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Ksa.Milestones;
using Campaign.Ksa.UI;
using Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Flight;

/// <summary>
/// KSP1's flight UI, laid out as the export read it from the player's KSP (the whole flight screen at any width, its
/// rows, meshes.json) and drawn over KSA's flight in KSP's or ZTheme's pictures: the navball (KSP's sphere
/// and markers turned with the vehicle, heading, speed and its mode, SAS and RCS, SAS modes, throttle and G needles,
/// tucked away by its tab), the altimeter (tumbler drums, ASL/AGL, vertical speed; its abort plate and its slide with
/// Recover / Space Center keys out on hover), the clock (MET/UT, time warp out on hover), the staging stack (KSA's
/// sequences left, as KSP's stage groups and icons, the stage tumbler), the crew portraits (EVA/IVA out on hover), the
/// app launcher with Resources (out on hover) and Messages, and part action windows. Map view folds
/// what KSP folds there (altimeter, crew, staging); the abort key flips the Abort action group. Not here: the action
/// groups' flight editor, docking and maneuver modes, alarm clock.
/// </summary>
internal sealed class FlightKspSkin(KspTheme theme, string folder) : ILook
{
    /// <summary>What layout.json says of a node beyond what KspLayout reads.</summary>
    private sealed class Extra
    {
        internal bool Off;
        internal float2 Pivot = new(0.5f, 0.5f);
        internal float2 Hover;
        internal float Sharpness;
        internal Dictionary<string, float2>? Slide;
        internal string? Mesh, Texture, Pointer;
        internal float MeshScale = 1;
        internal float4 Turn = new(0, 0, 0, 1);
        internal float2 UvScale = new(1, 1), UvOffset;
        /// <summary>A rotating gauge: min, max value, min, max angle, responsiveness, log base.</summary>
        internal float[]? Gauge;
        /// <summary>A sliding gauge: min, max value, its pointer's move from where it is laid at min (x, y) and at max (x, y), sharpness, log base, exponent.</summary>
        internal float[]? Linear;
        /// <summary>A sized window's piece: how far it moves and grows down per pixel the window grows.</summary>
        internal float2 Grow;
        /// <summary>A Slider's fill (laid full): its direction (Unity's Slider.Direction, -1 for none) and its area's span.</summary>
        internal float2 Bar = new(-1, 0);
        /// <summary>Where Grow and Bar start from: the rect as laid.</summary>
        internal (float X, float Y, float W, float H) Laid;
    }

    private const float VectorScale = 112, VectorCutoff = 2, VectorThreshold = 0.1f, Slide = 0.33f;
    // KSP's time warp rates in flight (on rails), a warp arrow each.
    private static readonly double[] Rates = [1, 5, 10, 50, 100, 1000, 10000, 100000];
    private static readonly string[] Modes = ["Stability", "Prograde", "Retrograde", "Normal", "AntiNormal", "Radial", "AntiRadial", "Target", "AntiTarget", "Maneuver"];
    private static readonly FlightComputerAttitudeTrackTarget[] Tracks = [FlightComputerAttitudeTrackTarget.None, FlightComputerAttitudeTrackTarget.Prograde,
        FlightComputerAttitudeTrackTarget.Retrograde, FlightComputerAttitudeTrackTarget.Normal, FlightComputerAttitudeTrackTarget.AntiNormal,
        FlightComputerAttitudeTrackTarget.RadialOut, FlightComputerAttitudeTrackTarget.RadialIn, FlightComputerAttitudeTrackTarget.Toward,
        FlightComputerAttitudeTrackTarget.Away, FlightComputerAttitudeTrackTarget.PositiveDv];

    public string Name => theme.Name;
    private string Own => theme.In(folder);

    private KspLayout? layout;
    private bool loaded;
    private Extra[] extra = [];
    private Dictionary<string, KspMesh> meshes = new();
    private readonly Dictionary<string, int> index = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Parent, string Name), int> under = new();
    private float laidW = -1, laidH = -1;

    // Per frame: what the drawing pass changes on a node (its subtree moved, turned, its words, picture, ink, shown).
    private float2[] shift = [];
    private float[] angle = [];
    private string?[] say = [], pic = [];
    private uint[] ink = [];
    private bool[] show = [], hide = [];
    // Kept between frames: panels' slides, hover slides, gauges' pointers (how far along, 0 to 1), the drums' digits and
    // what each has left to roll, the number each row of drums shows.
    private readonly Dictionary<int, float2> slid = new();
    private readonly Dictionary<int, KspSlide> hovers = new();
    private readonly Dictionary<int, float> needles = new();
    private readonly Dictionary<int, (long Digit, double Left)> drums = new();
    private readonly Dictionary<int, long> numbers = new();
    private static readonly string[] DrumNames = ["TumblerDigits", "TumblerTens", "TumblerHundreds", "TumblerThousands", "TumblerTenThousands", "TumblerHundredThousands"];
    /// <summary>The telemetry row's pictures, by the keys the export gives them.</summary>
    private Dictionary<string, string> telemetry = new(StringComparer.Ordinal);
    private bool sinking;

    // KSP's staging input: the parts lit from the stack (hovered, chosen, dragged), the icon chosen, what is being
    // dragged, and where things were drawn this frame to drop onto.
    private readonly HashSet<Part> lit = new(ReferenceEqualityComparer.Instance);
    internal Part? chosen;
    private Part? hoveredIcon, draggedPart;
    private Sequence? draggedFrom, draggedStage;
    private readonly List<(Sequence Stage, int Index, float Top, float Bottom)> stageAreas = new();
    private readonly List<(Part Part, Sequence Stage, float X, float Y)> iconAreas = new();
    private readonly Dictionary<string, double> lastAmounts = new(StringComparer.Ordinal);
    private readonly FlightData data = new();
    private FlightData.SpeedMode speedMode = FlightData.SpeedMode.Surface;
    private bool navballOut, showUt, agl, mapLast;
    private string tip = "";
    private int resourcesOpen = -1;
    internal bool resourcesPinned;
    private readonly List<(Part Part, Vehicle Owner, float2 At, bool Pinned, float Scroll)> windows = new();
    /// <summary>The altimeter's drawer brought down from the screen's top edge.</summary>
    private bool altimeterOut;

    private KspLayout? Layout
    {
        get
        {
            if (!loaded)
            {
                loaded = true;
                layout = KspLayout.Load(Path.Combine(Own, "layout.json"));
                if (layout != null) Prepare(layout);
            }
            return layout;
        }
    }

    public bool Ready => Layout != null;

    private (ImTextureRef, float, float)? Sprite(string name) => ImageTexture.Of(Path.Combine(Own, name + ".png")) is { } p ? (p.Handle, p.Width, p.Height) : null;

    private void Prepare(KspLayout l)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Own, "layout.json")));
        var list = new List<Extra>();
        foreach (var e in doc.RootElement.GetProperty("Nodes").EnumerateArray())
        {
            var x = new Extra { Off = e.TryGetProperty("Off", out _) };
            if (e.TryGetProperty("Pivot", out var pivot)) x.Pivot = F2(pivot);
            if (e.TryGetProperty("Hover", out var hover)) (x.Hover, x.Sharpness) = (F2(hover), hover[2].GetSingle());
            if (e.TryGetProperty("Slide", out var s)) x.Slide = s.EnumerateObject().ToDictionary(k => k.Name, k => F2(k.Value));
            if (e.TryGetProperty("Mesh", out var mesh))
            {
                x.Mesh = mesh.GetString();
                x.Texture = e.GetProperty("Texture").GetString();
                x.MeshScale = e.GetProperty("MeshScale").GetSingle();
                var t = e.GetProperty("Turn");
                x.Turn = new float4(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle(), t[3].GetSingle());
                (x.UvScale, x.UvOffset) = (F2(e.GetProperty("UvScale")), F2(e.GetProperty("UvOffset")));
            }
            if (e.TryGetProperty("Gauge", out var g))
                (x.Pointer, x.Gauge) = (g.GetProperty("Pointer").GetString(), new[] { "minValue", "maxValue", "minRot", "maxRot", "responsiveness", "logarithmic" }.Select(k => g.GetProperty(k).GetSingle()).ToArray());
            if (e.TryGetProperty("Linear", out var lin))
            {
                float2 lo = F2(lin.GetProperty("min")), hi = F2(lin.GetProperty("max"));
                x.Pointer = lin.GetProperty("Pointer").GetString();
                x.Linear = [lin.GetProperty("minValue").GetSingle(), lin.GetProperty("maxValue").GetSingle(), lo.X, lo.Y, hi.X, hi.Y,
                    lin.GetProperty("sharpness").GetSingle(), lin.GetProperty("logarithmic").GetSingle(), lin.GetProperty("exponential").GetSingle()];
            }
            if (e.TryGetProperty("Grow", out var grow)) x.Grow = F2(grow);
            if (e.TryGetProperty("Bar", out var bar)) x.Bar = F2(bar);
            var r = l.Nodes[list.Count];
            x.Laid = (r.X, r.Y, r.W, r.H);
            list.Add(x);
        }
        extra = [.. list];
        if (doc.RootElement.TryGetProperty("Telemetry", out var pictures))
            telemetry = pictures.EnumerateObject().Where(k => k.Value.ValueKind == JsonValueKind.String).ToDictionary(k => k.Name, k => k.Value.GetString()!, StringComparer.Ordinal);
        int n = l.Nodes.Length;
        (shift, angle, say, pic, ink, show, hide) = (new float2[n], new float[n], new string?[n], new string?[n], new uint[n], new bool[n], new bool[n]);
        meshes = KspMesh.Load(Path.Combine(Own, "meshes.json"));
    }

    private static float2 F2(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle());

    /// <summary>A node's index by its path's end (once looked up, kept); -1 when the layout has none.</summary>
    private int I(string path)
    {
        if (!index.TryGetValue(path, out int i))
        {
            try { i = layout!.Find(path); }
            catch (KeyNotFoundException) { i = -1; }
            index[path] = i;
        }
        return i;
    }

    private int Under(int parent, string name)
    {
        var key = (parent, name);
        if (!under.TryGetValue(key, out int i))
        {
            try { i = layout!.Find(name, parent, layout.Nodes[parent].End); }
            catch (KeyNotFoundException) { i = -1; }
            under[key] = i;
        }
        return i;
    }

    private string Word(string key) => layout!.Words.GetValueOrDefault(key, key);

    private uint Colour(string key, uint fallback) => KspTheme.Colour(Own, key, fallback);

    private readonly record struct Frame(float2 Origin, float Unit, float FontRatio);

    private delegate void Fill(Paint p);

    /// <summary>One frame of the flight UI; false when not in flight (nothing drawn).</summary>
    internal bool Draw()
    {
        if (Layout is not { } l || FlightData.Read(data, speedMode) is not { } d) return false;
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        float width = view.Size.X / unit, height = view.Size.Y / unit;
        if (width != laidW || height != laidH)
        {
            l.Resize(width, height);
            (laidW, laidH) = (width, height);
        }
        float dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0, 0.1f);
        var frame = new Frame(view.Pos, unit, Sheet.FontRatio());
        Array.Clear(shift); Array.Clear(angle); Array.Clear(say); Array.Clear(pic); Array.Clear(ink); Array.Clear(show); Array.Clear(hide);
        tip = "";
        bool map = Program.GetCameraMode() == CameraMode.Map;
        AutoSpeedMode(d);
        // Map view folds the altimeter, the crew and the staging panel.
        Panel("TopFrame", map ? "Out" : "In", dt);
        Panel("CrewFrame", map ? "Out" : "In", dt);
        Panel("UIModeSelector", map ? "Map" : "Staging", dt);
        Panel("UIModeStage", map ? "Out" : "In", dt);
        Panel("NavballFrame", navballOut ? "Out" : "In", dt);
        mapLast = map;
        ImFontPtr? face = Paint.Face;
        Paint.Face = Faces.KspNoto;
        try
        {
            Region(frame, "##FlightKspTime", "Canvas/TimeFrame", p => Time(p, d, dt));
            if (!map) Region(frame, "##FlightKspTop", "Canvas/TopFrame", p => Top(p, d, dt));
            Region(frame, "##FlightKspNavball", "Canvas/NavballFrame", p => Navball(p, d, dt));
            Region(frame, "##FlightKspModes", "Canvas/UIModeFrame", p => Stages(p, d, dt, map));
            if (!map) Region(frame, "##FlightKspCrew", "Canvas/CrewFrame", p => Crew(p, d));
            Apps(frame, d, width, dt);
            Windows(frame, d, width, height);
            var over = new Paint(ImGui.GetForegroundDrawList(), frame.Origin, frame.Unit, frame.FontRatio);
            KspWidgets.Tip(over, Sprite, tip, width);
        }
        finally { Paint.Face = face; }
        return true;
    }

    // As in KSP: surface below 0.055 of the body's radius, orbit above 0.06 (target kept).
    private void AutoSpeedMode(FlightData d)
    {
        double radius = d.Vehicle.Parent.MeanRadius;
        if (speedMode == FlightData.SpeedMode.Surface && d.Altitude > radius * 0.06) speedMode = FlightData.SpeedMode.Orbit;
        else if (speedMode == FlightData.SpeedMode.Orbit && d.Altitude < radius * 0.055) speedMode = FlightData.SpeedMode.Surface;
        if (speedMode == FlightData.SpeedMode.Target && !d.HasTarget) speedMode = FlightData.SpeedMode.Orbit;
    }

    /// <summary>A panel moved to one of its places (KSP's 0.33 s ease); its subtree drawn there.</summary>
    private void Panel(string name, string state, float dt)
    {
        int i = I(name);
        if (i < 0 || extra[i].Slide is not { } states || !states.TryGetValue(state, out float2 to)) return;
        float2 at = slid.GetValueOrDefault(i, to);
        float2 left = to - at;
        float step = dt / Slide * 4;
        at = left.X * left.X + left.Y * left.Y < 0.01f ? to : at + left * MathF.Min(1, step);
        slid[i] = at;
    }

    private float2 Moved(int i) => slid.GetValueOrDefault(i) + shift[i];

    /// <summary>A hover slide stepped with whether the pointer is on its node; true while it is out.</summary>
    private bool HoverSlide(Paint p, int i, float2 offset, float dt, bool held = false)
    {
        if (i < 0 || extra[i].Sharpness <= 0) return false;
        if (!hovers.TryGetValue(i, out var slide)) hovers[i] = slide = new KspSlide(default, extra[i].Hover, extra[i].Sharpness);
        var n = layout!.Nodes[i];
        float2 at = offset + slide.At;
        bool over = Inside(p, at.X + n.X, at.Y + n.Y, n.W, n.H);
        shift[i] += slide.Step(over || held, dt);
        return slide.Open;
    }

    private static bool Inside(Paint p, float x, float y, float w, float h) => p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;

    /// <summary>A window over one of KSP's frames only (the world keeps the rest of the pointer); drawn in KSP's pixels.</summary>
    private void Region(Frame f, string id, string root, Fill fill)
    {
        int i = I(root);
        if (i < 0) return;
        var (x, y, w, h) = Bounds(i, slid.GetValueOrDefault(i));
        if (w <= 0 || h <= 0) return;
        Window(f, id, x, y, w, h, fill);
    }

    private static void Window(Frame f, string id, float x, float y, float w, float h, Fill fill)
    {
        using var sheet = new Sheet(id, f.Origin + new float2(x, y) * f.Unit, new float2(w, h) * f.Unit, f.Unit,
            Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus);
        if (sheet.Open) fill(new Paint(ImGui.GetWindowDrawList(), f.Origin, f.Unit, f.FontRatio));
    }

    /// <summary>
    /// The box round a node's drawn pieces (off ones left out), moved by an offset, each piece where its panels and
    /// hover slides have it now: a drawer out stays inside its window (and under the pointer).
    /// </summary>
    private (float X, float Y, float W, float H) Bounds(int from, float2 offset)
    {
        var l = layout!;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        var ends = new Stack<(int End, float2 Off)>();
        float2 off = default;
        for (int i = from; i < l.Nodes[from].End; i++)
        {
            while (ends.Count > 0 && ends.Peek().End <= i) off = ends.Pop().Off;
            var n = l.Nodes[i];
            if (extra[i].Off) { i = n.End - 1; continue; }
            float2 here = i == from ? off : off + slid.GetValueOrDefault(i) + (hovers.TryGetValue(i, out var hover) ? hover.At : default);
            if (n.End > i + 1)
            {
                ends.Push((n.End, off));
                off = here;
            }
            float r = extra[i].Mesh != null ? extra[i].MeshScale * (extra[i].Mesh == "Sphere01" ? 0.05f : 0.5f) : 0;
            if (n.W <= 0 && n.H <= 0 && r == 0) continue;
            (x0, y0) = (MathF.Min(x0, n.X + here.X - r), MathF.Min(y0, n.Y + here.Y - r));
            (x1, y1) = (MathF.Max(x1, n.X + here.X + n.W + r), MathF.Max(y1, n.Y + here.Y + n.H + r));
        }
        return x0 > x1 ? (0, 0, 0, 0) : (x0 + offset.X, y0 + offset.Y, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// The nodes from one index to another, as KspLayout draws them, with this frame's changes: a node's subtree moved
    /// (panels, slides, linear needles), turned about its pivot (round needles), meshes drawn in place, other words,
    /// pictures or ink, off nodes shown when asked, any node hidden.
    /// </summary>
    private void Tree(Paint p, int from, int to, float2 at, Action<Paint, int, float2>? custom = null)
    {
        var l = layout!;
        int clips = 0;
        var ends = new Stack<int>();
        for (int i = from; i < to; i++)
        {
            for (; ends.Count > 0 && ends.Peek() <= i; ends.Pop(), clips--) p.Unclip();
            var n = l.Nodes[i];
            if (hide[i] || extra[i].Off && !show[i]) { i = n.End - 1; continue; }
            float2 moved = Moved(i);
            if (i != from && (moved.X != 0 || moved.Y != 0 || angle[i] != 0))
            {
                // Its whole subtree elsewhere: drawn by itself from here (this node first, then the rest).
                Tree(p, i, n.End, at, custom);
                i = n.End - 1;
                continue;
            }
            float2 here = i == from ? at + moved : at;
            if (i == from) at = here;
            if (angle[i] != 0)
            {
                Turned(p, i, here);
                i = n.End - 1;
                continue;
            }
            if (custom != null && extra[i].Mesh != null) custom(p, i, here);
            else One(p, i, here);
            if (!n.Clip) continue;
            p.Clip(here.X + n.X, here.Y + n.Y, n.W, n.H);
            ends.Push(n.End);
            clips++;
        }
        for (; clips > 0; clips--) p.Unclip();
    }

    private void One(Paint p, int i, float2 at)
    {
        var l = layout!;
        var n = l.Nodes[i];
        string? text = say[i];
        if (n.Wrap && n.W < n.Size * 0.5f && (text ?? n.Text) is { Length: > 1 } word && !word.Contains('\n'))
            text = string.Join('\n', word.ToCharArray());
        if (ink[i] != 0 && (text ?? n.Text) is not { Length: > 0 } && (pic[i] ?? n.Picture) is { } tinted)
        {
            l.Picture(p, Sprite, tinted, at.X + n.X, at.Y + n.Y, n.W, n.H, ink[i], n.Sliced, n.Scale);
            return;
        }
        if (ink[i] != 0 && (text ?? n.Text) is { Length: > 0 } words)
        {
            if ((pic[i] ?? n.Picture) is { } picture) l.Picture(p, Sprite, picture, at.X + n.X, at.Y + n.Y, n.W, n.H, n.Tint, n.Sliced, n.Scale);
            uint kept = n.Ink;
            n.Ink = ink[i];
            KspLayout.Say(p, Sprite, n, at.X + n.X, at.Y + n.Y, n.W, n.H, words);
            n.Ink = kept;
            return;
        }
        l.One(p, Sprite, n, at.X, at.Y, text, pic[i]);
    }

    /// <summary>A node and all under it turned about its pivot (a rotating gauge's pointer); pictures only.</summary>
    private void Turned(Paint p, int from, float2 at)
    {
        var l = layout!;
        var root = l.Nodes[from];
        float cx = at.X + root.X + extra[from].Pivot.X * root.W, cy = at.Y + root.Y + extra[from].Pivot.Y * root.H;
        // Unity's angle is anticlockwise on the screen; here y goes down.
        float a = angle[from] * MathF.PI / 180, c = MathF.Cos(a), s = MathF.Sin(a);
        for (int i = from; i < root.End; i++)
        {
            var n = l.Nodes[i];
            if ((pic[i] ?? n.Picture) is not { } name || Sprite(name) is not { } sprite) continue;
            float x = at.X + n.X, y = at.Y + n.Y;
            float2 p1 = p.Pixel(cx + (x - cx) * c + (y - cy) * s, cy - (x - cx) * s + (y - cy) * c);
            float2 p2 = p.Pixel(cx + (x + n.W - cx) * c + (y - cy) * s, cy - (x + n.W - cx) * s + (y - cy) * c);
            float2 p3 = p.Pixel(cx + (x + n.W - cx) * c + (y + n.H - cy) * s, cy - (x + n.W - cx) * s + (y + n.H - cy) * c);
            float2 p4 = p.Pixel(cx + (x - cx) * c + (y + n.H - cy) * s, cy - (x - cx) * s + (y + n.H - cy) * c);
            p.List.AddImageQuad(sprite.Item1, in p1, in p2, in p3, in p4, new float2(0, 0), new float2(1, 0), new float2(1, 1), new float2(0, 1), n.Tint);
        }
    }

    /// <summary>A round gauge: its needle turned to a value.</summary>
    private void Needle(string name, double value, float dt)
    {
        int i = I(name);
        if (i < 0 || extra[i].Gauge is not [var least, var most, var from, var to, var speed, var log]) return;
        int pointer = Under(i, extra[i].Pointer ?? "") is var under && under >= 0 ? under : i;
        angle[pointer] = from + (to - from) * Share(pointer, Scaled((float)value, log), Scaled(least, log), Scaled(most, log), speed, dt);
    }

    /// <summary>A sliding gauge: its pointer moved between its two places by a value.</summary>
    private void Slider(string name, double value, float dt)
    {
        int i = I(name);
        if (i < 0 || extra[i].Linear is not [var least, var most, var x0, var y0, var x1, var y1, var speed, var log, var power]) return;
        int pointer = extra[i].Pointer == layout!.Nodes[i].Name ? i : Under(i, extra[i].Pointer ?? "");
        if (pointer < 0) return;
        float share = Share(pointer, Scaled((float)value, log, power), least, most, speed, dt);
        shift[pointer] += new float2(x0 + (x1 - x0) * share, y0 + (y1 - y0) * share);
    }

    /// <summary>A value on a gauge's scale, the same either side of 0: its logarithm (0 up to 1), a power of it, or as it is.</summary>
    private static float Scaled(float value, float log, float power = 0)
    {
        float size = MathF.Abs(value);
        if (log != 0) size = size > 1 ? MathF.Log(size, log) : 0;
        else if (power != 0) size = MathF.Pow(size, power);
        return MathF.CopySign(size, value);
    }

    /// <summary>How far along its scale a gauge's pointer is, 0 to 1, eased towards a value.</summary>
    private float Share(int pointer, float value, float least, float most, float speed, float dt)
    {
        float goal = most == least ? 0 : Math.Clamp((value - least) / (most - least), 0, 1), now = needles.GetValueOrDefault(pointer, goal);
        return needles[pointer] = now + (goal - now) * MathF.Min(1, speed * dt);
    }

    // ---- The clock: MET or UT, the time warp out on hover --------------------------------------------------------

    private void Time(Paint p, FlightData d, float dt)
    {
        int frame = I("Canvas/TimeFrame");
        float2 at = slid.GetValueOrDefault(frame);
        int quadrant = I("TimeQuadrant");
        // The time warp keys: out while time runs faster, else on hover.
        bool open = HoverSlide(p, quadrant, at, dt, Universe.GetSimulationSpeed() > Rates[0] * 1.001);
        int warp = I("TimeQuadrant/TimeWarp");
        if (warp >= 0) show[warp] = open;
        int label = I("TimeQuadrant/Label_Warp");
        if (label >= 0) show[label] = open;
        double now = Universe.GetElapsedSeconds();
        int text = I("TimeQuadrant/TextTime");
        if (text >= 0)
        {
            say[text] = showUt ? CompactDate(now) : Word("T+") + " " + Stamp(now - d.Vehicle.LaunchGameTime.Seconds());
            ink[text] = Colour("METDisplayColorGreen", Paint.Rgb(0x00FF00));
        }
        int button = I("TimeQuadrant/METButton");
        if (button >= 0 && Under(button, "Text") is var bt && bt >= 0) say[bt] = Word(showUt ? "UT" : "MET");
        // The time warp arrows: a click sets an arrow's rate.
        double rate = Universe.GetSimulationSpeed();
        int level = 0;
        for (int k = 0; k < Rates.Length; k++) if (rate >= Rates[k] * 0.999) level = k;
        Telemetry(d);
        Tree(p, frame, layout!.Nodes[frame].End, default);
        if (button >= 0 && Click(p, "##met", button)) showUt = !showUt;
        if (open && warp >= 0)
            for (int k = 0; k < Rates.Length; k++)
                if (Under(warp, "Warp" + k) is var w && w >= 0)
                {
                    if (Click(p, "##warp" + k, w)) Universe.SetSimulationSpeed(Rates[k]);
                    if (Hovered) tip = layout.Nodes[w].Tip ?? "";
                }
        _ = level;
    }

    /// <summary>
    /// The telemetry row: who flies it (a kerbal, or a probe lit by its link), the signal's bars, its way (up: home is
    /// reached), the first hop when a relay carries it and the last (home); none without the career's links. A hidden
    /// icon closes the row up and the plate fits what is left. The CommNet view key shows in map view only.
    /// </summary>
    private void Telemetry(FlightData d)
    {
        var l = layout!;
        int plate = I("Telemetry/Background_Lg");
        if (plate < 0 || telemetry.Count == 0) return;
        bool known = CampaignRuntime.State is not null;
        var (strength, relay) = CampaignRuntime.State is not null ? Relays.Status(d.Vehicle) : (0, false);
        bool crewed = false;
        foreach (var seat in d.Vehicle.Crew) crewed |= seat.AssignedKittenHash != KeyHash.Zero;
        bool linked = strength > 0, map = Program.GetCameraMode() == CameraMode.Map;
        var icons = new (string Name, string? Key)[]
        {
            ("ControlIcon", !known ? null : crewed ? "CK3" : linked ? "CP3" : "CP1"),
            ("SignalIcon", !known ? null : strength > 0.75 ? "SS4" : strength > 0.5 ? "SS3" : strength > 0.25 ? "SS2" : linked ? "SS1" : "SS0"),
            ("FirstHopIcon", known && linked && relay ? "EP0" : null),
            ("ArrowIcon", !known ? null : linked ? "AUP" : "NOSIG"),
            ("LastHopIcon", !known ? null : linked ? "EP2" : "NOEP"),
            ("CommNetVisualisation", map ? "" : null),
        };
        var pn = l.Nodes[plate];
        float[] pad = pn.Rows ?? [0, 0, 0, 0, 0];
        float x = pn.X + pad[2];
        foreach (var (name, key) in icons)
        {
            int i = Under(plate, name);
            if (i < 0) continue;
            if (key is null)
            {
                hide[i] = true;
                continue;
            }
            if (key.Length > 0 && telemetry.TryGetValue(key, out var picture)) pic[i] = picture;
            shift[i] = new float2(x - l.Nodes[i].X, 0);
            x += l.Nodes[i].W + pad[0];
        }
        pn.W = x - pad[0] + pad[3] - pn.X;
    }

    private string CompactDate(double seconds)
    {
        // KSP's compact date: "Y1, D01, 0:00:00" in Kerbin's calendar (days of six hours, years of 426).
        long s = (long)Math.Max(0, seconds), day = s / 21600;
        return $"{Word("Year")}{day / 426 + 1}, {Word("Day")}{day % 426 + 1:00}, {s % 21600 / 3600}:{s % 3600 / 60:00}:{s % 60:00}";
    }

    private string Stamp(double seconds)
    {
        // KSP's compact time stamp (days, years): "0y, 0d, 00:00:00".
        long s = (long)Math.Max(0, seconds), day = s / 21600;
        return $"{day / 426}{Word("y")}, {day % 426}{Word("d")}, {s % 21600 / 3600:00}:{s % 3600 / 60:00}:{s % 60:00}";
    }

    private bool Hovered;

    /// <summary>An unseen button over a node where it is drawn now; true when clicked. <see cref="Hovered"/> after.</summary>
    private bool Click(Paint p, string id, int i)
    {
        var n = layout!.Nodes[i];
        float2 at = Offset(i);
        bool clicked = p.Hit(id, at.X + n.X, at.Y + n.Y, n.W, n.H);
        Hovered = ImGui.IsItemHovered();
        return clicked;
    }

    /// <summary>Where a node is drawn now: its own and its parents' moves.</summary>
    private float2 Offset(int i)
    {
        float2 total = default;
        var l = layout!;
        for (int k = i; k >= 0; k--)
            if (l.Nodes[k].End > i) total += Moved(k);
        return total;
    }

    // ---- The altimeter -------------------------------------------------------------------------------------------

    private void Top(Paint p, FlightData d, float dt)
    {
        var l = layout!;
        int top = I("Canvas/TopFrame");
        float2 at = slid.GetValueOrDefault(top);
        HoverSlide(p, I("AbortGroupContainer"), at, dt);
        // The altimeter's buttons: Recover once KSA allows it, Space Center while nothing is steered and the vessel is
        // down, or coasting well clear of the ground. Its lamp: yellow neither, blue Space Center, green both.
        int recover = I("ButtonRecoverVessel"), home = I("ButtonSpaceCenter");
        bool canRecover = d.Vehicle.CanRecover, canLeave = d.Keys == 0 && (d.Landed || d.Gees < 0.1 && d.Radar > 500);
        int unlock = canRecover ? 2 : canLeave ? 1 : 0;
        if (I("LEDSliderLock") is var lamp && lamp >= 0) pic[lamp] = l.Nodes[lamp].State(unlock switch { 2 => "green", 1 => "blue", _ => "yellow" });
        // The drawer: the pointer on the altimeter within 15 px of the screen's top brings it down as far
        // as what is unlocked shows (Space Center: Semi, both: Full; nothing: it stays); it stays while the pointer is
        // on it (its hover area moves down with it), then goes back.
        int slide = I("SlideFrameParent");
        if (slide >= 0)
        {
            var n = l.Nodes[slide];
            float2 off = at + slid.GetValueOrDefault(slide);
            bool over = Inside(p, off.X + n.X, off.Y + n.Y, n.W, n.H) && (ImGui.IsWindowHovered() || p.MouseY < 15);
            if (!over) altimeterOut = false;
            else if (p.MouseY < 15) altimeterOut = true;
            Panel("SlideFrameParent", !altimeterOut ? "Locked" : unlock switch { 2 => "Full", 1 => "Semi", _ => "Locked" }, dt);
            int buttons = Under(slide, "ButtonGroup");
            if (buttons >= 0) hide[buttons] = !altimeterOut && slid.GetValueOrDefault(slide).Y < 1;
        }
        double value = agl ? d.Radar : d.Altitude;
        Drums("AltimeterTumblers", value, 6, dt, 10);
        int mode = I("TumblerMode");
        if (mode >= 0)
        {
            hide[Under(mode, "Icon_ASL")] = agl;
            hide[Under(mode, "Icon_AGL")] = !agl;
        }
        Needle("GaugeVerticalSpeed", d.VerticalSpeed, dt);
        int sink = I("LEDSinkRate");
        sinking = sinking ? d.VerticalSpeed <= -14 : d.VerticalSpeed < -15;
        if (sink >= 0) pic[sink] = layout!.Nodes[sink].State(sinking ? "yellow" : "off");
        Slider("GaugeAtmosphere", d.Atmosphere, dt);
        Key(p, recover, canRecover);
        Key(p, home, canLeave);
        // KSP's abort key, out from under the altimeter on hover: it flips the Abort group, its lamp lit while it is on.
        int abort = I("ButtonActionGroupAbort");
        if (abort >= 0)
        {
            bool aborted = ActionGroups.Groups.IsOn(d.Vehicle, ActionGroups.Groups.Abort);
            if (I("ActionGroupAbortOn") is var lit && lit >= 0) hide[lit] = !aborted;
            if (I("ActionGroupAbortOff") is var dark && dark >= 0) hide[dark] = aborted;
            Key(p, abort, d.Vehicle.IsControllable);
        }
        Tree(p, top, l.Nodes[top].End, default, DrawMesh);
        if (abort >= 0 && Click(p, "##abort", abort) && d.Vehicle.IsControllable) ActionGroups.Groups.Toggle(d.Vehicle, ActionGroups.Groups.Abort);
        int modeButton = I("AltitudeModeButton");
        if (modeButton >= 0 && Click(p, "##altmode", modeButton)) agl = !agl;
        if (slide >= 0 && Under(slide, "ButtonGroup") is var group && group >= 0 && !hide[group])
        {
            // Recover acts at once (no question, as KSP); Space Center leaves for the site.
            if (recover >= 0 && Click(p, "##recover", recover) && canRecover) d.Vehicle.Recover();
            if (home >= 0 && Click(p, "##spacecenter", home) && canLeave) Missions.ToSpaceCenter();
        }
    }

    /// <summary>A key's picture: KSP's disabled one when it cannot act, its highlighted one under the pointer.</summary>
    private void Key(Paint p, int i, bool enabled)
    {
        if (i < 0) return;
        var n = layout!.Nodes[i];
        float2 at = Offset(i);
        pic[i] = !enabled ? n.State("Disabled") : Inside(p, at.X + n.X, at.Y + n.Y, n.W, n.H) ? n.State("Highlighted") : null;
    }

    /// <summary>
    /// A row of digit drums, rolling on while the value grows and back while it shrinks. Past what the row holds it counts
    /// in thousands, and the unit's labels roll to say which.
    /// </summary>
    private void Drums(string name, double value, int count, float dt, float sharpness)
    {
        int row = I(name);
        if (row < 0) return;
        double size = Math.Abs(value), full = Math.Pow(10, count), ease = Math.Min(1, (double)sharpness * dt);
        int unit = 0;
        for (; size >= full && unit < 9; unit++) size /= 1000;
        long number = (long)size;
        int way = Math.Sign(number - numbers.GetValueOrDefault(row));
        numbers[row] = number;
        for (int k = 0; k < count; k++, number /= 10)
            if (Under(row, DrumNames[k]) is var drum && drum >= 0) Roll(drum, number % 10, way, ease);
        // The unit's labels, 23 px apart: the row's own, or the altimeter's on its plate.
        int own = Under(row, "TumblerMagnitude");
        int units = own >= 0 && Under(own, "Label_0") >= 0 ? own : name == "AltimeterTumblers" ? I("Background/TumblerMagnitude") : -1;
        if (units < 0) return;
        string[] words = Word("Magnitudes").Split(',');
        double at = Roll(units, unit, 0, ease);
        for (int k = 0; k < 5; k++)
            if (Under(units, "Label_" + k) is var label && label >= 0)
            {
                int shown = (int)Math.Floor(at) + k - 2;
                say[label] = words[(shown % words.Length + words.Length) % words.Length];
                shift[label] = new float2(0, (float)(at - shown) * 23);
            }
    }

    /// <summary>A drum eased towards a digit, on through 9 or back through 0 as its way says (1, -1; 0: straight). Where it stands, in digits.</summary>
    private double Roll(int drum, long digit, int way, double ease)
    {
        var (was, left) = drums.GetValueOrDefault(drum, (digit, 0));
        long turn = digit - was;
        if (turn * way < 0) turn += 10 * way;
        left = (left + turn) * (1 - ease);
        drums[drum] = (digit, left);
        return digit - left;
    }

    private void DrawMesh(Paint p, int i, float2 at)
    {
        var x = extra[i];
        var n = layout!.Nodes[i];
        if (x.Mesh is null || !meshes.TryGetValue(x.Mesh, out var mesh) || x.Texture is null || Sprite(x.Texture) is not { } texture) return;
        float cx = at.X + n.X + x.Pivot.X * n.W, cy = at.Y + n.Y + x.Pivot.Y * n.H;
        if (drums.TryGetValue(i, out var drum))
        {
            // The drum turned back by its rotation about X: its near face.
            float a = (float)((drum.Left - drum.Digit) * Math.PI / 5), c = MathF.Cos(a), s = MathF.Sin(a);
            uint digits = Colour("tumblerColorPositive", Paint.Rgb(0x000000));
            // Seen through the plate's painted cells: kept to its tumbler's box (the parent's rect).
            int parent = i;
            while (parent > 0 && layout.Nodes[--parent].End <= i) { }
            var box = layout.Nodes[parent];
            p.Clip(at.X + box.X, at.Y + box.Y, box.W, box.H);
            mesh.Draw(p, texture.Item1, cx, cy, x.MeshScale, new float3(1, 0, 0), new float3(0, c, -s), new float3(0, s, c), x.UvScale, x.UvOffset, -1, digits);
            p.Unclip();
            return;
        }
        var (right, up, into) = KspMesh.Rows(x.Turn.X, x.Turn.Y, x.Turn.Z, x.Turn.W);
        mesh.Draw(p, texture.Item1, cx, cy, x.MeshScale, right, up, into, x.UvScale, x.UvOffset, 0, 0xFFFFFFFF);
    }

    // ---- The navball ---------------------------------------------------------------------------------------------

    private void Navball(Paint p, FlightData d, float dt)
    {
        var l = layout!;
        int root = I("Canvas/NavballFrame");
        var v = d.Vehicle;
        int heading = I("HeadingFrame/TextHeading");
        if (heading >= 0) (say[heading], ink[heading]) = (((int)Math.Round(d.Heading) % 360).ToString("000", CultureInfo.InvariantCulture) + "°", Colour("navBallHeadingColor", 0));
        int title = I("SpeedFrame/TextSpeedTitle"), speed = I("SpeedFrame/TextSpeed");
        if (title >= 0)
        {
            (say[title], ink[title]) = (Word(speedMode.ToString()), Colour("speedDisplayColorText", 0));
            layout!.Nodes[title].Align = speedMode switch { FlightData.SpeedMode.Orbit => "MidRight", FlightData.SpeedMode.Surface => "MidLeft", _ => "MidCenter" };
        }
        if (speed >= 0) (say[speed], ink[speed]) = (Math.Round(d.Speed, 1).ToString("0.0", CultureInfo.InvariantCulture) + Word("Units"), Colour("speedDisplayColorSpeed", 0));
        bool sas = v.IsStabilizationOn(), rcs = v.FlightComputer.RCSMode == FlightComputerRCSMode.Enabled;
        Lamp("NavballFrame/IVAEVACollapseGroup/SAS", sas);
        Lamp("NavballFrame/IVAEVACollapseGroup/RCS", rcs);
        int modes = I("AutopilotModes");
        if (modes >= 0)
        {
            hide[modes] = !sas;
            for (int k = 0; k < Modes.Length; k++)
                if (Under(modes, Modes[k]) is var m && m >= 0)
                {
                    bool on = sas && v.FlightComputer.AttitudeTrackTarget == Tracks[k];
                    pic[m] = l.Nodes[m].State(on ? "True" : "False");
                    hide[m] = !Ksa.Crew.Autopilot.Allows(v, Tracks[k]);  // As KSP: modes above the pilot's or core's level are not shown.
                }
        }
        Needle("ThrottleGaugePointer", d.Throttle, dt);
        Needle("GeeGaugePointer", d.Gees, dt);
        Tree(p, root, l.Nodes[root].End, default, (pp, i, at) => NavballMesh(pp, i, at, d));
        // Keys: SAS, RCS, speed mode, the tab, SAS modes.
        if (Click(p, "##sas", I("NavballFrame/IVAEVACollapseGroup/SAS")))
        {
            v.SetStabilization(!sas);
            ActionGroups.Groups.Follow(v, ActionGroups.Groups.Sas);
        }
        if (Hovered) tip = l.Nodes[I("NavballFrame/IVAEVACollapseGroup/SAS")].Tip ?? "";
        if (Click(p, "##rcs", I("NavballFrame/IVAEVACollapseGroup/RCS"))) ActionGroups.Groups.Toggle(v, ActionGroups.Groups.Rcs);
        if (Hovered) tip = l.Nodes[I("NavballFrame/IVAEVACollapseGroup/RCS")].Tip ?? "";
        if (I("SpeedFrame") is var sf && sf >= 0 && Click(p, "##speedmode", sf))
            speedMode = speedMode switch
            {
                FlightData.SpeedMode.Orbit => FlightData.SpeedMode.Surface,
                FlightData.SpeedMode.Surface => d.HasTarget ? FlightData.SpeedMode.Target : FlightData.SpeedMode.Orbit,
                _ => FlightData.SpeedMode.Orbit,
            };
        if (I("IVAEVACollapseGroup/ButtonTabToggle") is var tab && tab >= 0 && Click(p, "##navtab", tab)) navballOut = !navballOut;
        if (modes >= 0 && sas)
            for (int k = 0; k < Modes.Length; k++)
                if (Under(modes, Modes[k]) is var m && m >= 0 && !hide[m])
                {
                    if (Click(p, "##mode" + k, m))
                    {
                        if (Tracks[k] == FlightComputerAttitudeTrackTarget.None) v.SetStabilization(true);
                        else v.SetEnum(Tracks[k]);
                    }
                    if (Hovered) tip = l.Nodes[m].Tip ?? "";
                }
    }

    private void Lamp(string path, bool on)
    {
        int i = I(path);
        if (i >= 0) pic[i] = layout!.Nodes[i].State(on ? "On" : "Off");
    }

    private void NavballMesh(Paint p, int i, float2 at, FlightData d)
    {
        var x = extra[i];
        var n = layout!.Nodes[i];
        if (x.Mesh is null || !meshes.TryGetValue(x.Mesh, out var mesh) || x.Texture is null || Sprite(x.Texture) is not { } texture) return;
        if (x.Mesh == "Sphere01")
        {
            // The ball turned with the horizon: its mesh's x, y, z are east, up, north; screen right, up and into are the
            // helm's +Y, -Z and +X (KSA's Helm2Screen); its far half shows, as KSP's.
            var (e, u, no) = (d.East, d.Up, d.North);
            mesh.Draw(p, texture.Item1, at.X + n.X, at.Y + n.Y, x.MeshScale,
                new float3((float)e.Y, (float)u.Y, (float)no.Y), new float3((float)-e.Z, (float)-u.Z, (float)-no.Z), new float3((float)e.X, (float)u.X, (float)no.X),
                x.UvScale, x.UvOffset, 1, 0xFFFFFFFF);
            return;
        }
        // A marker stands where its direction meets the ball, on the half ahead of the pilot only.
        double3 dir = n.Name switch
        {
            "ProgradeVector" => d.Speed > VectorThreshold ? d.Prograde : default,
            "RetrogradeVector" => d.Speed > VectorThreshold ? -d.Prograde : default,
            "NormalVector" when speedMode == FlightData.SpeedMode.Orbit => d.Normal,
            "AntiNormalVector" when speedMode == FlightData.SpeedMode.Orbit => -d.Normal,
            "RadialOutVector" when speedMode == FlightData.SpeedMode.Orbit => d.RadialOut,
            "RadialInVector" when speedMode == FlightData.SpeedMode.Orbit => -d.RadialOut,
            "ProgradeWaypoint" => d.TargetDir,
            "RetrogradeWaypoint" => -d.TargetDir,
            _ => default,
        };
        if (dir.X * VectorScale < VectorCutoff) return;
        // It fades towards the ball's rim, and out before the plates over the ball's top and foot.
        float up = (float)-dir.Z, alpha = Math.Clamp((float)dir.X, 0, 1) * Math.Clamp(MathF.Min((0.9f - up) * 4, (up + 0.95f) * 5), 0, 1);
        var (right, upRow, into) = KspMesh.Rows(x.Turn.X, x.Turn.Y, x.Turn.Z, x.Turn.W);
        mesh.Draw(p, texture.Item1, at.X + n.X + (float)dir.Y * VectorScale, at.Y + n.Y + (float)dir.Z * VectorScale, x.MeshScale, right, upRow, into,
            x.UvScale, x.UvOffset, 0, Paint.Rgb(0xFFFFFF, alpha));
    }

    // ---- Staging: the stage panel and the stack ------------------------------------------------------------------

    private void Stages(Paint p, FlightData d, float dt, bool map)
    {
        var l = layout!;
        int root = I("Canvas/UIModeFrame");
        var sequences = d.Vehicle.Parts.SequenceList.Sequences;
        // KSP's stage numbers: the last sequence with parts is stage 0, counting up to the first to fire. The drums show
        // the stage fired last, before any the first to fire.
        int last = -1, fired = -1;
        for (int k = 0; k < sequences.Length; k++)
        {
            if (sequences[k].Parts.Length > 0) last = k;
            if (sequences[k].Activated) fired = k;
        }
        int stages = last + 1;
        Drums("StageTumblers", Math.Max(0, fired >= 0 ? stages - 1 - fired : stages - 1), 3, dt, 8);
        // The controls as they stand, pitch shown upside down.
        Slider("GaugePitchPointer", -d.Pitch, dt);
        if (I("LEDStage") is var lamp && lamp >= 0) pic[lamp] = layout!.Nodes[lamp].State("green");
        Slider("GaugeYawPointer", d.Yaw, dt);
        Slider("GaugeRollPointer", d.Roll, dt);
        // The stack goes first: the stage panel draws over it.
        if (!map) Stack(p, d, sequences, stages);
        Tree(p, root, l.Nodes[root].End, default, DrawMesh);
    }

    /// <summary>
    /// KSP's staging list: a group for each stage with parts on the vessel (fired ones too), in firing order from the
    /// bottom, numbered as KSP counts them (the last stage 0), its parts as icons (by what the part
    /// does, a burning engine's propellant box beside it); the total delta-v under them.
    /// </summary>
    private void Stack(Paint p, FlightData d, ReadOnlySpan<Sequence> sequences, int stages)
    {
        var l = layout!;
        int parent = I("StageManagerParent");
        int group = I("Row:StageGroup"), icon = I("Row:StageIcon");
        if (parent < 0 || group < 0 || icon < 0) return;
        var area = l.Nodes[parent];
        float2 at = Offset(parent);
        var g = l.Nodes[group];
        int header = Under(group, "Header"), body = Under(group, "Body"), footer = Under(group, "Footer"), number = Under(group, "GroupNumber");
        int iconBox = Under(group, "IconLayout");
        if (header < 0 || body < 0 || footer < 0 || iconBox < 0) return;
        var ic = l.Nodes[icon];
        float headerH = l.Nodes[header].H, footerH = l.Nodes[footer].H, iconH = ic.H;
        float x = at.X + area.X, bottom = at.Y + area.Y + area.H;
        stageAreas.Clear();
        iconAreas.Clear();
        hoveredIcon = null;
        // The total delta-v section sits under the stack.
        int dv = I("Row:DVSection");
        if (dv >= 0)
        {
            var dn = l.Nodes[dv];
            bottom -= dn.H;
            float2 off = new float2(x, bottom) - new float2(dn.X, dn.Y);
            int text = I("Row:DVSection/DVButton/DVButtonText");
            if (text >= 0) say[text] = $"{d.Vehicle.Parts.PerformanceSequences.TotalDeltaV:0}{Word("Units")}";
            Tree(p, dv, dn.End, off);
        }
        int shown = 0, deltaV = Under(group, "DeltaV"), deltaText = Under(group, "DeltaVText");
        // In flight KSP's groups have no add or delete keys (the group's editor-only buttons).
        foreach (string key in new[] { "DeleteButton", "AddButton" })
            if (Under(group, key) is var k && k >= 0) hide[k] = true;
        var b = l.Nodes[body];
        var box = l.Nodes[iconBox];
        // The icons' list: its padding and spacing, the icons centred across it.
        float[] rows = box.Rows ?? [0, 0, 0, 0, 0];
        float spacing = rows[0], padTop = rows[1], padLeft = rows[2], padRight = rows[3], padBottom = rows.Length > 4 ? rows[4] : 0;
        var performance = d.Vehicle.Parts.PerformanceSequences.PerformanceSequences;
        for (int k = 0; k < sequences.Length; k++)
        {
            var s = sequences[k];
            // A fired stage stays while it still has parts on the vessel (its engines burning), at the bottom.
            if (s.Parts.Length == 0) continue;
            int parts = s.Parts.Length;
            // The group with its icon list as tall as its icons: the body grows, the footer moves down.
            // The delta-v heading only for a stage with some (the icons move up).
            double stageDv = k < performance.Length ? performance[k].DeltaV : 0;
            float lift = stageDv > 0 || deltaV < 0 ? 0 : l.Nodes[deltaV].H;
            float list = padTop + parts * iconH + (parts - 1) * spacing + padBottom, grow = MathF.Max(0, list - box.H) - lift, top = bottom - (g.H + grow);
            if (top < at.Y + area.Y) break;
            float2 off = new(x - g.X, top - g.Y);
            if (number >= 0) say[number] = (stages - 1 - k).ToString(CultureInfo.InvariantCulture);
            if (deltaText >= 0) say[deltaText] = $"{stageDv:0}{Word("Units")}";
            Tree(p, header, l.Nodes[header].End, off);
            if (b.Picture is { } plate) l.Picture(p, Sprite, plate, off.X + b.X, off.Y + b.Y, b.W, b.H + grow, b.Tint, b.Sliced, b.Scale);
            if (deltaV >= 0 && lift == 0) Tree(p, deltaV, l.Nodes[deltaV].End, off);
            float boxY = off.Y + box.Y - lift;
            if (box.Picture is { } inner) l.Picture(p, Sprite, inner, off.X + box.X, boxY, box.W, box.H + grow + lift, box.Tint, box.Sliced, box.Scale);
            float across = off.X + box.X + padLeft + (box.W - padLeft - padRight - ic.W) / 2;
            for (int j = 0; j < parts; j++) Icon(p, s.Parts[j], d.Vehicle, across, boxY + padTop + j * (iconH + spacing), ic, s);
            Tree(p, footer, l.Nodes[footer].End, off + new float2(0, grow));
            // A group's header drags the stage (KSP's group drag); a fired stage stays where it is.
            var hn = l.Nodes[header];
            p.Hit("##stagegroup" + k, off.X + hn.X, off.Y + hn.Y, hn.W, hn.H);
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4) && draggedPart is null && !s.Activated) draggedStage = s;
            stageAreas.Add((s, k, top, bottom));
            bottom = top;
            shown++;
        }
        Drop(p, d, sequences, x, g.W, ic);
    }

    /// <summary>
    /// A stage icon dropped as in KSP, done as KSA's own staging list does it: an icon on
    /// another icon goes after it, on a stage goes last in it, just above the top stage makes a new last stage; a stage
    /// dragged onto another goes before it (its lower half) or after it. Fired stages take nothing. Then the parts lit
    /// from the stack: the hovered icon's, the chosen one's, the dragged one's.
    /// </summary>
    private void Drop(Paint p, FlightData d, ReadOnlySpan<Sequence> sequences, float x, float w, KspLayout.Node ic)
    {
        float mx = p.MouseX, my = p.MouseY;
        bool inColumn = mx >= x && mx < x + w;
        int over = stageAreas.FindIndex(a => inColumn && my >= a.Top && my < a.Bottom);
        var tree = d.Vehicle.Parts;
        if (draggedPart is { } part && draggedFrom is { } from)
        {
            Icon(p, part, d.Vehicle, mx - ic.W / 2, my - ic.H / 2, ic, null);
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                var change = new InputEvents.SequenceChangeData { PartTree = tree, SequenceList = tree.SequenceList, Part = part, FromSequence = from, Operation = InputEvents.SequenceOp.PlacePart };
                int onto = iconAreas.FindIndex(a => !ReferenceEquals(a.Part, part) && mx >= a.X && mx < a.X + ic.W && my >= a.Y && my < a.Y + ic.H);
                if (onto >= 0 && !iconAreas[onto].Stage.Activated)
                    InputEvents.SequenceChangeBuffer.Add(change with { Sequence = iconAreas[onto].Stage, Target = iconAreas[onto].Part, Mode = InputEvents.SequencePlaceMode.After });
                else if (over >= 0 && !stageAreas[over].Stage.Activated && !ReferenceEquals(stageAreas[over].Stage, from))
                    InputEvents.SequenceChangeBuffer.Add(change with { Sequence = stageAreas[over].Stage, Mode = InputEvents.SequencePlaceMode.Last });
                else if (inColumn && stageAreas.Count > 0 && my < stageAreas[^1].Top && my > stageAreas[^1].Top - ic.H * 2)
                    InputEvents.SequenceChangeBuffer.Add(change with { Operation = InputEvents.SequenceOp.PlacePartNewSequence, Number = stageAreas[^1].Stage.Number + 1 });
                (draggedPart, draggedFrom) = (null, null);
            }
        }
        else if (draggedStage is { } stage)
        {
            if (over >= 0)
            {
                // The line where the stage would go.
                var a = stageAreas[over];
                bool before = my >= (a.Top + a.Bottom) / 2;
                p.Line(x, before ? a.Bottom : a.Top, x + w, before ? a.Bottom : a.Top, 0xFFFFFFFF, 2);
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && !a.Stage.Activated && !ReferenceEquals(a.Stage, stage))
                    InputEvents.SequenceChangeBuffer.Add(new InputEvents.SequenceChangeData
                    {
                        Operation = InputEvents.SequenceOp.Reorder, PartTree = tree, SequenceList = tree.SequenceList, Sequence = stage,
                        InsertBefore = before ? a.Stage : a.Index + 1 < sequences.Length ? sequences[a.Index + 1] : null,
                    });
            }
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left)) draggedStage = null;
        }
        if (chosen is { } c && !iconAreas.Exists(a => ReferenceEquals(a.Part, c))) chosen = null;
        foreach (var gone in lit)
            if (!ReferenceEquals(gone, hoveredIcon) && !ReferenceEquals(gone, chosen) && !ReferenceEquals(gone, draggedPart) && !ReferenceEquals(gone, d.Vehicle.Highlighted))
                gone.Selected = false;
        lit.Clear();
        foreach (var on in new[] { hoveredIcon, chosen, draggedPart })
            if (on is not null && lit.Add(on)) on.Selected = true;
    }

    /// <summary>A parachute icon's colour by state: armed cyan, opening yellow, open green, cut red.</summary>
    private static uint? ChuteTint(Part part)
    {
        var chutes = part.Modules.Get<Parachute>();
        if (chutes.Length == 0) return null;
        return chutes[0].State switch
        {
            ChuteState.Armed => Rgba(172 / 255f, 1f, 252 / 255f, 1f),
            ChuteState.LineStretch or ChuteState.Reefed or ChuteState.Disreefing => Rgba(1f, 0.9921569f, 1 / 255f, 1f),
            ChuteState.Full => Rgba(0.172549f, 0.9803922f, 0.1215686f, 1f),
            ChuteState.Cut or ChuteState.Ripped or ChuteState.SeveredLines => Rgba(229 / 255f, 0f, 0f, 1f),
            _ => null,
        };
    }

    /// <summary>
    /// An engine's propellant (a solid motor's grain, or the mix it is plumbed to): its name, or past 14 letters its
    /// short one, the whole name then a tip.
    /// </summary>
    private static (string Shown, string Full) Fuel(Part part)
    {
        foreach (var engine in part.Modules.Get<EngineController>())
            foreach (var rocket in engine.Rockets)
                foreach (var core in rocket.Cores)
                    if (core is SolidMotor solid && solid.Stack.Segments.FirstOrDefault(g => g.Propellant != null)?.Propellant is { } grain)
                        return (grain.Name.Length > 14 ? grain.Substance.ShortName : grain.Name, grain.Name);
                    else if (core is PlumbedCore plumbed && plumbed.ResourceManager?.Mix is { } mix)
                    {
                        if (mix.Name.Length <= 14) return (mix.Name, mix.Name);
                        var parts = new List<string>();
                        foreach (var reactant in mix.Reactants) parts.Add(reactant.SubstancePhase.Substance.ShortName);
                        string joined = string.Join("+", parts);
                        // Still past the limit: two letters each, as KSP's abbreviations (Ox, LF): "Hy+Ox".
                        return (joined.Length <= 14 ? joined : string.Join("+", parts.Select(n => n.Length <= 3 ? n : n[..2])), mix.Name);
                    }
        return ("", "");
    }

    private static uint Rgba(float r, float g, float b, float a) =>
        ((uint)(a * 255 + 0.5f) << 24) | ((uint)(b * 255 + 0.5f) << 16) | ((uint)(g * 255 + 0.5f) << 8) | (uint)(r * 255 + 0.5f);

    /// <summary>A stage icon; <paramref name="stage"/> null draws the one being dragged, under the pointer.</summary>
    private void Icon(Paint p, Part part, Vehicle v, float x, float y, KspLayout.Node row, Sequence? stage)
    {
        var l = layout!;
        int root = I("Row:StageIcon");
        float2 off = new(x - row.X, y - row.Y);
        int image = Under(root, "IconImage");
        bool over = stage is not null && Inside(p, x, y, row.W, row.H);
        if (over) hoveredIcon = part;
        // The icon's border: none while off, the white one hovered or chosen.
        if (Under(root, "Button") is var ring && ring >= 0)
            ink[ring] = over || stage is null || ReferenceEquals(part, chosen) ? 0 : 0x00FFFFFFu;
        // As in KSP: the star and the symmetry count show only on icons grouped by symmetry (not made here).
        foreach (string mark in new[] { "Text_star", "Text_symmetry" })
            if (Under(root, mark) is var m && m >= 0) hide[m] = true;
        Tree(p, root, image < 0 ? row.End : image, off);
        if (image >= 0 && Sprite("StageIconMapDefault") is { } sheet)
        {
            // A 64 px cell of the sheet, counted from its top left.
            int kind = part.Modules.Get<Parachute>().Length > 0 ? 8
                : part.Modules.Get<Decoupler>().Length > 0 ? 5
                : part.Modules.Get<EngineController>().Length > 0 ? 2
                : part.Modules.Get<IVASeat>().Length > 0 ? 4 : 1;
            int across = Math.Max(1, (int)(sheet.Item2 / 64));
            float cx = (kind - 1) % across, cy = (kind - 1) / across;
            var n = l.Nodes[image];
            p.Image(sheet.Item1, off.X + n.X, off.Y + n.Y, n.W, n.H, new float2(cx / across, cy / across), new float2((cx + 1) / across, (cy + 1) / across), ChuteTint(part) ?? n.Tint);
            Tree(p, image + 1, row.End, off);
        }
        if (stage is null) return;
        iconAreas.Add((part, stage, x, y));
        if (p.Hit("##stageicon" + part.InstanceId, x, y, row.W, row.H) && draggedPart is null)
            chosen = ReferenceEquals(chosen, part) ? null : part;
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4) && draggedPart is null && draggedStage is null && !stage.Activated)
            (draggedPart, draggedFrom) = (part, stage);
        if (over && draggedPart is null) tip = part.DisplayName;
        // While the engine burns: a box right of the icon with the propellant's name and what is left of it (KSA: the
        // engine's stage's tanks of its mix).
        int list = Under(root, "InfoBoxList"), box = I("Row:StageIconInfoBox");
        if (list < 0 || box < 0 || !part.Modules.Get<EngineController>().ToArray().Any(e => e.IsActive)) return;
        float left = SequenceList.GetEngineFuelVolumeFraction(part, v);
        if (left < 0) return;
        var bn = l.Nodes[box];
        var ln = l.Nodes[list];
        float2 at = new(off.X + ln.X - bn.X, off.Y + ln.Y - bn.Y);
        var (shown, full) = Fuel(part);
        if (Under(box, "Title") is var title && title >= 0) (say[title], ink[title]) = (shown, Rgba(0.6588235f, 1f, 0.01568628f, 0.6f));
        if (shown != full && Inside(p, at.X + bn.X, at.Y + bn.Y, bn.W, bn.H)) tip = full;
        if (Under(box, "Title bg") is var plate && plate >= 0) ink[plate] = Rgba(132 / 255f, 183 / 255f, 1 / 255f, 0.6f);
        if (Under(box, "Slider") is var bed && bed >= 0) ink[bed] = Rgba(132 / 255f, 183 / 255f, 1 / 255f, 0.6f);
        int fill = Under(box, "Fill");
        if (fill >= 0) ink[fill] = Rgba(1f, 1f, 0.07843138f, 0.6f);
        if (Under(box, "Caption") is var caption && caption >= 0) say[caption] = "";
        Level(fill, left);
        Tree(p, box, bn.End, at);
    }

    // ---- Crew portraits ------------------------------------------------------------------------------------------

    private readonly List<IVASeat> listed = [];

    private void Crew(Paint p, FlightData d)
    {
        var l = layout!;
        int root = I("Canvas/CrewFrame"), row = I("Row:KerbalPortrait"), box = I("PortraitContainer"), gallery = I("PortraitGallery");
        if (root < 0 || row < 0 || box < 0 || gallery < 0) return;
        Tree(p, root, l.Nodes[root].End, default);
        // The crew (on EVA, the kitten alone), three in view from the first, paged by the arrows.
        listed.Clear();
        foreach (var seat in d.Vehicle.Crew) if (Portraits.Listed(seat)) listed.Add(seat);
        var walker = d.Vehicle as KittenEva;
        int count = walker is not null ? 1 : listed.Count;
        int last = Math.Max(0, count - Portraits.Page);
        if (Under(gallery, "ButtonLeft") is var left && left >= 0 && Click(p, "##crewleft", left)) Portraits.First--;
        if (Under(gallery, "ButtonRight") is var right && right >= 0 && Click(p, "##crewright", right)) Portraits.First++;
        Portraits.First = Math.Clamp(Portraits.First, 0, last);
        if (!GameSettings.ShowCrewPortraitCameras()) Portraits.Off();
        var r = l.Nodes[row];
        var container = l.Nodes[box];
        float2 at = Offset(box);
        int name = Under(row, "Name Tag") is var tag && tag >= 0 ? Under(tag, "Text") : -1;
        int mask = Under(row, "PortraitMask"), portrait = Under(row, "Portrait"), hover = Under(row, "HoverObjects"), role = Under(row, "Role");
        int meter = Under(row, "GeeMeter");
        int eva = hover >= 0 ? Under(hover, "EVA Button") : -1, iva = hover >= 0 ? Under(hover, "IVA Button") : -1;
        int shown = Math.Min(Portraits.Page, count - Portraits.First);
        // The portraits side by side from the gallery's right, its name tag under each.
        var (_, _, _, tall) = Bounds(row, default);
        float x = at.X + container.X + container.W - shown * r.W;
        for (int k = 0; k < shown; k++, x += r.W)
        {
            var seat = walker is null ? listed[Portraits.First + k] : null;
            var kitten = walker is not null ? Universe.KittenRoster.Find(walker.Id) : Universe.KittenRoster.Find(seat!.AssignedKittenHash);
            float2 off = new(x - r.X, at.Y + container.Y + container.H - tall - r.Y);
            if (name >= 0) say[name] = kitten?.Name ?? "";
            // The kerbal's face as KSP films it (its seat's portrait camera), else KSP's suit icon; the mask's
            // corners are rounded a little.
            bool live = Portraits.View(k) is { Visible: true } view && mask >= 0;
            if (live)
            {
                var m = l.Nodes[mask];
                Portraits.Pixels = Math.Clamp((int)MathF.Round(m.W * p.Unit), 64, 512);
                p.List.AddImageRounded(Portraits.Picture(Portraits.View(k)!), p.Pixel(off.X + m.X, off.Y + m.Y), p.Pixel(off.X + m.X + m.W, off.Y + m.Y + m.H),
                    new float2(0, 0), new float2(1, 1), 0xFFFFFFFF, 3 * p.Unit);
            }
            if (portrait >= 0)
            {
                hide[portrait] = live;
                pic[portrait] = "kerbalicon_suit";
            }
            bool over = Inside(p, x, off.Y + r.Y, r.W, r.H);
            if (hover >= 0) hide[hover] = seat is null || !over;
            if (role >= 0) hide[role] = true;
            // KSP's gee meter fills with the g-strain a kerbal has built up, none unless pushed past its tolerance; the
            // game keeps no such strain, so it stays out of sight as KSP's at rest.
            if (meter >= 0) hide[meter] = true;
            if (seat is null || eva < 0 || iva < 0)
            {
                Tree(p, row, r.End, off);
                continue;
            }
            // The keys under the pointer: EVA (refused with KSA's reason) and View, into the IVA at this kitten's seat.
            EvaCheck check = kitten is null ? EvaCheck.Ready : d.Vehicle.CheckEva(kitten, seat);
            Shade(p, eva, off, check == EvaCheck.Ready);
            Shade(p, iva, off, true);
            Tree(p, row, r.End, off);
            if (Click(p, "##eva" + seat.InstanceId, eva, off) && check == EvaCheck.Ready) EVADoor.PerformEvaForSeat(d.Vehicle, seat);
            if (Hovered && check != EvaCheck.Ready) tip = System.Text.Encoding.UTF8.GetString(EvaSuit.GetRefusalTooltip(check));
            if (Click(p, "##iva" + seat.InstanceId, iva, off))
            {
                Program.MainViewport.SetCameraMode(CameraMode.IVA);
                Program.MainViewport.IvaController.Seat = seat;
            }
        }
    }

    /// <summary>A key drawn at a row's offset: KSP's disabled picture when it cannot act, pressed or highlighted under the pointer.</summary>
    private void Shade(Paint p, int i, float2 at, bool enabled)
    {
        if (i < 0) return;
        var n = layout!.Nodes[i];
        pic[i] = !enabled ? n.State("Disabled")
            : Inside(p, at.X + n.X, at.Y + n.Y, n.W, n.H) ? n.State(ImGui.IsMouseDown(ImGuiMouseButton.Left) ? "Pressed" : "Highlighted") : null;
    }

    /// <summary>A window KSP sizes at run time, at a height: its pieces moved and stretched as their anchors would.</summary>
    private void Stretch(int root, float height)
    {
        var l = layout!;
        float more = height - extra[root].Laid.H;
        for (int i = root; i < l.Nodes[root].End; i++)
            if (extra[i].Grow is { X: not 0 } or { Y: not 0 })
                (l.Nodes[i].Y, l.Nodes[i].H) = (extra[i].Laid.Y + extra[i].Grow.X * more, extra[i].Laid.H + extra[i].Grow.Y * more);
    }

    /// <summary>A Slider's fill at a value (0 to 1), anchored from its start along its direction as Unity's Slider does.</summary>
    private void Level(int fill, double value)
    {
        if (fill < 0 || extra[fill].Bar.X < 0) return;
        var (n, laid) = (layout!.Nodes[fill], extra[fill].Laid);
        float cut = (1 - (float)Math.Clamp(value, 0, 1)) * extra[fill].Bar.Y;
        switch ((int)extra[fill].Bar.X)
        {
            case 0: n.W = laid.W - cut; break;
            case 1: (n.X, n.W) = (laid.X + cut, laid.W - cut); break;
            case 2: (n.Y, n.H) = (laid.Y + cut, laid.H - cut); break;
            default: n.H = laid.H - cut; break;
        }
        hide[fill] = n.W <= 0 || n.H <= 0;
    }

    // ---- The app launcher ---------------------------------------------------------------------------------------

    private void Apps(Frame f, FlightData d, float width, float dt)
    {
        var l = layout!;
        int list = I("Launcher/VerticalTopDown/AppLists/ListStock"), button = I("Row:ApplicationButton");
        if (list < 0 || button < 0) return;
        var b = l.Nodes[button];
        var ln = l.Nodes[list];
        // The buttons go down from the screen's top right.
        float x = ln.X + ln.W - b.W, y = ln.Y;
        var state = CampaignRuntime.State;
        bool over = false;
        Window(f, "##FlightKspApps", x, y, b.W, b.H * (state is null ? 1 : 2), p =>
        {
            int image = Under(button, "Image");
            if (image >= 0) pic[image] = "applist_icon_resources_nomal";
            Tree(p, button, b.End, new float2(x - b.X, y - b.Y));
            if (p.Hit("##resources", x, y, b.W, b.H)) resourcesPinned = !resourcesPinned;
            over = ImGui.IsItemHovered();
            if (state is not null && MessagesApp.Button(p, l, Sprite, state, x, y + b.H, b.W, b.H))
            {
                if (MessagesApp.Visible) MessagesApp.Visible = false;
                else
                {
                    MessagesApp.Open();
                    (resourcesPinned, resourcesOpen) = (false, -1);
                }
            }
        });
        if (over) MessagesApp.Visible = false;
        if (state is not null && MessagesApp.Visible)
        {
            (resourcesPinned, resourcesOpen) = (false, -1);
            float left = MathF.Max(0, x - MessagesApp.Width - 116);
            float top = MathF.Min(y + b.H, MathF.Max(0, ImGui.GetMainViewport().WorkSize.Y / f.Unit - MessagesApp.Height));
            Window(f, "##FlightKspMessages", left, top, MessagesApp.Width, MessagesApp.Height,
                p => MessagesApp.Draw(p, state, CampaignRuntime.Content, left, top));
        }
        // The Resources app: its frame out while the pointer is on the button or the frame, or pinned, left of the
        // button column.
        int frame = I("Row:GenericAppFrame"), item = I("Row:ResourceItem"), option = I("Row:ResourceOption"), rowsAt = Under(frame, "list");
        if (frame < 0 || item < 0 || rowsAt < 0) return;
        var fr = l.Nodes[frame];
        float fx = x - fr.W, fy = y;
        bool inFrame = ImGui.GetMousePos() is var m && (m.X - f.Origin.X) / f.Unit >= fx && (m.X - f.Origin.X) / f.Unit < fx + fr.W
            && (m.Y - f.Origin.Y) / f.Unit >= fy && (m.Y - f.Origin.Y) / f.Unit < fy + fr.H;
        resourcesOpen = !MessagesApp.Visible && (over || resourcesPinned || inFrame && resourcesOpen >= 0) ? 1 : -1;
        var rows = Resources(d.Vehicle);
        // The rate: what went since the last frame, per second (shown as KSP writes it).
        var rates = new double[rows.Count];
        for (int k = 0; k < rows.Count; k++)
        {
            if (dt > 0 && lastAmounts.TryGetValue(rows[k].Name, out double before)) rates[k] = (before - rows[k].Have) / dt;
            lastAmounts[rows[k].Name] = rows[k].Have;
        }
        if (resourcesOpen < 0) return;
        var it = l.Nodes[item];
        var group = l.Nodes[rowsAt];
        float[] pad = group.Rows ?? [0, 0, 0, 0, 0];
        int count = rows.Count + (option >= 0 ? 1 : 0);
        // The frame's height, as in KSP: the list's height and 27.
        Stretch(frame, pad[1] + pad[4] + count * it.H + Math.Max(0, count - 1) * pad[0] + 27);
        Window(f, "##FlightKspResources", fx, fy, fr.W, fr.H, p =>
        {
            float2 off = new(fx - fr.X, fy - fr.Y);
            int header = Under(frame, "header") is var hd && hd >= 0 ? Under(hd, "Text") : -1;
            if (header >= 0) say[header] = Word("Resources");
            Tree(p, frame, fr.End, off);
            int name = Under(item, "ResourceName"), amount = Under(item, "txt_amt"), total = Under(item, "txt_total"), rate = Under(item, "txt_delta"),
                fill = Under(item, "Fill");
            for (int k = 0; k < count; k++)
            {
                bool last = k == rows.Count;
                int row = last ? option : item;
                var rn = l.Nodes[row];
                float2 at = new(off.X + group.X + pad[2] - rn.X, off.Y + group.Y + pad[1] + k * (it.H + pad[0]) - rn.Y);
                if (!last)
                {
                    var (label, have, most) = rows[k];
                    if (name >= 0) say[name] = label;
                    if (amount >= 0) say[amount] = "<color=#000000>" + Number(have, false) + "</color>";
                    if (total >= 0) say[total] = "<color=#000000>" + Number(most, false) + "</color>";
                    double r = rates[k];
                    if (rate >= 0) say[rate] = r == 0 ? "<color=#000000>(0)</color>" : r < 0 ? "<color=#110000>(-" + r.ToString("F2", CultureInfo.InvariantCulture) + ")</color>"
                        : "<color=#000011>(" + r.ToString("F2", CultureInfo.InvariantCulture) + ")</color>";
                    Level(fill, most > 0 ? have / most : 0);
                }
                Tree(p, row, rn.End, at);
            }
        });
    }

    /// <summary>KSP's amounts: two decimals up to 100 (a part's window drops them from 100, the Resources app past it).</summary>
    private static string Number(double value, bool part) => value.ToString((part ? value >= 100 : value > 100) ? "F0" : "F2", CultureInfo.InvariantCulture);

    /// <summary>What the vehicle holds by substance (KSA's tanks: litres held and room), and its batteries' charge (kJ, KSP's EC).</summary>
    internal static List<(string Name, double Have, double Most)> Resources(Vehicle v)
    {
        var rows = new List<(string, double, double)>();
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in v.Parts.Moles.ModulesAndStates)
        {
            string name = pair.Module.SubstancePhase.Name;
            double have = pair.Module.GetStoredVolume(pair.State.Mass) * 1000, most = pair.Module.ContainerVolume * 1000;
            if (byName.TryGetValue(name, out int k)) rows[k] = (name, rows[k].Item2 + have, rows[k].Item3 + most);
            else { byName[name] = rows.Count; rows.Add((name, have, most)); }
        }
        double charge = 0, capacity = 0;
        foreach (var battery in v.Parts.Batteries.Modules)
        {
            capacity += battery.MaximumCapacity.Value();
            charge += v.Parts.Batteries.GetState(battery).Charge.Value();
        }
        if (capacity > 0) rows.Add(("ElectricCharge", charge / 1000, capacity / 1000));
        return rows;
    }

    // ---- Part action windows -------------------------------------------------------------------------------------

    /// <summary>KSP opens a part's action window where it was right-clicked (KSA's own popup is not opened then).</summary>
    /// <summary>Opens a part's window pinned, where asked (screen pixels): proofs and captures.</summary>
    internal void Pin(Part part, Vehicle owner, float2 at) => windows.Add((part, owner, at, true, 0));

    /// <summary>
    /// A right click on a part, as in KSP: the unpinned windows close unless the modifier (Alt) is held,
    /// the part's own window stays (or comes back where it was).
    /// </summary>
    internal void Open(Part part, Vehicle owner)
    {
        int had = windows.FindIndex(w => ReferenceEquals(w.Part, part));
        float2 at = had >= 0 ? windows[had].At : ImGui.GetMousePos();
        float scroll = had >= 0 ? windows[had].Scroll : 0;
        if (had >= 0 && windows[had].Pinned) return;
        Deselect();
        windows.RemoveAll(w => ReferenceEquals(w.Part, part));
        windows.Add((part, owner, at, false, scroll));
    }

    /// <summary>Deselecting, as in KSP: the unpinned windows close (the modifier, Alt, keeps them).</summary>
    internal void Deselect()
    {
        if (!ImGui.GetIO().KeyAlt) windows.RemoveAll(w => !w.Pinned);
    }

    /// <summary>
    /// One line of a part's window, as KSP's part window lists them: a button, a label, a toggle, a slider, a chooser, a
    /// resource with an optional tank flow switch, or a tank's transfer keys.
    /// </summary>
    private sealed record Line(int Row, string Words, Action? Act = null, bool Enabled = true, Tank? Tank = null, double Have = 0, double Most = 0)
    {
        internal double Place { get; init; }
        internal string Shown { get; init; } = "";
        /// <summary>A slider moved to a place.</summary>
        internal Action<double>? Set { get; init; }
        /// <summary>A chooser stepped back (-1) or on (+1).</summary>
        internal Action<int>? Step { get; init; }
        internal bool Transfer { get; init; }
        internal bool Toggle { get; init; }
        internal bool On { get; init; }
        internal bool Bar { get; init; }
        /// <summary>Tooltip shown on hover.</summary>
        internal string Tip { get; init; } = "";
    }

    private static readonly FlowRule[] Rules = Enum.GetValues<FlowRule>();
    private static readonly PowerSwitchMode[] PowerModes = Enum.GetValues<PowerSwitchMode>();
    private static readonly float AltitudeLog = MathF.Log10(20001);
    private static readonly MethodInfo? SetHatchOpenMethod = AccessTools.Method(typeof(DockingPort), "SetHatchOpen");
    private static readonly MethodInfo? ApplyMirroredAnimMethod = AccessTools.Method(typeof(KeyframeAnimationModule), "ApplyToMirroredParts");
    private readonly List<LifeSupportForecast> zoneForecasts = [];

    /// <summary>KSA's names (FlowRule) as words.</summary>
    private static string Spaced(string name) => System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");

    /// <summary>KSA's flow rules in a word or two, as short as KSP's options (the chooser's value box is 85 px).</summary>
    private static string Short(FlowRule rule) => rule switch
    {
        FlowRule.FurtherestToNearest => "Far first",
        FlowRule.NearestToFurtherest => "Near first",
        FlowRule.FurtherestToNearestSameStage => "Stage, far",
        _ => "Stage, near",
    };

    private static string FormatPower(double watts)
    {
        Span<char> buffer = stackalloc char[64];
        var sb = new SpanBuilder(buffer);
        PowerReference.ToNearest(watts, ref sb);
        return sb.Written.ToString();
    }

    private static string FormatDistance(double metres)
    {
        Span<char> buffer = stackalloc char[64];
        var sb = new SpanBuilder(buffer);
        DistanceReference.ToNearest(metres, ref sb);
        return sb.Written.ToString();
    }

    private static string FormatMassRate(double kgPerSec)
    {
        Span<char> buffer = stackalloc char[64];
        var sb = new SpanBuilder(buffer);
        MassRateReference.ToNearest(kgPerSec, ref sb);
        return sb.Written.ToString();
    }

    private static string FormatSpan(double seconds)
    {
        Span<char> buffer = stackalloc char[64];
        var sb = new SpanBuilder(buffer);
        LifeSupportForecast.AppendSpan(ref sb, seconds);
        return sb.Written.ToString();
    }

    private static string ChuteStatus(ReadOnlySpan<Parachute> chutes)
    {
        int stowed = 0, armed = 0, opening = 0, full = 0, cut = 0;
        for (int i = 0; i < chutes.Length; i++)
            switch (chutes[i].State)
            {
                case ChuteState.Stowed: stowed++; break;
                case ChuteState.Armed: armed++; break;
                case ChuteState.LineStretch or ChuteState.Reefed or ChuteState.Disreefing: opening++; break;
                case ChuteState.Full: full++; break;
                default: cut++; break;
            }
        if (chutes.Length == 1) return chutes[0].State.ToString();
        if (stowed == chutes.Length) return "Stowed";
        if (armed == chutes.Length) return "Armed";
        if (full == chutes.Length) return "Full";
        if (cut == chutes.Length) return chutes[0].State.ToString();
        return opening > 0 ? "Deploying" : full > 0 ? "Deployed" : armed > 0 ? "Armed" : "Mixed";
    }

    private static void ToggleDockingCamera(DockingPort port, Vehicle vehicle)
    {
        if (ViewportRegistry.TryGetOwned(port, out IGameViewport? owned) && owned is { Visible: true })
        {
            owned.FixedController.DockingConnector = null;
            ViewportRegistry.ReleaseSecondaryViewport(port);
            return;
        }
        if (!ViewportRegistry.TryClaimSecondaryViewport(port, out IGameViewport? claimed) || claimed is null) return;
        claimed.SetVisible(inValue: true);
        claimed.RequestResize(new int2(500, 500));
        claimed.SetCameraMode(CameraMode.Fixed);
        claimed.FixedController.Camera.SetFollow(vehicle, tidalLocking: true, changeControl: false);
        claimed.FixedController.DockingConnector = port.Connector;
        claimed.SetResizeAllowed(inValue: false);
        claimed.SetName($"Docking Camera##{claimed.ShaderSlot}");
    }

    private static void AddDockingLines(List<Line> lines, DockingPort port, Vehicle v, Vehicle? controlled, int button, int label)
    {
        bool isControlled = ReferenceEquals(v, controlled);
        if (isControlled && button >= 0)
        {
            bool active = ReferenceEquals(v.ControlPart, port.Parent.FullPart) && ReferenceEquals(v.ControlConnector, port.Connector);
            string text = active ? $"Clear Control: {port.Connector.Id}" : $"{KspWords.Of("#autoLOC_6001365", "Control From Here")}: {port.Connector.Id}";
            lines.Add(new(button, text, () => InputEvents.ChangeControlPartBuffer.Add(new InputEvents.ChangeControlPartData
            {
                Vehicle = v,
                ControlPart = active ? null : port.Parent.FullPart,
                ControlConnector = active ? null : port.Connector,
            })));
        }
        if (button >= 0)
        {
            bool camOn = ViewportRegistry.TryGetOwned(port, out IGameViewport? vp) && vp is { Visible: true };
            lines.Add(new(button, camOn ? "Close Docking Camera" : "Docking Camera", () => ToggleDockingCamera(port, v)));
        }
        if (port.Docked)
        {
            if (label >= 0 && port.DockedToPart is { } other) lines.Add(new(label, $"Docked to: {other.DisplayName}"));
            if (button >= 0)
            {
                lines.Add(new(button, port.HatchOpen ? "Close Hatch" : "Open Hatch", () => SetHatchOpenMethod?.Invoke(port, [!port.HatchOpen])));
                lines.Add(new(button, KspWords.Of("#autoLOC_6001444", "Undock"), () => InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData
                {
                    Vehicle = v, DockingPort = port, Undock = true,
                })));
            }
            return;
        }
        if (controlled is not null)
        {
            var targetVehicle = controlled.Target as Vehicle;
            DockingPort? targetPort = null;
            if (controlled.TargetPart is { } tp)
            {
                var tpSpan = tp.SubtreeModules.Get<DockingPort>();
                if (tpSpan.Length > 0) targetPort = tpSpan[0];
            }
            if (targetVehicle is not null && targetPort is not null)
            {
                if (label >= 0) lines.Add(new(label, $"Targeted Port: {targetVehicle.Id} / {targetPort.Connector.Id}"));
                if (button >= 0)
                    lines.Add(new(button, "Clear Target", () => InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = controlled, Target = null })));
            }
            if (!isControlled && !ReferenceEquals(port.Parent.FullPart.Tree?.OwningVehicle, controlled) && !port.IsTarget(controlled, v, port) && button >= 0)
                lines.Add(new(button, "Set as Target", () => InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData
                {
                    Vehicle = controlled, Target = v, TargetPart = port.Parent.FullPart,
                })));
        }
        if (!isControlled || button < 0) return;
        double3 myPos = v.GetPositionCce() + (port.Connector.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(v.Body2Cce);
        doubleQuat myRot = port.Connector.Asmb2VehicleAsmb.Concatenate(v.Asmb2Cce);
        double3 myFwd = new double3(1.0, 0.0, 0.0).Transform(myRot);
        Span<Vehicle> nearby = v.NearbyVehicles;
        for (int i = 0; i < nearby.Length; i++)
        {
            Vehicle other = nearby[i];
            if (ReferenceEquals(other, v)) continue;
            Span<DockingPort> otherPorts = other.Parts.DockingPorts.Modules;
            for (int j = 0; j < otherPorts.Length; j++)
            {
                DockingPort otherPort = otherPorts[j];
                if (otherPort.Docked) continue;
                double3 otherPos = other.GetPositionCce() + (otherPort.Connector.PositionVehicleAsmb - other.CenterOfMassAsmb).Transform(other.Body2Cce);
                double dist = (myPos - otherPos).Length();
                if (dist > 500.0) continue;
                lines.Add(new(button, $"Target: {other.Id} / {otherPort.Connector.Id}", () => InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData
                {
                    Vehicle = v, Target = other, TargetPart = otherPort.Parent.FullPart,
                })));
                doubleQuat otherRot = otherPort.Connector.Asmb2VehicleAsmb.Concatenate(other.Asmb2Cce);
                double3 otherFwd = new double3(1.0, 0.0, 0.0).Transform(otherRot);
                if (double3.Dot(myFwd, otherFwd) < -0.5 && dist < 2.0)
                    lines.Add(new(button, $"Dock: {other.Id}", () => InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData
                    {
                        Vehicle = v, DockingPort = port, NearbyVehicle = other, NearbyDockingPort = otherPort, Undock = false,
                    })));
            }
        }
    }

    /// <summary>
    /// All native KSA part controls and readouts in KSP/ZTheme PAW rows (matching Part.ShowContextMenu across subtree
    /// modules), plus mod lines (PartLines) and resources/transfers.
    /// </summary>
    private List<Line> Lines(Part part, Vehicle v)
    {
        var lines = new List<Line>();
        int button = I("Row:Button:EventButton"), label = I("Row:Label:FieldLabel"), toggle = I("Row:Toggle:FieldToggle"),
            range = I("Row:Range:FieldFloatRange"), choose = I("Row:Choose:FieldChooseOption"), resource = I("Row:Resource:ResourceFlight");
        int toggleRow = toggle >= 0 ? toggle : button;
        bool control = v.IsControllable;
        Vehicle? controlled = Program.ControlledVehicle;

        // EVA kitten boarding nearby vehicles.
        if (button >= 0 && v is KittenEva kittenEva)
        {
            Span<Vehicle> nearby = v.NearbyVehicles;
            for (int i = 0; i < nearby.Length; i++)
            {
                Vehicle host = nearby[i];
                ReadOnlySpan<Part> parts = host.Parts.Parts;
                for (int j = 0; j < parts.Length; j++)
                {
                    Span<EVADoor> doors = parts[j].SubtreeModules.Get<EVADoor>();
                    for (int m = 0; m < doors.Length; m++)
                    {
                        EVADoor door = doors[m];
                        if (kittenEva.CheckBoarding(host, door) != BoardingCheck.Ready) continue;
                        string doorName = door.Parent.FullPart.StructuralPart.DisplayName;
                        lines.Add(new(button, $"Enter {host.Id} · {doorName}", () => InputEvents.KittenBoardBuffer.Add(new InputEvents.KittenBoardData
                        {
                            Kitten = kittenEva, Host = host, Door = door,
                        })));
                    }
                }
            }
        }

        // Camera focus.
        if (button >= 0)
        {
            bool focused = ReferenceEquals(v.OrbitView.OffsetPart, part);
            lines.Add(new(button, focused ? "UnFocus Camera" : "Focus Camera", () => v.OrbitView.OffsetPart = focused ? null : part));
        }

        // Control From Here.
        if (button >= 0 && ReferenceEquals(v, controlled) && part.SubtreeModules.Get<Control>().Length > 0)
        {
            bool active = ReferenceEquals(v.ControlPart, part) && v.ControlConnector is null;
            lines.Add(new(button, active ? "Clear Control Point" : Word("MakeReference"), () => InputEvents.ChangeControlPartBuffer.Add(new InputEvents.ChangeControlPartData
            {
                Vehicle = v, ControlPart = active ? null : part, ControlConnector = null,
            })));
        }

        // Docking ports.
        foreach (DockingPort port in part.SubtreeModules.Get<DockingPort>())
            AddDockingLines(lines, port, v, controlled, button, label);

        // EVA doors.
        if (button >= 0)
        {
            Span<EVADoor> evaDoors = part.SubtreeModules.Get<EVADoor>();
            if (evaDoors.Length > 0)
            {
                v.Parts.EnsureDerived(DerivedData.EvaSeats);
                for (int i = 0; i < evaDoors.Length; i++)
                {
                    EVADoor door = evaDoors[i];
                    IVASeat? seat = door.AlignedSeat ?? v.GetFirstOccupiedSeat();
                    KittenRosterEntryData? kitten = seat is not null && seat.AssignedKittenHash != KeyHash.Zero ? Universe.KittenRoster.Find(seat.AssignedKittenHash) : null;
                    if (kitten is null || seat is null) continue;
                    EvaCheck check = v.CheckEva(kitten, seat);
                    lines.Add(new(button, $"EVA {kitten.Name}", () => InputEvents.EvaSpawnBuffer.Add(new InputEvents.EvaSpawnData
                    {
                        Door = door, Vehicle = v, Seat = seat, RosterEntry = kitten, Camera = Program.GetHoveredCamera(),
                    }), check == EvaCheck.Ready)
                    {
                        Tip = check == EvaCheck.Ready ? "" : Encoding.UTF8.GetString(EvaSuit.GetRefusalTooltip(check)),
                    });
                }
            }
        }

        // Keyframe animations (deploy / retract / actuate).
        Span<KeyframeAnimationModule> anims = part.SubtreeModules.Get<KeyframeAnimationModule>();
        if (anims.Length > 0 && part.Tree is { } animTree && animTree.States.TryGetTypeList(
            out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList animStates))
        {
            for (int i = 0; i < anims.Length; i++)
            {
                KeyframeAnimationModule anim = anims[i];
                var state = animStates.GetModuleAndState(anim).State.DeploymentState;
                if (anim.ShowDeployRetract)
                {
                    if (button >= 0 && state == KeyframeAnimationModule.DeploymentState.Retracted)
                        lines.Add(new(button, "Deploy", () =>
                        {
                            anim.TimeGoal = anim.Shared.Duration;
                            ApplyMirroredAnimMethod?.Invoke(anim, [anim.TimeGoal, KeyframeAnimationModule.DeploymentState.Retracted]);
                        }));
                    else if (button >= 0 && state == KeyframeAnimationModule.DeploymentState.Deployed)
                        lines.Add(new(button, "Retract", () =>
                        {
                            anim.TimeGoal = 0f;
                            ApplyMirroredAnimMethod?.Invoke(anim, [anim.TimeGoal, KeyframeAnimationModule.DeploymentState.Deployed]);
                        }));
                    if (label >= 0) lines.Add(new(label, $"State: {state}"));
                }
                else if (range >= 0 && anim.Shared.Duration > 0)
                {
                    float frac = Math.Clamp(anim.TimeGoal / anim.Shared.Duration, 0f, 1f);
                    lines.Add(new(range, "Actuate")
                    {
                        Place = frac,
                        Shown = $"{frac * 100f:0}%",
                        Set = place => anim.TimeGoal = (float)place * anim.Shared.Duration,
                    });
                }
            }
        }

        // Parachutes (full native parity: diameter, altitude, arm/disarm/force deploy/un-reef/cut, state).
        Parachute[] allChutes = part.SubtreeModules.Get<Parachute>().ToArray();
        if (allChutes.Length > 0)
        {
            int primaryCount = allChutes.Count(c => c.IsPrimaryOnPart);
            foreach (Parachute primary in allChutes)
            {
                if (!primary.IsPrimaryOnPart) continue;
                Parachute[] cluster = primary.Parent.Modules.Get<Parachute>().ToArray();
                if (primaryCount > 1 && label >= 0) lines.Add(new(label, $"Chutes on {primary.Parent.DisplayName}"));
                if (range >= 0 && primary.PartCanTuneDiameter && primary.Tuning.MaxDiameterM > primary.Tuning.MinDiameterM)
                {
                    float lo = primary.Tuning.MinDiameterM, hi = primary.Tuning.MaxDiameterM, cur = primary.Tuning.DiameterM;
                    lines.Add(new(range, "Canopy Diameter")
                    {
                        Place = Math.Clamp((cur - lo) / (hi - lo), 0f, 1f),
                        Shown = $"{cur.ToString("0.0", CultureInfo.InvariantCulture)} m",
                        Set = place => primary.SetDiameter(lo + (float)place * (hi - lo)),
                    });
                }
                if (range >= 0)
                {
                    float height = primary.Tuning.DeployAltitudeM;
                    lines.Add(new(range, Word("Altitude"))
                    {
                        Place = height <= 0 ? 0 : MathF.Log10(height + 1) / AltitudeLog,
                        Shown = height <= 0 ? Word("EngineOff") : height.ToString("0", CultureInfo.InvariantCulture),
                        Set = place => primary.SetDeployAltitude(MathF.Round(MathF.Pow(10, (float)place * AltitudeLog) - 1)),
                    });
                }
                if (button >= 0)
                {
                    if (cluster.Any(c => c.Fitted && c.IsEnabled && c.State == ChuteState.Stowed))
                        lines.Add(new(button, Word("DeployChute"), () => { foreach (var c in cluster) c.Arm(); }, control));
                    if (cluster.Any(c => c.State == ChuteState.Armed))
                        lines.Add(new(button, Word("Disarm"), () => { foreach (var c in cluster) c.Disarm(); }, control));
                    if (cluster.Any(c => c.Fitted && c.IsEnabled && c.State is ChuteState.Stowed or ChuteState.Armed))
                        lines.Add(new(button, "Force Deploy", () => { foreach (var c in cluster) if (c.IsEnabled) c.Deploy(); }, control));
                    if (cluster.Any(c => c.State == ChuteState.Reefed))
                        lines.Add(new(button, "Un-reef", () => { foreach (var c in cluster) if (c.State == ChuteState.Reefed) c.ReefElapsedS = c.Tuning.ReefDurationS; }, control));
                    if (cluster.Any(c => c.State is ChuteState.LineStretch or ChuteState.Reefed or ChuteState.Disreefing or ChuteState.Full))
                        lines.Add(new(button, KspWords.Of("#autoLOC_6001347", "Cut Chute"), () => { foreach (var c in cluster) c.CutAway(); }, control));
                }
                if (label >= 0) lines.Add(new(label, $"State: {ChuteStatus(cluster)}"));
            }
        }

        // Decouplers: action + enabled toggle.
        foreach (Decoupler decoupler in part.SubtreeModules.Get<Decoupler>())
        {
            if (decoupler.Connector.Connection is null) continue;
            string suffix = ModuleBase.TemplateDataBase.IsDefaultKey<Decoupler.TemplateData>(decoupler.TemplateId) ? "" : $" '{decoupler.TemplateId}'";
            if (button >= 0 && decoupler.IsEnabled)
                lines.Add(new(button, Word("Decouple") + suffix, () => ((IActivate)decoupler).Activate(v), !part.IsRoot && control));
            if (toggleRow >= 0)
            {
                bool enabled = decoupler.IsEnabled;
                lines.Add(new(toggleRow, $"Decoupler{suffix}", () => InputEvents.IEnableInputBuffer.Add(new InputEvents.IEnableInputData
                {
                    Target = decoupler, IsEnabled = !enabled,
                })) { Toggle = toggle >= 0, On = enabled, Shown = enabled ? "On" : "Off" });
            }
        }

        // RCS Thrusters.
        ThrusterController[] thrusters = part.SubtreeModules.Get<ThrusterController>().ToArray();
        if (thrusters.Length > 0 && toggleRow >= 0)
        {
            bool active = thrusters[0].IsActive;
            lines.Add(new(toggleRow, "RCS Thrusters", () =>
            {
                foreach (IActivate thruster in thrusters)
                    if (active) thruster.Deactivate(v);
                    else thruster.Activate(v);
            }, control) { Toggle = toggle >= 0, On = active, Shown = active ? "On" : "Off" });
        }

        // Engines.
        EngineController[] engines = part.SubtreeModules.Get<EngineController>().ToArray();
        if (engines.Length > 0 && button >= 0 && label >= 0)
        {
            bool on = engines[0].IsActive;
            lines.Add(new(button, Word(on ? "Shutdown" : "Activate"), () =>
            {
                foreach (IActivate engine in engines)
                    if (on) engine.Deactivate(v);
                    else engine.Activate(v);
            }, control));
            lines.Add(new(label, $"{Word("Status")}: {Word(!on ? "EngineOff" : SequenceList.GetEngineFuelVolumeFraction(part, v) == 0 ? "Flameout" : "Nominal")}"));
            if (choose >= 0 && engines[0].Rockets.Length > 0
                && engines[0].Rockets[0].Cores is [PlumbedCore { ResourceManager: { } manager }, ..])
            {
                int at = Math.Max(0, Array.IndexOf(Rules, manager.FlowRule));
                lines.Add(new(choose, Word("FuelFlow"))
                {
                    Place = Rules.Length > 1 ? at / (double)(Rules.Length - 1) : 0,
                    Shown = Short(manager.FlowRule),
                    Tip = Spaced(manager.FlowRule.ToString()),
                    Step = step =>
                    {
                        // As KSA's combo: every plumbed core of the part's engines, and what the save keeps.
                        FlowRule rule = Rules[(at + step + Rules.Length) % Rules.Length];
                        foreach (var engine in engines)
                            foreach (var rocket in engine.Rockets)
                                foreach (var core in rocket.Cores)
                                    if (core is PlumbedCore plumbed)
                                    {
                                        if (plumbed.ResourceManager is { } each) each.FlowRule = rule;
                                        plumbed.PersistedFlowRule = rule;
                                    }
                    },
                });
            }
        }

        // Power consumers (lights, probe power switch, storm standby, consumption & forecast).
        ReadOnlySpan<PowerConsumerState> pcStates = v.Parts.PowerConsumers.States;
        foreach (PowerConsumer pc in part.SubtreeModules.Get<PowerConsumer>())
        {
            PowerConsumerState st = (uint)pc.StatesIdx < (uint)pcStates.Length ? pcStates[pc.StatesIdx] : default;
            if (pc.LightSwitch && toggleRow >= 0)
            {
                bool lit = pc.LightIsActive;
                lines.Add(new(toggleRow, "Light", () => pc.SetLightIsActive(!lit)) { Toggle = toggle >= 0, On = lit, Shown = lit ? "On" : "Off" });
            }
            else if (pc.PowerSwitch)
            {
                if (choose >= 0)
                {
                    int at = Math.Max(0, Array.IndexOf(PowerModes, pc.Mode));
                    lines.Add(new(choose, "Power Switch")
                    {
                        Place = PowerModes.Length > 1 ? at / (double)(PowerModes.Length - 1) : 0,
                        Shown = pc.Mode.ToString(),
                        Step = step => pc.SetMode(PowerModes[(at + step + PowerModes.Length) % PowerModes.Length]),
                    });
                }
                if (toggleRow >= 0)
                {
                    bool standby = pc.StandbyInStorms;
                    lines.Add(new(toggleRow, "Storm Standby", () => pc.SetStandbyInStorms(!standby)) { Toggle = toggle >= 0, On = standby, Shown = standby ? "On" : "Off" });
                }
                if (label >= 0)
                {
                    string status = pc.Hold == PowerHold.Failed ? "Failed"
                        : pc.Mode == PowerSwitchMode.Off ? "Off"
                        : pc.Hold switch
                        {
                            PowerHold.StormStandby => "Storm standby",
                            PowerHold.AutoStandby => "Standby",
                            PowerHold.Rebooting => "Rebooting",
                            _ => st.Active ? "On" : "No power",
                        };
                    lines.Add(new(label, $"Power: {status}"));
                }
            }
            else if (label >= 0)
            {
                lines.Add(new(label, $"Power Active: {(st.Active ? "Yes" : "No")}"));
            }
            if (label >= 0) lines.Add(new(label, $"Consuming: {FormatPower(st.Consumed.Value())}"));
            if (label >= 0 && pc.PowerSwitch && pc.IsOn && pc.Parent.FullPart.Tree is { } pTree)
            {
                PowerForecast fc = PowerForecast.Compute(pTree, pc.Parent.FullPart);
                string left = fc.Drain switch
                {
                    PowerDrain.NotDraining => fc.Supply > fc.Draw ? "Charging" : "Not draining",
                    PowerDrain.Draining => FormatSpan(fc.Remaining.Seconds()),
                    PowerDrain.Empty => "Out of power",
                    PowerDrain.NoBattery => "No battery",
                    _ => "",
                };
                if (left.Length > 0) lines.Add(new(label, $"Power Left: {left}"));
            }
        }

        // Generators.
        ReadOnlySpan<GeneratorState> genStates = v.Parts.Generators.States;
        if (label >= 0)
            foreach (Generator gen in part.SubtreeModules.Get<Generator>())
            {
                GeneratorState st = (uint)gen.StatesIdx < (uint)genStates.Length ? genStates[gen.StatesIdx] : default;
                lines.Add(new(label, $"Generator: {(st.Active ? "Active" : "Inactive")} ({FormatPower(st.Produced.Value())})"));
            }

        // Solar panels & solar trackers.
        ReadOnlySpan<SolarPanelState> spStates = v.Parts.SolarPanels.States;
        if (label >= 0)
            foreach (SolarPanel sp in part.SubtreeModules.Get<SolarPanel>())
            {
                SolarPanelState st = (uint)sp.StatesIdx < (uint)spStates.Length ? spStates[sp.StatesIdx] : default;
                lines.Add(new(label, $"Solar: {(st.IsOccluded ? "Occluded" : st.Active ? "Active" : "Inactive")} ({st.SunEfficiency * 100.0:0.0}%)"));
                lines.Add(new(label, $"Produced: {FormatPower(st.Produced.Value())}"));
            }
        ReadOnlySpan<SolarTrackerState> stStates = v.Parts.SolarTrackers.States;
        if (label >= 0)
            foreach (SolarTracker stMod in part.SubtreeModules.Get<SolarTracker>())
            {
                SolarTrackerState st = (uint)stMod.StatesIdx < (uint)stStates.Length ? stStates[stMod.StatesIdx] : default;
                lines.Add(new(label, $"Tracker: {(st.IsOccluded ? "Occluded" : st.Active ? "Active" : "Inactive")}"));
            }

        // Avionics radiation dose.
        if (label >= 0 && Universe.Rules.Radiation)
            foreach (Avionics av in part.SubtreeModules.Get<Avionics>())
            {
                var health = av.ComputeHealth();
                string dose = health == AvionicsHealth.Failed ? "Failed" : $"{av.DoseGy:0.0} / {av.ToleranceGy:0} Gy";
                lines.Add(new(label, $"Radiation Dose: {dose}"));
                if (health != AvionicsHealth.Failed && !double.IsNaN(av.DoseRate))
                {
                    double left = av.ComputeSecondsLeft();
                    lines.Add(new(label, $"Radiation Life: {(left > Avionics.LIFETIME_SHOWN_SECONDS ? "Over 100 years" : FormatSpan(left))}"));
                }
            }

        // Magnetic scoops.
        if (ModuleStateful<MagneticScoop, MagneticScoopState, EmptyStruct, EmptyStruct>.TryGetFrom(v.Parts.States, out var scoopStates))
            foreach (MagneticScoop scoop in part.SubtreeModules.Get<MagneticScoop>())
            {
                if (toggleRow >= 0)
                {
                    bool on = scoop.IsOn;
                    lines.Add(new(toggleRow, "Scoop Field", () => scoop.IsOn = !on) { Toggle = toggle >= 0, On = on, Shown = on ? "On" : "Off" });
                }
                if (label >= 0)
                {
                    lines.Add(new(label, $"Capture Radius: {FormatDistance(scoop.CaptureRadius)}"));
                    lines.Add(new(label, $"Collecting: {FormatMassRate(scoopStates.States[scoop.StatesIdx].CollectionRate)}"));
                }
            }

        // Life support (Habitats).
        if (Universe.Rules.LifeSupport)
        {
            Span<Habitat> habitats = part.SubtreeModules.Get<Habitat>();
            if (habitats.Length > 0 && habitats[0] is { Zone: { } zone } && part.Tree is { } habTree)
            {
                zoneForecasts.Clear();
                LifeSupport.ComputeFlightZoneForecasts(habTree, LifeSupport.GetFlightAir(habTree), zoneForecasts);
                if (zone.Number - 1 >= 0 && zone.Number - 1 < zoneForecasts.Count)
                {
                    var fc = zoneForecasts[zone.Number - 1];
                    string prefix = zoneForecasts.Count > 1 ? $"Zone {zone.Number} · " : "";
                    string summary = fc.Kittens <= 0 ? "No crew"
                        : fc.Level == LifeSupportLevel.Out ? $"Out · {fc.LimitName}"
                        : $"Lasts {FormatSpan(fc.LevelRemaining.Seconds())} · {fc.LimitName}";
                    if (label >= 0) lines.Add(new(label, $"Life Support: {prefix}{summary}"));
                }
                if (button >= 0) lines.Add(new(button, "Life Support", () => LifeSupportWindow.Open(v)));
            }
        }

        // What the mod's systems add (UI/PartLines.cs): keys and fields, before the resources as KSP's modules come.
        foreach (var added in PartLines.Of(part, v))
            if ((added.Act is null ? label : button) is var row && row >= 0)
                lines.Add(new(row, added.Words, added.Act, added.Enabled && (control || added.Remote)));

        // Resources: liquid/gas tanks, solid motors, batteries.
        if (resource >= 0)
        {
            var states = v.Parts.Moles.States;
            int transfer = I("Row:Transfer:ResourceTransfer");
            bool power = part.Tree is { } tree && Tank.HasTransferPower(tree), blocked = part.Tree?.Transfer is { Running: true, Block: TransferBlock.FromUseDisabled };
            foreach (Tank tank in part.SubtreeModules.Get<Tank>())
            {
                foreach (var mole in tank.Moles)
                    lines.Add(new(resource, mole.SubstancePhase.Name, Tank: tank, Have: mole.GetStoredVolume(states[mole.StatesIdx].Mass) * 1000, Most: mole.ContainerVolume * 1000) { Bar = true });
                if (transfer < 0) continue;
                lines.Add(new(transfer, "", Tank: tank) { Transfer = true, Place = (power && tank.PropellantUseEnabled ? 1 : 0) + (power && !blocked ? 2 : 0) });
            }
            var seenMotors = new HashSet<ulong>();
            var motorEnum = part.SubtreeModules.GetUsing<SolidMotor>().GetEnumerator();
            while (motorEnum.MoveNext())
            {
                SolidMotor motor = motorEnum.Current;
                seenMotors.Add(motor.InstanceId);
                float mass = motor.ComputeGrainMass(states), frac = motor.FilledFraction(states);
                double most = frac > 1e-4f ? mass / frac : mass;
                lines.Add(new(resource, motor.Propellant.Name, Have: mass, Most: most) { Bar = true });
            }
            foreach (SolidGrainSegment seg in part.SubtreeModules.Get<SolidGrainSegment>())
            {
                if (seg.Motor is { } m)
                {
                    if (ReferenceEquals(m.Parent.FullPart, part.FullPart) || !seenMotors.Add(m.InstanceId)) continue;
                    float mass = m.ComputeGrainMass(states), frac = m.FilledFraction(states);
                    double most = frac > 1e-4f ? mass / frac : mass;
                    lines.Add(new(resource, m.Propellant.Name, Have: mass, Most: most) { Bar = true });
                }
                else if (seg.Propellant is { } prop)
                {
                    float mass = seg.Grain is { } g ? states[g.StatesIdx].Mass : 0f, frac = seg.FilledFraction(states);
                    double most = frac > 1e-4f ? mass / frac : mass;
                    lines.Add(new(resource, prop.Name, Have: mass, Most: most) { Bar = true });
                }
            }
            ReadOnlySpan<BatteryState> batStates = v.Parts.Batteries.States;
            foreach (Battery battery in part.SubtreeModules.Get<Battery>())
            {
                BatteryState st = (uint)battery.StatesIdx < (uint)batStates.Length ? batStates[battery.StatesIdx] : default;
                lines.Add(new(resource, "ElectricCharge", Have: st.Charge.Value() / 1000.0, Most: battery.MaximumCapacity.Value() / 1000.0) { Bar = true });
            }
        }
        return lines;
    }

    private float RowHeight(Line line)
    {
        var l = layout!;
        float h = l.Nodes[line.Row].H;
        if (line.Toggle && Under(line.Row, "TipText") is var tt && tt >= 0) h -= l.Nodes[tt].H;
        return h;
    }

    private void Windows(Frame f, FlightData d, float width, float height)
    {
        var l = layout!;
        int root = I("Row:PartActionWindow"), title = Under(root, "TitleBar"), viewport = Under(root, "Viewport"),
            content = Under(root, "Content"), bar = Under(root, "Scrollbar Vertical");
        if (root < 0 || title < 0 || content < 0) return;
        var w = l.Nodes[root];
        float[] pad = l.Nodes[content].Rows ?? [0, 0, 0, 0, 0];
        int numeric = Under(title, "Numeric Toggle"), pin = Under(title, "Pinned Toggle"), pinMark = pin >= 0 ? Under(pin, "Checkmark") : -1;
        for (int k = windows.Count - 1; k >= 0; k--)
            if (!ReferenceEquals(windows[k].Owner, d.Vehicle) || windows[k].Owner.IsDisposed) windows.RemoveAt(k);
        float maxH = MathF.Max(l.Nodes[title].H + 60, height - 120);
        for (int k = windows.Count - 1; k >= 0; k--)
        {
            var (part, owner, at, pinned, scroll) = windows[k];
            var lines = Lines(part, d.Vehicle);
            // The window's size, as in KSP: the title bar and the items, at most the screen less 60 px a side.
            float items = pad[1] + pad[4] + lines.Sum(RowHeight) + Math.Max(0, lines.Count - 1) * pad[0];
            float titleH = l.Nodes[title].H;
            float winH = Math.Min(titleH + items, maxH);
            Stretch(root, winH);
            float viewH = MathF.Max(1, winH - titleH);
            float maxScroll = MathF.Max(0, items - viewH);
            bool overflows = maxScroll > 0.5f;
            scroll = Math.Clamp(scroll, 0, maxScroll);
            float x = Math.Clamp((at.X - f.Origin.X) / f.Unit + 20, 20, width - w.W - 20), y = Math.Clamp((at.Y - f.Origin.Y) / f.Unit - 20, 20, height - 20 - w.H);
            Window(f, "##FlightKspPaw" + k, x, y, w.W, w.H, p =>
            {
                float2 off = new(x - w.X, y - w.Y);
                if (overflows && ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows))
                    scroll = Math.Clamp(scroll - ImGui.GetIO().MouseWheel * 36f, 0, maxScroll);
                if (Under(title, "Text") is var text && text >= 0) say[text] = part.DisplayName;
                // Static scrollbar node hidden; interactive KspWidgets.Scrollbar drawn below when content overflows.
                if (bar >= 0) hide[bar] = true;
                // The numeric toggle shows only for parts with numeric fields (none in KSA); the pin keeps the window.
                if (numeric >= 0) hide[numeric] = true;
                if (pinMark >= 0) show[pinMark] = pinned;
                Tree(p, root, w.End, off);
                var c = l.Nodes[content];
                float clipX = off.X + (viewport >= 0 ? l.Nodes[viewport].X : 0);
                float clipY = off.Y + (viewport >= 0 ? l.Nodes[viewport].Y : titleH);
                float clipW = overflows && bar >= 0 ? l.Nodes[bar].X - (viewport >= 0 ? l.Nodes[viewport].X : 0) : (viewport >= 0 ? l.Nodes[viewport].W : w.W);
                float clipH = viewport >= 0 ? l.Nodes[viewport].H : viewH;
                p.Clip(clipX, clipY, clipW, clipH);
                float down = pad[1] - scroll;
                for (int r = 0; r < lines.Count; r++)
                {
                    var line = lines[r];
                    var rn = l.Nodes[line.Row];
                    float rowH = RowHeight(line);
                    float rowY = off.Y + c.Y + down;
                    down += rowH + pad[0];
                    if (rowY + rowH <= clipY || rowY >= clipY + clipH) continue;
                    float2 ro = new(off.X + c.X + pad[2] - rn.X, rowY - rn.Y);
                    if (DrawLine(p, line, ro, k * 1024 + r)) line.Act?.Invoke();
                }
                p.Unclip();
                if (overflows && bar >= 0)
                {
                    var bn = l.Nodes[bar];
                    KspWidgets.Scrollbar(p, Sprite, "##pawscroll" + k, along: false, off.X + bn.X, off.Y + bn.Y, bn.W, bn.H, viewH / items, maxScroll, ref scroll, least: 24);
                }
                if (pin >= 0 && l.Nodes[pin] is var pn && p.Hit("##pawpin" + k, x + pn.X - w.X, y + pn.Y - w.Y, pn.W, pn.H))
                    pinned = !pinned;
                // The title bar, up to the pin, carries the window.
                var tn = l.Nodes[title];
                float grip = (pin >= 0 ? l.Nodes[pin].X : tn.X + tn.W) - tn.X;
                p.Hit("##pawdrag" + k, x + tn.X - w.X, y + tn.Y - w.Y, grip, tn.H);
                if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0))
                    at += ImGui.GetIO().MouseDelta;
            });
            windows[k] = (part, owner, at, pinned, scroll);
        }
    }

    /// <summary>Sets a tank as giver or taker in the vessel's transfer and starts it, as the game's own part window does; no side takes it out.</summary>
    private static void Move(Tank tank, TransferSide? side)
    {
        if (tank.Parent.FullPart.Tree is not { } tree) return;
        InputEvents.ResourceTransferBuffer.Add(new() { Tree = tree, Edit = side is null ? TransferEdit.Remove : TransferEdit.Add, Tank = tank, Side = side ?? default });
        if (side is not null) InputEvents.ResourceTransferBuffer.Add(new() { Tree = tree, Edit = TransferEdit.Start });
    }

    /// <summary>A line of a part's window drawn at an offset; true when its key was pressed.</summary>
    private bool DrawLine(Paint p, Line line, float2 at, int id)
    {
        var l = layout!;
        int row = line.Row;
        var rn = l.Nodes[row];
        if (line.Transfer && line.Tank is { } giver)
        {
            // Out, Stop, In; the way set shows pressed, a way KSA cannot run now dimmed.
            int done = (int)line.Place;
            TransferSide? way = giver.Parent.FullPart.Tree?.Transfer.SideOf(giver);
            var ways = new[] { ("ButtonOut", (TransferSide?)TransferSide.From, (done & 1) != 0), ("ButtonStop", null, true), ("ButtonIn", TransferSide.To, (done & 2) != 0) };
            foreach (var (name, mode, can) in ways)
                if (Under(row, name) is var b && b >= 0)
                {
                    var bn = l.Nodes[b];
                    bool chosen = mode is not null && way == mode;
                    pic[b] = chosen ? bn.State("Pressed") : can && Inside(p, at.X + bn.X, at.Y + bn.Y, bn.W, bn.H) ? bn.State("Highlighted") : null;
                    ink[b] = can ? 0 : 0x80FFFFFF;
                }
            Tree(p, row, rn.End, at);
            foreach (var (name, mode, can) in ways)
                if (Under(row, name) is var b && b >= 0 && Click(p, "##" + name + id, b, at) && can) Move(giver, mode);
            return false;
        }
        if (line.Toggle)
        {
            // Toggle button + name + status on a single compact 14 px row.
            int toggleNode = Under(row, "Toggle"), img = toggleNode >= 0 ? Under(toggleNode, "ToggleImage") : -1;
            int name = Under(row, "Name"), status = Under(row, "Status"), tipNode = Under(row, "TipText");
            if (name >= 0) say[name] = line.Words;
            if (status >= 0) say[status] = line.Shown;
            if (tipNode >= 0) hide[tipNode] = true;
            if (toggleNode >= 0)
            {
                var tn = l.Nodes[toggleNode];
                bool over = Inside(p, at.X + tn.X, at.Y + tn.Y, tn.W, tn.H);
                string? state = !line.Enabled ? tn.State("Disabled") : line.On ? tn.State("On") : over ? tn.State("Highlighted") : tn.State("Off");
                pic[toggleNode] = state;
                if (img >= 0) pic[img] = state;
            }
            Tree(p, row, rn.End, at);
            if (toggleNode < 0) return false;
            bool clicked = Click(p, "##tog" + id, toggleNode, at) && line.Enabled;
            if (Hovered && line.Tip.Length > 0) tip = line.Tip;
            return clicked;
        }
        if (line.Set is { } set)
        {
            // A slider: its name and amount, the bar filled to the value, the knob at the fill's end; a press or drag on
            // the bar sets it.
            int fill = Under(row, "Fill"), handle = fill >= 0 ? Under(fill, "Handle") : -1, bed = Under(row, "Background");
            if (Under(row, "Name") is var name && name >= 0) say[name] = line.Words;
            if (Under(row, "Amount") is var amount && amount >= 0) say[amount] = line.Shown;
            Level(fill, line.Place);
            if (fill >= 0) hide[fill] = false;
            if (handle >= 0) shift[handle] = new float2(MathF.Max(0, l.Nodes[fill].W) - extra[fill].Laid.W, 0);
            Tree(p, row, rn.End, at);
            if (bed >= 0)
            {
                var bn = l.Nodes[bed];
                bool down = p.Hit("##range" + id, at.X + bn.X, at.Y + bn.Y, bn.W, bn.H);
                if (down || ImGui.IsItemActive()) set(Math.Clamp((p.MouseX - at.X - bn.X) / bn.W, 0, 1));
            }
            return false;
        }
        if (line.Step is { } step)
        {
            // A chooser: name and option, the bar at the option's place, << and >> to step.
            int fill = Under(row, "Fill");
            if (Under(row, "Name") is var name && name >= 0) say[name] = line.Words;
            if (Under(row, "Value") is var value && value >= 0 && l.Nodes[value] is var vn)
            {
                say[value] = line.Shown;
                if (line.Tip.Length > 0 && Inside(p, at.X + vn.X, at.Y + vn.Y, vn.W, vn.H)) tip = line.Tip;
            }
            Level(fill, line.Place);
            foreach (string side in new[] { "Dec", "Inc" })
                if (Under(row, side) is var b && b >= 0 && l.Nodes[b] is var bn)
                    pic[b] = Inside(p, at.X + bn.X, at.Y + bn.Y, bn.W, bn.H) ? bn.State("Highlighted") : null;
            Tree(p, row, rn.End, at);
            if (Under(row, "Dec") is var dec && dec >= 0 && Click(p, "##dec" + id, dec, at)) step(-1);
            if (Under(row, "Inc") is var inc && inc >= 0 && Click(p, "##inc" + id, inc, at)) step(1);
            return false;
        }
        if (line.Bar || line.Tank is not null)
        {
            // A resource: the bar's fill, amount and capacity (two decimals under 100), and flow switch for tanks.
            int flow = Under(row, "FieldToggle"), image = flow >= 0 ? Under(flow, "ToggleImage") : -1;
            if (Under(row, "Name") is var name && name >= 0) say[name] = line.Words;
            if (Under(row, "Amount") is var amount && amount >= 0) say[amount] = Number(line.Have, true);
            if (Under(row, "Total") is var total && total >= 0) say[total] = Number(line.Most, true);
            Level(Under(row, "Fill"), line.Most > 0 ? line.Have / line.Most : 0);
            if (line.Tank is { } tank)
            {
                if (flow >= 0) hide[flow] = false;
                if (image >= 0) pic[image] = l.Nodes[flow].State(tank.PropellantUseEnabled ? "On" : "Off");
                Tree(p, row, rn.End, at);
                if (flow >= 0 && Click(p, "##flow" + id, flow, at))
                    InputEvents.TankPropellantUseChangeBuffer.Add(new InputEvents.TankPropellantUseChangeData { Tank = tank, Enabled = !tank.PropellantUseEnabled });
            }
            else
            {
                if (flow >= 0) hide[flow] = true;
                Tree(p, row, rn.End, at);
            }
            return false;
        }
        int key = Under(row, "Button"), words = Under(row, key >= 0 ? "Text" : "LabelText");
        if (words >= 0) say[words] = line.Words;
        if (key < 0)
        {
            Tree(p, row, rn.End, at);
            return false;
        }
        var kn = l.Nodes[key];
        bool overKey = Inside(p, at.X + kn.X, at.Y + kn.Y, kn.W, kn.H);
        pic[key] = !line.Enabled ? kn.State("Disabled") : overKey ? kn.State(ImGui.IsMouseDown(ImGuiMouseButton.Left) ? "Pressed" : "Highlighted") : null;
        Tree(p, row, rn.End, at);
        bool hit = Click(p, "##key" + id, key, at);
        if (Hovered && line.Tip.Length > 0) tip = line.Tip;
        return hit && line.Enabled;
    }

    /// <summary>An unseen button over a node drawn at an offset (a row's); true when clicked.</summary>
    private bool Click(Paint p, string id, int i, float2 at)
    {
        var n = layout!.Nodes[i];
        bool clicked = p.Hit(id, at.X + n.X, at.Y + n.Y, n.W, n.H);
        Hovered = ImGui.IsItemHovered();
        return clicked;
    }
}
