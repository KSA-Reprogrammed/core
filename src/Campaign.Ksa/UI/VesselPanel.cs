using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>One experiment on the vessel, as a skin shows it.</summary>
internal sealed record Row(PartKey Key, ExperimentDefinition Experiment, bool On, bool Running, bool Here, float Fill,
    double Have, double Worth, double SecondsLeft, string Note, bool Trouble, string Detail, SubjectId? Subject = null)
{
    internal int Id => HashCode.Combine(Key, Experiment.Id);
}

/// <summary>One antenna as a rail of stops: IN, OUT, SEND when it deploys; OFF, SEND when it is fixed.</summary>
internal sealed record Aerial(EquipmentPart Part, string Name, string[] Stops, int Stop, bool Moving, bool Sending, string Note)
{
    internal int Id => HashCode.Combine(Part.Key, 7);
}

/// <summary>Something on a drive: a file an antenna can send, or a sample that has to come home.</summary>
internal sealed record Cargo(string Title, string Where, double Mb, double Science, bool Sample);

/// <summary>Everything the science panel shows for one vessel, gathered once a frame.</summary>
internal sealed record Model(Vehicle Vessel, string Name, string Where, string[] Biomes, int BiomeIndex, double Science,
    double Charge, double Capacity, bool Antenna, LinkQuality Link, double Files, double FileCapacity, double Samples,
    int SampleSlots, bool CanRecover, List<Row> Rows, List<Aerial> Aerials, string[] Levels, int LevelIndex, double?[][] LeftAt,
    bool Landed, double PowerRate, double Altitude, double[] Floors, List<(string Name, double Watts)> Drains, List<Cargo> Stored,
    double Distance, double BaseRate, double SignalExponent,
    string Home, string Body, bool Remote, string Flown, Status Ship)
{
    /// <summary>Power as time, not a level: how long until the battery is empty or full; its level when it holds steady.</summary>
    internal (string Big, string Small) PowerClock => PowerRate switch
    {
        < -0.01 when Charge > 0 => (VesselPanel.Clock(Charge / -PowerRate), "UNTIL EMPTY"),
        > 0.01 when Charge < Capacity * 0.995 => (VesselPanel.Clock((Capacity - Charge) / PowerRate), "UNTIL FULL"),
        _ => ($"{Power * 100:0}%", VesselPanel.Energy(Charge))
    };

    /// <summary>What is left to earn at a height over a biome with the instruments on board: a number, DONE, or nothing to do there.</summary>
    internal string Left(int level, int biome) => LeftAt[level][biome] switch
    {
        null => "--",
        < 0.005 => "DONE",
        { } left => $"{left:0.0}"
    };

    /// <summary>Where the most is left to earn: height, biome, how much. Null when nothing is left anywhere.</summary>
    internal (int Level, int Biome, double Left)? Best
    {
        get
        {
            (int, int, double)? best = null;
            for (int level = 0; level < Levels.Length; level++)
                for (int biome = 0; biome < Biomes.Length; biome++)
                    if (LeftAt[level][biome] is { } left && left > 0.005 && left > (best?.Item3 ?? 0)) best = (level, biome, left);
            return best;
        }
    }

    /// <summary>Every instrument that can work here is switched on / every instrument is switched off: what latches RUN ALL and STOP ALL.</summary>
    internal bool AllOn => Rows.Exists(r => r.Here) && Rows.TrueForAll(r => r.On || !r.Here);
    internal bool AllOff => Rows.TrueForAll(r => !r.On);

    /// <summary>
    /// How far up its band of heights the vessel is: 0 on the band's floor, 1 at its ceiling. A band that starts
    /// above the ground is read in ratios, as altitudes are; the last has no ceiling, so 1 is never reached there.
    /// </summary>
    internal float Climb
    {
        get
        {
            double floor = Floors[LevelIndex], altitude = Math.Max(Altitude, floor);
            if (Landed || altitude <= 0) return 0;
            if (LevelIndex + 1 >= Floors.Length) return (float)(1 - floor / altitude);
            double ceiling = Floors[LevelIndex + 1];
            if (ceiling <= floor) return 0;
            return (float)Math.Clamp(floor > 0 ? Math.Log(altitude / floor) / Math.Log(ceiling / floor) : altitude / ceiling, 0, 1);
        }
    }

    /// <summary>Megabytes a second the antennas now sending would manage at a distance.</summary>
    internal double RateAt(double meters) =>
        BaseRate * Math.Pow(LinkRules.Strength(meters, Link.MaxRangeMeters), SignalExponent);

    internal float Power => Capacity > 0 ? (float)Math.Clamp(Charge / Capacity, 0, 1) : 0;

    internal string LinkNote => !Antenna ? "NO ANTENNA" : Link.Status switch
    {
        TransmissionStatus.Sending => $"{Link.MbPerSecond * 1000:0.#} kB/s",
        TransmissionStatus.NoLink => "HOME HIDDEN",
        TransmissionStatus.OutOfRange => "OUT OF RANGE",
        _ => "ANTENNA OFF"
    };
}

