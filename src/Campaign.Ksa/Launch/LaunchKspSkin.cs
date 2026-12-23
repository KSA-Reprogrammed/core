using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Crew;
using Campaign.Ksa.UI;

namespace Campaign.Ksa.Launch;

/// <summary>
/// The launch dialog as KSP1 draws it, piece for piece: where each piece sits is KSP's own layout, measured in the
/// running game and brought with its pictures by tools/port_ksp_launch_ui.py into the mod's
/// launch/ui folder (layout.json, <see cref="KspLayout"/>); the ZTheme look is this one drawn from launch/ui-ztheme
/// (the same tool with --ztheme: ZTheme's pixels, KSP's layout). What never changes is drawn straight from it; what does is
/// drawn here in the rect KSP gives it: the craft of the list on KSP's own row, the craft's name and words, the
/// flag, the crew part by part and those free to fly on KSP's own rows, the buttons with their states.
/// KSP's pop-ups come up over it in its skin's rounded plate. The tip, the scroll bars and the search box are
/// <see cref="KspWidgets"/>'. In KSP's pixels.
/// </summary>
internal sealed class LaunchKspSkin(KspTheme theme) : ILook
{
    public string Name => theme.Name;

    private static readonly uint White = Paint.Rgb(0xFFFFFF), Tab = Paint.Rgb(0xD5F5FE), Empty = Paint.Rgb(0xABB0B8), Flag = Paint.Rgb(0xA6D0CD);
    private const string Fine = "<color=#fefefe>", Over = "<color=#feb200>", Wrong = "<color=#db6227>", Good = "<color=#b4d455>";
    private static readonly string[] Sorts = ["Name", "Mass", "Cost", "Size"];

    /// <summary>The mod's launch folder: each theme's layout and pictures are in its folder there (ui, ui-ztheme).</summary>
    internal static string Folder { get; set; } = "";

    private KspLayout? layout;
    private string? loaded;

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

    private float scroll, seatScroll, freeScroll, wordsScroll;
    private string tip = "";

    private ImageTexture? Get(string name) => ImageTexture.Of(Path.Combine(Own, name + ".png"));

    private (ImTextureRef, float, float)? Sprite(string name) => !name.Contains('/') && Get(name) is { } picture ? (picture.Handle, picture.Width, picture.Height) : null;

    /// <summary>The pieces drawn here, not straight from the layout: what changes with the craft, the crew or the pointer.</summary>
    private static bool Ours(KspLayout.Node n) =>
        n.Name.StartsWith("VesselListItem", StringComparison.Ordinal) || n.Name.StartsWith("ListItem_", StringComparison.Ordinal)
        || n.Name.StartsWith("Button ", StringComparison.Ordinal) || n.Name.StartsWith("StateImage", StringComparison.Ordinal)
        || n.Name is "SearchInput" or "Handle" or "LaunchSiteSelectorMask" or "FlagImage" or "Button_exit" or "Button_launch" or "Button_edit" or "Button_delete"
        || n.Path.EndsWith("PanelRight_info/Image/Text", StringComparison.Ordinal) || n.Path.EndsWith("ScrollRect/Text", StringComparison.Ordinal)
        || n.Path.EndsWith("HL/Button", StringComparison.Ordinal);

    internal void Draw(Paint p, LaunchView view)
    {
        if (Layout is not { } l) return;
        float width = view.Width, height = view.Height;
        Paint.Face = Faces.KspNoto;
        try
        {
            tip = "";
            // KSP's dialog: in the middle of the screen, 20 down.
            float x = MathF.Round((width - l.Nodes[0].W) / 2), y = MathF.Round((height - l.Nodes[0].H) / 2 + 20);
            bool live = view.Prompt is null;
            l.Draw(p, Sprite, x, y, 0, l.Nodes.Length, Ours);
            Info(p, l, view, x, y, live);
            Crew(p, l, view, x, y, live);
            List(p, l, view, x, y, live);
            Buttons(p, l, view, x, y, live);
            // Ours, beside KSP's dialog: the way to the other look.
            if (LaunchSite.OtherSkin is { } other && Plate(p, "look", other + " look", x, y + l.Nodes[0].H + 6, 110, 26, live)) LaunchSite.TurnSkin();
            if (view.Prompt is { } prompt) Question(p, prompt, width, height);
            else KspWidgets.Tip(p, Sprite, tip, width);
        }
        finally { Paint.Face = null; }
    }

