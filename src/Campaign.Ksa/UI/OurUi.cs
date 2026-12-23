using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;

namespace Campaign.Ksa.UI;

/// <summary>
/// The mod's own look: the tech tree's, and the tracking station's where KSP's pictures of it are not installed. KSP's
/// own layout and verbs in one language: panels of dark glass over the world, square tiles whose frame and fill say a
/// thing's state, colour only where it means something (a state, a currency). An act that cannot be undone asks first.
/// Set in KSP's Noto Sans (the game's font when KSP's was not exported). Sizes are in interface units.
/// </summary>
internal static class OurUi
{
    internal static readonly uint Scrim = Paint.Rgb(0x05080D, 0.62f), Panel = Paint.Rgb(0x1A212C), PanelLow = Paint.Rgb(0x141A23),
        Raised = Paint.Rgb(0x232C39), Hover = Paint.Rgb(0x2B3646), Well = Paint.Rgb(0x10151D), Rule = Paint.Rgb(0x2E3948),
        Text = Paint.Rgb(0xEDF1F6), Sub = Paint.Rgb(0xA7B1C0), Muted = Paint.Rgb(0x6B7687),
        Funds = Paint.Rgb(0xA6E36B), Science = Paint.Rgb(0x62C3FF), Reputation = Paint.Rgb(0xFFCB4D),
        Good = Paint.Rgb(0x7DDB8A), Warn = Paint.Rgb(0xFFB24A), Bad = Paint.Rgb(0xFF6B5E);

    /// <summary>The buildings' colours.</summary>
    internal static readonly uint ResearchHue = Paint.Rgb(0x55B8FF), TrackingHue = Paint.Rgb(0x3ED3CB);

    internal const float Gap = 20, HeaderHeight = 76, ButtonHeight = 42;

    internal enum Role { Main, Plain, Danger, Quiet }

    internal enum Icon { None, Funds, Science, Reputation, Close, Search, Check, Lock, Clock, Rocket, Delete, Plus, Minus, Fit, Dish }

    /// <summary>Glass: a panel over the world; its edge; a hairline between rows.</summary>
    internal static readonly uint Glass = Paint.Rgb(0x0B1017, 0.95f), Edge = Paint.Rgb(0xFFFFFF, 0.12f), Hair = Paint.Rgb(0xFFFFFF, 0.07f),
        Ink = Paint.Rgb(0x0C1118);

    // ---- Motion ----

    private static readonly Dictionary<string, float> eased = [];

    /// <summary>A value that glides to where it is going, a share of the way each frame (lazy tween).</summary>
    internal static float Ease(string id, float target, float speed = 0.3f)
    {
        float now = eased.TryGetValue(id, out float was) ? was + (target - was) * speed : target;
        if (MathF.Abs(now - target) < 0.002f) now = target;
        eased[id] = now;
        return now;
    }

    // ---- Glass, the bar, tiles ----

    /// <summary>A panel of glass over the world.</summary>
    internal static void Pane(Paint p, float x, float y, float w, float h)
    {
        p.Box(x, y, w, h, Glass);
        p.Frame(x, y, w, h, Edge, 0, 1);
    }

    internal const float BarHeight = 52;

