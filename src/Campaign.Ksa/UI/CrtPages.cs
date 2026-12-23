using Brutal.ImGuiApi;
using Campaign.Core;
using static Campaign.Ksa.UI.CrtSkin;

namespace Campaign.Ksa.UI;

/// <summary>
/// The console's pages: the vessel at a glance, then the survey, power, link and data, two drawings of each of
/// those (the VIEW key switches). Each drawing is shaped like the thing it shows, so it reads before its labels
/// do: an orbit is a path around a body, heights are stacked ground up, a battery is a vessel that empties
/// downward, a link is a line that thins with distance, a drive is a shelf that fills.
/// </summary>
internal static class CrtPages
{
    private const float Wide = Right - Left, Top = PageTop;

    internal static void Draw(Paint p, Model model, float height)
    {
        bool second = VesselPanel.Variant[VesselPanel.Page] == 1;
        switch (VesselPanel.Page)
        {
            case VesselPanel.Ship:
                Ship(p, model, height);
                break;
            case VesselPanel.Survey:
                if (second) Table(p, model, height);
                else
                {
                    Ladder(p, model, height);
                    Instruments(p, model);
                }
                break;
            case VesselPanel.Power:
                if (second) Tank(p, model, height); else Trace(p, model, height);
                break;
            case VesselPanel.Link:
                if (second) Curve(p, model, height); else Path(p, model, height);
                break;
            default:
                if (second) Ledger(p, model, height); else Shelf(p, model, height);
                break;
        }
    }

    // ---- Survey: what is left to learn, by height and biome ----

    /// <summary>
    /// Heights as they are: the ground at the bottom, each band of height stacked on the one below, space at the
    /// top, the altitude where one becomes the next written on the line between them. Each band shows what one
    /// biome still holds: the one under the vessel, which sits in its band as high as it flies, or another the
    /// player steps to with the arrows beside its name (a body has up to some twenty: the VIEW key lists them all).
    /// </summary>
    private static void Ladder(Paint p, Model model, float height)
    {
        const float labelW = 100, gridX = Left + labelW, gridW = 384 - labelW;
        int levels = model.Levels.Length, shown = VesselPanel.Shown(model);
        bool under = shown == model.BiomeIndex;
        float top = Top + 24, bottom = Top + height - 12;
        double most = Math.Max(model.Best?.Left ?? 0, 0.01);

        // The biome: its name between two arrows, where it is among the body's, and whether the vessel is over it.
        if (model.Biomes.Length > 1)
        {
            if (Step(p, "biome back", gridX, "<")) VesselPanel.Pick(model, shown - 1);
            if (Step(p, "biome on", gridX + gridW - 22, ">")) VesselPanel.Pick(model, shown + 1);
        }
        string name = model.Biomes[shown];
        p.Text(gridX + gridW / 2, Top, 13, under ? Main : Mark, name.Length > 26 ? name[..25] + "." : name, 0.5f, under);
        p.Text(Left, Top - 1, 10, under ? Main : Mark, under ? "OVER IT" : "ELSEWHERE");
        p.Text(Left, Top + 10, 10, MainDim, $"{shown + 1} OF {model.Biomes.Length}");
        if (!under && p.Hit("biome home", gridX + 24, Top - 3, gridW - 48, 20)) VesselPanel.Pick(model, model.BiomeIndex);
        if (!under && ImGui.IsItemHovered()) VesselPanel.Hint($"The vessel is over {model.Biomes[model.BiomeIndex]}. A click follows it again.");

        // Higher bands are taller: there is more room up there.
        Span<float> edges = stackalloc float[levels + 1];
        float total = 0;
        for (int level = 0; level < levels; level++) total += Weight(model.Levels[level]);
        edges[levels] = top;
        for (int level = levels - 1; level >= 0; level--)
            edges[level] = edges[level + 1] + Weight(model.Levels[level]) / total * (bottom - top);

        for (int level = 0; level < levels; level++)
        {
            float rowTop = edges[level + 1], rowBottom = edges[level], middle = (rowTop + rowBottom) / 2;
            bool mine = level == model.LevelIndex, here = mine && under;
            p.Text(Left, middle - 8, 12, mine ? Main : Mark, mine ? "> " + model.Levels[level] : "  " + model.Levels[level], glow: mine);
            double? left = model.LeftAt[level][shown];
            p.Box(gridX + 1, rowTop + 1, gridW - 2, rowBottom - rowTop - 2, Cell(left, here, most), 2);
            string text = left is null ? "" : left < 0.005 ? "ALL LEARNED" : $"{left:0.0} LEFT";
            // The vessel's cell keeps its number out of the vessel's way: beside it.
            p.Text(gridX + (here ? gridW * 0.25f : gridW / 2), middle - 8, 13,
                here || left / most > 0.45 ? Screen : left > 0.005 ? Main : Mark, text, 0.5f);
            // The floor of this band: where it starts, and the edge of the air where there is one.
            if (level > 0 && model.Floors[level] > 0)
            {
                bool air = model.Levels[level] == "SPACE LOW" && levels > 3;
                // A tick beside the grid only: the gap between the rows already is the line across it.
                p.Dash(Left, rowBottom, gridX - 4, rowBottom, air ? Mark : MarkFaint, 1, 5, 5);
                p.Text(Left + 14, rowBottom - 13, 10, air ? Mark : MainDim, VesselPanel.Far(model.Floors[level]) + (air ? "  AIR ENDS" : ""));
            }
        }
        // The ground.
        for (float x = Left; x < gridX + gridW - 6; x += 12)
        {
            p.Line(x, bottom + 8, x + 6, bottom + 2, MainDim, 1.2f);
            p.Line(x + 6, bottom + 2, x + 12, bottom + 8, MainDim, 1.2f);
        }

        // The vessel, as high in its band as it flies: in the column when that is its biome, beside it when not.
        float low = edges[model.LevelIndex] - 9, high = edges[model.LevelIndex + 1] + 9;
        Craft(p, under ? gridX + gridW * 0.72f : gridX - 12, low + (high - low) * model.Climb);

        if (!p.Over("ladder", gridX, top, gridW, bottom - top)) return;
        int row = 0;
        while (row < levels - 1 && p.MouseY < edges[row + 1]) row++;
        VesselPanel.Hint($"{model.Levels[row]} over {model.Biomes[shown]}: {Describe(model, row, shown)}");
    }

