using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa.UI;

/// <summary>
/// How a flight ended, told at the end of it. A flight recorder: on its scope the flight played back (altitude
/// and speed against time, drawn as it was flown), under it the flight's records, and beside it the slip the
/// recorder printed, with the science brought home, the funds, and a stamp for how it ended. Its key goes back
/// to the space center.
///
/// A lost vessel is not cut away from: a card under the view says what was lost (the flight's trace to where it
/// ended, the last reading, the crew, the cost) and waits for the player, with no clock. KEEP WATCHING folds it
/// to a bar while they look round the wreck; DEBRIEF brings up the recorder; SPACE CENTER (or Enter) goes home.
/// </summary>
internal static class Debrief
{
    private const float W = 1500, H = 820;
    // The order of things, in seconds from when the recorder comes up: the trace is drawn while the slip prints,
    // and the stamp comes down when both are done.
    private const float TraceFrom = 0.7f, TraceFor = 4.0f, FeedFrom = 0.6f, StampAt = FeedFrom + FeedFor + 0.4f;
    // The printer is a real one: Sounds/Print.wav is an Epson TM-H6000II's slip printer (dot matrix) printing
    // fifteen lines of its test pattern, and these are the moments in it, in seconds, when it feeds the paper
    // on between two lines. The slip moves up one row at each, so
    // what is seen is what is heard; the move itself is a little longer than the real feed, which on a screen
    // would be a jump.
    private static readonly float[] FeedSteps =
        [0.086f, 0.386f, 0.667f, 0.976f, 1.262f, 1.547f, 1.841f, 2.122f, 2.409f, 2.694f, 2.992f, 3.273f, 3.556f, 3.847f, 4.146f];
    private const float StepFor = 0.09f, FeedFor = 4.3f;

    private static readonly uint Cream = Paint.Rgb(0xF2EBDD), Grey = Paint.Rgb(0x9AA3B8), Dim = Paint.Rgb(0x6A7390);
    // The recorder's own inks: fixed, whatever the science screen is set to.
    private static readonly uint Amber = Paint.Rgb(0xFFB52E), Cyan = Paint.Rgb(0x6FE3FF), Alarm = Paint.Rgb(0xFF5C7A), Gold = Paint.Rgb(0xFFD23F);
    private static readonly uint ScopeDim = Paint.Rgb(0xB07A22), ScopeFaint = Paint.Rgb(0xFFB52E, 0.2f);
    private static readonly uint Ink = Paint.Rgb(0x2B2A26), InkSoft = Paint.Rgb(0x2B2A26, 0.55f), InkFaint = Paint.Rgb(0x2B2A26, 0.18f);
    private static readonly uint MetalTop = Paint.Rgb(0x2C3140), MetalBottom = Paint.Rgb(0x1B1E29), MetalUnder = Paint.Rgb(0x0A0B10);
    private const uint GreenInk = 0x2C7A4B, RedInk = 0xB3312C;

    internal enum Stage { Card, Folded, Shown }

    private static MissionReport? report;
    internal static Stage stage;
    private static double shownAt = -1, cardAt = -1;
    private static bool raise, stamped;
    private static float tilt = 28;
    private static int inkSeed;

    /// <summary>Callable from the simulation's safe point: nothing of ImGui is touched here. A loss shows its card first.</summary>
    internal static void Open(MissionReport ended)
    {
        report = ended;
        stage = ended.End == MissionEnd.Recovered ? Stage.Shown : Stage.Card;
        shownAt = cardAt = -1;
        raise = true;
        // No two stamps come down alike: turned anticlockwise by about 30 degrees, inked its own way.
        stamped = false;
        printed = false;
        tilt = 22 + Random.Shared.NextSingle() * 14;
        inkSeed = Random.Shared.Next();
    }

    internal static void Draw()
    {
        if (!Program.IsLoaded || report is not { } ended) return;
        Hold(stage == Stage.Shown);
        VesselPanel.Tick();
        if (stage == Stage.Shown) Board(ended);
        else if (stage == Stage.Card) Card(ended);
        else Folded(ended);
    }

    /// <summary>What is up now and whether it is a loss's card; and the way on, as its key: for the proofs.</summary>
    internal static MissionReport? Current => report;
    internal static bool Carded => report is not null && stage == Stage.Card;
    internal static void Go() => Leave(true);
    /// <summary>Closes it where it is, going nowhere (a proof starting the next scenario from its save).</summary>
    internal static void Close() => Leave(false);

    // The game's pace from before the recorder came up, while it holds the game still.
    private static double? paceBefore;

    /// <summary>
    /// The recorder covers the view, so the game stands still under it: what is left of the flight cannot be lost
    /// behind it. The card and its bar leave the game running (they are for watching). Its pace comes back on leaving.
    /// </summary>
    private static void Hold(bool still)
    {
        if (still == paceBefore.HasValue) return;
        if (still) paceBefore = Universe.GetSimulationSpeed();
        Universe.SetSimulationSpeed(still ? 0.0 : paceBefore!.Value, alert: false);
        if (!still) paceBefore = null;
    }

    private static void Leave(bool toSpaceCenter)
    {
        Hold(false);
        report = null;
        words = null;
        printing?.Stop();
        printing = null;
        if (toSpaceCenter) Missions.ToSpaceCenter();
    }

    // ---- The card: a lost vessel, what went with it, and the ways on ----

    // On the shared look switch, as the flight's: KSP first. The KSP and ZTheme looks draw it in KSP's dialog skin with
    // the pop-ups' pictures (popup/ui, ui-ztheme: tools/port_ksp_popup_ui.py); Ours flat.
    private static readonly KspLooks<NamedLook> Looks = new(new NamedLook(KspTheme.Stock.Name, () => Skinned(KspTheme.Stock)),
        new NamedLook(KspTheme.ZTheme.Name, () => Skinned(KspTheme.ZTheme)), new NamedLook("Ours", () => true));

    // The switch asks every frame: whether a theme's pictures are there is looked up once.
    private static readonly Dictionary<string, bool> Installed = new(StringComparer.Ordinal);

    private static bool Skinned(KspTheme theme)
    {
        if (GamePopups.Folder.Length == 0) return false;
        if (!Installed.TryGetValue(theme.Name, out bool there))
            Installed[theme.Name] = there = Picture(theme.In(GamePopups.Folder), "rect_round_dark") is not null;
        return there;
    }

