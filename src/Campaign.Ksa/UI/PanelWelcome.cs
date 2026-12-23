using Brutal.ImGuiApi;

namespace Campaign.Ksa.UI;

/// <summary>
/// The vessel panel's welcome. The first time a panel shows, its screen walks through a few steps in place of a page:
/// the first points at what the panel is worked by; each of the others lays one setup line out as pictures of its
/// stops, and a click takes one at once, so the whole panel shows it. Steps are a list: one line adds one.
/// Leaving it any way (done, skipped, another page) counts as having had it; the setup page shows it again.
/// </summary>
internal static class PanelWelcome
{
    /// <summary>A step's middle, in the box between its name and its keys, in the panel's units.</summary>
    internal delegate void Body(Paint p, Model model, float x, float y, float w, float h);

    /// <summary>One stop of a setup line drawn as what it looks like, in its tile.</summary>
    internal delegate void Tile(Paint p, int stop, float x, float y, float w, float h, bool hovered);

    /// <summary>One step: the word over it (none for the greeting), what it draws, and what its forward key says.</summary>
    internal sealed record Step(string Title, Body Draw, string Next = "NEXT >");

    internal static readonly Step[] Steps =
    [
        new("", Greeting, "SET IT UP >"),
        Pick("BORDER", "BORDER", CrtSkin.Miniature, named: true),
        Pick("CURSOR", "CURSOR", Cursor),
        Pick("COLOUR", "COLOUR", CrtSkin.Swatch),
        Pick("TYPEFACE", "TYPE", Typeface),
        Pick("SCREEN", "SCREEN", CrtSkin.Glass),
    ];

    private const float Head = 30, Foot = 38;
    private static int step;
    private static double stepAt;

    /// <summary>Puts the panel on the welcome's first step.</summary>
    internal static void Begin()
    {
        Go(0);
        VesselPanel.Show(VesselPanel.Welcome);
    }

    private static void Go(int to)
    {
        (step, stepAt) = (to, ImGui.GetTime());
        VesselPanel.Turn();
    }

    /// <summary>The step shown, in the page's place: its name; its middle; back, a dot a step, the way out and on.</summary>
    internal static void Draw(Paint p, Model model, float pageH)
    {
        const float left = CrtSkin.Left, right = CrtSkin.Right, top = CrtSkin.PageTop;
        float bottom = top + pageH, keyY = bottom - 28;
        var current = Steps[step];
        bool last = step == Steps.Length - 1;
        if (current.Title.Length > 0) p.Text(left, top + 2, 15, CrtSkin.Mark, current.Title);

        current.Draw(p, model, left, top + Head, right - left, pageH - Head - Foot);

        if (step > 0 && Key(p, "< BACK", left, keyY, false)) Go(step - 1);
        if (last) p.Text(left + 124, keyY + 7, 12, CrtSkin.MainDim, "THE SET KEY BRINGS ALL OF THIS BACK");
        for (int i = 0; i < Steps.Length; i++)
        {
            float x = right - 176 - (Steps.Length - 1 - i) * 16;
            bool go = p.Hit("welcome dot " + i, x - 7, keyY, 14, 26);
            uint colour = ImGui.IsItemHovered() || i == step ? CrtSkin.Main : CrtSkin.MainDim;
            if (i == step) p.Dot(x, keyY + 13, 4.5f, colour);
            else if (i < step) p.Dot(x, keyY + 13, 3, colour);
            else p.Ring(x, keyY + 13, 3, colour, 1.2f);
            if (go) Go(i);
        }
        if (!last)
        {
            if (p.Hit("welcome skip", right - 160, keyY, 44, 26)) VesselPanel.Show(VesselPanel.Ship);
            p.Text(right - 124, keyY + 7, 12, ImGui.IsItemHovered() ? CrtSkin.Main : CrtSkin.MainDim, "SKIP", 1);
        }
        if (Key(p, last ? "DONE" : current.Next, right - 110, keyY, true))
        {
            if (last) VesselPanel.Show(VesselPanel.Ship);
            else Go(step + 1);
        }
    }