    /// <summary>An arrow of the biome's name: steps to the body's next or last biome.</summary>
    private static bool Step(Paint p, string id, float x, string glyph)
    {
        bool clicked = p.Hit(id, x, Top - 3, 22, 20);
        bool hovered = ImGui.IsItemHovered();
        if (hovered) p.Box(x, Top - 3, 22, 20, Paint.Fade(Mark, 0.12f), 3);
        p.Text(x + 11, Top, 13, hovered ? Main : Mark, glyph, 0.5f, hovered);
        return clicked;
    }

    /// <summary>
    /// Everything at once, over the whole tube: a line for each biome of the body, a column for each height, what
    /// each still holds. A long list (Tekto has twenty-two) runs in two or three tables side by side. The vessel's
    /// biome and height are lit; a click on a line makes it the biome the ladder shows.
    /// </summary>
    private static void Table(Paint p, Model model, float height)
    {
        const float head = 16, gap = 20;
        int biomes = model.Biomes.Length, levels = model.Levels.Length, shown = VesselPanel.Shown(model);
        int fit = Math.Max(1, (int)((height - head) / 15));
        int tables = (biomes + fit - 1) / fit, rows = (biomes + tables - 1) / tables;
        float tableW = (Wide - (tables - 1) * gap) / tables, rowH = MathF.Min(24, (height - head) / rows);
        float nameW = MathF.Min(210, tableW * 0.44f), cellW = (tableW - nameW) / levels;
        float size = rowH >= 19 ? 12 : 10;
        int letters = (int)(nameW / (size * 0.62f)) - 2;
        double most = Math.Max(model.Best?.Left ?? 0, 0.01);

        for (int table = 0; table < tables; table++)
        {
            float x0 = Left + table * (tableW + gap), y0 = Top + head;
            for (int level = 0; level < levels; level++)
                p.Text(x0 + nameW + (level + 0.5f) * cellW, Top, 10, level == model.LevelIndex ? Main : Mark,
                    cellW > 92 ? model.Levels[level] : Short(model.Levels[level]), 0.5f);
            int first = table * rows, count = Math.Min(rows, biomes - first);
            for (int row = 0; row < count; row++)
            {
                int biome = first + row;
                float y = y0 + row * rowH;
                bool mine = biome == model.BiomeIndex;
                string name = model.Biomes[biome];
                if (name.Length > letters) name = name[..Math.Max(1, letters - 1)] + ".";
                if (biome == shown && !mine) p.Box(x0 - 4, y, nameW, rowH - 1, Paint.Fade(Mark, 0.12f), 2);
                p.Text(x0, y + (rowH - size) / 2 - 2, size, mine ? Main : Mark, (mine ? "> " : "  ") + name, glow: mine);
                for (int level = 0; level < levels; level++)
                {
                    bool here = mine && level == model.LevelIndex;
                    double? left = model.LeftAt[level][biome];
                    float x = x0 + nameW + level * cellW;
                    p.Box(x + 1, y + 1, cellW - 2, rowH - 2, Cell(left, here, most), 2);
                    string text = left is null ? "" : left < 0.005 ? "OK" : left < 100 ? $"{left:0.0}" : $"{left:0}";
                    p.Text(x + cellW / 2, y + (rowH - size) / 2 - 2, size, here || left / most > 0.45 ? Screen : left > 0.005 ? Main : Mark, text, 0.5f);
                }
            }
            bool clicked = p.Hit("biomes " + table, x0 - 4, y0, tableW + 4, count * rowH);
            if (!ImGui.IsItemHovered()) continue;
            int over = first + Math.Clamp((int)((p.MouseY - y0) / rowH), 0, count - 1);
            int column = Math.Clamp((int)((p.MouseX - x0 - nameW) / cellW), 0, levels - 1);
            if (clicked) VesselPanel.Pick(model, over);
            VesselPanel.Hint(p.MouseX < x0 + nameW
                ? $"{model.Biomes[over]}{(over == model.BiomeIndex ? ": the vessel is over it" : "")}"
                : $"{model.Levels[column]} over {model.Biomes[over]}: {Describe(model, column, over)}");
        }
    }

    private static string Short(string level) => level switch
    {
        "LANDED" => "LAND",
        "SPLASHED" => "SEA",
        "FLYING LOW" => "LOW",
        "FLYING HIGH" => "HIGH",
        "SPACE LOW" => "SP.LO",
        "SPACE HIGH" => "SP.HI",
        _ => level
    };

    private static float Weight(string level) => level switch
    {
        "SPACE HIGH" => 1.5f,
        "SPACE LOW" => 1.25f,
        "LANDED" or "SPLASHED" => 0.8f,
        _ => 1
    };

    /// <summary>A cell's light: dark where nothing on board works, teal where all is learned, the main ink by how much is left.</summary>
    private static uint Cell(double? left, bool here, double most) => left switch
    {
        _ when here => Main,
        null => Paint.Rgb(0x0F2620),
        < 0.005 => Paint.Rgb(0x1D5560),
        _ => Shade(0.36f + 0.49f * (float)Math.Clamp(left.Value / most, 0, 1))
    };

    private static string Describe(Model model, int level, int biome) => model.LeftAt[level][biome] switch
    {
        null => "nothing on board works there",
        < 0.005 => "all learned",
        { } left => $"{left:0.0} science left"
    };

    private static void Craft(Paint p, float x, float y)
    {
        float pulse = 0.5f + 0.5f * MathF.Sin((float)ImGui.GetTime() * 3);
        p.Dot(x, y, 5.5f, Screen);
        p.Dot(x, y, 3.5f, White);
        p.Ring(x, y, 8 + pulse * 4, Paint.Rgb(0xFBF6E8, 0.9f - pulse * 0.6f), 1.6f);
    }