    private static (ImTextureRef Handle, float Width, float Height)? Picture(string folder, string name) =>
        ImageTexture.Of(Path.Combine(folder, name + ".png")) is { } picture ? (picture.Handle, picture.Width, picture.Height) : null;

    private static string skinLook = "";
    private static KspSprite? skin;

    /// <summary>The look's pictures, each found once; null on Ours.</summary>
    private static KspSprite? Skin()
    {
        string look = Looks.Current.Name;
        if (look == skinLook) return skin;
        skinLook = look;
        if (look == "Ours") return skin = null;
        string folder = (look == KspTheme.ZTheme.Name ? KspTheme.ZTheme : KspTheme.Stock).In(GamePopups.Folder);
        var found = new Dictionary<string, (ImTextureRef, float, float)?>(StringComparer.Ordinal);
        return skin = name => found.TryGetValue(name, out var picture) ? picture : found[name] = Picture(folder, name);
    }

    /// <summary>One figure of the card: what it is, the figure, whether it is a loss, and a line under it.</summary>
    private readonly record struct Fact(string Label, string Value, bool Bad, string Note);

    /// <summary>
    /// What the card says, in one case (Ours writes in capitals): worked out once for a report, since nothing on it
    /// changes once the vessel is gone. The last reading; what it cost (in a sandbox, the science sent before it went).
    /// </summary>
    private sealed record Words(MissionReport Report, bool Upper, IReadOnlyList<FlightPoint> Trace, string Name, string Line, string Clock,
        string Highest, Fact Reading, Fact Cost, string Crew, IReadOnlyList<string> Names, string More);

    private static Words? words;

    private static Words Of(MissionReport ended, bool upper)
    {
        if (words is { } kept && ReferenceEquals(kept.Report, ended) && kept.Upper == upper) return kept;
        string Say(string words) => upper ? words.ToUpperInvariant() : words;
        var trace = ended.Log?.Trace() ?? [];
        var reading = new Fact(Say("Last reading"), "--", false, "");
        if (trace.Count > 0)
            reading = reading with { Value = Speed(trace[^1].SpeedMetersPerSecond), Note = Say("at ") + Length(trace[^1].AltitudeMeters) };
        var cost = ended.Sandbox ? new Fact(Say("Science sent"), $"+{ended.ScienceTotal:0.0}", false, Say("before it went"))
            : new Fact(Say(ended.End == MissionEnd.Destroyed ? "Value lost" : "Launch cost"), Signed(-ended.Cost), true,
                Say(ended.ScienceTotal > 0.05 ? $"science sent +{ended.ScienceTotal:0.0}" : "no science sent"));
        var crew = ended.Crew ?? [];
        string aboard = Say(crew.Count == 0 ? "Crew" : $"{(ended.End == MissionEnd.Destroyed ? "Crew lost" : "Crew aboard")} ({crew.Count})");
        string clock = ended.Log is { } flown ? "T+ " + VesselPanel.Clock(flown.DurationSeconds) : "";
        string where = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(ended.Where.ToLowerInvariant());
        string line = $"{ended.Vessel}  ·  {where}" + (clock.Length > 0 ? "  ·  " + clock : "");
        string highest = ended.Log is { } log && trace.Count >= 2 ? Say("Highest ") + Length(log.ApexMeters) : Say("No flight on record");
        return words = new(ended, upper, trace, Short(ended.Vessel, 26), line, clock, highest, reading, cost, aboard, [.. crew.Select(n => Short(n, 18))], Say($"and {crew.Count - 2} more"));
    }

    /// <summary>Enter takes the way home, unless the player is typing somewhere.</summary>
    private static bool EnterPressed() => ImGui.IsKeyPressed(ImGuiKey.Enter, false) && !ImGui.GetIO().WantTextInput;

    private const float CardW = 960, CardH = 172, FoldW = 470, FoldH = 56;
    private static readonly uint Panel = Paint.Rgb(0x0A0D13), Note = Paint.Rgb(0x9AA3B8, 0.8f);

    private static void Card(MissionReport ended)
    {
        double now = ImGui.GetTime();
        if (cardAt < 0) cardAt = now;
        // It comes down a little way as it shows.
        float rise = -(1 - Ease((float)(now - cardAt) / 0.3f)) * 16;
        if (Skin() is { } sprite)
        {
            SkinCard(ended, Of(ended, false), sprite, rise);
            return;
        }
        var said = Of(ended, true);
        using var sheet = Window("##DebriefCard", CardW, CardH, rise);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        bool lost = ended.End == MissionEnd.Destroyed;
        p.Box(0, 0, CardW, CardH, Panel, 3);
        p.Box(0, 0, CardW, 3, Alarm);
        p.Box(16, 16, 190, 140, CrtSkin.Screen, 3);
        Profile(p, said, 16, 16, 190, 140, 0xFFB52E, ScopeDim, 11.5f);

        const float x = 226;
        p.Text(x, 16, 14, Alarm, lost ? "VESSEL DESTROYED" : "CONTROL LOST", glow: true);
        p.Text(x, 34, 26, Cream, said.Name);
        p.Text(x, 68, 12, Grey, ended.Where);

        // What it came to: the last reading, who was aboard, what it cost.
        const float column = 164, y = 98;
        Readout(p, x, y, said.Reading);
        Aboard(p, x + column, y, said, lost);
        Readout(p, x + column * 2, y, said.Cost);

        // The ways on, down the right: the flight's clock over them.
        const float kx = CardW - 16 - 200, kw = 200;
        p.Text(CardW - 16, 14, 16, Amber, said.Clock, 1, true);
        if (Button(p, "SPACE CENTER", kx, 42, kw, 40, true) || EnterPressed()) Leave(true);
        else if (Button(p, "DEBRIEF", kx, 90, kw, 30, false)) (stage, raise) = (Stage.Shown, true);
        else if (Button(p, "KEEP WATCHING", kx, 126, kw, 30, false)) (stage, raise) = (Stage.Folded, true);
    }