/// <summary>
/// The vessel panel, drawn by hand as a console (<see cref="CrtSkin"/>): the vessel flown, or another the picker
/// holds it on. Any vessel has one, with or without science aboard. This class keeps the model, the actions and
/// the feel of the controls; the skin only decides where things go and what they look like.
/// </summary>
internal static class VesselPanel
{
    private const float HoldSeconds = 0.8f;
    /// <summary>The console's pages, in the order of its keys; then its setup, and the welcome that walks through it (<see cref="PanelWelcome"/>).</summary>
    internal const int Ship = 0, Survey = 1, Power = 2, Link = 3, Data = 4, Setup = 5, Welcome = 6;
    private static readonly Dictionary<int, (float At, float Speed)> Springs = [];
    private static double lastTime;
    private static float frameSeconds;
    private static int heldId;
    private static double heldSince;
    private static bool heldFired;

    private static int? picked;
    private static string pickedAt = "";
    private static Vehicle? watched;
    /// <summary>The vessel the picker holds the panel on; null follows the one flown.</summary>
    private static Vehicle? held;
    /// <summary>Where a proof wants the panel, in pixels from the screen's corner: out of the way of what it clicks.</summary>
    internal static float2? MoveTo;
    /// <summary>What the panel drew this frame; null when it drew nothing.</summary>
    internal static Model? Drawn { get; private set; }

    /// <summary>Holds the panel on a vessel; on the one flown (or null) it follows whichever is flown again.</summary>
    internal static void Watch(Vehicle? vessel) => held = vessel;

    private static string hint = "";
    /// <summary>What the pointer was over last frame, in words: the panel's status line shows it, where a tooltip would have been.</summary>
    internal static string Hinted { get; private set; } = "";
    internal static void Hint(string text) => hint = text.ToUpperInvariant();

    private static float? dragged, grabbed;
    /// <summary>How large the panel is drawn: as kept, or as the corner is being dragged.</summary>
    private static float Zoom => dragged ?? CampaignRuntime.Panel.Zoom;

    /// <summary>
    /// The vessel's name as the key that opens the picker: a steady dot before it on the vessel flown, and after it
    /// a chevron that turns over while the list is up.
    /// </summary>
    internal static void VesselKey(Paint p, Model model, float x, float y, float size, int most, uint colour, bool glow = false)
    {
        string name = model.Name.Length > most ? model.Name[..most] : model.Name;
        if (!model.Remote) p.Dot(x + 5, y + size * 0.55f, 4, colour);
        float nameX = model.Remote ? x : x + 16, width = p.Text(nameX, y, size, colour, name, glow: glow);
        float cx = nameX + width + 12, cy = y + size * 0.55f, tip = ShipPicker.Open ? -3 : 3;
        p.Line(cx - 5, cy - tip, cx, cy + tip, colour, 2);
        p.Line(cx, cy + tip, cx + 5, cy - tip, colour, 2);
        if (p.Hit("vessel", x, y - 2, cx + 8 - x, size + 6))
        {
            // Folded, the panel opens out on the list.
            if (CampaignRuntime.Panel.Folded) Fold();
            ShipPicker.Toggle();
        }
        if (ImGui.IsItemHovered()) Hint(ShipPicker.Open ? "Put the list away" : "Pick the vessel this panel shows");
    }

    private const float FoldSeconds = 0.3f;
    /// <summary>When the panel last began to fold or to open out.</summary>
    private static double foldedAt = -FoldSeconds;

    /// <summary>How far folded the panel is drawn: 0 open, 1 down to its top line and its status line. It glides between, slowing as it arrives.</summary>
    internal static float Folding
    {
        get
        {
            float t = (float)Math.Clamp((ImGui.GetTime() - foldedAt) / FoldSeconds, 0, 1), eased = 1 - (1 - t) * (1 - t) * (1 - t);
            return CampaignRuntime.Panel.Folded ? eased : 1 - eased;
        }
    }

    /// <summary>
    /// Folds the panel down to its top line and its status line, or opens it out again; caught on the way, it
    /// turns back from where it got to. Folding puts the picker's list away. Kept, like the panel's size.
    /// </summary>
    internal static void Fold()
    {
        var options = CampaignRuntime.Panel;
        // How far along the new glide the panel already stands: it starts where the old one is.
        float done = options.Folded ? 1 - Folding : Folding;
        foldedAt = ImGui.GetTime() - (1 - MathF.Cbrt(1 - done)) * FoldSeconds;
        if (!options.Folded && ShipPicker.Open) ShipPicker.Toggle();
        CampaignRuntime.Panel = options with { Folded = !options.Folded };
    }

