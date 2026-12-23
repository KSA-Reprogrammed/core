using System.Globalization;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;
using Campaign.Core;
using Campaign.Core.Crew;
using KSA;

namespace Campaign.Ksa.Crew;

/// <summary>
/// The Astronaut Complex as KSP1 draws it, piece for piece: KSP's own prefab, read from the install and laid out by
/// tools/port_ksp_crew_ui.py into the mod's crew/ui folder (layout.json, <see cref="KspLayout"/>, with KSP's words);
/// the ZTheme look is this one drawn from crew/ui-ztheme (the same tool with --ztheme: ZTheme's pixels, KSP's layout).
/// What never changes is drawn straight from the layout; what does is drawn here in the rect KSP gives it: the
/// building at its level, the counts, the tabs, and each kerbal on KSP's own row (applicants left, the crew right
/// under three tabs) with the button that shows under the pointer. In KSP's pixels.
/// Ours: the backdrop covers the screen keeping its shape (KSP stretches it), and the look switch in the top bar.
/// </summary>
internal sealed class CrewKspSkin(KspTheme theme) : ILook
{
    public string Name => theme.Name;

    private static readonly uint White = Paint.Rgb(0xFFFFFF);
    private static readonly Regex Plural = new(@"<<(\d)\[([^/\]]*)/([^\]]*)\]>>"), Argument = new(@"<<(\d)>>");

    /// <summary>The mod's crew folder: each theme's layout and pictures are in its folder there (ui, ui-ztheme).</summary>
    internal static string Folder { get; set; } = "";

    private enum Tab { Available, Assigned, Lost }

    private KspLayout? layout;
    private string? loaded;
    private Tab tab;
    private float applicantScroll, crewScroll;
    private string tip = "";

    private string Own => Folder.Length > 0 ? theme.In(Folder) : "";

    private KspLayout? Layout
    {
        get
        {
            if (loaded != Own) (loaded, layout) = (Own, Own.Length > 0 ? KspLayout.Load(Path.Combine(Own, "layout.json")) : null);
            return layout;
        }
    }

    public bool Ready => Layout != null;

    private ImageTexture? Get(string name) => ImageTexture.Of(Path.Combine(Own, name + ".png"));

    private (ImTextureRef, float, float)? Sprite(string name) => Get(name) is { } picture ? (picture.Handle, picture.Width, picture.Height) : null;

    /// <summary>The pieces drawn here, not straight from the layout: what changes with the crew, the level or the pointer.</summary>
    private static bool Ours(KspLayout.Node n) =>
        n.Name is "BackgroundUpper" or "Scrollbar" or "ExitButton" || n.Name.StartsWith("Tab ", StringComparison.Ordinal)
        || n.Path.EndsWith("/VL/Info/text", StringComparison.Ordinal);

    internal void Draw(Paint p, CrewView view)
    {
        if (Layout is not { } l) return;
        float width = view.Width, height = view.Height;
        l.Resize(width, height);
        Paint.Face = Faces.KspNoto;
        try
        {
            tip = "";
            Backdrop(p, l, view, width, height);
            bool funded = view.State.Mode == CampaignMode.Campaign;
            // Without funds (sandbox) KSP hides the next hire's box.
            l.Draw(p, Sprite, 0, 0, 0, l.Nodes[0].End, n => Ours(n) || !funded && n.Path.EndsWith("/VL/Info", StringComparison.Ordinal), n => Say(l, view, n));
            if (funded) NextHire(p, l, view);
            Tabs(p, l, view);
            List(p, l, view, "VL", view.Applicants, ref applicantScroll);
            List(p, l, view, "VL 1", tab switch { Tab.Available => view.Available, Tab.Assigned => view.Assigned, _ => view.Lost }, ref crewScroll);
            TopBar(p, l);
            KspWidgets.Tip(p, Sprite, tip, width);
        }
        finally { Paint.Face = null; }
    }