    /// <summary>The card folded while the player looks round the wreck: the vessel, how it ended, and the ways on.</summary>
    private static void Folded(MissionReport ended)
    {
        if (Skin() is { } sprite)
        {
            SkinFolded(ended, Of(ended, false), sprite);
            return;
        }
        var said = Of(ended, true);
        using var sheet = Window("##DebriefFolded", FoldW, FoldH, 0);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        p.Box(0, 0, FoldW, FoldH, Panel, 3);
        p.Box(0, 0, 3, FoldH, Alarm);
        p.Text(18, 10, 15, Cream, said.Name);
        p.Text(18, 31, 12, Alarm, ended.End == MissionEnd.Destroyed ? "DESTROYED" : "NO CONTROL");
        if (Button(p, "SPACE CENTER", FoldW - 8 - 150, 8, 150, 40, true)) Leave(true);
        else if (Button(p, "DEBRIEF", FoldW - 16 - 150 - 110, 8, 110, 40, false)) (stage, raise) = (Stage.Shown, true);
    }

    // In KSP's dialog skin (KspPopup): its window plate, a dark plate under each figure, its keys, Noto Sans, its
    // lime for the title and message. Sizes in KSP's pixels, a text's as TMP's line of it (size x 1.2531).
    private const float SkinW = 600, SkinH = 186, SkinFoldW = 430, SkinFoldH = 42, Tmp = 1.2531f;
    private static readonly uint Lime = Paint.Rgb(0xB7FE00), Pale = Paint.Rgb(0xD4F4FD), PaleSoft = Paint.Rgb(0xD4F4FD, 0.62f), Warn = Paint.Rgb(0xFF6A5A);

    private static void SkinCard(MissionReport ended, Words said, KspSprite sprite, float rise)
    {
        using var sheet = Window("##DebriefCard", SkinW, SkinH, rise);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        bool lost = ended.End == MissionEnd.Destroyed;
        KspPopup.Window(p, sprite, 0, 0, SkinW, SkinH);
        try
        {
            Paint.Face = Faces.KspNotoBold;
            p.Text(SkinW / 2, 6, 16 * Tmp, Lime, lost ? "Vessel Destroyed" : "Control Lost", 0.5f);
            Paint.Face = Faces.KspNoto;
            p.Text(SkinW / 2, 28, 12 * Tmp, Lime, said.Line, 0.5f);

            // The flight in small, then the last reading, the crew, the cost: each on the skin's dark plate.
            const float y = 52, h = 90, gap = 4, profile = 168, column = (SkinW - 12 - profile - 3 * gap) / 3;
            KspPopup.Window(p, sprite, 6, y, profile, h, "rect_round_dark");
            Profile(p, said, 6, y, profile, h, 0xB7FE00, PaleSoft, 10 * Tmp);
            for (int i = 0; i < 3; i++)
            {
                float x = 6 + profile + gap + i * (column + gap);
                KspPopup.Window(p, sprite, x, y, column, h, "rect_round_dark");
                if (i == 1) SkinAboard(p, x + 10, y + 8, said, lost);
                else SkinReadout(p, x + 10, y + 8, i == 0 ? said.Reading : said.Cost);
            }

            // The ways on, as the dialog's keys; Enter is Space Center's.
            const float ky = y + h + gap + 4, kh = 32, kw = (SkinW - 12 - 2 * gap) / 3;
            if (KspPopup.Key(p, sprite, "##lostStay", 6, ky, kw, kh, "Keep Watching")) (stage, raise) = (Stage.Folded, true);
            else if (KspPopup.Key(p, sprite, "##lostDebrief", 6 + kw + gap, ky, kw, kh, "Debrief")) (stage, raise) = (Stage.Shown, true);
            else if (KspPopup.Key(p, sprite, "##lostHome", 6 + 2 * (kw + gap), ky, kw, kh, "Space Center") || EnterPressed()) Leave(true);
        }
        finally { Paint.Face = null; }
    }

    private static void SkinFolded(MissionReport ended, Words said, KspSprite sprite)
    {
        using var sheet = Window("##DebriefFolded", SkinFoldW, SkinFoldH, 0);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        KspPopup.Window(p, sprite, 0, 0, SkinFoldW, SkinFoldH);
        try
        {
            Paint.Face = Faces.KspNotoBold;
            p.Text(10, 4, 13 * Tmp, Lime, said.Name);
            Paint.Face = Faces.KspNoto;
            p.Text(10, 22, 10 * Tmp, Warn, ended.End == MissionEnd.Destroyed ? "Destroyed" : "No control");
            if (KspPopup.Key(p, sprite, "##lostHome", SkinFoldW - 6 - 130, 5, 130, 32, "Space Center")) Leave(true);
            else if (KspPopup.Key(p, sprite, "##lostDebrief", SkinFoldW - 10 - 130 - 100, 5, 100, 32, "Debrief")) (stage, raise) = (Stage.Shown, true);
        }
        finally { Paint.Face = null; }
    }

    private static void SkinReadout(Paint p, float x, float y, Fact fact)
    {
        p.Text(x, y, 10 * Tmp, PaleSoft, fact.Label);
        Paint.Face = Faces.KspNotoBold;
        p.Text(x, y + 16, 16 * Tmp, fact.Bad ? Warn : Pale, fact.Value);
        Paint.Face = Faces.KspNoto;
        p.Text(x, y + 44, 10 * Tmp, PaleSoft, fact.Note);
    }

    private static void SkinAboard(Paint p, float x, float y, Words said, bool lost)
    {
        var crew = said.Names;
        p.Text(x, y, 10 * Tmp, PaleSoft, said.Crew);
        if (crew.Count == 0)
        {
            Paint.Face = Faces.KspNotoBold;
            p.Text(x, y + 16, 16 * Tmp, Pale, "None");
            Paint.Face = Faces.KspNoto;
            p.Text(x, y + 44, 10 * Tmp, PaleSoft, "no one was aboard");
            return;
        }
        for (int i = 0; i < Math.Min(crew.Count, 3); i++)
        {
            float row = y + 17 + i * 17;
            if (i == 2 && crew.Count > 3)
            {
                p.Text(x, row, 10 * Tmp, PaleSoft, said.More);
                break;
            }
            p.Dot(x + 3, row + 8, 2.6f, lost ? Warn : Pale);
            p.Text(x + 11, row, 11 * Tmp, Pale, said.Names[i]);
        }
    }

    /// <summary>A window for the card or its bar, high in the view: the wreck in its middle and the instruments along its foot stay in sight.</summary>
    private static Sheet Window(string id, float w, float h, float rise)
    {
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        if (raise) ImGui.SetNextWindowFocus();
        raise = false;
        return new(id, view.Pos + new float2((view.Size.X - w * unit) / 2, view.Size.Y * 0.17f + rise * unit), new float2(w, h) * unit, unit);
    }