    /// <summary>The left half: the search box, the sorting row's arrows, the craft.</summary>
    private void List(Paint p, KspLayout l, LaunchView view, float x, float y, bool live)
    {
        var search = l["SearchInput"];
        KspWidgets.Search(p, Sprite, "##LaunchSearch", x + search.X, y + search.Y, search.W, search.H, LaunchSite.Search, "Enter search...", Faces.KspNotoItalic, KspLayout.Em);
        for (int i = 0; i < Sorts.Length; i++)
        {
            var button = l["StateButton" + Sorts[i]];
            if (live && p.Hit("sort" + i, x + button.X, y + button.Y, button.W, button.H)) LaunchSite.SortBy(i);
            if (LaunchSite.Sorted.Column == i)
                l.One(p, Sprite, l["StateImage" + Sorts[i]], x, y, null, LaunchSite.Sorted.Ascending ? "toggleBtn_sort_up" : "toggleBtn_sort_down");
        }

        string sought = LaunchSite.Search.ToString().Trim();
        IReadOnlyList<Craft> crafts = sought.Length == 0 ? view.Crafts : [.. view.Crafts.Where(c => c.Name.Contains(sought, StringComparison.OrdinalIgnoreCase))];
        int panel = l.Find("PanelLeft_vesselList/ListAndScrollbar"), row = l.Find("VesselListItem(Clone)");
        KspLayout.Node port = l.In(panel, "ScrollRect"), bar = l.In(panel, "Scrollbar"), first = l.Nodes[row];
        bool over = Scroll(p, "craftbar", x + bar.X, y + bar.Y, bar.H, x + port.X, y + port.Y, port.W, port.H, crafts.Count * first.H, first.H, live, ref scroll);
        p.Clip(x + port.X, y + port.Y, port.W, port.H);
        for (int i = 0; i < crafts.Count; i++)
        {
            Craft craft = crafts[i];
            float rowY = y + port.Y + i * first.H - scroll;
            if (rowY + first.H < y + port.Y || rowY > y + port.Y + port.H) continue;
            ImGui.PushID(i);
            bool clicked = over && p.Hit("craft", x + first.X, rowY, first.W, first.H);
            bool twice = over && ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
            ImGui.PopID();
            float dy = rowY - first.Y;
            l.One(p, Sprite, first, x, dy, null, craft == view.Chosen ? "vsd_widget_vessels_bg_select" : null);
            bool read = craft.Read && !craft.Broken, paid = view.Paid;
            double funds = view.Funds;
            l.Draw(p, Sprite, x, dy, row + 1, first.End, null, n => n.Name switch
            {
                "name" => craft.Name,
                "parts" when read => (craft.Over("Craft has too many") ? Over : Fine) + $"{craft.Parts} parts.",
                "warnings" => !craft.Read ? "" : Wrong + (craft.Broken ? "Craft incompatible" : craft.Locked ? "Locked or Invalid Parts!" : ""),
                "cost" when read && paid => (craft.Cost <= funds ? Good : Over) + $"<sprite name=\"Funds\">  {craft.Cost:0.0}",
                "mass" when read => (craft.Over("Craft is too heavy") ? Over : Good) + $"Mass: {craft.Tonnes:0.0}t",
                "size" when read => (craft.Over("Craft is too large") ? Over : Fine) + $"Size: {craft.Tall:0.0}m, {craft.Across:0.0}m, {craft.Across:0.0}m",
                _ => "",
            });
            if (clicked) LaunchSite.Choose(craft);
            if (twice && view.CanLaunch) LaunchSite.Launch();
        }
        p.Unclip();
    }