    private static void Instruments(Paint p, Model model)
    {
        const float listX = 472;
        float y = Top;
        if (model.Rows.Count == 0) p.Text(listX, y + 6, 15, MainDim, "NO INSTRUMENTS ON BOARD");
        foreach (var row in model.Rows)
        {
            float width = Right - listX;
            ImGui.PushID(row.Id);
            if (p.Hit("row", listX - 8, y, width + 16, RowHeight - 2)) VesselPanel.Toggle(row);
            bool hovered = ImGui.IsItemHovered();
            ImGui.PopID();
            if (hovered) p.Box(listX - 8, y, width + 16, RowHeight - 2, Paint.Fade(Main, 0.12f), 3);
            if (hovered) VesselPanel.Hint(row.Here ? $"{row.Have:0.0} of {row.Worth:0.0} science earned here. {row.Detail}" : row.Detail);

            uint colour = !row.Here ? MainDim : row.Running ? Main : row.Trouble ? Alarm : row.On ? Mark : Main;
            float lit = Math.Clamp(VesselPanel.Spring(row.Id, row.On ? 1 : 0, click: true), 0, 1.3f);
            p.Frame(listX, y + 7, 15, 15, colour, 2, 1.4f);
            if (lit > 0.05f) p.Box(listX + 7.5f - 4.5f * lit, y + 14.5f - 4.5f * lit, 9 * lit, 9 * lit, colour, 1);
            string title = row.Experiment.Title.ToUpperInvariant();
            p.Text(listX + 26, y + 5, 15, colour, title.Length > 21 ? title[..20] + "." : title, glow: row.On);
            if (row.Here)
                for (int i = 0; i < 8; i++)
                    p.Box(listX + 222 + i * 8, y + 10, 6, 9, i < MathF.Ceiling(row.Fill * 8 - 0.01f) ? colour : MainFaint);
            string state = row.Running ? VesselPanel.Clock(row.SecondsLeft) : row.Note.Length > 0 ? row.Note : row.Fill >= 0.999f ? "FULL" : "";
            p.Text(Right, y + 6, 14, colour, state, 1, row.Running);
            y += RowHeight;
        }
    }

    // ---- Power: where the charge is going and when it runs out ----

    /// <summary>
    /// A scope trace: the battery's level behind the vessel, and ahead of it the same slope carried on until it
    /// meets the floor or the ceiling. Where the line lands is when. Beside it, what is drawing, longest bar most.
    /// </summary>
    private static void Trace(Paint p, Model model, float height)
    {
        const float px = Left, pw = 500, past = 0.7f;
        float py = Top + 22, ph = height - 46, now = px + pw * past;
        var history = VesselPanel.History;
        p.Frame(px, py, pw, ph, Mark, 0, 1.5f);
        for (int i = 1; i < 4; i++) p.Dash(px, py + ph * i / 4, px + pw, py + ph * i / 4, MarkFaint);
        p.Dash(now, py, now, py + ph, MarkFaint);
        p.Text(now, py + ph + 5, 11, Mark, "NOW", 0.5f);
        p.Text(px + 6, py + 3, 10, Mark, "FULL");
        p.Text(px + 6, py + ph - 15, 10, Mark, "EMPTY");

        if (history.Count < 2) p.Text(px + pw * 0.35f, py + ph / 2 - 8, 13, MainDim, "WATCHING THE BATTERY...", 0.5f);
        else
        {
            double from = history[0].At, span = Math.Max(history[^1].At - from, 1);
            p.Text(px, Top, 12, Mark, "CHARGE OVER THE LAST " + VesselPanel.Clock(span));
            for (int pass = 0; pass < 2; pass++)
                for (int i = 1; i < history.Count; i++)
                    p.Line(px + (float)((history[i - 1].At - from) / span) * pw * past, py + ph * (1 - history[i - 1].Level),
                        px + (float)((history[i].At - from) / span) * pw * past, py + ph * (1 - history[i].Level),
                        pass == 0 ? Paint.Fade(Main, 0.22f) : Main, pass == 0 ? 6 : 2);

            // Ahead: the same slope, until it lands.
            float level = model.Power;
            double slope = model.Capacity > 0 ? model.PowerRate / model.Capacity : 0, ahead = span * (1 - past) / past;
            double lands = slope < -1e-9 ? level / -slope : slope > 1e-9 ? (1 - level) / slope : double.PositiveInfinity;
            double shown = Math.Min(lands, ahead);
            float endX = now + (float)(shown / ahead) * pw * (1 - past), endY = py + ph * (1 - (float)Math.Clamp(level + slope * shown, 0, 1));
            p.Dash(now, py + ph * (1 - level), endX, endY, slope < 0 ? Alarm : Mark, 2, 7, 5, (float)ImGui.GetTime() * -14);
            p.Dot(now, py + ph * (1 - level), 4, Main);
            if (lands <= ahead)
            {
                p.Ring(endX, endY, 6, slope < 0 ? Alarm : Mark, 1.6f);
                p.Text(endX, endY + (slope < 0 ? -24 : 10), 12, slope < 0 ? Alarm : Mark,
                    (slope < 0 ? "EMPTY IN " : "FULL IN ") + VesselPanel.Clock(lands), 0.5f, true);
            }
        }
        Drains(p, model, Left + 530, Right, height);
    }