    private static bool Key(Paint p, string label, float x, float y, bool main)
    {
        const float w = 110, h = 26;
        bool clicked = p.Hit("welcome " + label, x, y, w, h), hovered = ImGui.IsItemHovered();
        if (main) p.Box(x, y, w, h, hovered ? CrtSkin.White : CrtSkin.Main, 4);
        else p.Frame(x, y, w, h, hovered ? CrtSkin.Main : CrtSkin.MainDim, 4, 1.4f);
        p.Text(x + w / 2, y + 6, 13, main ? CrtSkin.Screen : hovered ? CrtSkin.Main : CrtSkin.MainDim, label, 0.5f);
        return clicked;
    }

    /// <summary>
    /// The greeting: what the panel is for, then, one after another, a lock closing on each thing it is worked by,
    /// with a tag that says what to do there: the vessel's name, the fold key, the readings.
    /// </summary>
    private static void Greeting(Paint p, Model model, float x, float y, float w, float h)
    {
        float since = (float)(ImGui.GetTime() - stepAt), up = CrtSkin.Drop(model), readTop = CrtSkin.ReadTop(model), bottom = y + h + Foot;
        // How far along callout n is: each starts a little after the one before.
        float Shown(int n) => Math.Clamp((since - 0.4f - n * 0.35f) / 0.3f, 0, 1);

        p.Text(x + w / 2, y + 34, 34, CrtSkin.Main, "WELCOME ABOARD", 0.5f, glow: true);
        p.Text(x + w / 2, y + 84, 14, CrtSkin.MainDim, "THIS PANEL IS USED TO MONITOR YOUR SHIP'S VITALS AND MANAGE ITS SYSTEMS.", 0.5f);

        // The vessel's name, as its key draws it: a dot on the one flown, the name, a chevron.
        string name = model.Name.Length > 14 ? model.Name[..14] : model.Name;
        float nameW = (model.Remote ? 0 : 16) + p.Measure(24, name) + 20;
        Lock(p, x - 8, 48 - up, nameW + 14, 36, Shown(0), since);
        Tag(p, x, y - Head + 2, "CHANGE VESSEL", 0, x + 20, true, Shown(0));
        Lock(p, CrtSkin.Right - 27, 51 - up, 32, 32, Shown(1), since);
        Tag(p, CrtSkin.Right + 4, y - Head + 2, "MINIMIZE", 1, CrtSkin.Right - 11, true, Shown(1));
        Lock(p, x - 10, readTop + 4, 538, 88, Shown(2), since);
        Tag(p, x + 259, bottom - 22, "CLICK A READING TO OPEN ITS PAGE", 0.5f, x + 259, false, Shown(2));
    }

    /// <summary>Corner marks closing on a box, as a sight locks on: they come in from wide, then breathe.</summary>
    private static void Lock(Paint p, float x, float y, float w, float h, float shown, float since)
    {
        if (shown <= 0) return;
        float eased = 1 - (1 - shown) * (1 - shown) * (1 - shown), spread = 14 * (1 - eased);
        float alpha = shown < 1 ? shown : 0.75f + 0.25f * MathF.Sin(since * 4);
        uint colour = Paint.Fade(CrtSkin.Mark, alpha);
        float left = x - spread, top = y - spread, right = x + w + spread, bottom = y + h + spread, arm = MathF.Min(10, MathF.Min(w, h) / 3);
        foreach (var (cx, cy, sx, sy) in ((float, float, float, float)[])[(left, top, 1, 1), (right, top, -1, 1), (right, bottom, -1, -1), (left, bottom, 1, -1)])
        {
            p.Line(cx, cy, cx + sx * arm, cy, colour, 2);
            p.Line(cx, cy, cx, cy + sy * arm, colour, 2);
        }
    }

    /// <summary>A lit tag with a notch toward what it is about, above or below it.</summary>
    private static void Tag(Paint p, float x, float y, string text, float align, float notchX, bool notchUp, float shown)
    {
        if (shown <= 0) return;
        const float h = 20;
        float w = p.Measure(12, text) + 16, left = x - w * align;
        uint fill = Paint.Fade(CrtSkin.Mark, 0.92f * shown);
        p.Box(left, y, w, h, fill, 3);
        if (notchUp) p.Triangle(notchX, y - 6, notchX + 6, y, notchX - 6, y, fill);
        else p.Triangle(notchX, y + h + 6, notchX - 6, y + h, notchX + 6, y + h, fill);
        p.Text(left + 8, y + 4, 12, Paint.Fade(CrtSkin.Screen, shown), text);
    }