    /// <summary>The top of the right half: the craft's name on its plate, its words, the flag and its button.</summary>
    private void Info(Paint p, KspLayout l, LaunchView view, float x, float y, bool live)
    {
        l.One(p, Sprite, l["PanelRight_info/Image/Text"], x, y, view.Chosen?.Name ?? "");

        int words = l.Find("Description/bg");
        KspLayout.Node bed = l.Nodes[words], port = l.In(words, "ScrollRect"), text = l.In(words, "Text");
        float glyph = text.Size * KspLayout.Em, lineH = text.Size * KspLayout.Pitch;
        var lines = new List<(string Text, uint Colour)>();
        if (view.Chosen is { } craft)
        {
            string says = craft.Broken ? KspWords.Of("#autoLOC_8004246", "Craft incompatible") : KspWords.Of("#autoLOC_8004254", $"This vessel has no description yet: the {(view.Site == "runway" ? "SPH" : "VAB")} gives it one.");
            foreach (string line in KspLayout.Wrap(says, text.Size, port.W)) lines.Add((line, text.Ink));
            // Ours: what would stop it, said before Launch is pressed.
            if (craft.Problems.Count > 0)
                foreach (string line in KspLayout.Wrap(CampaignRules.Describe(craft.Problems, CampaignRuntime.PartName).Replace("Launch refused: ", ""), text.Size, port.W))
                    lines.Add((line, Paint.Rgb(0xFEB200)));
        }
        float wx = x + port.X, wy = y + port.Y;
        // KSP shows this scroll bar only when the words run past the panel.
        if (lines.Count * lineH > port.H) Scroll(p, "wordsbar", x + bed.X + bed.W, y + bed.Y, bed.H, wx, wy, port.W, port.H, lines.Count * lineH, lineH, live, ref wordsScroll);
        else wordsScroll = 0;
        p.Clip(wx, wy, port.W, port.H);
        for (int i = 0; i < lines.Count; i++) p.Text(wx, wy + i * lineH - wordsScroll, glyph, lines[i].Colour, lines[i].Text);
        p.Unclip();

        var cloth = l["FlagImage"];
        if (view.State.Options.Flag is { Length: > 0 } flag && FlagPole.Picture(flag) is { } picture) p.Image(picture.Handle, x + cloth.X, y + cloth.Y, cloth.W, cloth.H, White);
        var change = l["HL/Button"];
        if (Plate(p, "flag", "Mission Flag", x + change.X, y + change.Y, change.W, change.H, live, Flag, false)) FlagPole.Visible = true;
        if (live && ImGui.IsItemHovered()) tip = "Select mission flag";
    }

    /// <summary>
    /// The crew, two lists side by side: the seats of the craft part by part with Fill, Clear
    /// and Reset; the crew free to fly with the way to the Astronaut Complex. The rows are KSP's own (a part's heading,
    /// a kerbal), put where the list has them.
    /// </summary>
    private void Crew(Paint p, KspLayout l, LaunchView view, float x, float y, bool live)
    {
        int heading = l.Find("ListItem_border(Clone)"), kerbal = l.Find("ListItem_crew(Clone)");
        for (int column = 0; column < 2; column++)
        {
            int panel = l.Find(column == 0 ? "CrewAssignmentDialog(Clone)/VL" : "CrewAssignmentDialog(Clone)/VL 1");
            KspLayout.Node port = l.In(panel, "ScrollRect"), bar = l.In(panel, "Scrollbar");
            float inX = x + port.X, inY = y + port.Y, headH = l.Nodes[heading].H, rowH = l.Nodes[kerbal].H;

            // What the list holds: on the left a heading a part and a row a seat; on the right a row a kerbal.
            var rows = new List<(string Heading, Seated? Seat, string Name)>();
            if (column == 0)
                for (int i = 0; i < view.Seats.Count; i++)
                {
                    if (i == 0 || view.Seats[i].Part != view.Seats[i - 1].Part) rows.Add((view.Seats[i].Part, null, ""));
                    rows.Add(("", view.Seats[i], view.Seats[i].Kitten));
                }
            else if (view.Chosen != null)
                foreach (string name in view.Free) rows.Add(("", null, name));
            float content = rows.Sum(r => r.Heading.Length > 0 ? headH : rowH);
            bool over = column == 0
                ? Scroll(p, "seatbar", x + bar.X, y + bar.Y, bar.H, inX, inY, port.W, port.H, content, rowH, live, ref seatScroll)
                : Scroll(p, "freebar", x + bar.X, y + bar.Y, bar.H, inX, inY, port.W, port.H, content, rowH, live, ref freeScroll);
            p.Clip(inX, inY, port.W, port.H);
            float rowY = inY - (column == 0 ? seatScroll : freeScroll);
            for (int i = 0; i < rows.Count; i++)
            {
                var (part, seat, name) = rows[i];
                float tall = part.Length > 0 ? headH : rowH;
                if (rowY + tall >= inY && rowY <= inY + port.H)
                {
                    ImGui.PushID(column * 1000 + i);
                    if (part.Length > 0)
                        l.Draw(p, Sprite, inX - l.Nodes[heading].X, rowY - l.Nodes[heading].Y, heading, l.Nodes[heading].End, null, n => n.Name == "title" ? part : null);
                    else if (name.Length == 0)
                    {
                        l.Picture(p, Sprite, "vsd_widget_crew_empty2", inX, rowY, port.W, rowH);
                        KspLayout.Mid(p, inX + port.W / 2, rowY + rowH / 2, 16, Empty, "Empty Seat", 0.5f);
                    }
                    else if (Kerbal(p, l, kerbal, view, name, inX, rowY, port.W, column == 0 ? "x" : "v", over))
                    {
                        if (seat != null) LaunchSite.Unseat(seat.Seat);
                        else LaunchSite.Seat(name);
                    }
                    ImGui.PopID();
                }
                rowY += tall;
            }
            p.Unclip();

            bool seats = live && view.Seats.Count > 0;
            if (column == 1)
            {
                if (Generic(p, l, "Button AC", x, y, live, "")) LaunchSite.ToCrew();
                continue;
            }
            if (Generic(p, l, "Button Fill", x, y, seats, "Fill empty seats")) LaunchSite.FillSeats();
            if (Generic(p, l, "Button Clear", x, y, seats, "Remove all crew")) LaunchSite.ClearSeats();
            if (Generic(p, l, "Button Reset", x, y, seats, "Reset to the default crew"))
            {
                LaunchSite.ClearSeats();
                LaunchSite.FillSeats();
            }
        }
    }