    /// <summary>
    /// The battery as a vessel: full is up, and it empties downward. Power comes in at the top, runs out at the
    /// bottom to whatever is drawing; the dashes move as fast as the power does.
    /// </summary>
    private static void Tank(Paint p, Model model, float height)
    {
        const float tx = Left + 30, tw = 150, pipe = Left + 250;
        float ty = Top + 30, th = height - 46, time = (float)ImGui.GetTime(), level = model.Power;
        p.Box(tx + 55, ty - 10, 40, 10, Mark, 2);
        p.Frame(tx, ty, tw, th, Mark, 8, 2);
        float fill = (th - 8) * level, surface = ty + th - 4 - fill;
        p.Box(tx + 4, surface, tw - 8, fill, model.Power < 0.2f ? Paint.Rgb(0xB8405A) : Shade(0.79f), 4);
        for (int i = 0; i < 14 && level > 0.02f; i++)
            p.Box(tx + 4 + i * (tw - 8) / 14, surface - 1.5f + MathF.Sin(time * 2.4f + i * 0.9f) * 1.8f, (tw - 8) / 14 + 0.5f, 3, Main);
        for (int i = 1; i < 4; i++)
        {
            p.Line(tx + tw - 14, ty + th * i / 4, tx + tw - 2, ty + th * i / 4, Mark, 1.2f);
            p.Text(tx + tw + 6, ty + th * i / 4 - 7, 10, Mark, $"{100 - i * 25}");
        }
        p.Text(tx + tw / 2, ty + th / 2 - 14, 26, level > 0.56f ? Screen : Main, $"{level * 100:0}%", 0.5f, level <= 0.56f);

        double drawn = model.Drains.Sum(d => d.Watts), input = Math.Max(0, model.PowerRate + drawn);
        // In at the top.
        bool fed = input > 0.005;
        p.Dash(pipe + 150, ty + 12, tx + tw + 30, ty + 12, fed ? Mark : MarkFaint, 2, 7, 5, fed ? -time * (10 + (float)Math.Min(input, 20) * 6) : 0);
        p.Text(pipe + 158, ty + 4, 13, fed ? Mark : MainDim, fed ? $"IN  +{input:0.00} W" : "NOTHING COMING IN");
        // Out at the bottom, a branch to each thing that draws.
        float outY = ty + th - 14, y = Top + 76;
        p.Line(tx + tw + 30, outY, pipe, outY, model.Drains.Count > 0 ? Main : MainFaint, 2);
        if (model.Drains.Count == 0) p.Text(pipe + 12, outY - 8, 13, MainDim, "NOTHING DRAWING");
        foreach (var (name, watts) in model.Drains)
        {
            if (y > outY) break;
            p.Line(pipe, y, pipe, outY, Main, 2);
            p.Dash(pipe, y, pipe + 70, y, Main, 2, 7, 5, time * (10 + (float)Math.Min(watts, 20) * 6));
            p.Text(pipe + 80, y - 8, 13, Main, name.Length > 22 ? name[..22] : name);
            p.Text(pipe + 380, y - 8, 13, Main, $"{watts:0.00} W", 1);
            y += 28;
        }
        var (big, small) = model.PowerClock;
        p.Text(Right, Top + 4, 12, Mark, small, 1);
        p.Text(Right, Top + 22, 34, model.PowerRate < -0.01 ? Alarm : Main, big, 1, true);
        p.Text(Right, Top + 66, 12, Mark, $"NET {model.PowerRate:+0.00;-0.00} W", 1);
    }

    private static void Drains(Paint p, Model model, float x, float right, float height)
    {
        p.Text(x, Top, 12, Mark, "DRAWING POWER");
        double most = model.Drains.Count > 0 ? model.Drains.Max(d => d.Watts) : 1, drawn = model.Drains.Sum(d => d.Watts);
        float y = Top + 24, bottom = Top + height - 62;
        if (model.Drains.Count == 0) p.Text(x, y, 13, MainDim, "NOTHING");
        foreach (var (name, watts) in model.Drains)
        {
            if (y > bottom) break;
            p.Text(x, y, 13, Main, name.Length > 20 ? name[..20] : name);
            p.Text(right, y, 13, Main, $"{watts:0.00} W", 1);
            p.Box(x, y + 19, (right - x) * (float)(watts / most), 4, Main);
            y += 32;
        }
        double input = Math.Max(0, model.PowerRate + drawn);
        p.Line(x, Top + height - 50, right, Top + height - 50, MainFaint);
        p.Text(x, Top + height - 42, 13, Mark, "COMING IN");
        p.Text(right, Top + height - 42, 13, Mark, $"+{input:0.00} W", 1);
        p.Text(x, Top + height - 22, 15, model.PowerRate < -0.01 ? Alarm : Main, "NET", glow: true);
        p.Text(right, Top + height - 22, 15, model.PowerRate < -0.01 ? Alarm : Main, $"{model.PowerRate:+0.00;-0.00} W", 1, true);
    }

    // ---- Link: how far home is and what that does to the signal ----

