using System.Globalization;
using System.Text;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using KSA;

using static KsaShared.KspUi;

namespace Campaign.Ksa.UI;

/// <summary>
/// The research screen as KSP1's Research and Development, drawn with the pictures and the tree of the player's own
/// install (the export puts them in the mod's rnd folder), in KSP's pixels: the top bar with its two tabs and its
/// exit; under Technology the grid of nodes and the lines between them, with the node picked in the panel on the
/// right; under Archives the bodies, the filters and the reports. The nodes are the campaign's, each where the
/// install's tree puts it.
/// </summary>
internal static class TechKspSkin
{
    internal sealed record Link(string Id, string From, string To);
    internal sealed record Place(float X, float Y, float Scale, string Icon, string Description, Link[] Parents);

    private const float GridW = 4000, GridH = 2300, Node = 70;
    private static readonly uint White = Paint.Rgb(0xFFFFFF), Soft = Paint.Rgb(0xE6E6E6), Header = Paint.Rgb(0xFDD901), TabText = Paint.Rgb(0xFDF3D4);
    private static readonly uint LineGreen = Paint.Rgb(0x5A7611), LineGrey = Paint.Rgb(0x646464), Clock = Paint.Rgb(0x00FF00), Blue = Paint.Rgb(0x6DCFF6);
    private static readonly uint Orange = Paint.Rgb(0xDB8310), ReportName = Paint.Rgb(0xFEFF87), ButtonText = Paint.Rgb(0xD3F4FD);
    private static readonly string[] Needed =
    [
        "mainBorder_top", "UiElements_13", "EditorButtons_exit_0", "RnD_maintab_subj_normal", "RnD_maintab_arch_normal", "RnD_grid",
        "panel4_5c626e_d_r124", "scrollbarVbg", "scrollbarVknob", "scrollbarHbg", "scrollbarHknob", "RnD_zoom_minus_normal", "RnD_zoom_plus_normal",
        "RnD_node_bg_gray", "RnD_node_bg_green", "RnD_node_bg_faded", "RnD_node_selection", "RnD_node_circle", "tab_std_normal",
        "RnD_btn_research_normal", "RnD_part_available_normal", "RnD_part_unlocked_normal", "bg_middle", "RnD_bg_planets", "vsd_widget_crew_bg_trans",
    ];

    private static readonly string Folder = Path.Combine(ModFolders.Content, "rnd");
    private static bool? present;
    private static bool broken;
    private static Dictionary<string, Place>? tree;

    // The research screen's looks on the shared switch: our chart (TechGraph), this one, and this one from the pictures
    // with ZTheme over them (rnd/ui-ztheme, port_ksp_rnd_ui.py --ztheme). ZTheme changes pictures only here: layout,
    // lines and text colours stay KSP's.
    private static readonly NamedLook Ksp = new(KspTheme.Stock.Name, () => Ready), Themed = new(KspTheme.ZTheme.Name, () => Ready && ZThemeReady);
    private static readonly KspLooks<NamedLook> Looks = new(new("Ours", () => true), Ksp, Themed);
    private static bool? themed;
    private static bool ZThemeReady => themed ??= Needed.All(n => File.Exists(Path.Combine(KspTheme.ZTheme.In(Folder), n + ".png")));
    private static KspTheme Theme => Looks.Current == Themed ? KspTheme.ZTheme : KspTheme.Stock;

    /// <summary>One of KSP's looks is the one shown.</summary>
    internal static bool Chosen => Looks.Current == Ksp || Looks.Current == Themed;

    /// <summary>On to the next look, here and on every screen that has it.</summary>
    internal static void Turn() => Looks.Turn();
    internal static bool archives;
    internal static string selected = "";
    private static float scrollX, scrollY, zoom = 1, fontRatio = 1, partScroll, width, height;
    private static bool placed;
    private static double shownAt = -1;
    private static readonly byte[] SearchBuffer = new byte[64];
    private static string search = "";

    // The archives: the body picked, what each list is narrowed to, how the reports are ordered.
    private static string body = "";
    private static readonly string[] Narrowed = ["", "", ""];
    private static readonly float[] ListScroll = new float[5];
    private static int order;
    private static bool descending;

    /// <summary>Its pictures and the tree are installed and load.</summary>
    internal static bool Ready => !broken && (present ??= File.Exists(Path.Combine(Folder, "tree.json")) && Needed.All(n => File.Exists(Path.Combine(Folder, "ui", n + ".png"))));

    internal static void Draw(CampaignState state, CampaignContent content)
    {
        tree ??= Load();
        tip = null;
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        // Under the game's own menu bar, which stays in front of everything.
        (width, height) = (view.WorkSize.X / unit, view.WorkSize.Y / unit);
        Sheet.ToFront(ref shownAt);
        using var sheet = new Sheet("##TechKsp", view.WorkPos, view.WorkSize, unit);
        if (!sheet.Open) return;
        fontRatio = Sheet.FontRatio();
        var p = sheet.Paint;
        Paint.Face = Faces.KspNoto ?? Faces.Ksp;
        try
        {
            if (archives) Archives(p, state, content);
            else
            {
                // The panel behind everything, 10 under the top; what it holds 6 in, 24 down.
                p.Box(0, 10, width, height - 10, Paint.Rgb(0x434750));
                Grid(p, state, content, unit);
                Panel(p, state, content);
                Search(p, unit);
            }
            TopBar(p, state);
            DrawTip(p);
            PartTips.PartTip.Draw(p, width, height);
        }
        finally { Paint.Face = null; }
    }

    /// <summary>KSP's tree, where it was exported: where each node stands, its icon and its words. Null without it.</summary>
    internal static Dictionary<string, Place>? Layout => !broken && File.Exists(Path.Combine(Folder, "tree.json")) ? tree ??= Load() : null;

    /// <summary>A node's icon from KSP's, where exported.</summary>
    internal static ImageTexture? IconOf(string name) => ImageTexture.Of(Path.Combine(Folder, "icons", name + ".png"));