    /// <summary>
    /// One of the crew on KSP's row: the plate, lit under the pointer; the suit, the coat hanger, the
    /// name, what they are, their experience on its slider, their level in stars; at the right, with the pointer on
    /// the row, the button that takes them off (x) or puts them aboard (v). True when that button is pressed.
    /// </summary>
    private bool Kerbal(Paint p, KspLayout l, int row, LaunchView view, string name, float x, float y, float w, string button, bool live)
    {
        KspLayout.Node first = l.Nodes[row];
        float dx = x - first.X, dy = y - first.Y;
        bool hover = live && p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + first.H;
        var known = view.State.Crew.Members.FirstOrDefault(k => k.Name == name);
        string trait = known is null ? "" : CampaignRuntime.Content.Crew.TitleOf(known.Trait);
        l.One(p, Sprite, l.Nodes[row + 1], dx, dy, null, hover ? "vsd_widget_crew_bg" : null);
        l.Draw(p, Sprite, dx, dy, row + 2, first.End, n => n.Name is "stars" or "Fill", n => n.Name switch { "name" => name, "stats" => trait, _ => null });
        if (known != null)
        {
            int level = Math.Clamp(CrewRules.Level(known, view.State, CampaignRuntime.Content), 0, 5);
            // The experience towards the next level, on its slider.
            var steps = CampaignRuntime.Content.Crew.LevelExperience;
            double share = level < steps.Count && steps[level] > 0 ? Math.Clamp(CrewRules.Experience(known, CampaignRuntime.Content) / steps[level], 0, 1) : 1;
            var slider = l.In(row, "Slider");
            if (share > 0.01) l.Picture(p, Sprite, "vsd_slider_fill", dx + slider.X, dy + slider.Y, MathF.Max(14, slider.W * (float)share), slider.H);
            l.One(p, Sprite, l.In(row, "stars"), dx, dy, null, "lvl" + level);
        }
        if (!hover) return false;
        // The button shows with the pointer on the row.
        string picture = "vsd_widget_crew_button_" + button;
        bool clicked = p.Hit("crew", x + w - 22, y, 22, first.H);
        string state = ImGui.IsItemActive() ? picture + "_down" : ImGui.IsItemHovered() ? picture + "_over" : picture;
        if (ImGui.IsItemHovered()) tip = button == "x" ? KspWords.Of("#autoLOC_900312", "Take off the vessel") : KspWords.Of("#autoLOC_900313", "Put on the vessel");
        if ((Get(state) ?? Get(picture)) is { } face) p.Image(face.Handle, x + w - 22, y, 22, first.H, White);
        return clicked;
    }

    /// <summary>A list's wheel and scroll bar (16 wide, beside the panel); true when the pointer is over the list.</summary>
    private bool Scroll(Paint p, string id, float barX, float barY, float barH, float x, float y, float w, float h, float content, float step, bool live, ref float scroll)
    {
        float most = MathF.Max(0, content - h);
        bool over = live && p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;
        if (over) scroll -= ImGui.GetIO().MouseWheel * step;
        if (live) KspWidgets.Scrollbar(p, Sprite, id, false, barX, barY, 16, barH, h / MathF.Max(content, 1), most, ref scroll);
        scroll = Math.Clamp(scroll, 0, most);
        return over;
    }