    /// <summary>The flight in small: altitude over its time in <paramref name="rgb"/>, the ground along the foot, and a cross where it ended.</summary>
    private static void Profile(Paint p, Words said, float x, float y, float w, float h, uint rgb, uint note, float size)
    {
        var trace = said.Trace;
        if (said.Report.Log is not { } log || trace.Count < 2)
        {
            p.Text(x + w / 2, y + h / 2 - 7, size, note, said.Highest, 0.5f);
            return;
        }
        const float pad = 12;
        float gx = x + pad, gy = y + 28, gw = w - pad * 2, gh = h - 28 - pad;
        double t0 = log.StartSeconds, span = Math.Max(log.DurationSeconds, 1), top = Round(Math.Max(log.ApexMeters, 100) * 1.15);
        p.Text(x + pad, y + 8, size, note, said.Highest);
        p.Clip(x, y, w, h);
        p.Line(gx, gy + gh, gx + gw, gy + gh, Paint.Rgb(rgb, 0.2f), 1);
        Curve(p, trace, gx, gy, gw, gh, t0, span, top, t0 + span, v => v.AltitudeMeters, Paint.Rgb(rgb), rgb);
        float ex = gx + gw, ey = gy + gh - (float)Math.Clamp(trace[^1].AltitudeMeters / top, 0, 1) * gh;
        const float s = 5;
        p.Line(ex - s, ey - s, ex + s, ey + s, Alarm, 2.2f);
        p.Line(ex - s, ey + s, ex + s, ey - s, Alarm, 2.2f);
        float beat = (float)(ImGui.GetTime() * 0.9 % 1);
        p.Ring(ex, ey, 7 + 12 * beat, Alarm & 0x00FFFFFF | (uint)((1 - beat) * (1 - beat) * 230) << 24, 1.4f);
        p.Unclip();
    }

    private static void Readout(Paint p, float x, float y, Fact fact)
    {
        p.Text(x, y, 12, Grey, fact.Label);
        p.Text(x, y + 16, 20, fact.Bad ? Alarm : Amber, fact.Value, glow: true);
        p.Text(x, y + 42, 12, Note, fact.Note);
    }

    /// <summary>Who was aboard: lost with the vessel, or still in it with nothing to steer.</summary>
    private static void Aboard(Paint p, float x, float y, Words said, bool lost)
    {
        var crew = said.Names;
        p.Text(x, y, 12, Grey, said.Crew);
        if (crew.Count == 0)
        {
            p.Text(x, y + 16, 20, Grey, "NONE");
            p.Text(x, y + 42, 12, Note, "NO ONE WAS ABOARD");
            return;
        }
        for (int i = 0; i < Math.Min(crew.Count, 3); i++)
        {
            float row = y + 17 + i * 16;
            if (i == 2 && crew.Count > 3)
            {
                p.Text(x, row, 12, Note, said.More);
                break;
            }
            p.Dot(x + 4, row + 8, 3, lost ? Alarm : Cream);
            p.Text(x + 13, row, 13.5f, Cream, said.Names[i]);
        }
    }

    /// <summary>A flat key: the filled one is the way on.</summary>
    private static bool Button(Paint p, string label, float x, float y, float w, float h, bool main)
    {
        bool clicked = p.Hit(label, x, y, w, h);
        bool over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        if (main) p.Box(x, y, w, h, Paint.Rgb(down ? 0xD9A21Eu : over ? 0xFFD35Au : 0xF5BF3Au), 3);
        else
        {
            p.Box(x, y, w, h, Paint.Rgb(0xFFFFFF, down ? 0.16f : over ? 0.1f : 0.05f), 3);
            p.Frame(x, y, w, h, Paint.Rgb(0xFFFFFF, over ? 0.4f : 0.18f), 3);
        }
        p.Text(x + w / 2, y + h / 2 - 8, 13, main ? Ink : Cream, label, 0.5f);
        return clicked;
    }

    // ---- The board: the recorder, its scope, its slip ----

    private static void Board(MissionReport ended)
    {
        var view = ImGui.GetMainViewport();
        var screen = view.Size;
        float unit = MathF.Min(ImGuiHelper.InterfaceScale * 1.1f, MathF.Min(screen.X * 0.96f / W, screen.Y * 0.92f / H));
        double now = ImGui.GetTime();
        if (shownAt < 0) shownAt = now;
        // Always in front: the game's instruments are windows too, and some come up after this one.
        ImGui.SetNextWindowFocus();
        raise = false;
        float t = (float)(now - shownAt);
        using var sheet = new Sheet("##Debrief", view.Pos, screen, unit);
        if (!sheet.Open) return;
        var corner = ImGui.GetWindowPos();
        // The scene behind goes dark, and the recorder comes up from just under where it rests.
        var whole = corner + screen;
        ImGui.GetWindowDrawList().AddRectFilled(in corner, in whole, Paint.Rgb(0x04060B, 0.78f * Math.Clamp(t / 0.35f, 0, 1)), 0, ImDrawFlags.None);
        float rise = (1 - Ease(t / 0.6f)) * 30;
        var p = new Paint(ImGui.GetWindowDrawList(), corner + new float2((screen.X - W * unit) / 2, (screen.Y - H * unit) / 2 + rise * unit), unit, Sheet.FontRatio());

        p.Shell(0, 0, W, H, MetalTop, MetalBottom, MetalUnder, 22, 31);
        foreach (float x in (float[])[20, W - 20])
        {
            p.Screw(x, 20, MetalUnder, MetalBottom);
            p.Screw(x, H - 20, MetalUnder, MetalBottom);
        }
        p.Text(40, 22, 11.5f, Dim, "FLIGHT RECORDER");
        p.Text(40, 40, 32, Cream, Short(ended.Vessel, 34));
        p.Text(966, 30, 12, Grey, ended.Where, 1);
        if (ended.Log is { } flown) p.Text(966, 50, 20, Amber, "T+ " + VesselPanel.Clock(flown.DurationSeconds), 1, true);

        Scope(p, ended, t);
        Records(p, ended, t);
        Slip(p, ended, t);

        bool stay = ended.End == MissionEnd.NoControl && Key(p, "KEEP WATCHING", W - 36 - 240 - 196, H - 70, 184, false);
        bool go = Key(p, "SPACE CENTER", W - 36 - 240, H - 70, 240, true) || EnterPressed();
        p.Text(W - 36 - 120, H - 20, 10.5f, Dim, "OR PRESS ENTER", 0.5f);
        if (go) Leave(true);
        else if (stay) Leave(false);
    }