    /// <summary>A step that lays one setup line out as tiles, a picture of each stop; a click takes it at once.</summary>
    private static Step Pick(string title, string label, Tile tile, bool named = false)
    {
        var choice = PanelOptions.Of(label);
        return new(title, (p, model, x, y, w, h) =>
        {
            const float gap = 12;
            var options = CampaignRuntime.Panel;
            int count = choice.Stops.Length, chosen = choice.At(options);
            // Narrow tiles are kept short, so what they show fills them.
            float tileW = MathF.Min(240, (w - gap * (count - 1)) / count), tileH = MathF.Min(MathF.Min(h - 8, 170), tileW * 1.2f + (named ? 24 : 0));
            float x0 = x + (w - (tileW * count + gap * (count - 1))) / 2, y0 = y + (h - tileH) / 2;
            for (int i = 0; i < count; i++)
            {
                float tx = x0 + i * (tileW + gap);
                bool clicked = p.Hit(label + " tile " + i, tx, y0, tileW, tileH), hovered = ImGui.IsItemHovered();
                if (i == chosen)
                {
                    p.Box(tx, y0, tileW, tileH, Paint.Fade(CrtSkin.Main, 0.1f), 6);
                    p.Frame(tx, y0, tileW, tileH, CrtSkin.Main, 6, 2);
                }
                else p.Frame(tx, y0, tileW, tileH, hovered ? CrtSkin.MainDim : CrtSkin.MainFaint, 6, 1.4f);
                tile(p, i, tx, y0, tileW, named ? tileH - 22 : tileH, hovered);
                if (named) p.Text(tx + tileW / 2, y0 + tileH - 24, 13, i == chosen ? CrtSkin.Main : CrtSkin.MainDim, choice.Stops[i], 0.5f);
                if (clicked) CampaignRuntime.Panel = choice.With(options, i);
            }
        });
    }

    /// <summary>
    /// A cursor shape at work: it glides off bare screen onto a key, closes on it, presses it, and glides back. On
    /// its tile the real cursor turns into it, to try.
    /// </summary>
    private static void Cursor(Paint p, int stop, float x, float y, float w, float h, bool hovered)
    {
        var shape = (PointerShape)stop;
        if (hovered) PanelCursor.Shape = shape;
        float wave = 0.5f - 0.5f * MathF.Cos((float)(ImGui.GetTime() % 2.8 / 2.8) * MathF.Tau);
        float along = Math.Clamp((wave - 0.1f) / 0.6f, 0, 1), tight = Math.Clamp((wave - 0.72f) / 0.08f, 0, 1) * 0.6f + Math.Clamp((wave - 0.92f) / 0.05f, 0, 1) * 0.4f;
        along = along * along * (3 - 2 * along);
        float fromX = x + w * 0.25f, keyX = x + w * 0.68f, keyY = y + h * 0.5f;
        p.Box(keyX - 18, keyY - 11, 36, 22, Paint.Fade(CrtSkin.Main, 0.08f + 0.3f * tight), 4);
        p.Frame(keyX - 18, keyY - 11, 36, 22, Paint.Fade(CrtSkin.Main, 0.4f + 0.6f * tight), 4, 1.4f);
        PanelCursor.Figure(p.List, p.Pixel(fromX + (keyX - fromX) * along, keyY), shape, tight, CrtSkin.Mark, p.Unit * 1.7f);
    }

    /// <summary>A reading set in one typeface.</summary>
    private static void Typeface(Paint p, int stop, float x, float y, float w, float h, bool hovered)
    {
        var face = Paint.Face;
        Paint.Face = VesselPanel.FaceOf((PanelFace)stop);
        p.Text(x + w / 2, y + h / 2 - 34, 30, CrtSkin.Main, "72.4 KM", 0.5f, glow: true);
        p.Text(x + w / 2, y + h / 2 + 8, 13, CrtSkin.Mark, "SCIENCE 12.5", 0.5f);
        p.Text(x + w / 2, y + h / 2 + 28, 13, CrtSkin.MainDim, "POWER UNTIL EMPTY", 0.5f);
        Paint.Face = face;
    }
}