    /// <summary>Delete, edit, launch and close, where KSP has them over the top right corner.</summary>
    private void Buttons(Paint p, KspLayout l, LaunchView view, float x, float y, bool live)
    {
        bool has = view.Chosen is { Read: true, Broken: false };
        if (Button(p, l["Button_delete"], "vsd_button_delete", "", x, y, live && view.Chosen != null, live, "Delete vessel")) LaunchSite.Delete();
        if (Button(p, l["Button_edit"], "vsd_button_edit", "_normal", x, y, live && has, live, "Edit vessel")) LaunchSite.Edit();
        if (Button(p, l["Button_launch"], "vsd_button_launch", "", x, y, live && view.CanLaunch, live, "Launch vessel")) LaunchSite.Launch();
        if (Button(p, l["Button_exit"], "vsd_button_close", "", x, y, live, live, "Close")) LaunchSite.Close();
    }

    /// <summary>One of the dialog's buttons: its picture plain, under the pointer, pressed, or greyed when it cannot.</summary>
    private bool Button(Paint p, KspLayout.Node at, string name, string plain, float dx, float dy, bool can, bool live, string says)
    {
        float x = dx + at.X, y = dy + at.Y;
        string state = name + "_disabled";
        bool clicked = false;
        if (can)
        {
            clicked = p.Hit(name, x, y, at.W, at.H);
            state = ImGui.IsItemActive() ? name + "_active" : ImGui.IsItemHovered() ? name + "_over" : name + plain;
            if (ImGui.IsItemHovered()) tip = says;
        }
        if ((Get(state) ?? Get(name + plain)) is { } picture) p.Image(picture.Handle, x, y, at.W, at.H, can || !live ? White : Paint.Rgb(0xFFFFFF, Get(state) is null ? 0.4f : 1));
        return clicked;
    }

    /// <summary>One of the crew's buttons, plate and word where KSP has them; tinted under the pointer and when pressed, as KSP's colour tint.</summary>
    private bool Generic(Paint p, KspLayout l, string name, float dx, float dy, bool can, string says)
    {
        int at = l.Find(name);
        KspLayout.Node plate = l.Nodes[at];
        bool clicked = can && p.Hit(name, dx + plate.X, dy + plate.Y, plate.W, plate.H);
        bool down = can && ImGui.IsItemActive(), over = can && ImGui.IsItemHovered();
        if (over && says.Length > 0) tip = says;
        l.Picture(p, Sprite, plate.Picture!, dx + plate.X, dy + plate.Y, plate.W, plate.H, !can ? Paint.Rgb(0xC8C8C8, 0.5f) : down ? Paint.Rgb(0xC8C8C8) : over ? White : Paint.Rgb(0xF5F5F5));
        l.One(p, Sprite, l.In(at, "Text"), dx, dy);
        return clicked;
    }

    /// <summary>A button of KSP's skin (lit under the pointer, sunk when pressed), its words in the middle, wrapped.</summary>
    private bool Plate(Paint p, string id, string label, float x, float y, float w, float h, bool live, uint? colour = null, bool bold = true)
    {
        bool clicked = live && p.Hit(id, x, y, w, h);
        bool down = live && ImGui.IsItemActive(), over = live && ImGui.IsItemHovered();
        Layout!.Picture(p, Sprite, down ? "rect_round_down" : over ? "rect_round_color" : "rect_round_dark", x, y, w, h);
        var lines = KspLayout.Wrap(label, 14, w - 8);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = y + h / 2 + (i - (lines.Count - 1) / 2f) * 14 * KspLayout.Pitch;
            if (bold) BoldMid(p, x + w / 2, ly, 14, colour ?? Tab, lines[i], 0.5f);
            else KspLayout.Mid(p, x + w / 2, ly, 14, colour ?? Tab, lines[i], 0.5f);
        }
        return clicked;
    }

    /// <summary>
    /// A pop-up of KSP's (the pre-flight check's dialog, 320 wide, room of 5 before its options when there is a
    /// way on): <see cref="KspPopup"/>. Modal as KSP's: nothing behind it takes a click; no dimming (KSP has none).
    /// </summary>
    private void Question(Paint p, Prompt prompt, float width, float height)
    {
        ImGui.SetNextItemAllowOverlap();
        p.Hit("##askBlock", 0, 0, width, height);
        int clicked = KspPopup.Draw(p, Sprite, width, height, prompt.Title, prompt.Text, [.. prompt.Buttons.Select(b => b.Label)], 320, prompt.Buttons.Length > 1);
        if (clicked >= 0) prompt.Buttons[clicked].Do();
    }

    private static void BoldMid(Paint p, float x, float y, float size, uint colour, string text, float align = 0)
    {
        Paint.Face = Faces.KspNotoBold ?? Faces.KspNoto;
        KspLayout.Mid(p, x, y, size, colour, text, align);
        Paint.Face = Faces.KspNoto;
    }
}