    /// <summary>The building at its level, covering the screen.</summary>
    private void Backdrop(Paint p, KspLayout l, CrewView view, float width, float height)
    {
        var node = l["BackgroundUpper"];
        int level = view.State.Mode == CampaignMode.Sandbox ? node.States!.Count - 1
            : view.Content.Economy?.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.ActiveCrew) is { } facility ? view.State.FacilityLevel(facility.Id) - 1 : 0;
        if (Get(node.State(Math.Clamp(level, 0, node.States!.Count - 1).ToString(CultureInfo.InvariantCulture)) ?? node.Picture!) is not { } room) return;
        float cover = MathF.Max(width / room.Width, height / room.Height);
        p.Image(room.Handle, (width - room.Width * cover) / 2, (height - room.Height * cover) / 2, room.Width * cover, room.Height * cover, node.Tint);
    }

    /// <summary>
    /// The next hire's cost (KSP's cost line: the funds' sign then the figure, orange when short of
    /// funds, the whole grey when the complex is full), drawn in two parts so the sign stands where it is in the line.
    /// </summary>
    private void NextHire(Paint p, KspLayout l, CrewView view)
    {
        var n = l["VL/Info/text"];
        string line = view.Full ? Format(l, n, "NextHireFull", l.Words["NeutralGrey"], "\u0001") : Format(l, n, "NextHire", "\u0001");
        string before = line[..line.IndexOf('\u0001')];
        KspLayout.Say(p, Sprite, n, n.X, n.Y, n.W, n.H, before);
        // The cost: the funds sign (a sprite of the words, in their colour), a space, the figure; orange when short of
        // funds, else the line's colour.
        string colour = view.HireCost > view.State.Funds ? l.Words["BrightOrange"] : Regex.Match(before, "#[0-9a-fA-F]{6}").Value;
        uint ink = colour.Length > 0 ? Paint.Rgb(Convert.ToUInt32(colour[1..], 16)) : n.Ink;
        float space = KspLayout.Measure(n.Size, " "), x = n.X + KspLayout.Measure(n.Size, Regex.Replace(before, "<[^>]+>", "").TrimEnd()) + space;
        // The sign as KspLayout.Say sets one: 0.56 by 0.96 of the size, a tenth of a line down.
        float tall = n.Size * KspLayout.Em, top = n.Y + (n.H - tall) / 2;
        if (Get("Funds") is { } sign) p.Image(sign.Handle, x, top + tall * 0.1f, n.Size * 0.56f, n.Size * 0.96f, ink);
        x += n.Size * 0.56f + space;
        string figure = (colour.Length > 0 ? $"<color={colour}>" : "") + view.HireCost.ToString("N2", CultureInfo.InvariantCulture);
        KspLayout.Say(p, Sprite, n, x, n.Y, n.W - (x - n.X), n.H, figure);
    }

    /// <summary>The words KSP writes in: the count of active kerbals, the clock.</summary>
    private static string? Say(KspLayout l, CrewView view, KspLayout.Node n)
    {
        if (n.Name == "Text Clock") return KspUi.Date(Universe.GetElapsedSeconds());
        if (n.Path.EndsWith("/VL 1/Info/text", StringComparison.Ordinal))
        {
            string active = view.Active.ToString(CultureInfo.InvariantCulture);
            if (double.IsInfinity(view.Limit)) return Format(l, n, "CountNoLimit", active);
            string limit = view.Limit.ToString("0", CultureInfo.InvariantCulture);
            return view.Full ? Format(l, n, "CountFull", l.Words["BrightOrange"], active, limit) : Format(l, n, "Count", active, limit);
        }
        return null;
    }

    /// <summary>
    /// One of KSP's lines with its arguments, as KSP fills them (a plural &lt;&lt;n[one/other]&gt;&gt; by
    /// the figure), a tab as TextMeshPro sets it: on to the next stop of ten spaces.
    /// </summary>
    private static string Format(KspLayout l, KspLayout.Node n, string key, params string[] args)
    {
        string text = Plural.Replace(l.Words[key], m => args[m.Groups[1].Value[0] - '1'] == "1" ? m.Groups[2].Value : m.Groups[3].Value);
        text = Argument.Replace(text, m => args[m.Groups[1].Value[0] - '1']);
        float space = MathF.Max(KspLayout.Measure(n.Size, " "), 0.01f);
        for (int at; (at = text.IndexOf('\t')) >= 0;)
        {
            float wide = KspLayout.Measure(n.Size, Regex.Replace(text[..at], "<[^>]+>", ""));
            int spaces = Math.Max(1, (int)MathF.Round(((MathF.Floor(wide / (10 * space)) + 1) * 10 * space - wide) / space));
            text = text[..at] + new string(' ', spaces) + text[(at + 1)..];
        }
        return text;
    }

    /// <summary>The crew's three tabs (toggles tinted under the pointer and when pressed, the chosen one with its mark) and their counts.</summary>
    private void Tabs(Paint p, KspLayout l, CrewView view)
    {
        foreach (var each in Enum.GetValues<Tab>())
        {
            int at = l.Find("Tab " + each);
            var plate = l.Nodes[at];
            bool clicked = p.Hit("tab" + each, plate.X, plate.Y, plate.W, plate.H);
            string state = ImGui.IsItemActive() ? "Pressed" : ImGui.IsItemHovered() ? "Highlighted" : "Normal";
            l.Picture(p, Sprite, plate.Picture!, plate.X, plate.Y, plate.W, plate.H, Times(plate.Tint, plate.Tints?.GetValueOrDefault(state) ?? White), plate.Sliced, plate.Scale);
            if (each == tab) l.One(p, Sprite, l.In(at, "Image On"), 0, 0);
            var text = l.In(at, "Text");
            string count = each switch
            {
                Tab.Available => Format(l, text, "TabAvailable", view.Available.Count.ToString(CultureInfo.InvariantCulture)),
                Tab.Assigned => Format(l, text, "TabAssigned", view.Assigned.Count.ToString(CultureInfo.InvariantCulture)),
                _ => Format(l, text, "TabLost", view.Lost.Count.ToString(CultureInfo.InvariantCulture), view.Content.Crew.MissingRespawn ? "1" : "0"),
            };
            l.One(p, Sprite, text, 0, 0, count);
            if (clicked && each != tab) (tab, crewScroll) = (each, 0);
        }
    }

    /// <summary>
    /// A half's list: KSP's row a kerbal (the applicants' left, the crew's right), stacked as the list's
    /// group stacks them, clipped by its scroll rect, with its scroll bar.
    /// </summary>
    private void List(Paint p, KspLayout l, CrewView view, string half, List<CrewRow> rows, ref float scroll)
    {
        int at = l.Find($"CrewAssignmentDialog/{half}");
        var port = l.In(at, "VesselScrollRect");
        var content = l.Nodes[l.Find("VesselScrollRect", at) + 1];
        var bar = l.In(at, "Scrollbar");
        int row = l.Find(half == "VL" ? "ListItem_applicants" : "ListItem_enlisted");
        var first = l.Nodes[row];
        float[] group = content.Rows ?? [0, 0, 0, 0];
        float step = first.H + group[0], most = MathF.Max(0, group[1] + rows.Count * step - group[0] - port.H);
        bool over = p.MouseX >= port.X && p.MouseX < port.X + port.W && p.MouseY >= port.Y && p.MouseY < port.Y + port.H;
        if (over) scroll -= ImGui.GetIO().MouseWheel * step;
        KspWidgets.Scrollbar(p, Sprite, "bar" + half, false, bar.X, bar.Y, bar.W, bar.H, port.H / MathF.Max(port.H + most, 1), most, ref scroll);
        p.Clip(port.X, port.Y, port.W, port.H);
        for (int i = 0; i < rows.Count; i++)
        {
            float x = content.X + group[2], y = content.Y + group[1] + i * step - scroll;
            if (y + first.H < port.Y || y > port.Y + port.H) continue;
            ImGui.PushID(half + i);
            Kerbal(p, l, view, row, rows[i], x - first.X, y - first.Y, over);
            ImGui.PopID();
        }
        p.Unclip();
    }

    /// <summary>
    /// One kerbal on KSP's row: the plate (lit under the pointer), the suit, the name, the trait, the
    /// status line, courage and stupidity, level and experience on the crew's rows; under the pointer, the button
    /// there is: hire (V) for an applicant, let go (X) for one available, X for one missing.
    /// </summary>
    private void Kerbal(Paint p, KspLayout l, CrewView view, int row, CrewRow item, float dx, float dy, bool live)
    {
        var k = item.Kerbal;
        var root = l.Nodes[row];
        bool hover = live && p.MouseX >= dx + root.X && p.MouseX < dx + root.X + root.W && p.MouseY >= dy + root.Y && p.MouseY < dy + root.Y + root.H;
        int level = Math.Clamp(item.Level, 0, 5);
        var steps = view.Content.Crew.LevelExperience;
        double xp = item.Level < steps.Count && item.NextLevel > 0 ? item.Experience / item.NextLevel : 1;
        string suit = !k.Hired ? "recruit" : k.Veteran ? "suit_orange" : "suit";
        string? status = k.Status switch
        {
            RosterStatus.Available => l.Words["Available"],
            RosterStatus.Assigned => item.Note.Length > 0 ? Argument.Replace(l.Words["Assigned"], m => m.Groups[1].Value == "1" ? item.Note : "").Split('\n')[0] : "",
            RosterStatus.Dead => l.Words["Kia"],
            RosterStatus.Missing => l.Words["Mia"],
            _ => "",
        };
        // The plate, lit under the pointer; then the row as KSP lays it, with this kerbal's words, suit, fills and stars.
        int plate = l.Find("DragObject", row, root.End);
        l.One(p, Sprite, l.Nodes[plate], dx, dy, "", hover ? root.State("Hover") : root.State("Normal"));
        l.Draw(p, Sprite, dx, dy, plate + 1, root.End, n => n.Name is "Button" or "Fill" or "kerbalIconButton" or "stars", n => n.Name switch
        {
            "name" => k.Name,
            "stats" => view.Content.Crew.TitleOf(k.Trait),
            "label" => status,
            _ => null,
        });
        var icon = l.In(row, "kerbalIconButton");
        l.One(p, Sprite, icon, dx, dy, "", $"kerbalicon_{suit}{(k.Gender == Gender.Female ? "_female" : "")}");
        Fill(p, l, row, "Slider_courage", k.Courage, dx, dy);
        Fill(p, l, row, "Slider_stupidity", k.Stupidity, dx, dy);
        if (k.Hired)
        {
            Fill(p, l, row, "Slider", xp, dx, dy);
            var stars = l.In(row, "stars");
            l.One(p, Sprite, stars, dx, dy, "", stars.State(level.ToString(CultureInfo.InvariantCulture)));
        }
        if (!hover) return;
        tip = AstronautComplex.Tip(view.Content, item);
        string? kind = !k.Hired ? "V" : k.Status is RosterStatus.Available or RosterStatus.Missing ? "X" : null;
        if (kind is null) return;
        var button = l.In(row, "Button");
        float x = dx + button.X, y = dy + button.Y;
        bool can = kind == "X" || view.CanHire;
        bool clicked = can && p.Hit("act", x, y, button.W, button.H);
        string state = can && ImGui.IsItemActive() ? "Pressed" : can && ImGui.IsItemHovered() ? "Highlighted" : "";
        l.Picture(p, Sprite, button.State(kind + state) ?? button.State(kind)!, x, y, button.W, button.H, button.Tint, button.Sliced, button.Scale);
        if (!can && p.MouseX >= x && p.MouseX < x + button.W && p.MouseY >= y && p.MouseY < y + button.H)
            tip = view.Full ? l.Words["FullCaption"] : "";
        if (!clicked) return;
        if (!k.Hired) AstronautComplex.Hire(k.Name);
        else if (k.Status == RosterStatus.Available) AstronautComplex.Sack(k.Name);
        else AstronautComplex.Dismiss(k.Name);
    }

    /// <summary>A slider's fill as Unity's Slider sets it: its Fill over the share of its Fill Area.</summary>
    private void Fill(Paint p, KspLayout l, int row, string slider, double share, float dx, float dy)
    {
        int at = l.Find(slider, row, l.Nodes[row].End);
        var area = l.In(at, "Fill Area");
        var fill = l.In(at, "Fill");
        float w = area.W * (float)Math.Clamp(share, 0, 1);
        if (w > 0) l.Picture(p, Sprite, fill.Picture!, dx + area.X, dy + area.Y, w, area.H, fill.Tint, fill.Sliced, fill.Scale);
    }

    /// <summary>The top bar's exit (its pictures lit and pressed, KSP's tip) and, ours, the way to the other look.</summary>
    private void TopBar(Paint p, KspLayout l)
    {
        var exit = l["ExitButton"];
        bool clicked = p.Hit("exit", exit.X, exit.Y, exit.W, exit.H);
        string? state = ImGui.IsItemActive() ? exit.State("Pressed") : ImGui.IsItemHovered() ? exit.State("Highlighted") : null;
        if (ImGui.IsItemHovered()) tip = exit.Tip ?? "";
        l.Picture(p, Sprite, state ?? exit.Picture!, exit.X, exit.Y, exit.W, exit.H, exit.Tint, exit.Sliced, exit.Scale);
        if (clicked) AstronautComplex.Close();
        if (AstronautComplex.OtherSkin is not { } other) return;
        // A tab's plate and words, left of the exit.
        var plate = l["Tab Available"];
        var words = l.In(l.Find("Tab Available"), "Text");
        float x = exit.X - plate.W - 8, y = exit.Y + (exit.H - plate.H) / 2;
        bool turn = p.Hit("look", x, y, plate.W, plate.H);
        string look = ImGui.IsItemActive() ? "Pressed" : ImGui.IsItemHovered() ? "Highlighted" : "Normal";
        l.Picture(p, Sprite, plate.Picture!, x, y, plate.W, plate.H, Times(plate.Tint, plate.Tints?.GetValueOrDefault(look) ?? White), plate.Sliced, plate.Scale);
        KspLayout.Say(p, Sprite, words, x + words.X - plate.X, y, words.W, plate.H, other + " look");
        if (turn) AstronautComplex.TurnSkin();
    }

    /// <summary>Two colours multiplied channel by channel, as Unity tints a graphic.</summary>
    private static uint Times(uint a, uint b)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
            result |= (uint)MathF.Round(((a >> shift) & 0xFF) * ((b >> shift) & 0xFF) / 255f) << shift;
        return result;
    }
}