    /// <summary>
    /// A thing as a square tile, as the tech tree's nodes: its frame in its state's colour, filled when it is held or
    /// done, its picture (or a sign) inside, a white frame round it when picked. Glides lighter under the pointer.
    /// True when clicked. <paramref name="id"/> null: drawn only.
    /// </summary>
    internal static bool Tile(Paint p, string? id, float x, float y, float s, uint colour, bool filled, ImTextureRef? picture = null,
        Icon sign = Icon.None, bool picked = false, bool dim = false, bool live = true)
    {
        bool click = id != null && p.Hit(id, x, y, s, s) && live;
        float hot = id == null ? 0 : Ease(id, ImGui.IsItemHovered() && live ? 1 : 0);
        if (picked) p.Frame(x - 5, y - 5, s + 10, s + 10, Paint.Fade(Text, 0.9f), 5, 2);
        p.Box(x, y, s, s, filled ? Paint.Fade(colour, 0.36f + 0.14f * hot) : Lerp(Raised, Hover, hot), 4);
        p.Frame(x, y, s, s, Paint.Fade(colour, dim ? 0.45f : 1), 4, dim ? 1 : 2);
        float alpha = dim ? 0.4f : 1;
        if (picture is { } image) p.Image(image, x + s * 0.1f, y + s * 0.1f, s * 0.8f, s * 0.8f, Paint.Rgb(0xFFFFFF, alpha));
        else if (sign != Icon.None) Mark(p, sign, x + s * 0.22f, y + s * 0.22f, s * 0.56f, Paint.Fade(colour, alpha));
        return click;
    }

    internal static uint Lerp(uint a, uint b, float t)
    {
        if (t <= 0) return a;
        if (t >= 1) return b;
        uint Mix(int shift) => (uint)MathF.Round(((a >> shift) & 0xFF) * (1 - t) + ((b >> shift) & 0xFF) * t) << shift;
        return Mix(0) | Mix(8) | Mix(16) | Mix(24);
    }

    // ---- Text ----

    /// <summary>Figures as the game's font can set them, for as long as the scope lasts: a French thousand's narrow space is not in it.</summary>
    internal readonly struct Figures : IDisposable
    {
        private readonly System.Globalization.CultureInfo was;
        public Figures()
        {
            was = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        }
        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = was;
    }

    /// <summary>Text in the look's face, bold or not. <paramref name="align"/> as <see cref="Paint.Text"/>. Its width back.</summary>
    internal static float Write(Paint p, float x, float y, float size, uint colour, string text, float align = 0, bool bold = false)
    {
        var face = Paint.Face;
        Paint.Face = (bold ? Faces.KspNotoBold : Faces.KspNoto) ?? face;
        bool glow = Paint.Glow;
        Paint.Glow = false;
        try { return p.Text(x, y, size, colour, text, align); }
        finally
        {
            Paint.Face = face;
            Paint.Glow = glow;
        }
    }

    internal static float Measure(Paint p, float size, string text, bool bold = false)
    {
        var face = Paint.Face;
        Paint.Face = (bold ? Faces.KspNotoBold : Faces.KspNoto) ?? face;
        try { return p.Measure(size, text); }
        finally { Paint.Face = face; }
    }

    /// <summary>A text cut to a width, ending in an ellipsis when it had to be.</summary>
    internal static string Fit(Paint p, float size, string text, float width, bool bold = false)
    {
        if (Measure(p, size, text, bold) <= width) return text;
        int keep = text.Length;
        while (keep > 1 && Measure(p, size, text[..keep] + "…", bold) > width) keep--;
        return text[..keep].TrimEnd() + "…";
    }