    /// <summary>
    /// Home on the left, the edge of the antennas' range on the right, the vessel where it is between them.
    /// The beam is as thick as the signal is strong; data runs down it; past the edge there is none.
    /// </summary>
    private static void Path(Paint p, Model model, float height)
    {
        const float homeX = Left + 70, from = homeX + 34, edge = Right - 150;
        float y = Top + height * 0.54f, time = (float)ImGui.GetTime();
        double range = model.Link.MaxRangeMeters;
        p.Line(from, y, Right, y, MainFaint);
        p.Dot(homeX, y, 30, Paint.Rgb(0x103842));
        p.Ring(homeX, y, 30, Mark, 1.5f);
        p.Text(homeX, y + 38, 12, Mark, model.Home, 0.5f);

        if (!model.Antenna || range <= 0)
        {
            p.Text(Left + Wide / 2, Top + 30, 16, model.Antenna ? MainDim : Alarm,
                model.Antenna ? "EVERY ANTENNA IS OFF: SWITCH ONE TO SEND" : "NO ANTENNA: DATA GOES HOME WITH THE VESSEL", 0.5f, true);
            return;
        }
        p.Dash(edge, Top + 16, edge, Top + height - 8, Alarm, 1.5f, 5, 5);
        p.Text(edge + 8, Top + 16, 11, Alarm, "EDGE OF RANGE");
        p.Text(edge + 8, Top + 31, 11, Alarm, VesselPanel.Far(range));
        foreach (float share in (float[])[0.25f, 0.5f, 0.75f])
        {
            float x = from + (edge - from) * share;
            p.Line(x, y - 5, x, y + 5, MainDim, 1.2f);
            p.Text(x, y + 10, 10, MainDim, $"{LinkRules.Strength(range * share, range) * 100:0}%", 0.5f);
        }

        float craft = MathF.Min(from + (edge - from) * (float)(model.Distance / range), Right - 16);
        var status = model.Link.Status;
        if (status == TransmissionStatus.Sending)
        {
            float strength = (float)model.Link.Strength;
            p.Line(from, y, craft, y, Paint.Fade(Main, 0.25f), 3 + 16 * strength);
            p.Line(from, y, craft, y, Main, 1.6f);
            if (model.Aerials.Exists(a => a.Sending))
                for (int i = 0; i < 6; i++)
                    p.Dot(craft - (craft - from) * ((time * 0.35f + i / 6f) % 1), y, 3, White);
            if (model.Files > VesselSimulation.DataEpsilon && model.Link.MbPerSecond > 0)
            {
                p.Text(Left, Top, 12, Mark, "EVERYTHING SENT IN");
                p.Text(Left, Top + 16, 22, Main, VesselPanel.Clock(model.Files / model.Link.MbPerSecond), glow: true);
            }
            else p.Text(Left, Top, 12, Mark, "LINKED: NOTHING WAITING TO BE SENT");
        }
        else
        {
            p.Dash(from, y, craft, y, Alarm, 1.6f, 4, 8);
            if (status == TransmissionStatus.NoLink)
            {
                float between = (from + craft) / 2;
                p.Dot(between, y, 22, Paint.Rgb(0x3A1620));
                p.Ring(between, y, 22, Alarm, 1.6f);
                p.Text(Left, Top, 14, Alarm, $"HOME IS HIDDEN BEHIND {(model.Body == model.Home ? "ANOTHER BODY" : model.Body)}", glow: true);
            }
            else if (status == TransmissionStatus.OutOfRange)
                p.Text(Left, Top, 14, Alarm, $"OUT OF RANGE BY {VesselPanel.Far(model.Distance - range)}", glow: true);
        }
        Craft(p, craft, y);
        p.Text(craft, y - 34, 12, Main, model.Name, craft > Right - 120 ? 1 : 0.5f);
        p.Text(craft, y + 16, 12, Mark, VesselPanel.Far(model.Distance), craft > Right - 120 ? 1 : 0.5f);
    }

    /// <summary>
    /// What distance costs: the rate the antennas give at every distance out to their range, the vessel a point
    /// on that curve. The slope where it sits says what moving closer would buy.
    /// </summary>
    private static void Curve(Paint p, Model model, float height)
    {
        const float px = Left + 70, pw = 520;
        float py = Top + 26, ph = height - 64;
        double range = model.Link.MaxRangeMeters, full = model.BaseRate;
        if (!model.Antenna || range <= 0 || full <= 0)
        {
            p.Text(Left + Wide / 2, Top + 30, 16, model.Antenna ? MainDim : Alarm,
                model.Antenna ? "SWITCH AN ANTENNA TO SEND TO SEE ITS REACH" : "NO ANTENNA ON BOARD", 0.5f, true);
            return;
        }
        p.Line(px, py, px, py + ph, Mark, 1.5f);
        p.Line(px, py + ph, px + pw + 90, py + ph, Mark, 1.5f);
        p.Text(px + 8, py - 4, 11, Mark, $"{full * 1000:0.#} kB/s AT HOME");
        p.Text(px, py + ph + 8, 11, Mark, model.Home);
        p.Text(px + pw, py + ph + 8, 11, Alarm, "RANGE " + VesselPanel.Far(range), 0.5f);
        for (float x = px + pw + 6; x < px + pw + 90; x += 12) p.Line(x, py + ph - 4, x + 14, py + ph - 26, Paint.Fade(Alarm, 0.5f), 1.2f);
        p.Text(px + pw + 12, py + ph - 46, 11, Alarm, "NO LINK");

        float lastX = px, lastY = py;
        for (int i = 1; i <= 48; i++)
        {
            float x = px + pw * i / 48, y = py + ph * (1 - (float)(model.RateAt(range * i / 48) / full));
            p.Line(lastX, lastY, x, y, Mark, 2);
            (lastX, lastY) = (x, y);
        }
        double rate = model.Link.Connected ? model.Link.MbPerSecond : 0;
        float craftX = px + pw * (float)Math.Min(model.Distance / range, 1.14), craftY = py + ph * (1 - (float)(rate / full));
        p.Dash(px, craftY, craftX, craftY, Main, 1.2f, 4, 5);
        p.Dash(craftX, craftY, craftX, py + ph, Main, 1.2f, 4, 5);
        Craft(p, craftX, craftY);
        p.Text(px - 8, craftY - 8, 12, Main, $"{rate * 1000:0.#}", 1, true);
        p.Text(craftX, py + ph + 22, 12, Main, VesselPanel.Far(model.Distance), 0.5f, true);

        float x0 = Left + 700;
        p.Text(x0, Top + 4, 12, Mark, "AT HALF THE");
        p.Text(x0, Top + 20, 12, Mark, "DISTANCE");
        p.Text(x0, Top + 38, 20, Main, $"{model.RateAt(model.Distance / 2) * 1000:0.#}", glow: true);
        p.Text(x0, Top + 64, 11, Mark, "kB/s");
        p.Text(x0, Top + 96, 12, Mark, "AT TWICE");
        p.Text(x0, Top + 114, 20, model.Distance * 2 > range ? Alarm : Main,
            model.Distance * 2 > range ? "LOST" : $"{model.RateAt(model.Distance * 2) * 1000:0.#}", glow: true);
    }

    // ---- Data: what is aboard, what it is worth, how it gets home ----