    /// <summary>
    /// The corner the panel is sized by, pressed into the case at (x, y): dragged, the whole panel grows or shrinks
    /// under the pointer; a double click sets it back. The size is kept when the corner is let go.
    /// </summary>
    internal static void Grip(Paint p, float x, float y, uint groove, uint light)
    {
        for (int i = 1; i <= 3; i++)
        {
            p.Line(x - i * 6, y, x, y - i * 6, groove, 1.6f);
            p.Line(x - i * 6 + 1.6f, y, x, y - i * 6 + 1.6f, light, 1);
        }
        p.Hit("size", x - 22, y - 22, 24, 24, ImGuiMouseCursor.ResizeNWSE);
        float pulled = ImGui.GetMousePos().X - ImGui.GetWindowPos().X;
        if (ImGui.IsItemActive())
        {
            // The point taken hold of stays under the pointer.
            grabbed ??= pulled / p.Unit;
            dragged = Math.Clamp(pulled / (grabbed.Value * ImGuiHelper.InterfaceScale), PanelOptions.SmallestZoom, PanelOptions.LargestZoom);
        }
        else if (dragged is { } zoom)
        {
            CampaignRuntime.Panel = CampaignRuntime.Panel with { Zoom = zoom };
            dragged = grabbed = null;
        }
        if (!ImGui.IsItemHovered()) return;
        Hint("Drag to size the panel. A double click sets it back.");
        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) CampaignRuntime.Panel = CampaignRuntime.Panel with { Zoom = new PanelOptions().Zoom };
    }
    private static double watchedAt, watchedCharge, powerRate;

    /// <summary>The battery's level over game time, oldest first: what the power page draws its trace from.</summary>
    internal static readonly List<(double At, float Level)> History = [];

    /// <summary>Which page the console shows, which drawing of it (the survey, power, link and data pages have two), and when that last changed.</summary>
    internal static int Page { get; set; }
    internal static readonly int[] Variant = new int[Welcome + 1];
    internal static double PageAt { get; private set; }
    /// <summary>The panel has been drawn once this session: whether to start on the welcome is settled.</summary>
    private static bool greeted;

    /// <summary>Opens a page; the picker's list, if it is up, makes way. Leaving the welcome, however, counts as having had it.</summary>
    internal static void Show(int page)
    {
        if (page == Page && !ShipPicker.Open) return;
        if (ShipPicker.Open) ShipPicker.Toggle();
        if (Page == Welcome && page != Welcome && !CampaignRuntime.Panel.Welcomed) CampaignRuntime.Panel = CampaignRuntime.Panel with { Welcomed = true };
        (Page, PageAt) = (page, ImGui.GetTime());
    }

    /// <summary>The picture changes as on a new page, the page staying: the welcome's steps turn so.</summary>
    internal static void Turn() => PageAt = ImGui.GetTime();

    internal static void NextVariant()
    {
        if (Page is Ship or Setup or Welcome) return;
        Variant[Page] = (Variant[Page] + 1) % 2;
        PageAt = ImGui.GetTime();
    }

    /// <summary>
    /// The biome the survey shows: the one under the vessel, until the player steps to another (the arrows beside
    /// its name, or a row of the full table). A step back onto the vessel's own, or another body, follows it again.
    /// </summary>
    internal static int Shown(Model model) =>
        picked is { } biome && pickedAt == model.Body && biome < model.Biomes.Length ? biome : model.BiomeIndex;

    internal static void Pick(Model model, int biome)
    {
        int count = model.Biomes.Length;
        biome = ((biome % count) + count) % count;
        (picked, pickedAt) = (biome == model.BiomeIndex ? null : biome, model.Body);
    }

    /// <summary>A height above the ground: to the metre while that still says something.</summary>
    internal static string Height(double meters) => meters < 10000 ? $"{Math.Max(0, meters):0} M" : Far(meters);

    internal static string Far(double meters) => meters switch
    {
        >= 1e9 => $"{meters / 1e9:0.##} GM",
        >= 1e6 => $"{meters / 1e6:0.#} MM",
        _ => $"{meters / 1000:0} KM"
    };

    internal static void Draw()
    {
        var options = CampaignRuntime.Panel;
        PanelCursor.Shape = options.Pointer;
        CrtSkin.Colour(options.Colour);
        CrtSkin.Slim = options.Border == PanelBorder.Slim;
        (Hinted, hint) = (hint, "");
        // A vessel's panel: not at the space center, where none is flown.
        if (!Program.IsLoaded || Program.ControlledVehicle is null || Program.MainViewport.BaseCamera.Following?.GetType().Name == "KscSite"
            || CampaignRuntime.State is not { } state || Read(state, options.Refresh) is not { } model)
        {
            Drawn = null;
            return;
        }
        Drawn = model;
        // The first time a panel shows, it starts on its welcome.
        if (!greeted)
        {
            greeted = true;
            if (!options.Welcomed) PanelWelcome.Begin();
        }

        Tick();

        float unit = ImGuiHelper.InterfaceScale * Zoom;
        var size = CrtSkin.Size(model);
        // Right of the screen's middle, clear of the vessel; never off a small screen.
        var view = ImGui.GetMainViewport();
        var screen = view.Size;
        ImGui.SetNextWindowPos(view.Pos + new float2(MathF.Min(screen.X * 0.5f + 420 * unit, screen.X - (size.X + 30) * unit), 140 * unit), ImGuiCond.FirstUseEver);
        if (MoveTo is { } to) ImGui.SetNextWindowPos(view.Pos + to, ImGuiCond.Always);
        MoveTo = null;
        ImGui.SetNextWindowSize(size * unit, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, in ConsoleStyle.Transparent);
        ImGui.PushStyleColor(ImGuiCol.Border, in ConsoleStyle.Transparent);
        if (ImGui.Begin("##VesselPanel", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var paint = new Paint(ImGui.GetWindowDrawList(), ImGui.GetWindowPos() - CrtSkin.Origin * unit, unit, Sheet.FontRatio());
            // The player's setup: the typeface, and how much a screen does to its picture.
            Paint.Face = FaceOf(options.Face);
            (Paint.Glow, Tube.Effects) = (options.Effects != ScreenEffects.Flat, options.Effects);
            try { CrtSkin.Draw(paint, model); }
            finally { (Paint.Face, Paint.Glow, Tube.Effects) = (null, true, ScreenEffects.Full); }
            // On the panel the pointer is the panel's own.
            PanelCursor.Draw(ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && CrtSkin.Covers(paint, model), CrtSkin.Mark);
        }
        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();
    }

    /// <summary>The font a typeface choice is set in; null is the game's own.</summary>
    internal static ImFontPtr? FaceOf(PanelFace face) => face switch { PanelFace.Mono => Faces.Typewriter, PanelFace.Narrow => Faces.Stamp, _ => null };

    /// <summary>Measures the frame once, whichever panel asks first: what every spring and key moves by.</summary>
    internal static void Tick()
    {
        double now = ImGui.GetTime();
        if (now == lastTime) return;
        frameSeconds = (float)Math.Clamp(now - lastTime, 0, 0.05);
        lastTime = now;
    }

    // ---- Actions the skin calls ----

    internal static void Toggle(Row row) => CampaignRuntime.SetInstrument(row.Key, row.Experiment.Id, !row.On);

    internal static void RunAll(Model model, bool on)
    {
        foreach (var row in model.Rows)
            if (row.On != on && (row.Here || !on)) CampaignRuntime.SetInstrument(row.Key, row.Experiment.Id, on);
    }

    internal static void Recover(Model model) => CampaignRuntime.Recover(model.Vessel);

    private static string warpingTo = "";

    /// <summary>The warp a key of the panel started is still running.</summary>
    internal static bool Warping(string id) => Universe.IsAutoWarpActive && warpingTo == id;

    /// <summary>Warps to half a minute before a moment that many seconds ahead; asked again while it runs, stops it.</summary>
    internal static void Warp(string id, double seconds)
    {
        if (Warping(id))
        {
            Universe.AutoWarpStop(resetSimulationSpeed: true);
            return;
        }
        warpingTo = id;
        Universe.AutoWarpTo(Universe.GetElapsedTime() + (seconds - 30));
    }

    /// <summary>The panel back on the vessel flown.</summary>
    internal static void Back() => held = null;

    internal static void Flip(Model model, Switch group)
    {
        ActionGroups.Groups.Toggle(model.Vessel, group.Group);
        Stale();
    }

    /// <summary>Takes the vessel the panel is held on under the hands; the view goes to it.</summary>
    internal static void Fly(Model model)
    {
        Program.ControlledVehicle = model.Vessel;
        Program.MainViewport.GetCamera().SetFollow(model.Vessel, tidalLocking: true);
    }

    /// <summary>The vessel the panel is held on is what the flown one steers for.</summary>
    internal static bool Targeted(Model model) => ReferenceEquals(Program.ControlledVehicle?.Target, model.Vessel);

    internal static void Target(Model model) => Program.ControlledVehicle?.SetTarget(Targeted(model) ? null : model.Vessel);

    /// <summary>The view is on the vessel the panel is held on, the hands still on the flown one.</summary>
    internal static bool Viewed(Model model) => ReferenceEquals(Program.MainViewport.GetCamera().Following, model.Vessel);

    internal static void View(Model model)
    {
        if ((Viewed(model) ? Program.ControlledVehicle : model.Vessel) is { } vessel)
            Program.MainViewport.GetCamera().SetFollow(vessel, tidalLocking: true, changeControl: false);
    }

    /// <summary>Moves an antenna's rail to a stop. Retracting leaves the transmit switch alone, so extending again resumes.</summary>
    internal static void SetStop(Aerial aerial, int stop)
    {
        if (aerial.Moving || stop == aerial.Stop) return;
        bool send = stop == aerial.Stops.Length - 1;
        if (aerial.Stops.Length == 2)
        {
            CampaignRuntime.SetTransmitter(aerial.Part.Key, send);
            return;
        }
        bool extended = aerial.Stop > 0;
        if (stop == 0) { PartAnimations.Move(aerial.Part.Part, false); return; }
        if (!extended) PartAnimations.Move(aerial.Part.Part, true);
        CampaignRuntime.SetTransmitter(aerial.Part.Key, send);
    }

    // ---- Control feel ----

    /// <summary>
    /// A value that chases its target with a little overshoot: pucks, keys and lamps settle instead of jumping.
    /// <paramref name="click"/> makes it a stiff, heavily damped latch: it snaps home and stops.
    /// </summary>
    internal static float Spring(int id, float target, bool click = false)
    {
        if (!Springs.TryGetValue(id, out var spring)) spring = (target, 0);
        // A click is fast and dead: home in under a tenth of a second, no bounce to speak of.
        var (stiff, damp) = click ? (2600f, 94f) : (520f, 30f);
        // Two half steps: a stiff spring over one long frame would overshoot itself.
        for (int half = 0; half < 2; half++)
        {
            spring.Speed += ((target - spring.At) * stiff - spring.Speed * damp) * frameSeconds / 2;
            spring.At += spring.Speed * frameSeconds / 2;
        }
        Springs[id] = spring;
        return spring.At;
    }

    private static readonly Dictionary<int, (bool Down, double ReleasedAt)> Presses = [];

    /// <summary>
    /// How far down a key is, as a real latching key moves: a finger takes it almost all the way and holds it
    /// there; letting go is the last push, where it clicks home and takes effect. Then it stays if it latched,
    /// or comes back up.
    /// </summary>
    internal static float Travel(int id, bool down, bool latched, bool hovered, float depth)
    {
        double now = ImGui.GetTime();
        Presses.TryGetValue(id, out var press);
        if (press.Down && !down) press.ReleasedAt = now;
        Presses[id] = (down, press.ReleasedAt);
        // The click lasts long enough to cover the moment before the game reports the new state.
        bool clicking = !down && press.ReleasedAt > 0 && now - press.ReleasedAt < 0.06;
        float target = down ? depth * 0.95f : latched || clicking ? depth : hovered ? depth * 0.1f : 0;
        if (!Springs.TryGetValue(id, out var key)) key = (target, 0);
        if (down || target >= key.At - 0.001f) return Math.Clamp(Spring(id, target, click: true), -0.5f, depth + 0.5f);

        // Coming up is a compressed spring let go, not an ease: it pushes hardest at the start, is moving
        // fastest when it meets its stop, and stops there dead.
        float push = (key.At - target) * 900 + depth * 900;
        key.Speed = MathF.Min(key.Speed, 0) - push * frameSeconds;
        key.At += key.Speed * frameSeconds;
        if (key.At <= target) key = (target, 0);
        Springs[id] = key;
        return key.At;
    }

    /// <summary>Hold-to-commit: how far along a held control is (0-1), and whether it has just fired. One fire per hold.</summary>
    internal static float Hold(int id, bool held, out bool fired)
    {
        fired = false;
        if (!held)
        {
            if (heldId == id) heldId = 0;
            return 0;
        }
        if (heldId != id) { heldId = id; heldSince = ImGui.GetTime(); heldFired = false; }
        float done = (float)Math.Clamp((ImGui.GetTime() - heldSince) / HoldSeconds, 0, 1);
        if (done >= 1 && !heldFired) fired = heldFired = true;
        return done;
    }

    /// <summary>A rail's hit area and where its puck stands (in stops, fractional while it moves or is dragged).</summary>
    internal static float Rail(Paint paint, Aerial aerial, float x, float y, float w, float h)
    {
        float cell = w / aerial.Stops.Length;
        int under = Math.Clamp((int)((paint.MouseX - x) / cell), 0, aerial.Stops.Length - 1);
        ImGui.PushID(aerial.Id);
        if (paint.Hit("rail", x, y, w, h)) SetStop(aerial, under);
        bool dragging = ImGui.IsItemActive() && !aerial.Moving;
        ImGui.PopID();
        // Held or not, the puck glides to where it is wanted: it never jumps under the pointer.
        return Spring(aerial.Id, dragging ? Math.Clamp((paint.MouseX - x) / cell - 0.5f, 0, aerial.Stops.Length - 1) : aerial.Stop);
    }

    internal static string Clock(double seconds) => seconds switch
    {
        >= 360000 => $"{seconds / 86400:0}d",
        >= 3600 => $"{(int)(seconds / 3600)}h{(int)(seconds % 3600 / 60):00}",
        _ => $"{(int)(seconds / 60)}:{(int)(seconds % 60):00}"
    };

    internal static string Energy(double joules) => joules >= 10000 ? $"{joules / 1000:0.#} kJ" : $"{joules:0} J";

    // ---- Model ----

    private static Model? read;
    private static double readAt;
    private static int fresh;

    /// <summary>The next frame reads the vessel again, whatever the pace.</summary>
    private static void Stale() => fresh = 1;

    /// <summary>
    /// The model at the pace the player chose. It is read again at once when the vessel shown changes, and while
    /// the mouse works the panel and the frame after, so what a click did shows without a wait.
    /// </summary>
    private static Model? Read(CampaignState state, PanelRefresh pace)
    {
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseReleased(ImGuiMouseButton.Left)) fresh = 2;
        double now = ImGui.GetTime();
        float every = pace switch { PanelRefresh.Fast => 0.1f, PanelRefresh.Slow => 0.5f, _ => 0 };
        if (fresh-- <= 0 && now - readAt < every && read is { Vessel.IsDisposed: false } kept
            && ReferenceEquals(kept.Vessel, held is { IsDisposed: false } ? held : Program.ControlledVehicle))
            return kept;
        fresh = Math.Max(fresh, 0);
        readAt = now;
        return read = Gather(state);
    }

    private static Model? Gather(CampaignState state)
    {
        var content = CampaignRuntime.Content;
        // The vessel flown, or the one the picker holds the panel on while it lasts; with or without science aboard.
        if (held is { IsDisposed: true } || ReferenceEquals(held, Program.ControlledVehicle)) held = null;
        if ((held ?? Program.ControlledVehicle) is not { IsDisposed: false, Parts.Root: { } root } vessel) return null;
        var parts = EquipmentIndex.ByVessel.GetValueOrDefault(vessel) ?? [];
        var conditions = ConditionsMonitor.Sample(vessel) ?? ConditionsMonitor.Now(vessel);

        var situation = Situations.Classify(content.Body(conditions.Body.Id), conditions);
        string biome = content.BiomeAt(conditions.Body.Id, conditions.LatitudeDegrees, conditions.LongitudeDegrees);
        var (capacity, charge) = NativeCircuit.Read(vessel, parts.Length > 0 ? parts[0].Part : root);

        // How the battery and the latitude are moving, from one look to the next, in game time.
        double clock = Universe.GetElapsedSeconds();
        if (!ReferenceEquals(watched, vessel) || clock < watchedAt)
        {
            (watched, watchedAt, watchedCharge, powerRate) = (vessel, clock, charge, 0);
            History.Clear();
        }
        else if (clock - watchedAt >= 1)
        {
            powerRate = powerRate * 0.5 + (charge - watchedCharge) / (clock - watchedAt) * 0.5;
            (watchedAt, watchedCharge) = (clock, charge);
            if (capacity > 0 && (History.Count == 0 || clock - History[^1].At >= 5))
            {
                History.Add((clock, (float)Math.Clamp(charge / capacity, 0, 1)));
                if (History.Count > 240) History.RemoveAt(0);
            }
        }

        var rows = new List<Row>();
        var stored = new List<Cargo>();
        var drains = new List<(string Name, double Watts)>();
        var aerials = new List<Aerial>();
        var sending = new List<TransmitterDefinition>();
        double files = 0, fileCapacity = 0, samples = 0;
        int sampleSlots = 0;
        bool antenna = false;
        foreach (var part in parts)
        {
            if (!state.Equipment.TryGetValue(part.Key, out var equipment) || !content.TryEquipment(equipment.PartId, out var definition)) continue;
            double partFiles = VesselSimulation.Stored(content, equipment, samples: false), partSamples = VesselSimulation.Stored(content, equipment, samples: true);
            files += partFiles;
            samples += partSamples;
            var (data, sampleMb) = definition.Drive?.Capacity(state.UnlockedNodes, state.Mode) ?? (0, 0);
            // A drive without limit (a character's on EVA) shows what it carries.
            fileCapacity += double.IsFinite(data) ? data : partFiles;
            sampleSlots += double.IsFinite(sampleMb) ? (int)Math.Round(sampleMb / DriveDefinition.MbPerSampleSlot)
                : (int)Math.Ceiling(partSamples / DriveDefinition.MbPerSampleSlot - VesselSimulation.DataEpsilon);
            foreach (var (id, instrument) in equipment.Instruments)
                rows.Add(RowOf(state, content, part.Key, content.Experiment(id), instrument, conditions));
            foreach (var (subject, mb, analysed) in equipment.Drive.Select(d => (d.Key, d.Value, false)).Concat(equipment.Analysed.Select(d => (d.Key, d.Value, true))))
            {
                if (mb <= VesselSimulation.DataEpsilon) continue;
                var experiment = content.Experiment(subject.ExperimentId);
                stored.Add(new Cargo(experiment.Title.ToUpperInvariant() + (analysed ? " (ANALYSED)" : ""),
                    $"{subject.BodyId}, {subject.Situation.Title()}{(subject.Biome.Length > 0 ? ", " + Situations.BiomeTitle(subject.Biome) : "")}",
                    mb, content.SubjectValue(subject) * Math.Min(1, mb / experiment.DataMb), experiment.IsSample && !analysed));
            }
            if (definition.Transmitter is not { } transmitter) continue;
            antenna = true;
            if (equipment.TransmitterEnabled) sending.Add(transmitter);
            aerials.Add(AerialOf(part, equipment));
            if (aerials[^1].Sending) drains.Add((aerials[^1].Name, content.Joules(transmitter.EcPerSecond * content.Link.ActiveEcFactor)));
        }

        // The heights science tells apart at this body, ground up, and what each still holds over each region
        // for these instruments, were the vessel there on the orbit it flies now.
        var bodyRules = content.Body(conditions.Body.Id);
        double air = conditions.Body.AtmosphereHeightMeters;
        double flyHigh = Situations.FlyingHighAltitude(bodyRules, conditions.Body);
        double spaceHigh = Math.Max(Situations.SpaceHighAltitude(bodyRules, conditions.Body), air + 2);
        bool splashed = conditions.Contact == Contact.Splashed;
        var heights = new List<(string Name, VesselConditions At)>
        {
            (splashed ? "SPLASHED" : "LANDED", conditions with { Contact = splashed ? Contact.Splashed : Contact.Landed, AltitudeMeters = 0 })
        };
        if (conditions.Body.HasAtmosphere)
        {
            heights.Add(("FLYING LOW", conditions with { Contact = Contact.None, AltitudeMeters = flyHigh / 2 }));
            heights.Add(("FLYING HIGH", conditions with { Contact = Contact.None, AltitudeMeters = (flyHigh + air) / 2 }));
        }
        heights.Add(("SPACE LOW", conditions with { Contact = Contact.None, AltitudeMeters = (air + spaceHigh) / 2 }));
        heights.Add(("SPACE HIGH", conditions with { Contact = Contact.None, AltitudeMeters = spaceHigh * 2 }));
        foreach (var row in rows)
            if (row.Running) drains.Add((row.Experiment.Title.ToUpperInvariant(), content.Joules(row.Experiment.EcPerSecond)));
        double[] floors = conditions.Body.HasAtmosphere ? [0, 0, flyHigh, air, spaceHigh] : [0, 0, spaceHigh];
        int levelIndex = Math.Max(0, heights.FindIndex(h => Situations.Classify(bodyRules, h.At) == situation));
        var biomes = content.BiomesOf(conditions.Body.Id);
        var leftAt = new double?[heights.Count][];
        for (int level = 0; level < heights.Count; level++)
        {
            leftAt[level] = new double?[biomes.Count];
            for (int over = 0; over < biomes.Count; over++)
                foreach (var row in rows)
                    if (content.SubjectFor(row.Experiment, heights[level].At, out _, biomes[over]) is { } subject)
                        leftAt[level][over] = (leftAt[level][over] ?? 0) + Math.Max(0, content.SubjectValue(subject) - state.Credited(subject));
        }
        string[] titles = biomes.Select(b => b.Length > 0 ? Situations.BiomeTitle(b).ToUpperInvariant() : "GLOBAL").ToArray();

        var link = LinkRules.Quality(Relays.Settings, sending, conditions.Link);
        var ship = VesselStatus.Of(vessel, state, conditions, capacity > 0 ? (float)(charge / capacity) : -1, sending.Count > 0, link.Connected,
            fileCapacity > 0 && files / fileCapacity > 0.95);
        return new Model(vessel, $"{vessel.Id}".ToUpperInvariant(),
            $"{conditions.Body.Id} / {situation.Title()}".ToUpperInvariant(),
            titles, Math.Max(0, biomes.ToList().IndexOf(biome)),
            state.ScienceBalance, charge, capacity, antenna,
            link, files, fileCapacity,
            samples / DriveDefinition.MbPerSampleSlot, sampleSlots,
            CampaignRules.AtHome(content, conditions) && files + samples > VesselSimulation.DataEpsilon, rows, aerials,
            heights.Select(h => h.Name).ToArray(), levelIndex, leftAt, conditions.Contact != Contact.None, powerRate,
            conditions.AltitudeMeters, floors, drains, stored, conditions.Link.DistanceMeters,
            sending.Count > 0 ? Math.Exp(sending.Sum(a => Math.Log(a.MbPerSecond)) / sending.Count) : 0, content.Link.SignalExponent,
            content.HomeBody.ToUpperInvariant(), conditions.Body.Id.ToUpperInvariant(), held is not null,
            $"{Program.ControlledVehicle?.Id}".ToUpperInvariant(), ship);
    }

    private static Row RowOf(CampaignState state, CampaignContent content, PartKey key, ExperimentDefinition experiment,
        InstrumentState instrument, VesselConditions conditions)
    {
        bool running = instrument.Enabled && instrument.Status == CollectionStatus.Running;
        if (VesselSimulation.Barred(state, experiment, conditions) is { } barred)
            return new Row(key, experiment, instrument.Enabled, false, false, 0, 0, 0, 0, barred == CollectionStatus.NoCrew ? "NO CREW" : "LOCKED", false,
                barred == CollectionStatus.NoCrew ? "Needs crew aboard." : Needs(content, experiment));
        if (content.SubjectFor(experiment, conditions, out var obstacle) is not { } subject)
        {
            bool orbit = obstacle == CollectionStatus.Requirement;
            string detail = orbit
                ? $"Needs an orbit inclined {experiment.MinInclination ?? 0:0}-{experiment.MaxInclination ?? 180:0} degrees."
                : "Works: " + string.Join(", ", content.Rules(experiment).Select(r => r.Situation.Title()));
            return new Row(key, experiment, instrument.Enabled, false, false, 0, 0, 0, 0, orbit ? "WRONG ORBIT" : "NOT HERE", false, detail);
        }
        double remaining = VesselSimulation.RemainingToCollect(content, state, subject);
        var (note, trouble) = instrument.Status switch
        {
            _ when !instrument.Enabled => ("", false),
            CollectionStatus.Running => ("", false),
            CollectionStatus.SubjectComplete => ("DONE HERE", false),
            CollectionStatus.DriveFull => ("STORAGE FULL", true),
            CollectionStatus.NoPower => ("NO POWER", true),
            CollectionStatus.Depleted => ("SAMPLE USED", false),
            CollectionStatus.WrongSituation => ("NOT HERE", false),
            CollectionStatus.Requirement => ("WRONG ORBIT", false),
            CollectionStatus.NoCrew => ("NO CREW", false),
            CollectionStatus.Locked => ("LOCKED", false),
            _ => ("STARTING", false)
        };
        return new Row(key, experiment, instrument.Enabled, running, true,
            (float)Math.Clamp(1 - remaining / experiment.DataMb, 0, 1), state.Credited(subject), content.SubjectValue(subject),
            remaining / experiment.MbPerSecond, note, trouble, experiment.IsSample ? "Sample: counts once the vessel is recovered." : "", subject);
    }

    /// <summary>The building level an experiment waits for, in words.</summary>
    internal static string Needs(CampaignContent content, ExperimentDefinition experiment) =>
        experiment.Needs is { } need && content.TryFacility(need.Facility, out var facility) ? $"Needs the {facility.Title} at level {need.Level}." : "";

    private static Aerial AerialOf(EquipmentPart part, EquipmentState equipment)
    {
        string name = (part.Part.DisplayName is { Length: > 0 } given ? given : CampaignRuntime.PartName(equipment.PartId)).ToUpperInvariant();
        bool sending = equipment.TransmitterEnabled && equipment.Transmission == TransmissionStatus.Sending;
        string status = equipment.Transmission switch
        {
            TransmissionStatus.Sending => "SENDING",
            TransmissionStatus.NoLink => "HOME HIDDEN",
            TransmissionStatus.OutOfRange => "OUT OF RANGE",
            TransmissionStatus.NoData => "NOTHING TO SEND",
            TransmissionStatus.NoPower => "NO POWER",
            _ => equipment.TransmitterEnabled ? "STARTING" : "OFF"
        };
        if (PartAnimations.DeploymentOf(part.Part) is not { } stands)
            return new Aerial(part, name, ["OFF", "SEND"], equipment.TransmitterEnabled ? 1 : 0, false, sending, status);
        bool deployed = stands == KeyframeAnimationModule.DeploymentState.Deployed;
        bool moving = stands is not (KeyframeAnimationModule.DeploymentState.Retracted or KeyframeAnimationModule.DeploymentState.Deployed);
        int stop = deployed ? (equipment.TransmitterEnabled ? 2 : 1) : stands == KeyframeAnimationModule.DeploymentState.Deploying ? 1 : 0;
        return new Aerial(part, name, ["IN", "OUT", "SEND"], stop, moving, deployed && sending,
            moving ? "MOVING" : deployed ? status : "RETRACTED");
    }
}