    /// <summary>The scope: altitude over the flight, and under it speed on the same clock. The trace is drawn as the flight went.</summary>
    private static void Scope(Paint p, MissionReport ended, float t)
    {
        const float x = 36, y = 92, w = 930, h = 560;
        p.Shadow(x, y, w, h, 20, 4, 0.4f);
        p.Slab(x - 3, y - 3, w + 6, h + 6, MetalUnder, Paint.Rgb(0x4A5166), 22);
        p.Box(x, y, w, h, Paint.Rgb(0x121310), 18);
        p.Slab(x + 8, y + 8, w - 16, h - 16, Paint.Rgb(0x10261F), CrtSkin.Screen, 13);
        p.Clip(x + 8, y + 8, w - 16, h - 16);

        const float gx = x + 92, gw = w - 92 - 40, ay = y + 56, ah = 296, sy = ay + ah + 62, sh = 104;
        var trace = ended.Log?.Trace() ?? [];
        if (ended.Log is not { } log || trace.Count < 2)
            p.Text(x + w / 2, y + h / 2 - 12, 18, ScopeDim, "NO FLIGHT ON RECORD", 0.5f, true);
        else
        {
            double t0 = log.StartSeconds, span = Math.Max(log.DurationSeconds, 1);
            float reveal = Ease((t - TraceFrom) / TraceFor);
            double shown = t0 + span * reveal;
            uint endColour = ended.End == MissionEnd.Recovered ? Gold : Alarm;
            string endWord = ended.End switch { MissionEnd.Recovered => "RECOVERED", MissionEnd.Destroyed => "LOST", _ => "NO CONTROL" };

            // Altitude: the ground at the bottom, the highest point near the top; where the air ends, if it got there.
            double top = Round(Math.Max(log.ApexMeters, 100) * 1.15);
            p.Text(gx, ay - 28, 13, Amber, "ALTITUDE", glow: true);
            Grid(p, gx, ay, gw, ah, top, Length, Amber);
            if (log.Home.HasAtmosphere && log.Home.AtmosphereHeightMeters < top)
            {
                float air = ay + ah - (float)(log.Home.AtmosphereHeightMeters / top) * ah;
                p.Dash(gx, air, gx + gw, air, Cyan, 1.2f, 10, 7);
                p.Text(gx + gw - 4, air - 17, 11, Cyan, "SPACE ABOVE THIS LINE", 1);
            }
            Curve(p, trace, gx, ay, gw, ah, t0, span, top, shown, v => v.AltitudeMeters, Amber, 0xFFB52E);
            if (shown >= log.ApexSeconds)
            {
                float mx = gx + (float)((log.ApexSeconds - t0) / span) * gw, my = ay + ah - (float)(log.ApexMeters / top) * ah;
                p.Dash(mx, my, mx, ay + ah, ScopeFaint, 1, 4, 5);
                p.Ring(mx, my, 6, CrtSkin.White, 1.6f);
                p.Text(Math.Clamp(mx, gx + 70, gx + gw - 70), my - 26, 13, CrtSkin.White, "HIGHEST " + Length(log.ApexMeters), 0.5f, true);
            }

            // Speed, on the same clock.
            double fastest = Round(Math.Max(log.TopSpeed, 10) * 1.15);
            p.Text(gx, sy - 28, 13, Cyan, "SPEED", glow: true);
            Grid(p, gx, sy, gw, sh, fastest, Speed, Cyan, 2);
            Curve(p, trace, gx, sy, gw, sh, t0, span, fastest, shown, v => v.SpeedMetersPerSecond, Cyan, 0x6FE3FF);

            // The clock under both, and how it ended at the end of it.
            for (int i = 0; i <= 4; i++)
                p.Text(gx + gw * i / 4, sy + sh + 8, 11, ScopeDim, i == 0 ? "LAUNCH" : "T+" + VesselPanel.Clock(span * i / 4), i == 0 ? 0 : i == 4 ? 1 : 0.5f);
            if (reveal >= 1)
            {
                float ey = ay + ah - (float)(trace[^1].AltitudeMeters / top) * ah;
                p.Dot(gx + gw, ey, 5, endColour);
                // A pulse: a ring leaves the dot, widening and fading as it goes, and the next follows.
                float beat = (float)(ImGui.GetTime() * 0.9 % 1), gone = (1 - beat) * (1 - beat);
                p.Ring(gx + gw, ey, 5 + 15 * beat, endColour & 0x00FFFFFF | (uint)(gone * 230) << 24, 1.6f);
                p.Text(gx + gw - 14, Math.Max(ey - 30, ay + 4), 13, endColour, endWord, 1, true);
            }
        }

        // The lines the picture is made of, and the glass over it.
        uint scan = Paint.Rgb(0x000000, 0.2f);
        for (float line = y + 9; line < y + h - 8; line += 3) p.Line(x + 8, line, x + w - 8, line, scan);
        p.Unclip();
        p.Hollow(x + 8, y + 8, w - 16, h - 16, 13, 18, 0.5f);
    }

    private static void Grid(Paint p, float x, float y, float w, float h, double top, Func<double, string> name, uint colour, int rows = 4)
    {
        uint faint = colour & 0x00FFFFFF | 0x38000000;
        for (int i = 0; i <= rows; i++)
        {
            float at = y + h * i / rows;
            if (i == rows) p.Line(x, at, x + w, at, colour, 1.4f);
            else p.Dash(x, at, x + w, at, faint, 1, 3, 7);
            p.Text(x - 10, at - 7, 11, colour & 0x00FFFFFF | 0xB0000000, name(top * (rows - i) / rows), 1);
        }
        p.Line(x, y, x, y + h, colour, 1.4f);
    }

