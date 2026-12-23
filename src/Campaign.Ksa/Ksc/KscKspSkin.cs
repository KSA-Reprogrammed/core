using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Ksa.Milestones;
using KSA;

namespace Campaign.Ksa.Ksc;

/// <summary>
/// The space center's overlay as KSP1 lays it out (layout.json of the theme's folder, in KSP's pixels, over the
/// whole screen at any width): the top bar (the clock, KSP's time warp steps, the exit:
/// here out of the space center), the currency widgets in a row from its top middle (funds on KSP's wheels,
/// reputation's plate, science), the building picker from the bottom left (a button a facility, its line to the
/// building while pointed at), a tip by the pointer over a building, and the facility menu over the
/// building right-clicked (its name, description, level, status, the level's words; Upgrade, Enter, Repair). Not
/// here: KSP's alarm line, the reputation gauge's needle (a mesh).
/// </summary>
internal sealed class KscKspSkin(KspTheme theme) : ILook
{
    public string Name => theme.Name;

    // The picker's buildings, top to bottom, as this project names them.
    private static readonly string[] Order = ["admin", "astronaut", "flagpole", "launchpad", "mission", "rnd", "runway", "sph", "tracking", "vab"];
    // The time warp rates, a step of the warp picture each.
    private static readonly double[] Rates = [1, 5, 10, 50, 100, 1000, 10000, 100000];
    // The picker (10, 10 from the bottom left; its group 4 in; each button 48) and the menu
    // (55 m over the building, pivot 0.5, -0.1 under it; kept 10 from the edges).
    private const float Margin = 10, Pad = 4, Item = 48, Edge = 10, Below = 0.1f, Stand = 55;
    private static readonly uint White = Paint.Rgb(0xFFFFFF), Lime = Paint.Rgb(0xA8FF04), PointerLine = Paint.Rgb(0xC0C4B0),
        ButtonText = Paint.Rgb(0xD5F5FE), Red = Paint.Rgb(0xE8463C);
    private const string Good = "#B4D455", Short = "#FF5B00", NextLevel = "#A8FF04";

    private KspLayout? layout;
    private string? loaded;
    private float laidW = -1, laidH = -1;
    private string tip = "";
    private bool upgradeOver;

    /// <summary>The building whose facility menu is open, or none.</summary>
    internal string? Menu { get; private set; }

    private string Own => KscOverlay.Folder.Length > 0 ? theme.In(KscOverlay.Folder) : "";

    private KspLayout? Layout
    {
        get
        {
            if (loaded != Own) (loaded, layout, laidW) = (Own, Own.Length > 0 ? KspLayout.Load(Path.Combine(Own, "layout.json")) : null, -1);
            return layout;
        }
    }

    public bool Ready => Layout != null;

    private (ImTextureRef, float, float)? Sprite(string name) => ImageTexture.Of(Path.Combine(Own, name + ".png")) is { } p ? (p.Handle, p.Width, p.Height) : null;

    private string Word(KspLayout l, string key) => l.Words.GetValueOrDefault(key, "");

    private readonly record struct Frame(float2 Origin, float Unit, float FontRatio);

    private delegate void Fill(Paint p);