    /// <summary>
    /// The drive as a shelf as wide as its capacity: each file takes the room its megabytes do, so fullness is
    /// what you see. Samples stand apart in their own slots: no antenna moves those.
    /// </summary>
    private static void Shelf(Paint p, Model model, float height)
    {
        float ry = Top + 24, rh = 76, time = (float)ImGui.GetTime();
        var files = model.Stored.Where(c => !c.Sample).ToList();
        var samples = model.Stored.Where(c => c.Sample).ToList();
        bool sending = model.Link.Connected && model.Aerials.Exists(a => a.Sending);
        p.Text(Left, Top, 12, Mark, sending ? $"FILES: SENDING, EMPTY IN {VesselPanel.Clock(model.Files / Math.Max(model.Link.MbPerSecond, 1e-9))}" : "FILES: AN ANTENNA SENDS THESE");
        p.Text(Right, Top, 12, Main, $"+{model.Stored.Sum(c => c.Science):0.0} SCIENCE ABOARD", 1, true);
        p.Frame(Left, ry, Wide, rh, Mark, 3, 1.5f);

        float x = Left + 3;
        for (int i = 0; i < files.Count && model.FileCapacity > 0; i++)
        {
            var file = files[i];
            float w = MathF.Max(4, (float)(file.Mb / model.FileCapacity) * (Wide - 6));
            p.Box(x, ry + 3, w - 2, rh - 6, i % 2 == 0 ? Mark : Paint.Fade(Mark, 0.75f), 2);
            if (w > 64)
            {
                int room = (int)((w - 12) / 7);
                p.Text(x + 6, ry + 8, 11, Screen, file.Title.Length > room ? file.Title[..room] : file.Title);
                p.Text(x + 6, ry + 26, 15, Screen, $"+{file.Science:0.0#}");
                p.Text(x + 6, ry + 52, 10, Screen, $"{file.Mb:0.##} MB");
            }
            if (i == 0 && sending) p.Dash(x + 2, ry + rh - 8, x + w - 4, ry + rh - 8, Screen, 3, 6, 6, -time * 30);
            ImGui.PushID(i);
            if (p.Over("file", x, ry + 3, w - 2, rh - 6)) VesselPanel.Hint($"{file.Title}: {file.Where}. {file.Mb:0.##} MB, worth {file.Science:0.0#} science.");
            ImGui.PopID();
            x += w;
        }
        float free = Left + Wide - 3 - x;
        if (free > 90) p.Text(x + free / 2, ry + rh / 2 - 8, 12, MainDim, $"FREE {Math.Max(0, model.FileCapacity - model.Files):0.##} MB", 0.5f);

        float sy = ry + rh + 20;
        p.Text(Left, sy, 12, Pink, model.SampleSlots > 0 ? "SAMPLES: THESE HAVE TO COME HOME" : "NO SAMPLE SLOTS ON BOARD");
        var held = new List<Cargo>();
        foreach (var sample in samples)
            for (int n = Math.Max(1, (int)Math.Round(sample.Mb / DriveDefinition.MbPerSampleSlot)); n > 0; n--) held.Add(sample);
        for (int slot = 0; slot < model.SampleSlots && slot < 11; slot++)
        {
            float vx = Left + 4 + slot * 70, vy = sy + 24, vh = MathF.Min(70, Top + height - vy - 20);
            p.Box(vx + 9, vy - 5, 26, 6, Pink, 2);
            p.Frame(vx, vy, 44, vh, Pink, 8, 1.6f);
            if (slot >= held.Count) continue;
            p.Box(vx + 4, vy + vh * 0.3f, 36, vh * 0.7f - 4, Pink, 5);
            p.Text(vx + 22, vy + vh + 4, 10, Pink, held[slot].Title.Length > 9 ? held[slot].Title[..9] : held[slot].Title, 0.5f);
            ImGui.PushID(100 + slot);
            if (p.Over("sample", vx, vy, 44, vh)) VesselPanel.Hint($"{held[slot].Title}: {held[slot].Where}. Worth {held[slot].Science:0.0#} science once recovered.");
            ImGui.PopID();
        }
    }

    /// <summary>The same cargo by worth: longest bar is the most science, and each says how it gets home.</summary>
    private static void Ledger(Paint p, Model model, float height)
    {
        const float barX = Left + 250, barW = 300;
        p.Text(Left, Top, 12, Mark, "ABOARD, MOST VALUABLE FIRST");
        p.Text(Right, Top, 12, Main, $"+{model.Stored.Sum(c => c.Science):0.0} SCIENCE ABOARD", 1, true);
        if (model.Stored.Count == 0)
        {
            p.Text(Left + Wide / 2, Top + height / 2 - 10, 15, MainDim, "NOTHING ABOARD YET: RUN AN INSTRUMENT", 0.5f);
            return;
        }
        var cargo = model.Stored.OrderByDescending(c => c.Science).ToList();
        double most = Math.Max(cargo[0].Science, 0.01);
        float y = Top + 26;
        for (int i = 0; i < cargo.Count && y < Top + height - 22; i++, y += 27)
        {
            var item = cargo[i];
            uint colour = item.Sample ? Pink : Mark;
            p.Text(Left, y, 13, colour, item.Title.Length > 26 ? item.Title[..26] : item.Title);
            p.Box(barX, y + 2, barW, 13, Paint.Rgb(0x0F2620));
            p.Box(barX, y + 2, MathF.Max(3, barW * (float)(item.Science / most)), 13, colour);
            p.Text(barX + barW + 12, y, 13, Main, $"+{item.Science:0.0#}", glow: true);
            p.Text(Right, y + 1, 11, colour, item.Sample ? "BRING HOME" : "SEND", 1);
            ImGui.PushID(i);
            if (p.Over("cargo", Left, y - 2, Wide, 24)) VesselPanel.Hint($"{item.Where}. {item.Mb:0.##} MB.");
            ImGui.PopID();
        }
    }

    // ---- Ship: how it flies, who is aboard, what it holds, what can be switched ----