    /// <summary>One trace, up to the moment shown: light under it, a halo, the line, and a bright head while it is still being drawn.</summary>
    private static void Curve(Paint p, IReadOnlyList<FlightPoint> trace, float x, float y, float w, float h, double t0, double span,
        double top, double shown, Func<FlightPoint, double> value, uint colour, uint rgb)
    {
        float X(double seconds) => x + (float)((seconds - t0) / span) * w;
        float Y(double v) => y + h - (float)Math.Clamp(v / top, 0, 1) * h;
        float headX = x, headY = Y(value(trace[0]));
        for (int pass = 0; pass < 3; pass++)
            for (int i = 1; i < trace.Count && trace[i - 1].Seconds < shown; i++)
            {
                var a = trace[i - 1];
                var b = trace[i];
                double part = Math.Clamp((shown - a.Seconds) / Math.Max(b.Seconds - a.Seconds, 1e-9), 0, 1);
                float x1 = X(a.Seconds), y1 = Y(value(a)), x2 = X(a.Seconds + (b.Seconds - a.Seconds) * part), y2 = Y(value(a) + (value(b) - value(a)) * part);
                if (pass == 0) p.Fade(x1, MathF.Min(y1, y2), x2 - x1 + 0.5f, y + h - MathF.Min(y1, y2), Paint.Rgb(rgb, 0.2f), Paint.Rgb(rgb, 0.02f));
                else p.Line(x1, y1, x2, y2, pass == 1 ? Paint.Rgb(rgb, 0.22f) : colour, pass == 1 ? 7 : 2.2f);
                (headX, headY) = (x2, y2);
            }
        if (shown < t0 + span)
        {
            p.Dot(headX, headY, 7, Paint.Rgb(rgb, 0.3f));
            p.Dot(headX, headY, 3.5f, CrtSkin.White);
        }
    }

    /// <summary>The flight's records, each in its own window under the scope; the figures run up as the trace is drawn.</summary>
    private static void Records(Paint p, MissionReport ended, float t)
    {
        const float y = 676, w = 218, h = 104;
        float run = Ease((t - TraceFrom) / TraceFor);
        var log = ended.Log;
        (string Label, string Value, string Note)[] records =
        [
            ("HIGHEST", log is null ? "--" : Length(log.ApexMeters * run), log is null ? "" : "OVER " + log.ApexBody.ToUpperInvariant()),
            ("FASTEST", log is null ? "--" : Speed(log.TopSpeed * run), "OVER THE GROUND"),
            ("TRAVELLED", log is null ? "--" : Length(log.GroundMeters * run), log is { Bodies.Count: > 1 } ? string.Join(" > ", log.Bodies).ToUpperInvariant() : "GROUND TRACK"),
            ("FLIGHT TIME", log is null ? "--" : VesselPanel.Clock(log.DurationSeconds * run), log is { Touchdowns: > 0 } ? $"{log.Touchdowns} TOUCHDOWN{(log.Touchdowns > 1 ? "S" : "")}" : "NO TOUCHDOWN")
        ];
        for (int i = 0; i < records.Length; i++)
        {
            float x = 36 + i * (w + 19.3f);
            p.Slab(x - 2, y - 2, w + 4, h + 4, MetalUnder, Paint.Rgb(0x464D61), 12);
            p.Slab(x, y, w, h, Paint.Rgb(0x0C1512), Paint.Rgb(0x13221D), 10);
            p.Hollow(x, y, w, h, 10, 6, 0.5f);
            p.Text(x + 16, y + 12, 11, ScopeDim, records[i].Label);
            p.Text(x + 16, y + 32, 30, Amber, records[i].Value, glow: true);
            p.Text(x + 16, y + 76, 10.5f, ScopeDim, Short(records[i].Note, 28));
        }
    }