    private static Dictionary<string, Place> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Place>>(File.ReadAllText(Path.Combine(Folder, "tree.json"))) ?? []; }
        catch (Exception e)
        {
            Log.Error($"research tree layout not read: {e.Message}");
            broken = true;
            return [];
        }
    }

    // ---- The top bar ----

    private static void TopBar(Paint p, CampaignState state)
    {
        Nine(p, "mainBorder_top", 0, 0, width, 36.1f, 1, 0, 1, 0, White);
        Tab(p, "subj", "Technology", 0, 40, !archives, false);
        Tab(p, "arch", "Archives", 130, 45, archives, true);

        // The clock, 264.6 in, its plate reaching 9.8 above the screen.
        Nine(p, "UiElements_13", 264.6f, -9.8f, 164, 44, 7, 21, 9, 16, White);
        Mid(p, 264.6f + 82 - 0.8f, -9.8f + 22 + 0.1f, 12.9f, KspTheme.Colour(Theme.In(Folder), "METDisplayColorGreen", Clock), Date(Universe.GetElapsedSeconds()), 0.5f);
        // Ours: the science in hand (KSP shows it in a widget of its own), and the way back to our chart.
        Mid(p, 446, 17, 14, Blue, "Science: " + state.ScienceBalance.ToString("0.#", CultureInfo.InvariantCulture));
        // The next look: KSP's, then with ZTheme where it is installed, then ours.
        if (Looks.Other is { } next && Button(p, "look", next == "Ours" ? "Our look" : next, width - 56 - 96, 5, 96, 24)) Looks.Turn();

        // The exit: 48 by 48, its middle 22 in from the right and 17 down.
        bool clicked = p.Hit("exit", width - 46, -7, 48, 48);
        string look = ImGui.IsItemActive() ? "EditorButtons_exit_2" : ImGui.IsItemHovered() ? "EditorButtons_exit_1" : "EditorButtons_exit_0";
        if (ImGui.IsItemHovered()) tip = new("", "Leave Facility", Header);
        if (Get(look) is { } face)
        {
            float h = 48 * face.Height / face.Width;
            p.Image(face.Handle, width - 46, -7 + 48 - h, 48, h, White);
        }
        if (clicked) TechGraph.Visible = false;
    }

    private static void Tab(Paint p, string kind, string label, float x, float inset, bool on, bool toArchives)
    {
        bool clicked = p.Hit(kind, x, 0, 133, 35);
        bool over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        string state = on ? (down ? "normal" : over ? "over" : "active") : down ? "active" : over ? "over" : "normal";
        Image(p, $"RnD_maintab_{kind}_{state}", x, 0, 133, 35, White);
        Mid(p, x + inset, 17.5f, 16, on ? Paint.Rgb(0xFFFFFF, 0.706f) : Paint.Rgb(0x1E1E1E, 0.706f), label);
        if (clicked) archives = toArchives;
    }

    // ---- Technology: the grid ----

    // Open: an empty node (nothing to research here) whose requirements are met; it passes the tree on like a researched one.
    private enum Look { Researched, Researchable, Faded, Open }

    private static Look LookOf(CampaignState state, TechNode node) => CampaignRules.Status(state, CampaignRuntime.Content, node) switch
    {
        NodeStatus.Purchased => Look.Researched,
        NodeStatus.Open => Look.Open,
        NodeStatus.MissingPrerequisite => Look.Faded,
        _ => Look.Researchable
    };

    private static void Grid(Paint p, CampaignState state, CampaignContent content, float unit)
    {
        // The view: from the left edge to 331 from the right, from 24 down to 22.2 above the bottom.
        float vx = 0, vy = 24, vw = width - 331, vh = height - 46.2f;
        Nine(p, "panel4_5c626e_d_r124", vx, vy, vw, vh, 4, 4, 4, 4, Paint.Rgb(0xFFFFFF, 0.392f));
        if (tree is null || vw <= 0 || vh <= 0) return;

        // KSP opens on the start node, a third of the view left of its middle.
        if (!placed && tree.TryGetValue(content.TechNodes.Count > 0 ? content.TechNodes[0].Id : "", out var first))
        {
            (scrollX, scrollY) = (GridW + first.X + Node * first.Scale / 2 - vw / 6, GridH - first.Y + Node * first.Scale / 2 - vh / 2);
            placed = true;
        }
        ImGui.SetNextItemAllowOverlap();
        p.Hit("grid", vx, vy, vw, vh);
        if (ImGui.IsItemActive())
        {
            var moved = ImGui.GetIO().MouseDelta;
            (scrollX, scrollY) = (scrollX - moved.X / (unit * zoom), scrollY - moved.Y / (unit * zoom));
        }
        bool over = p.MouseX >= vx && p.MouseX < vx + vw && p.MouseY >= vy && p.MouseY < vy + vh;
        float wheel = over ? ImGui.GetIO().MouseWheel : 0;
        if (wheel != 0) Zoom(zoom + 0.05f * MathF.Sign(wheel), p.MouseX - vx, p.MouseY - vy);
        float mostX = MathF.Max(0, GridW - vw / zoom), mostY = MathF.Max(0, GridH - vh / zoom);

        // The bars along the bottom and the right, their corner, and the zoom keys over the grid's corner.
        float barBottom = height - 22;
        Bar(p, "barH", true, vx, barBottom, vw, 16, vw / zoom / GridW, mostX, ref scrollX);
        Bar(p, "barV", false, vx + vw, vy, 16, barBottom - vy, vh / zoom / GridH, mostY, ref scrollY);
        Image(p, "scroll_corner", width - 347, height - 38, 32, 32, White);
        (scrollX, scrollY) = (Math.Clamp(scrollX, 0, mostX), Math.Clamp(scrollY, 0, mostY));

        p.Clip(vx, vy, vw, vh);
        var g = new Paint(p.List, p.Pixel(vx, vy) - new float2(scrollX, scrollY) * (unit * zoom), unit * zoom, fontRatio);
        if (Get("RnD_grid") is { } tile)
        {
            // Tiled from the grid's bottom left corner, as a tiled image is.
            float size = tile.Width, startY = GridH - MathF.Ceiling((GridH - scrollY) / size) * size;
            for (float ty = startY; ty < scrollY + vh / zoom; ty += size)
                for (float tx = MathF.Floor(scrollX / size) * size; tx < scrollX + vw / zoom; tx += size)
                    g.Image(tile.Handle, tx, ty, size, size, White);
        }

        var looks = content.TechNodes.ToDictionary(n => n.Id, n => LookOf(state, n), StringComparer.Ordinal);
        float thick = 2 / zoom;
        // Lines first, under every node: green from a parent researched to a node within reach, grey otherwise.
        foreach (var node in content.TechNodes)
        {
            if (!tree.TryGetValue(node.Id, out var place)) continue;
            bool reach = looks[node.Id] != Look.Faded;
            float side = Node * place.Scale;
            var links = node.Prerequisites.Where(tree.ContainsKey)
                .Select(id => (Parent: tree[id], Link: place.Parents.FirstOrDefault(l => l.Id == id) ?? new Link(id, "RIGHT", "LEFT"))).ToList();
            // Ours: KSP brings every line of a side in at one or two points, their heads on each other. Here the lines
            // of a side share it evenly, in the order they come from, each head as wide as its share at most.
            foreach (var entering in links.GroupBy(l => l.Link.To))
            {
                bool flank = entering.Key is "LEFT" or "RIGHT";
                var ordered = (flank ? entering.OrderByDescending(l => l.Parent.Y) : entering.OrderBy(l => l.Parent.X)).ToList();
                float share = side / (ordered.Count + 1), half = MathF.Min(7 * place.Scale, share / 2 - 0.5f);
                for (int i = 0; i < ordered.Count; i++)
                {
                    var (parent, link) = ordered[i];
                    float at = share * (i + 1);
                    float2? entry = ordered.Count == 1 ? null : On(place, link.To, at);
                    uint colour = reach && looks.GetValueOrDefault(link.Id) is Look.Researched or Look.Open ? LineGreen : LineGrey;
                    var points = Route(parent, link.From, place, link.To, entry);
                    for (int j = 0; j + 1 < points.Count; j++)
                        g.List.AddLine(g.Pixel(GridW + points[j].X, GridH - points[j].Y), g.Pixel(GridW + points[j + 1].X, GridH - points[j + 1].Y), colour, MathF.Max(1, thick * g.Unit));
                    // The head, its point on the node's edge.
                    var tip = points[^1];
                    var (along, across) = link.To switch { "BOTTOM" => (new float2(0, -1), new float2(1, 0)), "TOP" => (new float2(0, 1), new float2(1, 0)), "RIGHT" => (new float2(1, 0), new float2(0, 1)), _ => (new float2(-1, 0), new float2(0, 1)) };
                    float2 back = tip + along * (13 * place.Scale), one = back + across * half, other = back - across * half;
                    g.List.AddTriangleFilled(g.Pixel(GridW + tip.X, GridH - tip.Y), g.Pixel(GridW + one.X, GridH - one.Y), g.Pixel(GridW + other.X, GridH - other.Y), colour);
                }
            }
        }
        string wanted = search.Trim();
        foreach (var node in content.TechNodes)
        {
            if (!tree.TryGetValue(node.Id, out var place)) continue;
            float x = GridW + place.X, y = GridH - place.Y, side = Node * place.Scale;
            if (x + side < scrollX || y + side < scrollY || x > scrollX + vw / zoom || y > scrollY + vh / zoom) continue;
            ImGui.PushID(node.Id);
            bool clicked = over && g.Hit("node", x, y, side, side);
            bool pointed = over && ImGui.IsItemHovered();
            ImGui.PopID();
            var look = looks[node.Id];
            bool found = wanted.Length > 0 && (node.Title.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                || node.Parts.Any(part => CampaignRuntime.PartName(part).Contains(wanted, StringComparison.OrdinalIgnoreCase)));
            NodeAt(g, node, place.Icon, look, x, y, place.Scale, node.Id == selected, found, look != Look.Researched && look != Look.Faded ? node.Parts.Distinct().Count() : 0);
            if (pointed) tip = new(node.Title, Caption(state, node), CaptionColour(state, node));
            if (clicked) (selected, partScroll) = (node.Id == selected ? "" : node.Id, 0);
        }
        p.Unclip();

        // The zoom: 33 wide, minus under the level under plus, 16 in from the grid's bottom right corner.
        float zx = width - 364, zy = height - 22;
        if (Key(p, "RnD_zoom_minus", zx, zy - 32, 33, 32, zoom > 0.6f)) Zoom(zoom - 0.05f, vw / 2, vh / 2);
        if (Key(p, "RnD_zoom_plus", zx, zy - 82, 33, 32, zoom < 1)) Zoom(zoom + 0.05f, vw / 2, vh / 2);
        Mid(p, zx + 16.5f, zy - 40.5f, 14, White, $"{zoom * 100:0}%", 0.5f);
    }

    /// <summary>Changes the zoom (0.6 to 1, as KSP), keeping the grid point at a place of the view where it is.</summary>
    private static void Zoom(float to, float atX, float atY)
    {
        to = Math.Clamp(MathF.Round(to * 20) / 20, 0.6f, 1);
        (scrollX, scrollY) = (scrollX + atX * (1 / zoom - 1 / to), scrollY + atY * (1 / zoom - 1 / to));
        zoom = to;
    }

    /// <summary>A node at a scale: its plate by state, its picture, the ring when picked, the count of parts to come.</summary>
    private static void NodeAt(Paint p, TechNode node, string icon, Look look, float x, float y, float s, bool picked, bool found, int parts)
    {
        float mid = Node * s / 2;
        Image(p, look switch { Look.Researched => "RnD_node_bg_green", Look.Researchable => "RnD_node_bg_gray", _ => "RnD_node_bg_faded" }, x, y, Node * s, Node * s, White);
        // Ours: an empty node is a ghost of itself, its picture faint, wherever it stands.
        float alpha = CampaignRuntime.Content.IsEmpty(node) ? 0.3f : look == Look.Faded ? 0.5f : 1;
        if (Icon(icon) is { } picture) p.Image(picture.Handle, x + mid - 34 * s, y + mid - 34 * s, 64 * s, 64 * s, Paint.Rgb(0xFFFFFF, alpha));
        if (found) Image(p, "RnD_NodeHighlighter", x + mid - 42.5f * s, y + mid - 42.5f * s, 79 * s, 79 * s, White);
        if (picked) Image(p, "RnD_node_selection", x + mid - 42.5f * s, y + mid - 42.5f * s, 79 * s, 79 * s, White);
        if (parts <= 0) return;
        Image(p, "RnD_node_circle", x - 14.5f * s, y - 15 * s, 29 * s, 30 * s, White);
        Mid(p, x - 2 * s, y - 3.5f * s, 18 * s, White, parts.ToString(CultureInfo.InvariantCulture), 0.5f);
    }

    /// <summary>What KSP's tip says under a node's name.</summary>
    private static string Caption(CampaignState state, TechNode node) => CampaignRules.Status(state, CampaignRuntime.Content, node) switch
    {
        NodeStatus.Purchased => "Researched",
        NodeStatus.Open => "Nothing to research yet\n\nOpen: what it leads to is in reach.",
        _ when CampaignRuntime.Content.IsEmpty(node) => "Nothing to research yet\n\n" + Unmet,
        NodeStatus.Available => Cost(node),
        NodeStatus.InsufficientScience => Cost(node) + "\n\n" + Poor,
        _ => Cost(node) + "\n\n" + Unmet
    };

    /// <summary>KSP's words under a node it cannot research yet: its prerequisites, its cost.</summary>
    private static string Unmet => KspWords.Of("#autoLOC_469975", "Earlier technology is needed first.").Trim();
    private static string Poor => KspWords.Of("#autoLOC_469963", "Not enough science for it yet.").Trim();

    /// <summary>The colours KSP writes that line in: its green once researched, the science blue for a cost in reach, orange otherwise.</summary>
    private static uint CaptionColour(CampaignState state, TechNode node) => CampaignRules.Status(state, CampaignRuntime.Content, node) switch
    {
        NodeStatus.Purchased => Paint.Rgb(0xB4D455),
        NodeStatus.Available => Blue,
        NodeStatus.Open => Soft,
        _ => Paint.Rgb(0xF97306)
    };

    private static string Cost(TechNode node) => node.ScienceCost.ToString("0.#", CultureInfo.InvariantCulture) + " Science";

    /// <summary>
    /// A line from a parent to a node, in the grid's own axes (up positive): square, out of one side near its middle and
    /// into another, or in at the entry given. Between two flanks it leaves, and comes in, 5 nearer the other's height.
    /// </summary>
    private static List<float2> Route(Place from, string side, Place to, string into, float2? entry = null)
    {
        float2 start = On(from, side, Node * from.Scale / 2 - 1), end = entry ?? On(to, into, Node * to.Scale / 2 - 1);
        bool level = side is "LEFT" or "RIGHT", enters = into is "LEFT" or "RIGHT";
        if (level != enters) return Rounded(start, level ? new(end.X, start.Y) : new(start.X, end.Y), end);
        float apart = level ? end.Y - start.Y : end.X - start.X;
        if (MathF.Abs(apart) < 1) return [start, end];
        if (level)
        {
            // A given entry too near the parent's height for a bend: straight across at the entry's height.
            if (entry is not null && MathF.Abs(apart) < 6) return [new(start.X, end.Y), end];
            start.Y += 5 * MathF.Sign(apart);
            if (entry is null) end.Y += 5 * MathF.Sign(start.Y - end.Y);
        }
        float2 half = (start + end) * 0.5f;
        return level ? Rounded(start, new(half.X, start.Y), new(half.X, end.Y), end) : Rounded(start, new(start.X, half.Y), new(end.X, half.Y), end);
    }

    /// <summary>The point of a node's side so far along it, from the left or from the top.</summary>
    private static float2 On(Place place, string side, float along) => side switch
    {
        "TOP" => new(place.X + along, place.Y),
        "BOTTOM" => new(place.X + along, place.Y - Node * place.Scale),
        "RIGHT" => new(place.X + Node * place.Scale, place.Y - along),
        _ => new(place.X, place.Y - along)
    };

    /// <summary>A way through square corners, each rounded in four points: one on either leg, 8.4 from the corner (3.6 on a leg under 6), and two between.</summary>
    private static List<float2> Rounded(params ReadOnlySpan<float2> way)
    {
        List<float2> points = [way[0]];
        for (int i = 1; i < way.Length - 1; i++)
        {
            float2 corner = way[i];
            var (back, before) = Leg(way[i - 1] - corner);
            var (on, after) = Leg(way[i + 1] - corner);
            float2 across = Leg(on - back).Way * 2.4f;
            points.AddRange([corner + back * before, corner + back * 6 + across, corner + on * 6 - across, corner + on * after]);
        }
        points.Add(way[^1]);
        return points;

        static (float2 Way, float Reach) Leg(float2 leg)
        {
            float length = MathF.Sqrt(leg.X * leg.X + leg.Y * leg.Y);
            return (length > 1e-5f ? leg * (1 / length) : default, 6 + 2.4f * MathF.Sign(length - 6));
        }
    }

    // ---- Technology: the node picked ----

    private static void Panel(Paint p, CampaignState state, CampaignContent content)
    {
        // 311 wide, 5 from the right; things inside stand at shares of its height, as KSP anchors them.
        float x = width - 316, y = 24, w = 311, h = height - 30, bottom = y + h;
        Nine(p, "panel4_5c626e_d_r124", x, y, w, h, 4, 4, 4, 4, White);
        var node = content.TechNodes.FirstOrDefault(n => n.Id == selected);
        if (node is null || tree is null || !tree.TryGetValue(node.Id, out var place))
        {
            selected = "";
            Mid(p, x + w / 2, y + h / 2 - 116.9f, 14, White, "Nothing selected", 0.5f);
            return;
        }
        var status = CampaignRules.Status(state, CampaignRuntime.Content, node);
        var look = LookOf(state, node);

        // The node at full size beside its name, over its description.
        float top = y + 39.8f, topH = 0.323389f * h - 10.3f, headH = 0.450494f * topH;
        NodeAt(p, node, place.Icon, look, x + 10, top, 1, false, false, 0);
        Paint.Face = Faces.KspNotoBold ?? Paint.Face;
        float ty = top + 3;
        foreach (string line in Wrap(node.Title, 16, w - 20 - 85.8f))
        {
            p.Text(x + 10 + 84.8f, ty, 16 * LineEm, Header, line);
            ty += 16 * LineEm;
        }
        Paint.Face = Faces.KspNoto ?? Faces.Ksp;
        p.Clip(x + 10, top + topH / 2 - 0.8f, w - 20, topH / 2 + 1);
        ty = top + topH / 2 - 0.8f;
        foreach (string line in Wrap(place.Description, 14, w - 20))
        {
            p.Text(x + 10, ty, 14 * LineEm, Soft, line);
            ty += 14 * LineEm;
        }
        p.Unclip();
        _ = headH;

        // The parts: a tab over a list of 50 by 50 plates, 3 apart.
        float listTop = bottom - (0.686278f * h - 46.35f), listBottom = bottom - (0.354111f * h - 17.65f), lx = x + 12.1f, lw = w - 24.2f;
        Nine(p, "tab_std_normal", lx, listTop, 180, 24, 5, 4, 26, 4, White);
        Mid(p, lx + 5, listTop + 12, 14, TabText, "Available Parts");
        float py = listTop + 24, ph = listBottom - py;
        Nine(p, "panel4_5c626e_d_r124", lx, py, lw - 16, ph, 4, 4, 4, 4, Paint.Rgb(0xFFFFFF, 0.392f));
        var parts = node.Parts.Distinct().ToList();
        int columns = Math.Max(1, (int)((lw - 16 - 4 - 4 + 3) / 53));
        float length = 4 + (parts.Count + columns - 1) / columns * 75 - 3, most = MathF.Max(0, length - (ph - 4));
        if (p.MouseX >= lx && p.MouseX < lx + lw && p.MouseY >= py && p.MouseY < py + ph) partScroll -= ImGui.GetIO().MouseWheel * 30;
        Bar(p, "barParts", false, lx + lw - 16, py, 16, ph, most > 0 ? (ph - 4) / length : 1, most, ref partScroll);
        partScroll = Math.Clamp(partScroll, 0, most);
        p.Clip(lx + 2, py + 2, lw - 20, ph - 4);
        string plate = status == NodeStatus.Purchased ? "RnD_part_unlocked_normal" : "RnD_part_available_normal";
        for (int i = 0; i < parts.Count; i++)
        {
            float px = lx + 4 + i % columns * 53, pty = py + 4 + i / columns * 75 - partScroll;
            if (pty + 50 < py || pty > py + ph) continue;
            ImGui.PushID(i);
            p.Hit("part", px, pty, 50, 50);
            bool over = ImGui.IsItemHovered();
            ImGui.PopID();
            Nine(p, over && status != NodeStatus.Purchased ? "RnD_part_available_over" : plate, px, pty, 50, 50, 4, 4, 4, 4, White);
            if (CampaignRuntime.FindPart(parts[i])?.Thumbnail is { } thumbnail)
                p.Image(thumbnail.GetOrCreateImGuiTexture(Program.LinearClampedSampler), px + 2, pty + 2, 46, 46, White);
            if (over) PartTips.PartTip.Show(parts[i], Theme.Name);
        }
        p.Unclip();

        // The key: 39 high, its middle 50.3 under 0.359667 of the height. None for a node out of reach or already ours.
        if (status is NodeStatus.Available or NodeStatus.InsufficientScience && state.Mode == CampaignMode.Campaign)
        {
            float by = bottom - (0.359667f * h - 50.3f) - 19.5f;
            bool clicked = p.Hit("research", lx, by, lw, 39);
            bool over = ImGui.IsItemHovered();
            Nine(p, "RnD_btn_research_" + (ImGui.IsItemActive() ? "down" : over ? "over" : "normal"), lx, by, lw, 39, 32, 1, 20, 6, White);
            Mid(p, lx + 32 + (lw - 59.2f) / 2, by + 19.5f - 2.5f, 16, White, $"Research [{Cost(node)}]", 0.5f);
            if (over && status == NodeStatus.InsufficientScience) tip = new("", Poor, Header);
            if (clicked && status == NodeStatus.Available) CampaignRuntime.Purchase(node.Id);
        }

        // What it requires: a caption over a row a parent, each a small node and its name.
        float capTop = bottom - (0.293f * h - 29.3f), rowTop = bottom - (0.251325f * h - 29.8f);
        p.Text(lx, capTop, 16 * LineEm, White, node.Prerequisites.Count switch { 0 => "Requires Nothing:", 1 => "Requires:", _ => node.AnyPrerequisite ? "Requires Any:" : "Requires All:" });
        foreach (string id in node.Prerequisites)
        {
            if (content.TechNodes.FirstOrDefault(n => n.Id == id) is not { } parent || !tree.TryGetValue(id, out var parentPlace)) continue;
            ImGui.PushID(id);
            bool clicked = p.Hit("requires", lx, rowTop, lw, 50);
            ImGui.PopID();
            NodeAt(p, parent, parentPlace.Icon, LookOf(state, parent), lx, rowTop, 0.6f, false, false, 0);
            p.Text(lx + 47.9f, rowTop + 1, 14 * LineEm, White, parent.Title);
            if (clicked) (selected, partScroll) = (id, 0);
            rowTop += 50;
        }
    }

    /// <summary>The search field over the panel: what is typed lights the nodes whose name or parts have it.</summary>
    private static void Search(Paint p, float unit)
    {
        float x = width - 310 + 39 + 8, y = 32.65f + 1;
        Nine(p, "gen_bg_textfield", x, y, 237, 20, 4, 4, 4, 4, White);
        ImGui.SetCursorScreenPos(p.Pixel(x + 4, y));
        ImGui.PushItemWidth((237 - 28) * unit);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0, 1 * unit));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, in ConsoleStyle.Transparent);
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), 14 * LineEm * unit / fontRatio);
        if (ImGui.InputTextWithHint("##RnDSearch", "Enter search...", SearchBuffer))
        {
            int end = Array.IndexOf(SearchBuffer, (byte)0);
            search = Encoding.UTF8.GetString(SearchBuffer, 0, end < 0 ? SearchBuffer.Length : end);
        }
        ImGui.PopFont();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
        ImGui.PopItemWidth();
        if (search.Length == 0) return;
        bool clicked = p.Hit("clear", x + 237 - 19.6f, y - 0.9f, 20, 20);
        Image(p, "vsd_button_close", x + 237 - 19.6f, y - 0.9f, 20.13f, 20, White);
        if (!clicked) return;
        Array.Clear(SearchBuffer);
        search = "";
    }

    // ---- Archives ----

    private sealed record Report(SubjectId Subject, string Name, double Data, double Science, double Worth);

    private static void Archives(Paint p, CampaignState state, CampaignContent content)
    {
        float top = 23, h = height - top, cx = width / 2;
        p.Box(0, top, width, h, Paint.Rgb(0x0C1120));
        p.Box(0, top, MathF.Max(0, width - 967.5f), h, Paint.Rgb(0x000000));

        var all = state.CreditedScience.Where(c => c.Value > 0).Select(c =>
        {
            var experiment = content.Experiment(c.Key.ExperimentId);
            double worth = content.SubjectValue(c.Key);
            return new Report(c.Key, KspWords.Subject(experiment, c.Key), experiment.DataMb * (worth > 0 ? Math.Min(1, c.Value / worth) : 1), c.Value, worth);
        }).ToList();
        // The bodies: 190 wide. Every one of the system as KSP lists them: the star and its planets a plate of 80, the
        // moons of the planet picked (or of the picked moon's planet) under it, smaller, on plates of 60.
        var bodies = Bodies();
        if (body.Length > 0 && !bodies.Exists(b => b.Id == body)) body = "";
        string open = bodies.FirstOrDefault(b => b.Id == body) is { Level: 2 } moon ? moon.Parent : body;
        var listed = bodies.Where(b => b.Level < 2 || b.Parent == open).ToList();
        float px = cx - 512, listLength = listed.Sum(b => b.Level < 2 ? 80f : 60f);
        p.Box(px, top, 190, h, Paint.Rgb(0x000000));
        float most = MathF.Max(0, listLength - h);
        if (Over(p, px, top, 190, h)) ListScroll[3] -= ImGui.GetIO().MouseWheel * 30;
        Bar(p, "barBodies", false, px + 174, top, 16, h, most > 0 ? h / listLength : 1, most, ref ListScroll[3]);
        p.Clip(px, top, 174, h);
        float by = top - ListScroll[3];
        foreach (var item in listed)
        {
            float rowH = item.Level < 2 ? 80 : 60, size = item.Level < 2 ? 1 : 0.5f;
            ImGui.PushID(item.Id);
            bool clicked = p.Hit("body", px, by, 174, rowH);
            ImGui.PopID();
            Nine(p, item.Id == body ? "RnD_bg_planets_over" : "RnD_bg_planets", px, by, 174, rowH, 1, 1, 1, 1, White);
            // No picture of the body here (KSP turns the body itself in this place): a plain disc stands for it.
            p.Dot(px + 40, by + rowH / 2, 26 * size, Paint.Rgb(0x3A404C));
            p.Dot(px + 40 - 5 * size, by + rowH / 2 - 5 * size, 19 * size, Paint.Rgb(0x596070));
            Mid(p, px + 104, by + rowH / 2, 14, White, item.Id);
            if (clicked) (body, Narrowed[0], Narrowed[1], Narrowed[2]) = (item.Id == body ? "" : item.Id, "", "", "");
            by += rowH;
        }
        p.Unclip();

        // The filters: 220 wide, three lists one over the other, each under its tab.
        float sx = cx - 322;
        Nine(p, "bg_middle", sx, top, 220, h, 1, 1, 1, 1, White);
        var here = all.Where(r => body.Length == 0 || r.Subject.BodyId == body).ToList();
        (string Title, Func<Report, string> Of)[] lists =
        [
            ("Experiments", r => content.Experiment(r.Subject.ExperimentId).Title),
            ("Situations", r => Sentence(r.Subject.Situation.Title())),
            ("Biomes", r => r.Subject.Biome.Length > 0 ? Situations.BiomeTitle(r.Subject.Biome) : "")
        ];
        float listH = (h - 29) / lists.Length;
        for (int i = 0; i < lists.Length; i++)
        {
            float ly = top + 24 + i * listH;
            Nine(p, "tab_std_normal", sx + 5, ly, 180, 24, 5, 4, 26, 4, White);
            Mid(p, sx + 10, ly + 12, 14, White, lists[i].Title);
            float bx = sx + 5, bodyY = ly + 23.95f, bw = 210 - 15, bh = listH - 23.7f;
            Nine(p, "panel4_5c626e_d_r124", bx, bodyY, bw, bh, 4, 4, 4, 4, Paint.Rgb(0xFFFFFF, 0.392f));
            var options = here.Select(lists[i].Of).Where(o => o.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();
            if (Narrowed[i].Length > 0 && !options.Contains(Narrowed[i])) Narrowed[i] = "";
            float lineH = 42, mostList = MathF.Max(0, options.Count * lineH - (bh - 4));
            if (Over(p, bx, bodyY, bw + 16, bh)) ListScroll[i] -= ImGui.GetIO().MouseWheel * 42;
            Bar(p, "barList" + i, false, bx + bw - 0.3f, bodyY, 16, bh, mostList > 0 ? (bh - 4) / (options.Count * lineH) : 1, mostList, ref ListScroll[i]);
            p.Clip(bx + 2, bodyY + 2, bw - 4, bh - 4);
            for (int j = 0; j < options.Count; j++)
            {
                float oy = bodyY + 2 + j * lineH - ListScroll[i];
                ImGui.PushID(i * 1000 + j);
                bool clicked = p.Hit("option", bx + 2, oy, bw - 4, lineH);
                ImGui.PopID();
                bool on = options[j] == Narrowed[i];
                // A plate an option: its name in yellow over how many reports it has.
                Nine(p, on ? "RnD_list_sort_item_true" : "RnD_list_sort_item_false", bx + 2, oy, bw - 4, lineH, 12, 2, 3, 2, White);
                int count = here.Count(r => lists[i].Of(r) == options[j]);
                Mid(p, bx + 2 + 11.5f, oy + 21 - 9.5f, 14, ReportName, options[j]);
                Mid(p, bx + 2 + 11.5f, oy + 21 + 10.4f, 14, White, count == 1 ? "1 report" : $"{count} reports");
                if (clicked) Narrowed[i] = on ? "" : options[j];
            }
            p.Unclip();
        }
        var shown = here.Where(r => Enumerable.Range(0, lists.Length).All(i => Narrowed[i].Length == 0 || lists[i].Of(r) == Narrowed[i])).ToList();

        // The instructor over the reports: 730 wide, the picture the upper 24.32% of the height.
        float ax = cx - 72, ay = top + 7, aw = 730, ah = h - 7, avatarH = 0.243199f * ah - 3.85f;
        Image(p, "RnD_instructor_bg", ax + 5, ay, aw - 5, avatarH, White);
        float textX = ax + 5 + 0.295312f * (aw - 5) + 9.35f, textW = ax + aw - 7.15f - textX;
        Paint.Face = Faces.KspNotoBold ?? Paint.Face;
        var (who, hello) = KspWords.Spoken("#autoLOC_7003302", "Archives:", "Welcome. Pick a body to see its reports.");
        p.Text(textX, ay + 14.45f, 14 * LineEm, Orange, who);
        Paint.Face = Faces.KspNoto ?? Faces.Ksp;
        string says = all.Count == 0 ? "The archives are empty. Bring back some science!" : body.Length == 0 ? hello
            : $"{body}: {shown.Sum(r => r.Science).ToString("0.#", CultureInfo.InvariantCulture)} science from {shown.Count} reports shown.";
        float sy = ay + 14.45f + 2 * 14 * LineEm;
        foreach (string line in Wrap(says, 14, textW))
        {
            p.Text(textX, sy, 14 * LineEm, White, line);
            sy += 14 * LineEm;
        }

        float ry = ay + avatarH + 3.85f, rh = ay + ah - ry;
        Nine(p, "RnD_panel_bg_corner", ax, ry, aw, rh, 0, 5, 5, 0, White);
        Mid(p, ax + 10, ry + 12, 16, White, $"{shown.Count} of {all.Count} science {(all.Count == 1 ? "report" : "reports")} shown.");

        // The headings the reports are ordered by: a click orders by one, another turns the order round.
        float hx = ax + 10, hw = aw - 15, hy = ry + 24;
        Nine(p, "panel4_sortingBorder", hx, hy, hw, 20, 3, 2, 2, 2, White);
        (string Label, float At)[] headings = [("Name", 0.071f * hw - 26), ("Data", 0.279818f * hw - 27), ("Value", 0.503455f * hw - 27), ("Science", 0.773182f * hw - 33)];
        for (int i = 0; i < headings.Length; i++)
        {
            float bx = hx + headings[i].At, sortY = hy + 1.7f;
            if (p.Hit("order" + i, bx, sortY, 100, 17)) (order, descending) = (i, order == i && !descending);
            if (order == i) Image(p, descending ? "toggleBtn_sort_down" : "toggleBtn_sort_up", bx + 2.4f - 6.5f, sortY - 0.5f, 13, 17, White);
            Mid(p, bx + 7, sortY + 8.25f, 12, White, headings[i].Label);
        }
        IEnumerable<Report> ordered = order switch
        {
            1 => shown.OrderBy(r => r.Data),
            2 => shown.OrderBy(r => r.Worth > 0 ? r.Science / r.Worth : 0),
            3 => shown.OrderBy(r => r.Science),
            _ => shown.OrderBy(r => r.Name, StringComparer.Ordinal)
        };
        var rows = (descending ? ordered.Reverse() : ordered).ToList();

        // The reports: 44 each. Name; data gathered; its value so far on a bar; the science it brought.
        float listX = hx, listY = hy + 20, listW = hw - 16, listHeight = ry + rh - 5 - listY;
        Nine(p, "panel4_5c626e_d_r124", listX, listY, listW, listHeight, 4, 4, 4, 4, Paint.Rgb(0xFFFFFF, 0.392f));
        float mostRows = MathF.Max(0, rows.Count * 44 - (listHeight - 4));
        if (Over(p, listX, listY, hw, listHeight)) ListScroll[4] -= ImGui.GetIO().MouseWheel * 44;
        Bar(p, "barReports", false, hx + hw - 16, listY, 16, listHeight, mostRows > 0 ? (listHeight - 4) / (rows.Count * 44) : 1, mostRows, ref ListScroll[4]);
        float ix = listX + 2, iw = listW - 4;
        p.Clip(ix, listY + 2, iw, listHeight - 4);
        for (int i = 0; i < rows.Count; i++)
        {
            float y = listY + 2 + i * 44 - ListScroll[4];
            if (y + 44 < listY || y > listY + listHeight) continue;
            var row = rows[i];
            ImGui.PushID(i);
            p.Hit("report", ix, y, iw, 44);
            bool over = ImGui.IsItemHovered();
            ImGui.PopID();
            Nine(p, over ? "vsd_widget_crew_bg" : "vsd_widget_crew_bg_trans", ix, y, iw, 44, 14, 6, 3, 6, White);
            p.Clip(ix + 16, y, 0.946667f * iw - 15.7f, 44);
            p.Text(ix + 16, y + 3, 14 * LineEm, ReportName, row.Name);
            p.Unclip();
            p.Text(ix + 16, y + 25, 12 * LineEm, White, FormattableString.Invariant($"Current Data Value: {Math.Max(0, row.Worth - row.Science):0.00}"));
            p.Text(ix + 0.870222f * iw - 79.4f, y + 25, 12 * LineEm, White, FormattableString.Invariant($"Science: {row.Science:0.00}"));
            float box = ix + iw / 2 - 5 - 112.5f;
            p.Text(box + 0.507f * 225 - 78.2f, y + 23, 12 * LineEm, White, "Value", 1);
            Nine(p, "vsd_slider_bg", box + 40.1f, y + 25, 184.9f, 11, 7, 2, 7, 2, White);
            float share = row.Worth > 0 ? (float)Math.Clamp(row.Science / row.Worth, 0, 1) : 0;
            if (share > 0) Nine(p, "vsd_slider_fill", box + 40.1f, y + 25, 184.9f * share, 11, 7, 2, 7, 2, White);
            if (!over) continue;
            Image(p, "RnD_reportitem_btn_over", ix + iw - 24, y, 24, 44, White);
            if (KspWords.Found(row.Subject) is { Length: > 0 } result) tip = new(row.Name, result, Paint.Rgb(0xFFFFFF, 0.502f));
        }
        p.Unclip();
    }

    private sealed record Body(string Id, string Parent, int Level);

    /// <summary>The system's bodies, the star first, each planet before its moons, in the order the game holds them.</summary>
    private static List<Body> Bodies()
    {
        var found = new List<Body>();
        if (Universe.CurrentSystem is not { } system) return found;
        var celestials = new List<Celestial>();
        for (int i = 0; i < system.Count; i++)
            if (system.GetIndex(i) is Celestial celestial) celestials.Add(celestial);
        void Add(Celestial celestial, string parent, int level)
        {
            found.Add(new Body(celestial.Id, parent, Math.Min(level, 2)));
            foreach (var child in celestial.Children) if (child is Celestial moon) Add(moon, celestial.Id, level + 1);
        }
        var moons = celestials.SelectMany(c => c.Children.AsSpan().ToArray().OfType<Celestial>()).ToHashSet();
        foreach (var root in celestials.Where(c => !moons.Contains(c))) Add(root, "", 0);
        return found;
    }

    // ---- KSP's tips ----

    /// <summary>What the pointer is on says this frame: under a title (a node, a report), or alone (KSP's plain tip).</summary>
    private sealed record Tip(string Title, string Text, uint Colour);
    private static Tip? tip;

    /// <summary>
    /// The tip, as on KSP's screens: the dark plate at 78%, 8 around the text
    /// (12 on the left under a title), bold yellow 14 for a title or a plain tip, the text under a title 240 wide at
    /// least. It stands over the pointer, a tenth of its height clear of it, and stays on the screen.
    /// </summary>
    private static void DrawTip(Paint p)
    {
        if (tip is not { } t) return;
        bool titled = t.Title.Length > 0;
        float left = titled ? 12 : 8, room = titled ? 240 : 400, line = 14 * LineEm;
        var regular = Faces.KspNoto ?? Faces.Ksp;
        var bold = Faces.KspNotoBold ?? regular;
        List<string> Lines(string text) => text.Split('\n').SelectMany(part => part.Length == 0 ? [""] : Wrap(part, 14, room)).ToList();
        Paint.Face = bold;
        var head = Lines(titled ? t.Title : t.Text);
        float widest = head.Count == 0 ? 0 : head.Max(l => Measure(14, l));
        Paint.Face = regular;
        var body = titled ? Lines(t.Text) : [];
        float w = left + 8 + (titled ? room : widest), h = 16 + (head.Count + body.Count) * line;
        float mx = p.MouseX, my = p.MouseY;
        float x = Math.Clamp(mx - w / 2, 0, MathF.Max(0, width - w)), y = my - 0.1f * h - h;
        if (y < 0) y = MathF.Min(my + 24, height - h);
        Nine(p, "tooltip_bg", x, y, w, h, 10, 10, 10, 10, Paint.Rgb(0xFFFFFF, 0.784f));
        float at = y + 8;
        Paint.Face = bold;
        foreach (string l in head)
        {
            p.Text(x + left, at, line, Header, l);
            at += line;
        }
        Paint.Face = regular;
        foreach (string l in body)
        {
            if (l.Length > 0) p.Text(x + left, at, line, t.Colour, l);
            at += line;
        }
    }

    // ---- Helpers ----

    private static string Sentence(string text) => text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text[1..];

    private static bool Over(Paint p, float x, float y, float w, float h) => p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;

    private static void Bar(Paint p, string id, bool along, float x, float y, float w, float h, float share, float most, ref float scroll) =>
        KspWidgets.Scrollbar(p, name => Get(name) is { } picture ? (picture.Handle, picture.Width, picture.Height) : null, id, along, x, y, w, h, share, most, ref scroll);

    /// <summary>A key with a picture a state: name_normal, _over, _down, _disabled. True when clicked.</summary>
    private static bool Key(Paint p, string name, float x, float y, float w, float h, bool usable)
    {
        bool clicked = p.Hit(name, x, y, w, h) && usable;
        Image(p, name + (!usable ? "_disabled" : ImGui.IsItemActive() ? "_down" : ImGui.IsItemHovered() ? "_over" : "_normal"), x, y, w, h, White);
        return clicked;
    }

    /// <summary>A plain button of ours, dressed as KSP's panels are.</summary>
    private static bool Button(Paint p, string id, string label, float x, float y, float w, float h)
    {
        bool clicked = p.Hit(id, x, y, w, h);
        Nine(p, "panel4_5c626e_d_r124", x, y, w, h, 4, 4, 4, 4, Paint.Rgb(0xFFFFFF, ImGui.IsItemHovered() ? 1 : 0.7f));
        Mid(p, x + w / 2, y + h / 2, 12, ButtonText, label, 0.5f);
        return clicked;
    }

    private static void Image(Paint p, string name, float x, float y, float w, float h, uint tint)
    {
        if (Get(name) is { } picture) p.Image(picture.Handle, x, y, w, h, tint);
    }

    private static void Nine(Paint p, string name, float x, float y, float w, float h, float left, float top, float right, float bottom, uint tint)
    {
        if (Get(name) is { } picture) p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, left, top, right, bottom, tint);
    }

    /// <summary>One of the screen's pictures, put on the GPU the first time it is drawn and kept.</summary>
    private static ImageTexture? Get(string name) => ImageTexture.Of(Path.Combine(Theme.In(Folder), name + ".png"));

    /// <summary>A node's picture; KSP's plain one for a node that names none there is.</summary>
    private static ImageTexture? Icon(string name) => ImageTexture.Of(Path.Combine(Folder, "icons", name + ".png")) ?? Get("RDicon_generic");
}