    internal string? Draw(KscView v)
    {
        if (Layout is not { } l || v.Covered) return null;
        var screen = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, fontRatio = Sheet.FontRatio();
        float2 origin = screen.WorkPos;
        float width = screen.WorkSize.X / unit, height = screen.WorkSize.Y / unit;
        if (width != laidW || height != laidH)
        {
            l.Resize(width, height);
            (laidW, laidH) = (width, height);
        }
        var frame = new Frame(origin, unit, fontRatio);
        tip = "";
        string? lit = null;
        if (v.Opened is { } opened && v.Ids.Contains(opened)) Menu = opened;
        if (Menu != null && (ImGui.IsKeyPressed(ImGuiKey.Escape) || !v.Ids.Contains(Menu))) Menu = null;
        ImFontPtr? face = Paint.Face;
        Paint.Face = Faces.KspNoto;
        try
        {
            int bar = l.Find("TopBar");
            float barH = 0;
            for (int i = bar; i < l.Nodes[bar].End; i++) barH = MathF.Max(barH, l.Nodes[i].Y + l.Nodes[i].H);
            Region(frame, "##KscKspTop", 0, 0, width, barH, p => Top(p, l, v));

            string[] present = [.. Order.Where(v.Ids.Contains)];
            float content = 2 * Pad + Item * present.Length, top = height - Margin - content;
            if (present.Length > 0)
                Region(frame, "##KscKspPicker", Margin, top, 2 * Pad + Item, content, p => lit = Picker(p, l, v, present, Margin + Pad, top + Pad));
            Apps(frame, l, width, height);

            float2 mouse = (ImGui.GetMousePos() - origin) / unit;
            if (Menu is { } id && v.Place(id, Stand) is { } spot)
            {
                var m = l["FacilityContextMenu"];
                float2 at = (spot - origin) / unit;
                float x = Math.Clamp(at.X - m.W / 2, Edge, MathF.Max(Edge, width - Edge - m.W));
                float y = Math.Clamp(at.Y - m.H * (1 + Below), Edge, MathF.Max(Edge, height - Edge - m.H));
                Region(frame, "##KscKspMenu", x, y, m.W, m.H, p => Facility(p, l, v, id, x, y));
                // As in KSP: a click anywhere else closes it; not the click that opened it.
                bool outside = mouse.X < x || mouse.X > x + m.W || mouse.Y < y || mouse.Y > y + m.H;
                if (v.Opened is null && outside && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))) Menu = null;
            }