    /// <summary>
    /// The slip: paper the recorder prints, coming up out of its slot as it does, typed line by line: what the
    /// science was and what it paid, the funds, what the flight came to. Its top edge is where the last slip was
    /// torn off. When it is all out the stamp comes down on it.
    /// </summary>
    private static void Slip(Paint p, MissionReport ended, float t)
    {
        const float x = 1004, top = 34, w = 460, slot = 708, h = slot - top, left = x + 30, right = x + w - 30;
        uint paper = Paint.Rgb(0xF6F0E0), paperLow = Paint.Rgb(0xE7DFCA);
        float feed = Feed(t - FeedFrom), since = t - StampAt;
        // Still in the recorder: lower by what has not come out yet.
        float below = (1 - feed) * (h + 16);

        // The printer is heard from the moment it starts, once.
        if (t >= FeedFrom && !printed)
        {
            printed = true;
            if (ModLibrary.TryGet("KsaReprogrammed.Print", out SoundReference? noise) && noise is not null) GameAudio.PlaySound(noise, out printing);
        }

        // The slot it comes out of: a mouth in the recorder's face. Its dark inside first, the paper into the
        // middle of that, and the front lip over the paper last, so the slip stands in the slot, not on it.
        // Round the mouth a plate stands proud of the recorder's face, lit along its top and dark under it.
        const float mouth = 26, lip = slot + mouth / 2;
        p.Shadow(x - 28, slot - 9, w + 56, mouth + 20, 11, 5, 0.45f);
        p.Slab(x - 28, slot - 10, w + 56, mouth + 20, Paint.Rgb(0x474E63), Paint.Rgb(0x2A2F3E), 11);
        p.Line(x - 18, slot - 9, x + w + 18, slot - 9, Paint.Rgb(0xFFFFFF, 0.28f), 1);
        p.Frame(x - 28, slot - 10, w + 56, mouth + 20, Paint.Rgb(0x000000, 0.2f), 11, 1);
        // The plate does not drop straight into the dark: a chamfer round the mouth, two steps of grey between
        // the plate's and the inside's, in shade along the top and catching light along the bottom.
        p.Slab(x - 19.5f, slot - 3.5f, w + 39, mouth + 7, Paint.Rgb(0x363B49), Paint.Rgb(0x5D647C), 10.5f);
        p.Slab(x - 17.5f, slot - 1.5f, w + 35, mouth + 3, Paint.Rgb(0x222530), Paint.Rgb(0x474D60), 8.5f);
        p.Slab(x - 16, slot, w + 32, mouth, Paint.Rgb(0x010102), Paint.Rgb(0x0A0B0F), 7);
        p.Hollow(x - 16, slot, w + 32, mouth, 7, 5, 0.7f);

        p.Clip(x - 40, 0, w + 80, lip);
        var list = p.List;
        int mark = list.VtxBuffer.Count;

        p.Shadow(x, top + 12, w, h, 3, 10, 0.5f);
        // Torn along a serrated bar: small teeth, none quite like the next.
        var tear = new Random(5);
        const float tooth = 9.2f;
        for (float at = x; at < x + w - 0.1f; at += tooth)
            list.AddTriangleFilled(p.Pixel(at, top + 9), p.Pixel(at + tooth, top + 9), p.Pixel(at + tooth * (0.35f + tear.NextSingle() * 0.3f), top + 1 + tear.NextSingle() * 3.5f), paper);
        p.Slab(x, top + 8, w, h + 30, paper, paperLow, 0);
        p.Grain(x, top + 8, w, h, 500, 12);

        Paint.Face = Faces.Typewriter;
        p.Text(left, top + 26, 11, InkSoft, "MISSION SLIP");
        p.Text(left, top + 44, 20, Ink, Short(ended.Vessel, 24));
        p.Text(left, top + 74, 11, InkSoft, ended.Where);
        float row = top + 112;

        // Science: longest bar the most.
        p.Line(left, row, right, row, Ink, 1.6f);
        p.Text(left, row + 12, 14, Ink, "SCIENCE");
        p.Text(right, row + 6, 24, Ink, $"+{ended.ScienceTotal:0.0}", 1);
        row += 46;
        if (ended.Science.Count == 0)
        {
            p.Text(left, row, 12, InkSoft, "NOTHING NEW BROUGHT HOME");
            row += 30;
        }
        const int most = 6;
        double best = ended.Science.Count > 0 ? ended.Science[0].Science : 1;
        for (int i = 0; i < Math.Min(ended.Science.Count, most); i++)
        {
            var line = ended.Science[i];
            p.Text(left, row, 13, Ink, Short(line.Title, 34));
            p.Text(right, row, 13, Ink, $"+{line.Science:0.0}", 1);
            p.Text(left, row + 17, 10, InkSoft, Short(line.Place.ToUpperInvariant(), 58));
            p.Box(left, row + 33, right - left, 3, InkFaint);
            p.Box(left, row + 33, (right - left) * (float)(line.Science / best), 3, Paint.Rgb(0xC9501F));
            row += 46;
        }
        if (ended.Science.Count > most)
        {
            p.Text(left, row, 11, InkSoft, $"AND {ended.Science.Count - most} MORE, +{ended.Science.Skip(most).Sum(s => s.Science):0.0}");
            row += 26;
        }

        // Funds: what came back, what it cost, what is left of it.
        if (!ended.Sandbox)
        {
            row = Math.Max(row + 8, top + 112 + 46 + 3 * 46);
            p.Line(left, row, right, row, Ink, 1.6f);
            p.Text(left, row + 12, 14, Ink, "FUNDS");
            row += 40;
            bool home = ended.End == MissionEnd.Recovered;
            Money(p, left, right, ref row, home ? $"VESSEL RECOVERED, {ended.Share * 100:0}% OF VALUE" : "VESSEL LOST, NOTHING BACK", ended.Refund, home);
            if (ended.SciencePay > 0) Money(p, left, right, ref row, "PAID FOR THE SCIENCE", ended.SciencePay, true);
            if (ended.Cost > 0) Money(p, left, right, ref row, "COST OF THE LAUNCH", -ended.Cost, true);
            double net = ended.Refund + ended.SciencePay - ended.Cost;
            p.Line(left, row + 2, right, row + 2, Ink, 1);
            p.Line(left, row + 5, right, row + 5, Ink, 1);
            p.Text(left, row + 16, 13, Ink, "THE FLIGHT, ALL TOLD");
            p.Text(right, row + 10, 24, Paint.Rgb(net < 0 ? RedInk : GreenInk), Signed(net), 1);
            row += 52;
            if (ended.Reputation > 0.005)
            {
                p.Text(left, row, 11, InkSoft, "REPUTATION");
                p.Text(right, row, 13, Ink, $"+{ended.Reputation:0.#}", 1);
            }
        }
        Paint.Face = null;

        if (since > 0) Stamp(p, ended.End == MissionEnd.Recovered, x + w - 168, top + 100, since);

        var points = list.VtxBuffer.Span;
        for (int i = mark; i < points.Length; i++) points[i].pos.Y += below * p.Unit;
        p.Unclip();

        // The paper darkens going into the mouth; the front lip covers where it goes in, lit along its top edge.
        // In front of the paper, the tear bar: a strip of steel across the lower half of the mouth, its top edge
        // cut into teeth (what leaves the slip's own top edge as it is). The paper is in its shadow going in.
        p.Fade(x, slot - 12, w, lip - slot + 12, Paint.Rgb(0x000000, 0), Paint.Rgb(0x000000, 0.3f));
        // The bar sits in the lower half of the mouth a hair clear of its sides and floor, its bottom corners
        // rounded about the same centre as the mouth's: a thin line of the dark inside shows all round it, and
        // it reads as a part set into the slot. Bright along the cut edge, a little darker toward its foot.
        uint steel = Paint.Rgb(0x979DAA), steelLow = Paint.Rgb(0x7A808D);
        const float barX = x - 14.5f, barW = w + 29, barH = mouth / 2 - 2;
        // Each tooth is a filled triangle with its two cut edges drawn over as lines: the lines are what the game
        // smooths, so the edges are clean slopes at any size rather than steps of pixels. They run the bar's
        // whole length: the pitch is whatever divides it into a whole number of teeth.
        const float tall = 5.5f;
        int teeth = (int)MathF.Round(barW / 11.5f);
        float pitch = barW / teeth, edge = MathF.Max(1, 1.1f * p.Unit);
        for (int i = 0; i < teeth; i++)
        {
            var a = p.Pixel(barX + i * pitch, lip + 1);
            var b = p.Pixel(barX + (i + 1) * pitch, lip + 1);
            var tip = p.Pixel(barX + (i + 0.5f) * pitch, lip + 1 - tall);
            list.AddTriangleFilled(a, b, tip, steel);
            list.AddLine(a, tip, steel, edge);
            list.AddLine(tip, b, steel, edge);
        }
        p.Box(barX, lip + 0.5f, barW, barH, steelLow, 5.5f);
        p.Fade(barX, lip + 0.5f, barW, barH - 5.5f, steel, steelLow);
        p.Line(barX + 2, lip + 1.4f, barX + barW - 2, lip + 1.4f, Paint.Rgb(0xFFFFFF, 0.3f), 1);
        // Brushed along its length, and held at each end.
        var brush = new Random(3);
        for (int i = 0; i < 26; i++)
        {
            float bx = x - 10 + brush.NextSingle() * (w - 70), by = lip + 3 + brush.NextSingle() * (mouth / 2 - 8);
            p.Line(bx, by, bx + 30 + brush.NextSingle() * 60, by, Paint.Rgb(brush.Next(2) == 0 ? 0xFFFFFFu : 0x000000u, 0.09f), 0.8f);
        }
        foreach (float rivet in (float[])[x - 8, x + w + 8])
        {
            p.Dot(rivet, lip + mouth / 4 + 0.4f, 2.6f, Paint.Rgb(0x2B2F3A));
            p.Dot(rivet - 0.5f, lip + mouth / 4 - 0.2f, 1.5f, Paint.Rgb(0x9EA4B1));
        }
    }