    /// <summary>
    /// The vessel at a glance. Left, its orbit as it is: the body, its air, the path around it and the vessel on
    /// the path, with the high and low points and what comes next. Middle, the crew and what they have left to
    /// breathe, drink and eat. Right, the tanks. Along the bottom, the switches: the vessel's action groups, and
    /// for a vessel looked at from afar, taking it over, steering for it, looking at it.
    /// </summary>
    private static void Ship(Paint p, Model model, float height)
    {
        var ship = model.Ship;
        float switchesY = Top + height - 30, tall = switchesY - Top - 12;
        Orbit(p, model, ship, Left, tall);
        People(p, ship, Left + 290, tall);
        Stores(p, ship, Left + 560, tall);
        p.Line(Left, switchesY - 8, Right, switchesY - 8, MainFaint, 1);
        Switches(p, model, ship, switchesY);
    }

    private static void Orbit(Paint p, Model model, Status ship, float x, float tall)
    {
        const float span = 54;
        float cx = x + 62, cy = Top + 62;
        bool closed = ship.Eccentricity < 1 && ship.Apoapsis > 0;
        // The whole path in view when it comes back; of one that does not, the stretch around the body.
        double reach = Math.Max(closed ? ship.Apoapsis : ship.Periapsis * 3, Math.Max(ship.Radius, ship.BodyRadius * 1.1));
        float scale = (float)(span / reach);
        p.Dot(cx, cy, (float)ship.BodyRadius * scale, Paint.Rgb(0x103842));
        p.Ring(cx, cy, (float)ship.BodyRadius * scale, Mark, 1.4f);
        if (ship.AirRadius > ship.BodyRadius) p.Ring(cx, cy, (float)ship.AirRadius * scale, MarkFaint, 1);

        if (ship.Landed) Craft(p, cx, cy - (float)ship.BodyRadius * scale);
        else
        {
            // The path from its focus: the low point to the left, round the way the vessel goes.
            double e = ship.Eccentricity, latus = ship.Periapsis * (1 + e);
            (float X, float Y) At(double angle)
            {
                double r = latus / (1 + e * Math.Cos(angle));
                return (cx - (float)(r * Math.Cos(angle)) * scale, cy - (float)(r * Math.Sin(angle)) * scale);
            }
            double open = closed ? Math.PI : Math.Acos(Math.Clamp((latus / reach - 1) / e, -1, 1));
            var last = At(-open);
            for (int i = 1; i <= 72; i++)
            {
                double angle = -open + 2 * open * i / 72;
                var next = At(angle);
                bool under = latus / (1 + e * Math.Cos(angle)) < ship.BodyRadius;
                p.Line(last.X, last.Y, next.X, next.Y, under ? Alarm : Main, under ? 1.2f : 1.8f);
                last = next;
            }
            double cos = e > 1e-6 ? Math.Clamp((latus / ship.Radius - 1) / e, -1, 1) : 1;
            var here = At(ship.Climbing ? Math.Acos(cos) : -Math.Acos(cos));
            Craft(p, here.X, here.Y);
        }

        float rx = x + 136;
        p.Text(rx, Top, 10, Mark, ship.Landed ? "ON THE GROUND" : "ALTITUDE");
        p.Text(rx, Top + 12, 22, Main, VesselPanel.Height(ship.Radius - ship.BodyRadius), glow: true);
        p.Text(rx, Top + 44, 10, Mark, "SPEED");
        p.Text(rx, Top + 56, 22, Main, ship.Speed >= 10000 ? $"{ship.Speed / 1000:0.0} KM/S" : $"{ship.Speed:0} M/S", glow: true);
        p.Text(rx, Top + 88, 10, Mark, "DELTA-V LEFT");
        p.Text(rx, Top + 100, 16, ship.DeltaV > 0.5f ? Main : MainDim, ship.DeltaV > 0.5f ? $"{ship.DeltaV:0} M/S" : "NONE");

        float y = Top + 132;
        if (!ship.Landed)
        {
            bool low = ship.Periapsis < ship.AirRadius;
            Apsis(p, x, y, "HIGH", closed ? ship.Apoapsis - ship.BodyRadius : double.PositiveInfinity, ship.ToApoapsis, Main);
            Apsis(p, x, y + 20, "LOW", ship.Periapsis - ship.BodyRadius, ship.ToPeriapsis, low ? Alarm : Main);
            y += 42;
        }
        if (ship.Event.Length > 0 && y < Top + tall - 12)
        {
            p.Text(x, y, 13, ship.Event == "IMPACT" ? Alarm : Mark, p.Fit(13, $"{ship.Event} IN {VesselPanel.Clock(ship.EventIn)}", 220), glow: true);
            Warp(p, "event", x + 226, y, ship.EventIn);
        }
    }

    private static void Apsis(Paint p, float x, float y, string label, double altitude, double seconds, uint colour)
    {
        p.Text(x, y + 2, 10, Mark, label);
        p.Text(x + 40, y, 14, colour, double.IsFinite(altitude) ? VesselPanel.Height(altitude) : "NONE: IT LEAVES");
        if (!double.IsFinite(altitude) || !double.IsFinite(seconds)) return;
        p.Text(x + 218, y + 1, 12, MainDim, "IN " + VesselPanel.Clock(seconds), 1);
        Warp(p, label, x + 226, y, seconds);
    }

    /// <summary>A small key beside a moment ahead: warps to half a minute before it, and stops that warp while it runs.</summary>
    private static void Warp(Paint p, string id, float x, float y, double seconds)
    {
        bool on = VesselPanel.Warping(id);
        if (!on && seconds <= 60) return;
        bool clicked = p.Hit("warp " + id, x, y - 1, 52, 18);
        bool hovered = ImGui.IsItemHovered();
        p.Frame(x, y - 1, 52, 18, Mark, 3, hovered ? 2 : 1.2f);
        if (on) p.Box(x + 2, y + 1, 48, 14, Mark, 2);
        p.Text(x + 26, y + 2, 10, on ? Screen : Mark, on ? "STOP" : "WARP", 0.5f);
        if (hovered) VesselPanel.Hint(on ? "Stop the warp" : "Warp to half a minute before it");
        if (clicked) VesselPanel.Warp(id, seconds);
    }

