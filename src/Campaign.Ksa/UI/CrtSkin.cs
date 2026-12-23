using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Campaign.Ksa.UI;

/// <summary>
/// The vessel panel as a console: a moulded beige case, a recessed picture tube, keycaps under it. The tube always
/// carries who and where at the top, power, link and storage as large readouts at the bottom, and under them one
/// line that says what the pointer is over or what wants attention. Between them a page (<see cref="CrtPages"/>)
/// chosen with the radio keys or by clicking a readout, the picker's list, or the panel's own setup. Folded, the
/// tube keeps only its top line and that last line, and the case closes up around them.
/// </summary>
internal static class CrtSkin
{
    internal const float Left = 64, Right = 856, PageTop = 104, PageMin = 240, RowHeight = 30;
    private const float Width = 920, FoldedWidth = 500, RemoteBand = 26, StatusLine = 22;
    /// <summary>How wide the panel is now: folding narrows it too. Its right-hand things follow <see cref="Edge"/>; the page keeps the open measure and is squeezed.</summary>
    private static float Wide => float.Lerp(Width, FoldedWidth, VesselPanel.Folding);
    private static float Edge => Wide - (Width - Right);

    /// <summary>A slim case: a rim around the tube and the key deck, no more. The panel sets it each frame.</summary>
    internal static bool Slim;
    // The case, and how far under the key deck it ends.
    private static float CaseX => Slim ? 26 : 10;
    private static float CaseY => Slim ? 21 : 6;
    private static float CaseW => Wide - 2 * CaseX;
    private static float KeyHeight => Slim ? 30 : 42;
    // Open, the case ends under the key deck; folded, under the tube by as much as it rises over it (the tube's
    // housing reaches 13 below the glass and starts at 27). Between the two the deck slides in under the tube.
    private static float CaseEnd(Model model) => float.Lerp(OpenGlass(model) + (Slim ? 23 : 30) + KeyHeight + (Slim ? 7 : 22),
        ShutGlass(model) + 13 + (27 - CaseY), VesselPanel.Folding);
    /// <summary>Where the window's corner sits in the panel's units: a slim case leaves the full one's margin unused.</summary>
    internal static float2 Origin => Slim ? new(16, 15) : default;

    internal static readonly uint Screen = Paint.Rgb(0x07120F), Pink = Paint.Rgb(0xFF8FD0), White = Paint.Rgb(0xFBF6E8);
    /// <summary>The screen's inks as the player chose them: what it writes in, that dimmer and fainter, what it marks with, what it warns in.</summary>
    internal static uint Main, MainDim, MainFaint, Mark, MarkFaint, Alarm;
    // In ScreenColour's order: main, mark, alarm.
    private static readonly (uint Main, uint Mark, uint Alarm)[] Inks =
        [(0xFFB52E, 0x6FE3FF, 0xFF5C7A), (0x62F27A, 0xF3E36B, 0xFF7A6B), (0xF2EFE4, 0x8FD3FF, 0xFF8A5C), (0x8FDCFF, 0xFFD27A, 0xFF7A9A)];
    private static ScreenColour? inked;

    private static readonly uint CaseTop = Paint.Rgb(0xDCD5C3), CaseBottom = Paint.Rgb(0xC1B8A2), CaseShade = Paint.Rgb(0x7E7663);
    private static readonly uint CaseLight = Paint.Rgb(0xEFEADB), KeyLow = Paint.Rgb(0xD8D1BE), Lip = Paint.Rgb(0x151411);
    private static readonly uint Ink = Paint.Rgb(0x4A453B), Orange = Paint.Rgb(0xC9501F);

    /// <summary>The main ink at a share of its brightness: what its shades and fills are mixed from.</summary>
    internal static uint Shade(float share) => Paint.Rgb(Scaled(Inks[(int)(inked ?? default)].Main, share));

    private static uint Scaled(uint rgb, float by) =>
        (uint)((rgb >> 16 & 0xFF) * by) << 16 | (uint)((rgb >> 8 & 0xFF) * by) << 8 | (uint)((rgb & 0xFF) * by);