    private static bool printed;
    private static IChannel? printing;

    /// <summary>How much of the slip is out (0 to 1) after so long printing: a row more at each of the printer's feeds (<see cref="FeedSteps"/>).</summary>
    private static float Feed(float seconds)
    {
        float rows = 0;
        foreach (float at in FeedSteps)
        {
            float moved = Math.Clamp((seconds - at) / StepFor + 0.5f, 0, 1);
            rows += moved * moved * (3 - 2 * moved);
        }
        return rows / FeedSteps.Length;
    }

    /// <summary>
    /// A rubber stamp, as one lands: drawn straight, then every point of it turned anticlockwise about its
    /// middle and, for the first moment, larger (it is still coming down). The ink did not take everywhere:
    /// specks and a few dry streaks of paper show through, the same ones each frame.
    /// </summary>
    private static void Stamp(Paint p, bool good, float cx, float cy, float since)
    {
        if (!stamped)
        {
            stamped = true;
            if (ModLibrary.TryGet("KsaReprogrammed.Stamp", out SoundReference? thud) && thud is not null) GameAudio.PlaySound(thud, out _);
        }
        var list = p.List;
        int mark = list.VtxBuffer.Count;
        uint ink = Paint.Rgb(good ? GreenInk : RedInk, 0.74f * Math.Clamp(since / 0.04f, 0, 1)), bare = Paint.Rgb(0xF1EAD8, 0.9f);
        Paint.Face = Faces.Stamp;
        float half = p.Text(cx, cy - 25, 50, ink, good ? "RECOVERED" : "LOST", 0.5f) / 2 + 24;
        Paint.Face = null;
        const float tall = 37;
        p.Frame(cx - half, cy - tall, half * 2, tall * 2, ink, 7, 5);
        p.Frame(cx - half + 9, cy - tall + 9, half * 2 - 18, tall * 2 - 18, ink, 3, 1.6f);
        var dry = new Random(inkSeed);
        for (int i = 0; i < 110; i++)
            p.Dot(cx + (dry.NextSingle() * 2 - 1) * (half + 2), cy + (dry.NextSingle() * 2 - 1) * (tall + 2), 0.5f + dry.NextSingle() * dry.NextSingle() * 2.4f, bare);
        for (int i = 0; i < 4; i++)
        {
            float sx = cx + (dry.NextSingle() * 2 - 1) * half * 0.8f, sy = cy + (dry.NextSingle() * 2 - 1) * tall;
            p.Line(sx, sy, sx + 30 + dry.NextSingle() * 50, sy + dry.NextSingle() * 4 - 2, bare, 0.9f);
        }

        float size = 1 + 0.6f * (1 - Ease(since / 0.11f)), turn = tilt * MathF.PI / 180;
        float cos = MathF.Cos(turn) * size, sin = MathF.Sin(turn) * size;
        var about = p.Pixel(cx, cy);
        var points = list.VtxBuffer.Span;
        for (int i = mark; i < points.Length; i++)
        {
            ref var point = ref points[i];
            float dx = point.pos.X - about.X, dy = point.pos.Y - about.Y;
            point.pos = new float2(about.X + dx * cos + dy * sin, about.Y - dx * sin + dy * cos);
        }
    }

    private static void Money(Paint p, float left, float right, ref float row, string label, double funds, bool counted)
    {
        p.Text(left, row, 11.5f, InkSoft, label);
        p.Text(right, row - 2, 14, counted && funds < 0 ? Paint.Rgb(RedInk) : Ink, counted ? Signed(funds) : "0", 1);
        row += 26;
    }

    // ---- Small things ----

    /// <summary>A key on the recorder: the yellow one is the way on.</summary>
    private static bool Key(Paint p, string label, float x, float y, float w, bool main)
    {
        const float height = 46;
        bool clicked = p.Hit(label, x, y, w, height);
        bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
        float sink = VesselPanel.Travel(label.GetHashCode() ^ 0x0DEB, down, false, over, 4);
        float faceY = main
            ? p.Cap(x, y, w, height, sink, Paint.Rgb(0xFFDD72), Paint.Rgb(0xEDB52C), Paint.Rgb(0xA97B15), Paint.Rgb(0x6B4C0A), 9)
            : p.Cap(x, y, w, height, sink, Paint.Rgb(0x3A4158), Paint.Rgb(0x2A3044), Paint.Rgb(0x1A1E2C), Paint.Rgb(0x0C0E15), 9);
        p.Text(x + w / 2, faceY + 11, 13, main ? Ink : Cream, label, 0.5f);
        return clicked;
    }

    private static float Ease(float x)
    {
        x = Math.Clamp(x, 0, 1);
        return 1 - (1 - x) * (1 - x) * (1 - x);
    }

    /// <summary>A scale's top, rounded up to a figure that divides into easy steps.</summary>
    private static double Round(double value)
    {
        double step = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (double m in (double[])[1, 2, 4, 5, 8, 10])
            if (value <= step * m) return step * m;
        return step * 10;
    }

    private static string Short(string text, int most) => text.Length > most ? text[..(most - 1)] + "." : text;

    private static string Length(double meters) => meters switch
    {
        >= 1e9 => $"{meters / 1e9:0.00} Gm",
        >= 1e6 => $"{meters / 1e6:0.00} Mm",
        >= 1e4 => $"{meters / 1e3:0.0} km",
        >= 1e3 => $"{meters / 1e3:0.00} km",
        _ => $"{meters:0} m"
    };

    private static string Speed(double metersPerSecond) =>
        metersPerSecond >= 1e4 ? $"{metersPerSecond / 1e3:0.00} km/s" : $"{metersPerSecond:0} m/s";

    // Grouped with a plain space: the player's own culture may group with a character the game's font has not got.
    private static string Signed(double funds) =>
        (funds < 0 ? "-" : "+") + Math.Abs(funds).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ');
}