    /// <summary>A text broken between words into lines no wider than a room.</summary>
    internal static List<string> Wrap(Paint p, float size, string text, float room)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Measure(p, size, longer) > room)
                {
                    lines.Add(line);
                    line = word;
                }
                else line = longer;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>A paragraph; the height it took back.</summary>
    internal static float Paragraph(Paint p, float x, float y, float width, float size, uint colour, string text)
    {
        float line = size * 1.45f, at = y;
        foreach (string row in Wrap(p, size, text, width))
        {
            Write(p, x, at, size, colour, row);
            at += line;
        }
        return at - y;
    }

    // ---- The screen ----

    /// <summary>What the header shows of the agency's money: nothing in a sandbox.</summary>
    internal readonly record struct Money(double Funds, double Science, double Reputation, bool Shown)
    {
        internal static Money Of(CampaignState state) => new(state.Funds, state.ScienceBalance, state.Reputation, state.Mode == CampaignMode.Campaign);
    }

    /// <summary>
    /// The world dimmed, a panel of a size (the most of it the screen has room for, centred), and its header: the
    /// building's name, a line under it, the money, the look switch and the way out. Escape leaves as the cross does.
    /// The panel's inside, under the header, comes back.
    /// </summary>
    internal static (float X, float Y, float W, float H) Screen(Paint p, float viewW, float viewH, float width, float height, uint colour,
        string title, string line, Money money, string? otherLook, Action turn, Action close, bool live)
    {
        width = MathF.Min(width, viewW - 2 * Gap);
        height = MathF.Min(height, viewH - 2 * Gap);
        float x = MathF.Round((viewW - width) / 2), y = MathF.Round((viewH - height) / 2);
        p.Box(0, 0, viewW, viewH, Scrim);
        p.Shadow(x, y, width, height, 6, 28, 0.55f);
        p.Fade(x, y, width, height, Panel, PanelLow);
        p.Frame(x, y, width, height, Rule, 0, 1);
        p.Box(x, y, width, 4, colour);
        Write(p, x + Gap + 2, y + 16, 28, Text, title, bold: true);
        if (line.Length > 0) Write(p, x + Gap + 2, y + 50, 15, Sub, line);
        float right = x + width - Gap;
        if (IconButton(p, "close", right - 40, y + 18, Icon.Close, "Close (Esc)", live)) close();
        right -= 52;
        if (otherLook is { } other)
        {
            float w = Measure(p, 14, other + " look") + 24;
            if (Button(p, "look", right - w, y + 22, w, other + " look", Role.Quiet, live, height: 32)) turn();
            right -= w + 18;
        }
        if (money.Shown) Purse(p, right, y + 26, money);
        p.Line(x, y + HeaderHeight, x + width, y + HeaderHeight, Rule, 1);
        if (live && ImGui.IsKeyPressed(ImGuiKey.Escape)) close();
        return (x, y + HeaderHeight, width, height - HeaderHeight);
    }

    /// <summary>Funds, science and reputation, right-aligned to <paramref name="right"/>.</summary>
    internal static void Purse(Paint p, float right, float y, Money money)
    {
        foreach (var (icon, value, colour, tip) in new[] {
            (Icon.Reputation, $"{money.Reputation:N0}", Reputation, "Reputation"),
            (Icon.Science, $"{money.Science:N1}", Science, "Science"),
            (Icon.Funds, $"{money.Funds:N0}", Funds, "Funds") })
        {
            float w = Measure(p, 18, value, true) + 30;
            Mark(p, icon, right - w, y + 1, 22, colour);
            Write(p, right - w + 28, y - 1, 18, colour, value, bold: true);
            if (p.Over("purse" + tip, right - w, y - 4, w, 30)) ImGui.SetTooltip(tip);
            right -= w + 26;
        }
    }

    /// <summary>A section's name over what follows, quiet.</summary>
    internal static void Label(Paint p, float x, float y, string text, string? count = null)
    {
        float w = Write(p, x, y, 14, Muted, text, bold: true);
        if (count != null) Write(p, x + w + 8, y, 14, Muted, count);
    }

    /// <summary>A sunk area a list or a picture sits in.</summary>
    internal static void Inset(Paint p, float x, float y, float w, float h) => p.Box(x, y, w, h, Well, 4);

    // ---- Keys ----

    /// <summary>
    /// A key with its words and, before them, an icon. Main: filled in the screen's colour, the act the screen is for;
    /// plain: outlined; danger: red words; quiet: no frame. One that cannot be pressed is dim and says why on hover.
    /// True on the frame it is clicked.
    /// </summary>
    internal static bool Button(Paint p, string id, float x, float y, float w, string label, Role role = Role.Plain, bool live = true,
        Icon icon = Icon.None, uint colour = 0, string? why = null, float height = ButtonHeight)
    {
        bool clicked = p.Hit(id, x, y, w, height);
        bool over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        if (!live && over && why is { Length: > 0 }) ImGui.SetTooltip(why);
        if (!live) clicked = false;
        uint face = colour == 0 ? Text : colour;
        uint ink = role switch
        {
            Role.Main => live ? Ink : Muted,
            Role.Danger => live ? Bad : Muted,
            _ => live ? Text : Muted,
        };
        switch (role)
        {
            case Role.Main:
                p.Box(x, y, w, height, live ? Paint.Fade(face, down ? 0.8f : over ? 1f : 0.9f) : Paint.Fade(Raised, 0.8f), 2);
                break;
            case Role.Quiet:
                if (live && over) p.Box(x, y, w, height, Paint.Fade(Hover, 0.8f), 2);
                break;
            default:
                p.Box(x, y, w, height, live && over ? Paint.Fade(Hover, 0.9f) : Paint.Fade(Raised, 0.55f), 2);
                p.Frame(x, y, w, height, live && over ? Paint.Fade(role == Role.Danger ? Bad : Sub, 0.7f) : Edge, 2);
                break;
        }
        float size = height >= 40 ? 16 : 14, iconSize = size + 2;
        float textW = Measure(p, size, label, role == Role.Main), all = textW + (icon == Icon.None ? 0 : iconSize + 8);
        float at = x + (w - all) / 2;
        if (icon != Icon.None)
        {
            Mark(p, icon, at, y + (height - iconSize) / 2, iconSize, ink);
            at += iconSize + 8;
        }
        Write(p, at, y + (height - size * 1.36f) / 2, size, ink, label, bold: role == Role.Main);
        return clicked;
    }

    /// <summary>A square key with an icon only, its name on hover.</summary>
    internal static bool IconButton(Paint p, string id, float x, float y, Icon icon, string tip, bool live = true, float size = 40)
    {
        bool clicked = p.Hit(id, x, y, size, size) && live;
        bool over = ImGui.IsItemHovered();
        if (over) ImGui.SetTooltip(tip);
        if (over && live) p.Box(x, y, size, size, Hover, 4);
        float glyph = size * 0.5f;
        Mark(p, icon, x + (size - glyph) / 2, y + (size - glyph) / 2, glyph, !live ? Muted : over ? Text : Sub);
        return clicked;
    }

    /// <summary>
    /// A row of a list: a hairline under it, tinted in its colour when picked, lighter under the pointer (gliding).
    /// The click and the double click come back; drawing what is in it is the caller's.
    /// </summary>
    internal static (bool Click, bool Twice) Row(Paint p, string id, float x, float y, float w, float h, bool chosen, uint colour, bool live = true)
    {
        bool click = p.Hit(id, x, y, w, h) && live;
        bool over = ImGui.IsItemHovered() && live;
        bool twice = over && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        float hot = Ease(id, over ? 1 : 0);
        if (chosen) p.Box(x, y, w, h, Paint.Fade(colour, 0.16f + 0.06f * hot));
        else if (hot > 0) p.Box(x, y, w, h, Paint.Rgb(0xFFFFFF, 0.05f * hot));
        p.Line(x, y + h, x + w, y + h, Hair, 1);
        return (click, twice);
    }

    /// <summary>
    /// A scrolled region: the wheel over it moves <paramref name="at"/>, kept within what there is, and a thin bar on
    /// its right shows where; the bar can be dragged. Clips to the region until <see cref="Paint.Unclip"/>.
    /// </summary>
    internal static void Scroll(Paint p, string id, ref float at, float x, float y, float w, float h, float content, bool live = true)
    {
        float most = MathF.Max(0, content - h);
        bool over = live && p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;
        if (over) at -= ImGui.GetIO().MouseWheel * 60;
        if (most > 0)
        {
            float bar = MathF.Max(36, h * h / content), track = h - bar;
            p.Hit(id + "bar", x + w - 10, y, 10, h, ImGuiMouseCursor.Arrow);
            if (ImGui.IsItemActive() && live) at = Math.Clamp((p.MouseY - y - bar / 2) / track, 0, 1) * most;
            at = Math.Clamp(at, 0, most);
            p.Box(x + w - 6, y + track * (at / most), 4, bar, Paint.Fade(Sub, ImGui.IsItemHovered() ? 0.7f : 0.35f), 2);
        }
        at = Math.Clamp(at, 0, most);
        p.Clip(x, y, w, h);
    }

    /// <summary>A text box with a magnifier and a hint while empty. True when the text changed.</summary>
    internal static bool Search(Paint p, string id, float x, float y, float w, ImInputString text, string hint, float h = 38)
    {
        p.Box(x, y, w, h, Paint.Fade(Well, 0.9f));
        p.Frame(x, y, w, h, Edge, 0, 1);
        Mark(p, Icon.Search, x + 10, y + (h - 16) / 2, 16, Muted);
        var face = Paint.Face;
        Paint.Face = Faces.KspNoto ?? face;
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), (p.Pixel(0, 15).Y - p.Pixel(0, 0).Y) / Sheet.FontRatio());
        var none = new float4(0, 0, 0, 0);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, in none);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, in none);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, in none);
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(0.93f, 0.945f, 0.965f, 1));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0, MathF.Max(0, (p.Pixel(0, h).Y - p.Pixel(0, 0).Y - ImGui.GetFontSize()) / 2)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.SetCursorScreenPos(p.Pixel(x + 34, y));
        ImGui.SetNextItemWidth(p.Pixel(w - 44, 0).X - p.Pixel(0, 0).X);
        bool changed = ImGui.InputTextWithHint(id, "", text);
        bool typing = ImGui.IsItemActive();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(4);
        ImGui.PopFont();
        Paint.Face = face;
        if (text.IsEmpty && !typing) Write(p, x + 34, y + (h - 20) / 2, 15, Muted, hint);
        return changed;
    }

    // ---- Readouts ----

    /// <summary>An icon and a figure after it in the icon's colour; how wide it came out.</summary>
    internal static float Amount(Paint p, float x, float y, Icon icon, string text, uint colour, float size = 15)
    {
        Mark(p, icon, x, y + size * 0.12f, size + 1, colour);
        return size + 7 + Write(p, x + size + 7, y - size * 0.06f, size, colour, text);
    }

    /// <summary>Nothing to show: a line, and what to do about it, centred in a region.</summary>
    internal static void Empty(Paint p, float x, float y, float w, float h, string line, string hint = "")
    {
        Write(p, x + w / 2, y + h / 2 - 22, 17, Sub, line, 0.5f);
        if (hint.Length > 0) Write(p, x + w / 2, y + h / 2 + 6, 15, Muted, hint, 0.5f);
    }

    // ---- A question over the screen ----

    /// <summary>
    /// A question over everything: a title, what it is about, and its answers side by side, the first the one asked
    /// for (a danger when <paramref name="danger"/>). The index answered comes back, else -1. Escape is the last answer.
    /// </summary>
    internal static int Ask(Paint p, float viewW, float viewH, string title, string text, IReadOnlyList<string> answers, uint colour, bool danger = false)
    {
        p.Box(0, 0, viewW, viewH, Paint.Rgb(0x05080D, 0.5f));
        float width = MathF.Min(560, viewW - 24);
        var lines = Wrap(p, 16, text, width - 56);
        float height = 74 + lines.Count * 23 + (answers.Count > 0 ? 82 : 24);
        float x = MathF.Round((viewW - width) / 2), y = MathF.Round((viewH - height) / 2);
        p.Hit("ask-block", 0, 0, viewW, viewH, ImGuiMouseCursor.Arrow);
        p.Box(x, y, width, height, Paint.Rgb(0x121820, 0.97f));
        p.Frame(x, y, width, height, danger ? Paint.Fade(Bad, 0.8f) : Edge, 0, 1);
        Write(p, x + 28, y + 24, 21, Text, title, bold: true);
        float at = y + 62;
        foreach (string line in lines)
        {
            Write(p, x + 28, at, 16, Sub, line);
            at += 23;
        }
        int answered = -1;
        float right = x + width - 28;
        for (int i = answers.Count - 1; i >= 0; i--)
        {
            float w = MathF.Max(110, Measure(p, 16, answers[i], i == 0) + 36);
            var role = i > 0 ? Role.Plain : danger ? Role.Danger : answers.Count > 1 ? Role.Main : Role.Plain;
            if (Button(p, "ask" + i, right - w, y + height - 64, w, answers[i], role, colour: colour)) answered = i;
            right -= w + 12;
        }
        if (answers.Count > 0 && ImGui.IsKeyPressed(ImGuiKey.Escape)) answered = answers.Count - 1;
        return answered;
    }

    // ---- Icons ----

    /// <summary>An icon in a square of a size, drawn in lines so that it is sharp at any size.</summary>
    internal static void Mark(Paint p, Icon icon, float x, float y, float s, uint c)
    {
        float t = MathF.Max(1.2f, s * 0.1f), cx = x + s / 2, cy = y + s / 2;
        switch (icon)
        {
            case Icon.Funds:
                p.Ring(cx, cy, s * 0.44f, c, t);
                p.Line(cx - s * 0.12f, cy - s * 0.22f, cx - s * 0.12f, cy + s * 0.24f, c, t * 1.1f);
                p.Line(cx - s * 0.12f, cy - s * 0.22f, cx + s * 0.17f, cy - s * 0.22f, c, t * 1.1f);
                p.Line(cx - s * 0.12f, cy, cx + s * 0.1f, cy, c, t * 1.1f);
                break;
            case Icon.Science:
                for (int k = 0; k < 3; k++) Ellipse(p, cx, cy, s * 0.47f, s * 0.17f, k * MathF.PI / 3, c, t * 0.85f);
                p.Dot(cx, cy, s * 0.09f, c);
                break;
            case Icon.Reputation:
                Star(p, cx, cy + s * 0.03f, s * 0.5f, c);
                break;
            case Icon.Close:
                p.Line(x + s * 0.2f, y + s * 0.2f, x + s * 0.8f, y + s * 0.8f, c, t * 1.2f);
                p.Line(x + s * 0.8f, y + s * 0.2f, x + s * 0.2f, y + s * 0.8f, c, t * 1.2f);
                break;
            case Icon.Search:
                p.Ring(x + s * 0.42f, y + s * 0.42f, s * 0.28f, c, t);
                p.Line(x + s * 0.62f, y + s * 0.62f, x + s * 0.9f, y + s * 0.9f, c, t * 1.3f);
                break;
            case Icon.Check:
                p.Line(x + s * 0.15f, y + s * 0.52f, x + s * 0.4f, y + s * 0.77f, c, t * 1.3f);
                p.Line(x + s * 0.4f, y + s * 0.77f, x + s * 0.87f, y + s * 0.25f, c, t * 1.3f);
                break;
            case Icon.Lock:
                p.Box(x + s * 0.18f, y + s * 0.44f, s * 0.64f, s * 0.5f, c, s * 0.08f);
                p.Arc(cx, y + s * 0.44f, s * 0.21f, 0, 180, c, t);
                break;
            case Icon.Clock:
                p.Ring(cx, cy, s * 0.42f, c, t);
                p.Line(cx, cy, cx, y + s * 0.24f, c, t);
                p.Line(cx, cy, x + s * 0.7f, cy, c, t);
                break;
            case Icon.Rocket:
                p.Triangle(cx, y + s * 0.02f, x + s * 0.68f, y + s * 0.3f, x + s * 0.32f, y + s * 0.3f, c);
                p.Box(x + s * 0.32f, y + s * 0.3f, s * 0.36f, s * 0.44f, c);
                p.Triangle(x + s * 0.32f, y + s * 0.5f, x + s * 0.32f, y + s * 0.82f, x + s * 0.1f, y + s * 0.82f, c);
                p.Triangle(x + s * 0.68f, y + s * 0.5f, x + s * 0.9f, y + s * 0.82f, x + s * 0.68f, y + s * 0.82f, c);
                p.Triangle(x + s * 0.4f, y + s * 0.8f, x + s * 0.6f, y + s * 0.8f, cx, y + s * 0.98f, c);
                break;
            case Icon.Delete:
                p.Line(x + s * 0.12f, y + s * 0.22f, x + s * 0.88f, y + s * 0.22f, c, t);
                p.Line(x + s * 0.38f, y + s * 0.1f, x + s * 0.62f, y + s * 0.1f, c, t);
                p.Frame(x + s * 0.22f, y + s * 0.3f, s * 0.56f, s * 0.62f, c, 2, t);
                p.Line(cx, y + s * 0.42f, cx, y + s * 0.8f, c, t * 0.8f);
                break;
            case Icon.Plus:
                p.Line(cx, y + s * 0.18f, cx, y + s * 0.82f, c, t * 1.2f);
                p.Line(x + s * 0.18f, cy, x + s * 0.82f, cy, c, t * 1.2f);
                break;
            case Icon.Minus:
                p.Line(x + s * 0.18f, cy, x + s * 0.82f, cy, c, t * 1.2f);
                break;
            case Icon.Fit:
                foreach (var (ax, ay, dx, dy) in new[] { (0.1f, 0.1f, 1, 1), (0.9f, 0.1f, -1, 1), (0.1f, 0.9f, 1, -1), (0.9f, 0.9f, -1, -1) })
                {
                    p.Line(x + s * ax, y + s * ay, x + s * (ax + dx * 0.28f), y + s * ay, c, t);
                    p.Line(x + s * ax, y + s * ay, x + s * ax, y + s * (ay + dy * 0.28f), c, t);
                }
                break;
            case Icon.Dish:
                p.Arc(x + s * 0.42f, y + s * 0.42f, s * 0.36f, 0, 180, c, t * 1.2f);
                p.Line(x + s * 0.12f, y + s * 0.18f, x + s * 0.72f, y + s * 0.78f, c, t);
                p.Line(x + s * 0.42f, y + s * 0.62f, x + s * 0.42f, y + s * 0.94f, c, t);
                p.Line(x + s * 0.22f, y + s * 0.94f, x + s * 0.62f, y + s * 0.94f, c, t);
                p.Arc(x + s * 0.72f, y + s * 0.28f, s * 0.14f, -90, 0, c, t * 0.8f);
                p.Arc(x + s * 0.72f, y + s * 0.28f, s * 0.26f, -90, 0, c, t * 0.8f);
                break;
        }
    }

    private static void Ellipse(Paint p, float cx, float cy, float rx, float ry, float turn, uint colour, float thick)
    {
        var list = p.List;
        float cos = MathF.Cos(turn), sin = MathF.Sin(turn);
        for (int i = 0; i < 28; i++)
        {
            float a = i * MathF.Tau / 28, ex = MathF.Cos(a) * rx, ey = MathF.Sin(a) * ry;
            list.PathLineTo(p.Pixel(cx + ex * cos - ey * sin, cy + ex * sin + ey * cos));
        }
        list.PathStroke(colour, ImDrawFlags.Closed, thick * p.Unit);
    }

    private static void Star(Paint p, float cx, float cy, float r, uint colour)
    {
        Span<float2> points = stackalloc float2[10];
        for (int i = 0; i < 10; i++)
        {
            float a = -MathF.PI / 2 + i * MathF.PI / 5, reach = i % 2 == 0 ? r : r * 0.45f;
            points[i] = new float2(cx + MathF.Cos(a) * reach, cy + MathF.Sin(a) * reach);
        }
        for (int i = 0; i < 10; i++)
            p.Triangle(cx, cy, points[i].X, points[i].Y, points[(i + 1) % 10].X, points[(i + 1) % 10].Y, colour);
    }
}