    static CrtSkin() => Colour(CampaignRuntime.Panel.Colour);

    /// <summary>Mixes the inks for a choice of colour; the panel sets it each frame, and what else draws on a tube reads them.</summary>
    internal static void Colour(ScreenColour colour)
    {
        if (colour == inked) return;
        inked = colour;
        var (main, mark, alarm) = Inks[(int)colour];
        (Main, MainDim, MainFaint) = (Paint.Rgb(main), Paint.Rgb(Scaled(main, 0.69f)), Paint.Rgb(main, 0.2f));
        (Mark, MarkFaint, Alarm) = (Paint.Rgb(mark), Paint.Rgb(mark, 0.3f), Paint.Rgb(alarm));
    }

    internal static float PageHeight(Model model) => Math.Max(PageMin, model.Rows.Count * RowHeight);
    /// <summary>How far the remote band pushes everything under the top line down.</summary>
    internal static float Drop(Model model) => model.Remote ? RemoteBand : 0;
    /// <summary>Where the large readouts start, under the page.</summary>
    internal static float ReadTop(Model model) => PageTop + PageHeight(model) + 14;
    // Where the glass ends: open, under the readouts and the status line; folded, under the top line (and the band), the three readouts small and the status line.
    private static float OpenGlass(Model model) => Drop(model) + ReadTop(model) + 12 + Math.Max(82, model.Aerials.Count * 30) + 10 + StatusLine;
    private static float ShutGlass(Model model) => Drop(model) + 138 + StatusLine;
    private static float GlassBottom(Model model) => float.Lerp(OpenGlass(model), ShutGlass(model), VesselPanel.Folding);
    private static float KeysTop(Model model) => CaseEnd(model) - KeyHeight - (Slim ? 7 : 22);

    internal static float2 Size(Model model) => new float2(Wide, CaseEnd(model) + 30) - new float2(2 * Origin.X, Origin.Y);

    /// <summary>The pointer is on the case, not on the clear margin its shadow falls in.</summary>
    internal static bool Covers(Paint p, Model model) =>
        p.MouseX >= CaseX && p.MouseX <= CaseX + CaseW && p.MouseY >= CaseY && p.MouseY <= CaseEnd(model);