    private static void People(Paint p, Status ship, float x, float tall)
    {
        const float w = 240;
        p.Text(x, Top, 10, Mark, ship.Seats == 0 ? "NO SEATS" : $"CREW  {ship.Crew.Count} OF {ship.Seats} SEATS");
        float y = Top + 16;
        if (ship.Crew.Count == 0) p.Text(x, y + 2, 14, MainDim, "NOBODY ABOARD");
        for (int i = 0; i < Math.Min(ship.Crew.Count, 4); i++, y += 20)
        {
            var (name, role) = ship.Crew[i];
            if (i == 3 && ship.Crew.Count > 4)
            {
                p.Text(x, y, 13, MainDim, $"AND {ship.Crew.Count - 3} MORE");
                continue;
            }
            p.Text(x, y, 14, Main, name.Length > 18 ? name[..18] : name);
            p.Text(x + w, y + 1, 11, Mark, role, 1);
        }
        if (ship.Crew.Count == 0) return;

        // What they have left, as time: a bar against a week, in the warning ink under a day.
        y = Math.Max(y, Top + 16 + 20) + 10;
        foreach (var (name, seconds) in ship.Supplies)
        {
            if (y > Top + tall - 30) break;
            bool low = seconds < LifeSupportDay;
            uint colour = low ? Alarm : Main;
            p.Text(x, y, 11, Mark, name);
            p.Box(x + 74, y + 3, 96, 8, MainFaint);
            p.Box(x + 74, y + 3, 96 * (float)Math.Clamp(seconds / (7 * LifeSupportDay), 0.03, 1), 8, colour);
            p.Text(x + w, y - 1, 13, colour, double.IsFinite(seconds) ? VesselPanel.Clock(seconds) : "NO END", 1, low);
            y += 18;
        }
        p.Text(x, Top + tall - 12, 11, Mark, "DOSE");
        p.Text(x + w, Top + tall - 13, 12, MainDim, $"{ship.DosePerHour * 1000:0.###} MSV AN HOUR", 1);
    }

    private const double LifeSupportDay = 86400;

    private static void Stores(Paint p, Status ship, float x, float tall)
    {
        const float row = 20, barX = 122, barW = 66;
        float w = Right - x, y = Top + 16;
        p.Text(x, Top, 10, Mark, "TANKS");
        if (ship.Stores.Count == 0) p.Text(x, y + 2, 14, MainDim, "NONE ABOARD");
        int fit = Math.Max(1, (int)((tall - 16) / row));
        for (int i = 0; i < Math.Min(ship.Stores.Count, fit); i++, y += row)
        {
            var (name, have, most) = ship.Stores[i];
            if (i == fit - 1 && ship.Stores.Count > fit)
            {
                p.Text(x, y, 12, MainDim, $"AND {ship.Stores.Count - i} MORE");
                break;
            }
            float full = (float)Math.Clamp(have / most, 0, 1);
            uint colour = full < 0.1f ? Alarm : Main;
            // Not every typeface of the setup page has the small two of a chemist's formula.
            name = name.ToUpperInvariant().Replace('\u2082', '2');
            p.Text(x, y, 12, colour, p.Fit(12, name, barX - 8));
            p.Box(x + barX, y + 4, barW, 8, MainFaint);
            p.Box(x + barX, y + 4, barW * full, 8, colour);
            p.Text(x + w, y, 12, colour, $"{full * 100:0}%", 1);
            ImGui.PushID(i);
            if (p.Over("tank", x, y, w, row - 2)) VesselPanel.Hint($"{name}: {have:0} of {most:0} litres");
            ImGui.PopID();
        }
    }

    /// <summary>
    /// The switches, each lit while it is on: the vessel's action groups from the left, and from the right, for a
    /// vessel looked at from afar, taking it under the hands, steering the flown one for it, and looking at it.
    /// </summary>
    private static void Switches(Paint p, Model model, Status ship, float y)
    {
        float x = Left, limit = model.Remote ? Right - 250 : Right;
        foreach (var each in ship.Switches)
        {
            float w = Math.Max(48, p.Measure(12, each.Label) + 20);
            if (x + w > limit) break;
            if (Soft(p, "group" + each.Group, x, y, w, each.Label, each.On, Main))
                VesselPanel.Flip(model, each);
            if (ImGui.IsItemHovered()) VesselPanel.Hint($"{each.Name}: {(each.On ? "on" : "off")}. A click switches it.");
            x += w + 6;
        }
        if (!model.Remote) return;
        if (Soft(p, "fly", Right - 76, y, 76, "FLY IT", false, Mark)) VesselPanel.Fly(model);
        if (ImGui.IsItemHovered()) VesselPanel.Hint($"Take {model.Name} under your hands; the view goes to it.");
        if (Soft(p, "target", Right - 160, y, 78, "TARGET", VesselPanel.Targeted(model), Mark)) VesselPanel.Target(model);
        if (ImGui.IsItemHovered()) VesselPanel.Hint($"Make {model.Name} what {model.Flown} steers for.");
        if (Soft(p, "view", Right - 232, y, 66, "LOOK", VesselPanel.Viewed(model), Mark)) VesselPanel.View(model);
        if (ImGui.IsItemHovered()) VesselPanel.Hint($"Turn the view to {model.Name}; your hands stay on {model.Flown}.");
    }

    /// <summary>A switch on the screen: a frame, filled while it is on.</summary>
    private static bool Soft(Paint p, string id, float x, float y, float w, string label, bool on, uint colour)
    {
        bool clicked = p.Hit(id, x, y, w, 24);
        bool hovered = ImGui.IsItemHovered();
        float lit = Math.Clamp(VesselPanel.Spring(id.GetHashCode(), on ? 1 : 0, click: true), 0, 1);
        p.Frame(x, y, w, 24, colour, 4, hovered ? 2 : 1.4f);
        if (lit > 0.05f) p.Box(x + 2, y + 2, (w - 4) * lit, 20, colour, 3);
        p.Text(x + w / 2, y + 5, 12, lit > 0.5f ? Screen : colour, label, 0.5f, hovered && lit <= 0.5f);
        return clicked;
    }
}