            var over = new Paint(ImGui.GetForegroundDrawList(), origin, unit, fontRatio);
            if (lit != null && v.Place(lit, 0) is { } target)
            {
                // The line from the button's right middle to the building.
                int row = Array.IndexOf(present, lit);
                float2 to = (target - origin) / unit;
                over.Line(Margin + Pad + Item, top + Pad + row * Item + Item / 2, to.X, to.Y, PointerLine, 4);
            }
            else if (v.Pointed is { } pointed && Menu is null) Tip(over, l, pointed, mouse, width, height);
            KspWidgets.Tip(over, Sprite, tip, width);
        }
        finally { Paint.Face = face; }
        return lit;
    }

    private void Apps(Frame frame, KspLayout layout, float width, float height)
    {
        if (CampaignRuntime.State is not { } state) return;
        var launcher = layout.Nodes.FirstOrDefault(n => n.Path == "Launcher/HorizontalRightLeft/AppList/ListStock");
        var button = layout.Nodes.FirstOrDefault(n => n.Path == "Row:ApplicationButton");
        float w = button?.W ?? 41, h = button?.H ?? 41;
        float x = (launcher is null ? width : launcher.X + launcher.W) - w;
        float y = launcher?.Y ?? height - h;
        Region(frame, "##KscKspApps", x, y, w, h, p =>
        {
            if (!MessagesApp.Button(p, layout, Sprite, state, x, y, w, h)) return;
            if (MessagesApp.Visible) MessagesApp.Visible = false;
            else MessagesApp.Open();
        });
        if (!MessagesApp.Visible) return;
        float left = MathF.Max(0, x + w - MessagesApp.Width), top = MathF.Max(0, y - MessagesApp.Height);
        Region(frame, "##KscKspMessages", left, top, MessagesApp.Width, MessagesApp.Height,
            p => MessagesApp.Draw(p, state, CampaignRuntime.Content, left, top));
    }

    /// <summary>A window over a part of the overlay only, so the world around it still takes the pointer; drawn in the overlay's pixels.</summary>
    private static void Region(Frame f, string id, float x, float y, float w, float h, Fill fill)
    {
        using var sheet = new Sheet(id, f.Origin + new float2(x, y) * f.Unit, new float2(w, h) * f.Unit, f.Unit,
            Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing);
        if (sheet.Open) fill(new Paint(sheet.Paint.List, f.Origin, f.Unit, f.FontRatio));
    }

    /// <summary>The top bar and the currency widgets in it; the look switch, ours, left of the exit.</summary>
    private void Top(Paint p, KspLayout l, KscView v)
    {
        int bar = l.Find("TopBar");
        l.Draw(p, Sprite, 0, 0, bar, l.Nodes[bar].End,
            n => n.Name is "ExitButton" or "WarpToMorning" || n.Path.EndsWith("TimeWarpBackground/Image", StringComparison.Ordinal),
            n => n.Name == "Text Clock" ? KspUi.Date(Universe.GetElapsedSeconds()) : null);

        // The time warp: KSP's picture of the step it is at; a click on a step goes to its rate.
        int warpAt = l.Find("TimeWarpBackground/Image");
        var warp = l.Nodes[warpAt];
        double speed = Universe.GetSimulationSpeed();
        int step = Math.Max(0, Array.FindLastIndex(Rates, r => r <= speed + 1e-9));
        l.One(p, Sprite, warp, 0, 0, null, warp.State(step.ToString(CultureInfo.InvariantCulture)) ?? warp.Picture);
        for (int i = 0; i < Rates.Length; i++)
        {
            var s = l.In(warpAt, "Warp" + i);
            if (p.Hit("##KscWarp" + i, s.X, s.Y, s.W, s.H)) Universe.SetSimulationSpeed(Rates[i], alert: false);
        }
        if (Button(p, l, l["WarpToMorning"], 0, 0, "##KscMorning", true, "Warp to next morning")) Tracking.TrackingStation.WarpToMorning();
        if (Button(p, l, l["ExitButton"], 0, 0, "##KscExit", true, "Leave the space center")) v.Leave();
        var exit = l["ExitButton"];
        if (KscOverlay.Other() is { } other && Plate(p, l, "##KscLook", other + " look", exit.X - 8 - 110, exit.Y + (exit.H - 26) / 2, 110, 26))
            KscOverlay.Turn();

        // Funds, reputation, science, a widget's width apart.
        var row = l["TopBar/CurrencyWidgetParent"];
        float wide = l["FundsWidget"].W;
        Funds(p, l, row.X, row.Y);
        int reputation = l.Find("ReputationWidget");
        Gauge(p, l, reputation, row.X + wide, row.Y);
        l.Draw(p, Sprite, row.X + wide, row.Y, reputation, l.Nodes[reputation].End, n => n.Name == "circularGauge");
        int science = l.Find("ScienceWidget");
        l.Draw(p, Sprite, row.X + 2 * wide, row.Y, science, l.Nodes[science].End, null,
            n => n.Name == "Text" ? Career.Science().ToString("0.0", CultureInfo.InvariantCulture) : null);
    }

    /// <summary>
    /// The reputation gauge: KSP's drum standing behind the plate, its rim the reputation scale, turned
    /// about its upright axis from its least to its greatest angle as reputation goes from -1000 to 1000; seen face on through
    /// the plate, each column of the rim shows the scale at its angle (the mesh's u: a quarter turn on from its +x).
    /// </summary>
    private void Gauge(Paint p, KspLayout l, int root, float x, float y)
    {
        var drum = l.In(root, "circularGauge");
        var plate = l.In(root, "Image");
        if (drum.Picture is null || Sprite(drum.Picture) is not { } band) return;
        string[] turn = Word(l, "gauge:turn").Split(',');
        float min = float.Parse(turn[0], CultureInfo.InvariantCulture), max = float.Parse(turn[^1], CultureInfo.InvariantCulture);
        float share = (float)Math.Clamp((Career.Reputation() + 1000) / 2000, 0, 1);
        float angle = (min + (max - min) * share) * MathF.PI / 180, cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        float radius = drum.W / 2, centre = x + drum.X + radius;
        float from = MathF.Max(x + drum.X, x + plate.X), to = MathF.Min(x + drum.X + drum.W, x + plate.X + plate.W);
        float U(float at)
        {
            float across = Math.Clamp((at - centre) / radius, -1, 1), toward = -MathF.Sqrt(1 - across * across);
            float u = 0.25f + MathF.Atan2(across * sin + toward * cos, across * cos - toward * sin) / (2 * MathF.PI);
            return u - MathF.Floor(u);
        }
        const float Step = 0.5f;
        for (float at = from; at < to; at += Step)
        {
            float next = MathF.Min(at + Step, to), u0 = U(at), u1 = U(next);
            if (MathF.Abs(u1 - u0) > 0.5f) continue;  // the seam
            p.Image(band.Item1, at, y + drum.Y, next - at, drum.H, new float2(u0, 0), new float2(u1, 1), 0xFFFFFFFF);
        }
    }

    /// <summary>
    /// The funds widget: the bed of wheels, the unit's wheel (ours: red, as the editor's), the seven digits on KSP's
    /// numerals where its wheels stand (at 0.88 of the picture, 0.3 right, as matched on the editor's capture), the
    /// window plate with its commas over them, the sign. The digits in the theme's tumbler colour (KSP's black).
    /// </summary>
    private void Funds(Paint p, KspLayout l, float x, float y)
    {
        int root = l.Find("FundsWidget");
        double funds = Career.Funds();
        // From a million the figure is cut by a thousand, and again; the unit says how often.
        int unit = 0;
        double shown = Math.Abs(funds);
        for (; shown >= 1e6 && unit < 2; unit++) shown /= 1000;
        string figure = ((long)Math.Min(shown, 9_999_999)).ToString("0000000", CultureInfo.InvariantCulture);
        uint ink = funds < 0 ? KspTheme.Colour(Own, "tumblerColorNegative", Paint.Rgb(0x990000)) : KspTheme.Colour(Own, "tumblerColorPositive", Paint.Rgb(0x000000));
        var bed = l.In(root, "TumblerBG");
        l.One(p, Sprite, bed, x, y);
        var units = l.In(root, "TumblerUnits");
        if (Sprite("tumbler_wheel") is { } wheel) p.Image(wheel.Item1, x + units.X, y + bed.Y, units.W, bed.H, Red);
        if (unit > 0) l.One(p, Sprite, l.In(root, "Label_" + (unit - 1)), x, y);
        int tumblers = l.Find("Tumblers", root, l.Nodes[root].End);
        for (int i = 0, n = tumblers + 1; n < l.Nodes[tumblers].End && i < figure.Length; n++, i++)
            if (Sprite("tumbler_" + figure[i]) is { } digit)
            {
                var at = l.Nodes[n];
                float w = digit.Item2 * 0.88f, h = digit.Item3 * 0.88f;
                p.Image(digit.Item1, x + at.X + at.W / 2 + 0.3f - w / 2, y + at.Y + at.H / 2 - h / 2, w, h, ink);
            }
        int plate = l.Find("Foreground", root, l.Nodes[root].End);
        l.Draw(p, Sprite, x, y, plate, l.Nodes[plate].End);
        l.One(p, Sprite, l.In(root, "CurrencyIcon"), x, y);
    }

    /// <summary>The picker's buttons, KSP's own pictures a state each; a click goes in. The one pointed at comes back.</summary>
    private string? Picker(Paint p, KspLayout l, KscView v, string[] present, float x, float y)
    {
        string? pointed = null;
        for (int i = 0; i < present.Length; i++)
        {
            string id = present[i], family = Word(l, "button:" + id);
            float top = y + i * Item;
            bool clicked = p.Hit("##KscPick" + id, x, top, Item, Item);
            bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
            if (over) pointed = id;
            if (Sprite(family + (down ? "_2" : over ? "_1" : "_0")) is { } picture) p.Image(picture.Item1, x, top, Item, Item, White);
            if (clicked) v.Enter(id);
        }
        return pointed;
    }

    /// <summary>KSP's title-and-text tooltip by the pointer: the building's name over what it is for, placed as in KSP.</summary>
    private void Tip(Paint p, KspLayout l, string id, float2 mouse, float width, float height)
    {
        int root = l.Find("Tooltip_TitleAndText");
        var box = l.Nodes[root];
        var heading = l.In(root, "Title");
        var words = l.In(root, "Text");
        string name = l.Words.GetValueOrDefault("name:" + id, ""), about = l.Words.GetValueOrDefault("about:" + id, "");
        if (name.Length == 0) return;
        float[] rows = box.Rows ?? [0, 8, 12, 8, 8];
        // As wide as the title's least (240) and the padding; as high as its rows wrapped to that.
        const float room = 240;
        float w = rows[2] + room + rows[3];
        ImFontPtr? face = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? face;
        List<string> titled = KspLayout.Wrap(name, heading.Size, room);
        Paint.Face = face;
        List<string> said = about.Length > 0 ? KspLayout.Wrap(about, words.Size, room) : [];
        float titleH = heading.Size * KspLayout.Em + (titled.Count - 1) * heading.Size * KspLayout.Pitch;
        float textH = said.Count == 0 ? 0 : words.Size * KspLayout.Em + (said.Count - 1) * words.Size * KspLayout.Pitch;
        float h = rows[1] + titleH + rows[0] + textH + rows[4];
        float x = mouse.X + 13 + w > width ? mouse.X - (w + 5) : mouse.X + 13;
        float y = height - mouse.Y - h - 8 > 0 ? mouse.Y + 13 : mouse.Y - 5 - h;
        l.Picture(p, Sprite, "tooltip_bg", x, y, w, h, box.Tint, box.Sliced, box.Scale);
        Paint.Face = Faces.KspNotoBold ?? face;
        for (int i = 0; i < titled.Count; i++) p.Text(x + rows[2], y + rows[1] + i * heading.Size * KspLayout.Pitch, heading.Size * KspLayout.Em, heading.Ink, titled[i]);
        Paint.Face = face;
        float below = y + rows[1] + titleH + rows[0];
        for (int i = 0; i < said.Count; i++) p.Text(x + rows[2], below + i * words.Size * KspLayout.Pitch, words.Size * KspLayout.Em, words.Ink, said[i]);
    }

    private bool Button(Paint p, KspLayout l, KspLayout.Node n, float dx, float dy, string id, bool can, string says = "")
    {
        bool clicked = can && p.Hit(id, dx + n.X, dy + n.Y, n.W, n.H);
        bool down = can && ImGui.IsItemActive(), over = can && ImGui.IsItemHovered();
        if (over && says.Length > 0) tip = says;
        string? picture = !can ? n.State("Disabled") : down ? n.State("Pressed") : over ? n.State("Highlighted") : null;
        l.One(p, Sprite, n, dx, dy, null, picture ?? n.Picture);
        return clicked;
    }

    /// <summary>Ours: the way to the other look, a plate of KSP's skin (lit, sunk) with its word in the middle.</summary>
    private bool Plate(Paint p, KspLayout l, string id, string label, float x, float y, float w, float h)
    {
        bool clicked = p.Hit(id, x, y, w, h);
        bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
        l.Picture(p, Sprite, down ? "rect_round_down" : over ? "rect_round_color" : "rect_round_dark", x, y, w, h);
        ImFontPtr? face = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? face;
        KspLayout.Mid(p, x + w / 2, y + h / 2, 12, ButtonText, label, 0.5f);
        Paint.Face = face;
        return clicked;
    }

    /// <summary>KSP's facility menu over a building, filled as in KSP; its buttons dismiss it as KSP's do.</summary>
    private void Facility(Paint p, KspLayout l, KscView v, string id, float x, float y)
    {
        int root = l.Find("FacilityContextMenu");
        var (level, highest, cost, now, next) = v.Facts(id);
        bool can = level < highest;
        // Its title in electric lime, as KSP sets it for a facility in working order.
        l.In(root, "TitleField").Ink = Lime;
        l.Draw(p, Sprite, x, y, root, l.Nodes[root].End,
            n => n.Name is "UpgradeButton" or "AccessButton" or "RepairButton" or "descriptionField" or "nextLevelStatsField" or "statusField",
            n => n.Name switch
            {
                "TitleField" => l.Words.GetValueOrDefault("name:" + id, id),
                "FacilityLevelField" => Word(l, "#autoLOC_475323").Replace("<<1>>", level.ToString(CultureInfo.InvariantCulture)),
                _ => null,
            });
        // "Status:" in the field's white, what follows in its own colour (#autoLOC_475351's tags).
        var status = l.In(root, "statusField");
        string full = Word(l, "#autoLOC_475351");
        int cut = full.IndexOf('<');
        Paint.Face = Faces.KspNotoBold ?? Paint.Face;
        float said = p.Text(x + status.X, y + status.Y, status.Size * KspLayout.Em, status.Ink, cut > 0 ? full[..cut] : full);
        if (cut > 0) p.Text(x + status.X + said, y + status.Y, status.Size * KspLayout.Em, Hex(Good), Strip(full[cut..]));
        Paint.Face = Faces.KspNoto;

        // The two scroll views: what the facility is, and its level's words (the next level's while Upgrade is pointed at).
        int first = l.Find("Scroll View", root, l.Nodes[root].End);
        int second = l.Find("Scroll View", l.Nodes[first].End, l.Nodes[root].End);
        Words(p, l.Nodes[first], l.In(first, "descriptionText"), x, y, l.Words.GetValueOrDefault("about:" + id, ""));
        Words(p, l.Nodes[second], l.In(second, "nextLevelStatsText"), x, y, upgradeOver && can ? $"<color={NextLevel}>{next}</color>" : now);

        var upgrade = l.In(root, "UpgradeButton");
        bool clicked = Plated(p, l, upgrade, x, y, "##KscUpgrade" + id, can);
        upgradeOver = can && ImGui.IsItemHovered();
        var text = l.In(l.Find("UpgradeButton", root, l.Nodes[root].End), "Text");
        if (!can) KspLayout.Say(p, Sprite, text, x + text.X, y + text.Y, text.W, text.H, Word(l, "#autoLOC_475336"));
        else
        {
            // "Upgrade" over the cost line (as in KSP: green when there is enough, else orange).
            string line = double.IsNaN(cost) ? "" : $"{cost:N2}";
            string upgradeWord = Word(l, "#autoLOC_475331").Split('\n')[0];
            float lineH = text.Size * KspLayout.Em, pitch = text.Size * KspLayout.Pitch;
            float top = y + text.Y + (text.H - (line.Length > 0 ? lineH + pitch : lineH)) / 2, middle = x + text.X + text.W / 2;
            Paint.Face = Faces.KspNotoBold ?? Paint.Face;
            p.Text(middle, top, lineH, text.Ink, upgradeWord, 0.5f);
            if (line.Length > 0)
            {
                uint colour = Hex(Career.Funds() >= cost ? Good : Short);
                float wide = p.Text(middle, top + pitch, lineH, colour, line, 0.5f);
                if (Sprite("Funds") is { } sign)
                    p.Image(sign.Item1, middle - wide / 2 - text.Size * 0.5f - text.Size * 0.56f, top + pitch + lineH * 0.1f, text.Size * 0.56f, text.Size * 0.96f, colour);
            }
            Paint.Face = Faces.KspNoto;
        }
        if (clicked) v.Upgrade(id);

        var enter = l.In(root, "AccessButton");
        if (Plated(p, l, enter, x, y, "##KscEnter" + id, true))
        {
            Menu = null;
            v.Enter(id);
        }
        l.One(p, Sprite, l.In(l.Find("AccessButton", root, l.Nodes[root].End), "Text"), x, y);
        var repair = l.In(root, "RepairButton");
        Plated(p, l, repair, x, y, "##KscRepair" + id, false);
        var mend = l.In(l.Find("RepairButton", root, l.Nodes[root].End), "Text");
        KspLayout.Say(p, Sprite, mend, x + mend.X, y + mend.Y, mend.W, mend.H, Word(l, "#autoLOC_475425"));
    }

    /// <summary>A text of a scroll view: in its viewport (12 left for the bar), 2 in, wrapped, clipped as KSP's mask.</summary>
    private void Words(Paint p, KspLayout.Node view, KspLayout.Node style, float x, float y, string text)
    {
        float vx = x + view.X + 2, vy = y + view.Y + 2, vw = view.W - 12 - 2 - 6, vh = view.H - 4;
        p.Clip(x + view.X, y + view.Y, view.W - 12, view.H);
        KspLayout.Say(p, Sprite, style, vx, vy, vw, vh, text);
        p.Unclip();
    }

    /// <summary>A menu button's plate in its state: KSP's sprite swap, the Image's own tint kept.</summary>
    private bool Plated(Paint p, KspLayout l, KspLayout.Node n, float dx, float dy, string id, bool can)
    {
        bool clicked = can && p.Hit(id, dx + n.X, dy + n.Y, n.W, n.H);
        bool down = can && ImGui.IsItemActive(), over = can && ImGui.IsItemHovered();
        string? picture = !can ? n.State("Disabled") : down ? n.State("Pressed") : over ? n.State("Highlighted") : null;
        l.Picture(p, Sprite, picture ?? n.Picture!, dx + n.X, dy + n.Y, n.W, n.H, n.Tint, n.Sliced, n.Scale);
        return clicked;
    }

    private static string Strip(string text) => System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", "");

    private static uint Hex(string colour)
    {
        uint rgb = Convert.ToUInt32(colour.TrimStart('#'), 16);
        return Paint.Rgb(rgb);
    }
}