    internal static void Draw(Paint p, Model model)
    {
        var options = CampaignRuntime.Panel;
        bool moving = options.Effects == ScreenEffects.Full, flat = options.Effects == ScreenEffects.Flat;
        float fold = VesselPanel.Folding, wide = Wide, edge = Edge, glassBottom = GlassBottom(model), caseH = CaseEnd(model) - CaseY;

        // The case: one moulded shell, screws in three corners and in the fourth the ridges it is sized by.
        p.Shell(CaseX, CaseY, CaseW, caseH, CaseTop, CaseBottom, CaseShade, 18, 11);
        if (!Slim)
        {
            p.Screw(CaseX + 15, CaseY + 15, CaseShade, CaseBottom);
            p.Screw(CaseX + CaseW - 15, CaseY + 15, CaseShade, CaseBottom);
            p.Screw(CaseX + 15, CaseY + caseH - 15, CaseShade, CaseBottom);
        }
        VesselPanel.Grip(p, CaseX + CaseW - 7, CaseY + caseH - 7, CaseShade, CaseLight);
        // Under the tube, so that folding slides it in out of sight; never past the case as that narrows.
        if (fold < 1)
        {
            p.Clip(CaseX, CaseY, CaseW, caseH);
            Deck(p, model, KeysTop(model), fold > 0);
            p.Unclip();
        }

        // The tube: a chamfered opening, in shadow along the top and catching light along the bottom, a black
        // mask inside it, then the tinted glass.
        float glassH = glassBottom - 40;
        p.Shadow(34, 28, wide - 68, glassH + 22, 24, 4, 0.35f);
        p.Slab(31, 27, wide - 62, glassH + 26, CaseShade, CaseLight, 26);
        p.Box(35, 31, wide - 70, glassH + 18, Lip, 22);
        p.Hollow(35, 31, wide - 70, glassH + 18, 22, 5, 0.8f);
        p.Slab(44, 40, wide - 88, glassH, Paint.Rgb(0x10261F), Screen, 16);

        // From here to Tube.End everything is the picture: the tube bends, hums and flickers it.
        int mark = Tube.Begin(p.List, p.Pixel(wide / 2, 40 + glassH / 2), new float2((wide - 88) / 2 * p.Unit, glassH / 2 * p.Unit));

        // A vessel looked at from afar: its name and the rule under it in the marking ink, and a lit band that says so.
        uint head = model.Remote ? Mark : Main;
        VesselPanel.VesselKey(p, model, Left, 54, 24, 14, head, glow: true);
        // Where it is and the science fade as it folds: no room for them there, the last line says where.
        if (fold < 1)
        {
            p.Text(wide / 2, 57, 19, Paint.Fade(Mark, 1 - fold), model.Where, 0.5f, fold == 0);
            p.Text(edge - 34, 54, 24, Paint.Fade(Main, 1 - fold), $"SCI {model.Science:0.0}", 1, fold == 0);
        }
        FoldKey(p, edge - 22, 56, 22, head, fold);
        p.Line(Left, 90, edge, 90, head, 1.5f);
        if (model.Remote) Remote(p, model, moving, edge);

        // Everything under the header sits lower while that band is up. Folding squeezes the page and the
        // readouts up into the top line, as a tube's picture collapses; on the way they answer nothing.
        var q = p.Down(Drop(model));
        if (fold < 1)
        {
            int squeezed = p.List.VtxBuffer.Count;
            ImGui.BeginDisabled(fold > 0);
            Body(q, model, options);
            ImGui.EndDisabled();
            Tube.Squeeze(p.List, squeezed, q.Pixel(Left, 90), new float2((edge - Left) / (Right - Left), 1 - fold));
        }
        if (fold > 0) Glance(q, model, edge, fold);

        // One line under it all: what the pointer is over, else what wants attention, else that nothing does.
        // Folded, it says no more of the pointer: what wants attention, else where the vessel is.
        float lineY = glassBottom - Drop(model) - StatusLine - 4;
        q.Line(Left, lineY - 4, edge, lineY - 4, MainFaint, 1);
        var alerts = model.Ship.Alerts;
        if (VesselPanel.Hinted.Length > 0 && !options.Folded) q.Text(Left, lineY, 12, Mark, q.Fit(12, VesselPanel.Hinted, edge - Left));
        else if (alerts.Count > 0) q.Text(Left, lineY, 12, Alarm, q.Fit(12, "! " + string.Join("    ! ", alerts), edge - Left), glow: true);
        else q.Text(Left, lineY, 12, options.Folded ? Mark : MainDim, options.Folded ? q.Fit(12, model.Where, edge - Left) : "NOTHING NEEDS ATTENTION");

        // Snow, as thick on a folded screen as on an open one, then the lines the picture is made of. Every other
        // field the lines sit half a step lower.
        if (moving)
        {
            var snow = new Random((int)(ImGui.GetTime() * 24));
            for (int i = 0; i < glassH * (wide - 88) * 0.00016f; i++)
                p.Box(46 + snow.NextSingle() * (wide - 94), 42 + snow.NextSingle() * (glassH - 6), 1.6f, 1.2f, Paint.Rgb(0xFFFFFF, 0.05f + snow.NextSingle() * 0.12f));
        }
        if (!flat)
        {
            uint scan = Paint.Rgb(0x000000, 0.26f);
            float field = moving ? (int)(ImGui.GetTime() * 30) % 2 * 0.75f : 0;
            for (float line = 42 + field; line < glassBottom - 2; line += 3) p.Line(44, line, wide - 44, line, scan);
        }

        Tube.End(p.List, mark, p.Unit, (float)(ImGui.GetTime() - VesselPanel.PageAt));

        // The glass itself: dark toward its edges and corners.
        p.Hollow(44, 40, wide - 88, glassH, 16, 22, 0.55f);

        // A double click on the top line folds the panel or opens it, as on the title bar of the game's own
        // windows; folded, anywhere on its screen.
        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && !ImGui.IsAnyItemHovered() && ImGui.IsWindowHovered()
            && p.MouseX >= 44 && p.MouseX <= wide - 44 && p.MouseY >= 40 && p.MouseY <= (options.Folded ? glassBottom : 90))
            VesselPanel.Fold();
    }

    /// <summary>Between the top line and the status line: the page, then power, link and storage large, each opening its page, and the antennas beside them.</summary>
    private static void Body(Paint q, Model model, PanelOptions options)
    {
        float pageH = PageHeight(model);
        if (ShipPicker.Open) ShipPicker.Draw(q, model.Vessel, Left, PageTop - 4, Right - Left, pageH + 8, RowHeight, new(Main, MainDim, Mark, Alarm, Main, Screen, true));
        else if (VesselPanel.Page == VesselPanel.Setup) Setup(q, options);
        else if (VesselPanel.Page == VesselPanel.Welcome) PanelWelcome.Draw(q, model, pageH);
        else CrtPages.Draw(q, model, pageH);

        float top = ReadTop(model);
        q.Line(Left, top, Right, top, Main, 1.5f);
        var (big, small) = model.PowerClock;
        Readout(q, VesselPanel.Power, Left, top, "POWER", big, small, model.Power < 0.2f ? Alarm : Main);
        Readout(q, VesselPanel.Link, Left + 178, top, "LINK", model.Link.Connected ? $"{model.Link.Strength * 100:0}%" : "--", model.LinkNote,
            model.Link.Connected ? Main : Alarm);
        string samples = model.SampleSlots > 0 ? $", {model.Samples:0.#}/{model.SampleSlots} SAMPLE" : "";
        Readout(q, VesselPanel.Data, Left + 356, top, "DATA", $"{model.Files:0.#}/{model.FileCapacity:0.#}", "MB" + samples,
            model.FileCapacity > 0 && model.Files / model.FileCapacity > 0.95 ? Alarm : Main);
        float aerialY = top + 14;
        foreach (var aerial in model.Aerials)
        {
            Antenna(q, aerial, aerialY);
            aerialY += 30;
        }
    }

    /// <summary>
    /// What a folded panel still tells at a glance, under its top line: power, link and storage, small, in the
    /// warning ink when they warn. A click on one opens the panel out on its page. It comes up as the panel folds.
    /// </summary>
    private static void Glance(Paint q, Model model, float edge, float fold)
    {
        var (big, small) = model.PowerClock;
        (int Page, string Label, string Value, bool Bad)[] cells =
        [
            (VesselPanel.Power, small switch { "UNTIL EMPTY" => "EMPTY IN", "UNTIL FULL" => "FULL IN", _ => "POWER" }, big, model.Power < 0.2f),
            (VesselPanel.Link, "LINK", model.Link.Connected ? $"{model.Link.Strength * 100:0}%" : model.Antenna ? "NONE" : "--", model.Antenna && !model.Link.Connected),
            (VesselPanel.Data, "DATA MB", $"{model.Files:0.#}/{model.FileCapacity:0.#}", model.FileCapacity > 0 && model.Files / model.FileCapacity > 0.95)
        ];
        float cell = (edge - Left) / cells.Length;
        for (int i = 0; i < cells.Length; i++)
        {
            float x = Left + i * cell;
            bool hovered = false;
            if (fold >= 1)
            {
                if (q.Hit("glance " + cells[i].Label, x - 6, 94, cell - 4, 34))
                {
                    VesselPanel.Show(cells[i].Page);
                    VesselPanel.Fold();
                }
                hovered = ImGui.IsItemHovered();
                if (hovered) q.Box(x - 6, 94, cell - 4, 34, Paint.Fade(Mark, 0.1f), 3);
            }
            q.Text(x, 96, 10, Paint.Fade(Mark, fold), cells[i].Label);
            q.Text(x, 107, 19, Paint.Fade(cells[i].Bad ? Alarm : hovered ? White : Main, fold), cells[i].Value, glow: fold >= 1);
        }
    }

    /// <summary>
    /// The key that folds the panel, at the top line's end: the game's own collapse mark drawn in the screen's ink,
    /// a triangle in a frame. It points up while the panel is open and flips over through a flat line as it folds,
    /// as the picture does.
    /// </summary>
    private static void FoldKey(Paint p, float x, float y, float size, uint colour, float fold)
    {
        if (p.Hit("fold", x - 4, y - 4, size + 8, size + 8)) VesselPanel.Fold();
        bool hovered = ImGui.IsItemHovered();
        p.Frame(x, y, size, size, hovered ? colour : Paint.Fade(colour, 0.55f), 4, 1.4f);
        // Corners taken clockwise whichever way it points, as the edge smoothing wants them.
        float rise = size * 0.21f * MathF.Cos(MathF.PI * fold), side = MathF.CopySign(size * 0.24f, rise), middleX = x + size / 2, middleY = y + size / 2;
        p.Triangle(middleX, middleY - rise, middleX + side, middleY + rise, middleX - side, middleY + rise, colour);
    }

    /// <summary>
    /// The key deck under the tube: the pages as a bank of radio keys, then what acts on what the page shows, then
    /// the panel's own. It slides in under the tube as the panel folds and answers only when all the way out.
    /// </summary>
    private static void Deck(Paint p, Model model, float keys, bool sliding)
    {
        // The seam where the deck meets the tube's housing.
        float seam = keys - (Slim ? 6 : 10);
        p.Line(CaseX + 3, seam, CaseX + CaseW - 3, seam, Paint.Rgb(0x000000, 0.22f), 1);
        p.Line(CaseX + 3, seam + 1.3f, CaseX + CaseW - 3, seam + 1.3f, Paint.Rgb(0xFFFFFF, 0.4f), 1);
        ImGui.BeginDisabled(sliding);
        float x0 = CaseX + 32;
        string[] pages = ["SHIP", "SURVEY", "POWER", "LINK", "DATA"];
        for (int i = 0; i < pages.Length; i++)
            if (Key(p, pages[i], x0 + i * 71, keys, 66, CaseLight, KeyLow, false, !ShipPicker.Open && VesselPanel.Page == i)) VesselPanel.Show(i);
        float acts = x0 + pages.Length * 71 + 10;
        if (VesselPanel.Page == VesselPanel.Survey && model.Rows.Count > 0)
        {
            if (Key(p, "RUN ALL", acts, keys, 66, CaseLight, KeyLow, false, model.AllOn)) VesselPanel.RunAll(model, true);
            if (Key(p, "STOP ALL", acts + 70, keys, 66, CaseLight, KeyLow, false, model.AllOff)) VesselPanel.RunAll(model, false);
        }
        if (model.CanRecover && Key(p, "HOLD: RECOVER", acts + 140, keys, 92, Paint.Rgb(0xDE6A3C), Orange, true)) VesselPanel.Recover(model);
        float own = CaseX + CaseW - 32;
        if (Key(p, "VIEW", own - 54, keys, 54, CaseLight, KeyLow, false)) VesselPanel.NextVariant();
        if (Key(p, "TECH", own - 112, keys, 54, CaseLight, KeyLow, false, TechGraph.Visible)) TechGraph.Visible = !TechGraph.Visible;
        if (Key(p, "SET", own - 170, keys, 54, CaseLight, KeyLow, false, !ShipPicker.Open && VesselPanel.Page is VesselPanel.Setup or VesselPanel.Welcome))
            VesselPanel.Show(VesselPanel.Page == VesselPanel.Setup && !ShipPicker.Open ? VesselPanel.Ship : VesselPanel.Setup);
        ImGui.EndDisabled();
        if (!model.CanRecover)
        {
            // Where the recover key would be: cooling slots and the maker's mark, pressed into the case.
            for (int i = 0; i < 6; i++)
            {
                p.Box(acts + 150 + i * 9, keys + 6, 4, KeyHeight - 18, Paint.Rgb(0x1A1814, 0.7f), 2);
                p.Line(acts + 154.6f + i * 9, keys + 8, acts + 154.6f + i * 9, keys + KeyHeight - 14, Paint.Rgb(0xFFFFFF, 0.3f), 1);
            }
            p.Text(acts + 210, keys + (Slim ? 7 : 12), 10, Paint.Rgb(0x6B6455), "KSA-1");
        }
    }

    /// <summary>
    /// The band a vessel looked at from afar wears under its name: lit in the marking ink and breathing, it says
    /// this is not the vessel under the hands, and its key puts the panel back on that one.
    /// </summary>
    private static void Remote(Paint p, Model model, bool moving, float edge)
    {
        const float y = 95, h = 20;
        float beat = moving ? 0.82f + 0.18f * MathF.Sin((float)ImGui.GetTime() * 4) : 1;
        p.Box(Left, y, edge - Left, h, Paint.Fade(Mark, beat), 3);
        p.Text(Left + 10, y + 3, 13, Screen, edge < 600 ? "REMOTE" : "REMOTE VIEW: NOT THE VESSEL YOU FLY");
        string back = "< BACK TO " + (model.Flown.Length > 16 ? model.Flown[..16] : model.Flown);
        float keyW = p.Measure(12, back) + 20, keyX = edge - keyW - 3;
        bool clicked = p.Hit("current", keyX, y + 2, keyW, h - 4);
        bool hovered = ImGui.IsItemHovered();
        p.Box(keyX, y + 2, keyW, h - 4, Screen, 3);
        p.Text(keyX + keyW / 2, y + 4, 12, hovered ? White : Mark, back, 0.5f, hovered);
        if (hovered) VesselPanel.Hint("Put the panel back on the vessel you fly");
        if (clicked) VesselPanel.Back();
    }

    /// <summary>The panel's own setup, a line a choice: the stop chosen is lit, a click on another takes it. Kept at once. Its welcome can be had again.</summary>
    private static void Setup(Paint p, PanelOptions options)
    {
        const float stopsX = Left + 120, againW = 150;
        float y = PageTop + 4;
        if (p.Hit("welcome again", Right - againW, y, againW, 26)) PanelWelcome.Begin();
        uint again = ImGui.IsItemHovered() ? Main : MainDim;
        p.Frame(Right - againW, y, againW, 26, again, 4, 1.4f);
        p.Text(Right - againW / 2, y + 6, 13, again, "SHOW WELCOME", 0.5f);
        foreach (var choice in PanelOptions.Choices)
        {
            int chosen = choice.At(options);
            float stopW = MathF.Min(132, (Right - stopsX + 8) / choice.Stops.Length);
            p.Text(Left, y + 6, 14, Mark, choice.Label);
            for (int i = 0; i < choice.Stops.Length; i++)
            {
                float x = stopsX + i * stopW;
                bool clicked = p.Hit(choice.Label + i, x, y, stopW - 8, 26);
                bool hovered = ImGui.IsItemHovered();
                if (i == chosen) p.Box(x, y, stopW - 8, 26, Main, 4);
                else p.Frame(x, y, stopW - 8, 26, hovered ? Main : MainDim, 4, 1.4f);
                p.Text(x + (stopW - 8) / 2, y + 6, 13, i == chosen ? Screen : hovered ? Main : MainDim, choice.Stops[i], 0.5f);
                if (hovered) VesselPanel.Hint(choice.Note);
                if (clicked) CampaignRuntime.Panel = choice.With(options, i);
            }
            y += 39;
        }
    }

    // ---- The welcome's pictures of the setup's stops (PanelWelcome.Tile), drawn in the skin's own look ----

    /// <summary>The panel in small, in a thin case or a thick one: how much case there is around its screen.</summary>
    internal static void Miniature(Paint p, int stop, float x, float y, float w, float h, bool hovered)
    {
        bool slim = (PanelBorder)stop == PanelBorder.Slim;
        // At the open panel's shape; the case drawn thicker than to scale, or the two would hardly differ.
        float mh = MathF.Min(h - 20, (w - 20) / 1.55f), mw = mh * 1.55f, mx = x + (w - mw) / 2, my = y + (h - mh) / 2;
        float rim = slim ? 4 : 12, keyH = slim ? 7 : 11, deck = keyH + (slim ? 6 : 14);
        p.Shell(mx, my, mw, mh, CaseTop, CaseBottom, CaseShade, slim ? 6 : 9, 7);
        if (!slim)
            foreach (var (sx, sy) in ((float, float)[])[(mx + 6, my + 6), (mx + mw - 6, my + 6), (mx + 6, my + mh - 6)])
                p.Dot(sx, sy, 2, CaseShade);
        float gx = mx + rim, gy = my + rim, gw = mw - 2 * rim, gh = mh - rim - deck;
        p.Box(gx, gy, gw, gh, Lip, 5);
        p.Slab(gx + 2, gy + 2, gw - 4, gh - 4, Paint.Rgb(0x10261F), Screen, 4);
        // A top line, a page of lines, three readouts.
        p.Box(gx + 8, gy + 7, gw * 0.3f, 4, Main, 1);
        p.Line(gx + 8, gy + 15, gx + gw - 8, gy + 15, MainDim, 1);
        for (int i = 0; i < 4; i++) p.Box(gx + 8, gy + 21 + i * 7, gw * (0.35f + 0.1f * (i % 3)), 3, MainFaint, 1);
        for (int i = 0; i < 3; i++) p.Box(gx + 8 + i * (gw - 16) / 3, gy + gh - 15, (gw - 16) / 3 - 8, 8, MainDim, 1);
        // The key deck.
        for (int i = 0; i < 6; i++)
            p.Box(mx + rim + 4 + i * (mw - 2 * rim - 8) / 6, my + mh - deck + (deck - keyH) / 2 + 1, (mw - 2 * rim - 8) / 6 - 4, keyH, CaseLight, 2);
    }

    /// <summary>A screen lit in one choice of colour: its main ink large, what it marks with, what it warns in.</summary>
    internal static void Swatch(Paint p, int stop, float x, float y, float w, float h, bool hovered)
    {
        var (main, mark, alarm) = Inks[stop];
        float middle = x + w / 2, top = y + h / 2 - 44;
        p.Text(middle, top, 30, Paint.Rgb(main), "98%", 0.5f, glow: true);
        p.Text(middle, top + 40, 12, Paint.Rgb(mark), "POWER", 0.5f);
        p.Box(x + 22, top + 62, (w - 44) * 0.66f, 6, Paint.Rgb(main), 2);
        p.Frame(x + 22, top + 62, w - 44, 6, Paint.Rgb(main, 0.4f), 2, 1);
        p.Text(middle, top + 78, 12, Paint.Rgb(alarm), "! LINK LOST", 0.5f);
    }

    /// <summary>A screen as each choice of effects leaves it: alive (snow, a shiver, lines, glow), only lined and glowing, or plain.</summary>
    internal static void Glass(Paint p, int stop, float x, float y, float w, float h, bool hovered)
    {
        var effects = (ScreenEffects)stop;
        bool moving = effects == ScreenEffects.Full, flat = effects == ScreenEffects.Flat;
        float gx = x + 12, gy = y + 12, gw = w - 24, gh = h - 24, time = (float)ImGui.GetTime();
        // Now and then the picture slips a little sideways, as a live one does.
        float shift = moving && time % 2.3f < 0.09f ? 4 : 0;
        bool glow = Paint.Glow;
        Paint.Glow = !flat;
        p.Text(gx + gw / 2 + shift, gy + gh / 2 - 26, 32, moving ? Paint.Fade(Main, 0.9f + 0.1f * MathF.Sin(time * 61)) : Main, "72.4", 0.5f, glow: true);
        p.Text(gx + gw / 2 + shift, gy + gh / 2 + 14, 12, Mark, "KM UP", 0.5f);
        Paint.Glow = glow;
        if (moving)
        {
            var snow = new Random((int)(time * 24));
            for (int i = 0; i < gw * gh * 0.004f; i++)
                p.Box(gx + snow.NextSingle() * gw, gy + snow.NextSingle() * gh, 1.6f, 1.2f, Paint.Rgb(0xFFFFFF, 0.06f + snow.NextSingle() * 0.14f));
        }
        if (flat) return;
        float field = moving ? (int)(time * 30) % 2 * 0.75f : 0;
        for (float line = gy + field; line < gy + gh; line += 3) p.Line(gx, line, gx + gw, line, Paint.Rgb(0x000000, 0.3f));
        p.Hollow(gx, gy, gw, gh, 10, 12, 0.5f);
    }

    /// <summary>One of the three large readouts. Clicking it opens its page; the open one is underlined.</summary>
    private static void Readout(Paint p, int page, float x, float top, string label, string big, string small, uint colour)
    {
        if (p.Hit("readout " + label, x - 6, top + 6, 172, 82)) VesselPanel.Show(page); // Not the bare label: the page keys use it.
        if (ImGui.IsItemHovered()) p.Box(x - 6, top + 6, 172, 82, Paint.Fade(Mark, 0.08f), 3);
        bool open = VesselPanel.Page == page && !ShipPicker.Open;
        p.Text(x, top + 12, 13, open ? Main : Mark, open ? "> " + label : label);
        p.Text(x, top + 28, 34, colour, big, glow: true);
        p.Text(x, top + 70, 12, Mark, small);
    }

    /// <summary>An antenna: its rail of stops with a lit block for a puck.</summary>
    private static void Antenna(Paint p, Aerial aerial, float y)
    {
        const float nameX = 604, railX = 704, railW = Right - railX, railH = 22;
        p.Text(nameX, y + 4, 13, aerial.Sending ? Mark : Main, aerial.Name.Length > 11 ? aerial.Name[..11] : aerial.Name);
        float cell = railW / aerial.Stops.Length;
        float at = VesselPanel.Rail(p, aerial, railX, y, railW, railH);
        if (ImGui.IsItemHovered()) VesselPanel.Hint($"{aerial.Name}: {aerial.Note}");
        p.Frame(railX, y, railW, railH, aerial.Moving ? MainFaint : MainDim, 4, 1.4f);
        p.Box(railX + 2 + at * cell, y + 2, cell - 4, railH - 4, aerial.Sending ? Mark : Main, 3);
        for (int i = 0; i < aerial.Stops.Length; i++)
            p.Text(railX + (i + 0.5f) * cell, y + 4, 11, MathF.Abs(at - i) < 0.5f ? Screen : MainDim, aerial.Stops[i], 0.5f);
    }

    /// <summary>
    /// A keycap on the case. Radio keys carry an indicator slit: a latched one stays down with the slit lit; let
    /// go, a key springs up past its rest and settles. A hold key fills while held and answers only when full.
    /// </summary>
    private static bool Key(Paint p, string label, float x, float y, float w, uint top, uint bottom, bool hold, bool? latched = null)
    {
        bool clicked = p.Hit(label, x, y, w, KeyHeight);
        bool down = ImGui.IsItemActive(), hovered = ImGui.IsItemHovered();
        float done = hold ? VesselPanel.Hold(label.GetHashCode(), down, out clicked) : 0;
        float sink = VesselPanel.Travel(label.GetHashCode() ^ 0x5EED, down, latched == true, hovered, 4);
        float faceY = p.Cap(x, y, w, KeyHeight, sink, top, bottom, hold ? Paint.Rgb(0xA8431A) : Paint.Rgb(0xB4AB95),
            hold ? Paint.Rgb(0x74280A) : Paint.Rgb(0x8A816B), 7);
        if (done > 0) p.Box(x + 3, faceY, MathF.Max(12, (w - 6) * done), KeyHeight - 9, Paint.Rgb(0x000000, 0.25f), 5);
        p.Text(x + w / 2, faceY + (Slim ? latched is null ? 5 : 2 : latched is null ? 10 : 6), 11, Ink, label, 0.5f);
        if (latched is { } lit) p.Slit(x + w / 2 - 8, faceY + KeyHeight - (Slim ? 15 : 18), 16, Paint.Rgb(0xFFB040), lit);
        return clicked;
    }
}
