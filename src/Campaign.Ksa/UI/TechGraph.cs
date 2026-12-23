using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using KSA;
using static Campaign.Ksa.UI.OurUi;

namespace Campaign.Ksa.UI;

/// <summary>
/// Research in the mod's own look. What it is for: spend science on parts. So the questions it answers are what can be
/// bought now, what a technology gives, and what it takes to reach one further on. The tree stands as KSP lays it out,
/// left to right (by level when KSP's was not exported), each node saying at a glance whether it is researched, can
/// be, is short of science or is out of reach. Picking one lights the way to it and its price in all; the panel beside
/// shows its parts and the one key, Research. A search finds a technology by its name or the name of a part it gives.
/// </summary>
internal static class TechGraph
{
    private const float Side = 44, PanelWidth = 500, Pitch = 190, Row = 60;

    /// <param name="X">Its top-left corner on the tree, in tree units.</param>
    private sealed record Spot(TechNode Node, float X, float Y, string Icon, string Description);

    internal static bool Visible;
    private static CampaignContent? laidOut;
    private static List<Spot> spots = [];
    private static Dictionary<string, Spot> byId = [];
    private static float minX, minY, maxX, maxY;
    private static string picked = "";
    private static float2 camera, dragFrom;
    private static float zoom = 1, partsAt, readyAt;
    private static bool placed;
    private static double shownAt = -1;
    private static readonly ImInputString Find = new(64);

    /// <summary>Picks a node, and brings the view to it when the screen next opens.</summary>
    internal static void Pick(string id) => (picked, placed) = (id, false);

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        VesselPanel.Tick();
        var content = CampaignRuntime.Content;
        // The KSP look, where it is installed and is the one chosen.
        if (TechKspSkin.Chosen && TechKspSkin.Ready)
        {
            TechKspSkin.Draw(state, content);
            return;
        }
        if (!ReferenceEquals(content, laidOut)) LayOut(content);

        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        Sheet.ToFront(ref shownAt);
        using var sheet = new Sheet("##TechGraph", view.WorkPos, view.WorkSize, unit);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        float width = view.WorkSize.X / unit, height = view.WorkSize.Y / unit;
        p.Hit("block", 0, 0, width, height, ImGuiMouseCursor.Arrow);
        using var figures = new Figures();
        var researched = content.Researched(state.UnlockedNodes);
        int have = content.TechNodes.Count(n => researched.Contains(n.Id) && !content.IsEmpty(n));
        int all = content.TechNodes.Count(n => !content.IsEmpty(n));
        var (x, y, w, h) = Screen(p, width, height, width, height, ResearchHue, "Research and Development",
            $"{have} of {all} technologies researched", Money.Of(state), TechKspSkin.Ready ? "KSP" : null, TechKspSkin.Turn, () => Visible = false, true);
        float chartW = w - PanelWidth;
        Chart(p, state, content, x, y, chartW, h, unit);
        p.Line(x + chartW, y, x + chartW, y + h, Rule, 1);
        Panel(p, state, content, x + chartW + Gap, y + Gap, PanelWidth - 2 * Gap, h - 2 * Gap);
        PartTips.PartTip.Draw(p, width, height);
    }

    // ---- Where everything goes ----

    /// <summary>KSP's tree where it was exported; else a column a level, each node as near as it can be to what it grows from.</summary>
    private static void LayOut(CampaignContent content)
    {
        laidOut = content;
        placed = false;
        spots = [];
        var tree = TechKspSkin.Layout;
        if (tree is { Count: > 0 })
            foreach (var node in content.TechNodes)
                if (tree.TryGetValue(node.Id, out var place)) spots.Add(new(node, place.X, -place.Y, place.Icon, place.Description));
        if (spots.Count == 0)
        {
            double[] costs = [0, 5, 20, 45, 90, 160, 300, 550, 1000];
            int Level(TechNode node) => Array.FindIndex(costs, c => node.ScienceCost <= c) is var i and >= 0 ? i : costs.Length;
            var rows = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var column in content.TechNodes.GroupBy(Level).OrderBy(g => g.Key))
            {
                var nodes = column.OrderBy(n => n.Prerequisites.Where(rows.ContainsKey).Select(id => rows[id]).DefaultIfEmpty(0).Average())
                    .ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
                for (int i = 0; i < nodes.Count; i++)
                {
                    float row = (i - (nodes.Count - 1) / 2f) * Row;
                    rows[nodes[i].Id] = row;
                    spots.Add(new(nodes[i], column.Key * Pitch, row, "", ""));
                }
            }
        }
        byId = spots.ToDictionary(s => s.Node.Id, StringComparer.Ordinal);
        (minX, minY, maxX, maxY) = (spots.Min(s => s.X), spots.Min(s => s.Y), spots.Max(s => s.X) + Side, spots.Max(s => s.Y) + Side);
    }

    // ---- The tree ----

    private enum State { Done, Ready, Short, Out, Open, Passed }

    private static State StateOf(CampaignState state, CampaignContent content, TechNode node) => CampaignRules.Status(state, content, node) switch
    {
        NodeStatus.Purchased => State.Done,
        NodeStatus.Available => State.Ready,
        NodeStatus.InsufficientScience => State.Short,
        NodeStatus.Open => State.Passed,
        _ => content.IsEmpty(node) ? State.Open : State.Out,
    };

    private static uint Colour(State state) => state switch
    {
        State.Done or State.Passed => ResearchHue,
        State.Ready => Good,
        State.Short => Warn,
        _ => Muted,
    };

    private static void Chart(Paint p, CampaignState state, CampaignContent content, float x, float y, float w, float full, float unit)
    {
        const float strip = 60;
        float h = full - strip;
        var states = content.TechNodes.ToDictionary(n => n.Id, n => StateOf(state, content, n), StringComparer.Ordinal);
        float fit = MathF.Min(w / (maxX - minX + 160), h / (maxY - minY + 160));
        if (!placed)
        {
            // Open on what can be researched now, near enough to read; all of it when it fits.
            zoom = MathF.Max(fit, MathF.Min(1, 0.9f));
            var frontier = spots.Where(s => states[s.Node.Id] is State.Ready or State.Short).ToList();
            camera = zoom <= fit + 0.01f || frontier.Count == 0
                ? new float2((minX + maxX) / 2, (minY + maxY) / 2)
                : new float2(frontier.Average(s => s.X) + Side / 2, frontier.Average(s => s.Y) + Side / 2);
            if (byId.TryGetValue(picked, out var opening)) camera = new float2(opening.X + Side / 2, opening.Y + Side / 2);
            placed = true;
        }

        // Moving about: drag the ground, wheel to come closer to what is under the pointer.
        ImGui.SetNextItemAllowOverlap();
        p.Hit("ground", x, y, w, h);
        if (ImGui.IsItemActivated()) dragFrom = camera;
        if (ImGui.IsItemActive()) camera = dragFrom - ImGui.GetMouseDragDelta(ImGuiMouseButton.Left, 0) / (unit * zoom);
        bool over = p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;
        float midX = x + w / 2, midY = y + h / 2;
        void ZoomTo(float to, float2 pointer)
        {
            var under = camera + pointer / zoom;
            zoom = Math.Clamp(to, MathF.Min(fit, 0.5f), 2.2f);
            camera = under - pointer / zoom;
        }
        float wheel = over ? ImGui.GetIO().MouseWheel : 0;
        if (wheel != 0) ZoomTo(zoom * MathF.Pow(1.15f, wheel), new float2(p.MouseX - midX, p.MouseY - midY));
        camera = new float2(Math.Clamp(camera.X, minX, maxX), Math.Clamp(camera.Y, minY, maxY));

        // What it takes to reach the node picked: every node on the way not yet researched.
        var way = byId.TryGetValue(picked, out var chosen) ? Way(state, content, chosen.Node) : [];
        string wanted = Find.ToString().Trim();
        var found = wanted.Length == 0 ? null : spots.Where(s => Matches(s.Node, wanted)).Select(s => s.Node.Id).ToHashSet(StringComparer.Ordinal);

        p.Clip(x, y, w, h);
        var g = new Paint(p.List, p.Pixel(midX, midY) - camera * (unit * zoom), unit * zoom, Sheet.FontRatio());
        float thick = MathF.Max(1.2f, 2 / zoom);
        // The lines first, under the nodes: from the right of what is required to the left of what requires it.
        foreach (var spot in spots)
            foreach (string id in spot.Node.Prerequisites)
            {
                if (!byId.TryGetValue(id, out var from)) continue;
                bool lit = picked.Length > 0 && (way.Contains(spot.Node.Id) || spot.Node.Id == picked) && (way.Contains(id) || states[id] is State.Done or State.Passed);
                var (a, b) = (states[id], states[spot.Node.Id]);
                uint colour = lit ? Text
                    : a is State.Done or State.Passed && b is State.Done or State.Passed ? Paint.Fade(ResearchHue, 0.55f)
                    : a is State.Done or State.Passed ? Paint.Fade(Sub, 0.6f)
                    : Paint.Fade(Rule, 0.9f);
                if (found != null && !lit) colour = Paint.Fade(Rule, 0.5f);
                float x1 = from.X + Side, y1 = from.Y + Side / 2, x2 = spot.X, y2 = spot.Y + Side / 2;
                if (x2 - x1 < 20) g.Line(from.X + Side / 2, from.Y + Side / 2, spot.X + Side / 2, spot.Y + Side / 2, colour, lit ? thick * 1.6f : thick);
                else
                {
                    float bend = x2 - 24;
                    g.Line(x1, y1, bend, y1, colour, lit ? thick * 1.6f : thick);
                    g.Line(bend, y1, bend, y2, colour, lit ? thick * 1.6f : thick);
                    g.Line(bend, y2, x2, y2, colour, lit ? thick * 1.6f : thick);
                }
            }

        Spot? pointed = null;
        foreach (var spot in spots)
        {
            float sx = midX + (spot.X - camera.X) * zoom, sy = midY + (spot.Y - camera.Y) * zoom;
            if (sx + Side * zoom < x || sy + Side * zoom < y || sx > x + w || sy > y + h) continue;
            var node = spot.Node;
            var look = states[node.Id];
            bool hit = g.Hit("node" + node.Id, spot.X - 4, spot.Y - 4, Side + 8, Side + 8) && over;
            bool hot = over && ImGui.IsItemHovered();
            if (hit) (picked, partsAt) = (picked == node.Id ? "" : node.Id, 0);
            if (hot) pointed = spot;
            Node(g, spot, look, picked == node.Id, hot, way.Contains(node.Id), found == null || found.Contains(node.Id), found?.Contains(node.Id) == true, zoom);
        }
        p.Unclip();

        // The keys over the tree's corners: the search, the legend, the zoom.
        Search(p, "##techfind", x + Gap, y + Gap, 340, Find, "Find a technology or a part");
        if (found != null) Write(p, x + Gap + 356, y + Gap + 9, 15, found.Count > 0 ? Reputation : Bad, found.Count switch { 0 => "Nothing found", 1 => "1 found", var n => $"{n} found" });
        p.Line(x, y + h, x + w, y + h, Rule, 1);
        float lx = x + Gap, ly = y + h + 19;
        foreach (var (word, look) in new[] { ("Researched", State.Done), ("Can research", State.Ready), ("Not enough science", State.Short), ("Out of reach", State.Out) })
        {
            p.Box(lx, ly + 2, 16, 16, look == State.Done ? Paint.Fade(ResearchHue, 0.38f) : Raised, 3);
            p.Frame(lx, ly + 2, 16, 16, Colour(look), 3, look == State.Out ? 1 : 1.5f);
            lx += 24 + Write(p, lx + 24, ly, 15, Sub, word) + 22;
        }
        float kx = x + w - Gap - 40, ky = y + h + 10;
        if (IconButton(p, "fit", kx, ky, Icon.Fit, "See the whole tree")) (camera, zoom) = (new float2((minX + maxX) / 2, (minY + maxY) / 2), fit);
        if (IconButton(p, "zoomin", kx - 46, ky, Icon.Plus, "Closer", zoom < 2.2f)) ZoomTo(zoom * 1.25f, default);
        if (IconButton(p, "zoomout", kx - 92, ky, Icon.Minus, "Further", zoom > MathF.Min(fit, 0.5f))) ZoomTo(zoom / 1.25f, default);

        // The node pointed at, named over it.
        if (pointed is { } tip)
        {
            float sx = midX + (tip.X + Side / 2 - camera.X) * zoom, sy = midY + (tip.Y - camera.Y) * zoom;
            var look = states[tip.Node.Id];
            string line = Line(state, tip.Node, look);
            float tw = MathF.Max(Measure(p, 16, tip.Node.Title, true), Measure(p, 14, line)) + 28;
            float tx = Math.Clamp(sx - tw / 2, x + 4, x + w - tw - 4), ty = sy - 70;
            p.Shadow(tx, ty, tw, 58, 4, 12, 0.5f);
            p.Box(tx, ty, tw, 58, Raised, 4);
            p.Frame(tx, ty, tw, 58, Rule, 4);
            Write(p, tx + 14, ty + 8, 16, Text, tip.Node.Title, bold: true);
            Write(p, tx + 14, ty + 32, 14, Colour(look), line);
        }
    }

    /// <summary>A node: its picture, framed by how far it is (filled when researched), its price under it when it can be had.</summary>
    private static void Node(Paint g, Spot spot, State look, bool chosen, bool hot, bool onWay, bool shown, bool found, float zoom)
    {
        float x = spot.X, y = spot.Y;
        uint colour = Colour(look);
        float dim = shown ? 1 : 0.3f;
        if (look is State.Open or State.Passed)
        {
            // Nothing to research: a joint the lines run through, lit once open.
            g.Dot(x + Side / 2, y + Side / 2, 7, Paint.Fade(look == State.Passed ? ResearchHue : Rule, dim));
            if (chosen || hot) g.Ring(x + Side / 2, y + Side / 2, 12, Text, 2);
            return;
        }
        if (chosen) g.Box(x - 5, y - 5, Side + 10, Side + 10, Paint.Fade(Text, 0.9f), 8);
        else if (found) g.Box(x - 4, y - 4, Side + 8, Side + 8, Reputation, 8);
        else if (onWay) g.Box(x - 3, y - 3, Side + 6, Side + 6, Paint.Fade(Text, 0.55f), 7);
        g.Box(x, y, Side, Side, look == State.Done ? Paint.Fade(ResearchHue, hot ? 0.5f : 0.38f) : hot ? Hover : Raised, 5);
        g.Frame(x, y, Side, Side, Paint.Fade(colour, (look == State.Out ? 0.45f : 1) * dim), 5, look == State.Out ? 1 : 2);
        var icon = spot.Icon.Length > 0 ? TechKspSkin.IconOf(spot.Icon) : null;
        float alpha = (look == State.Out ? 0.35f : 1) * dim;
        if (icon != null) g.Image(icon.Handle, x + 5, y + 5, Side - 10, Side - 10, Paint.Rgb(0xFFFFFF, alpha));
        else if (spot.Node.Parts.Count > 0 && CampaignRuntime.FindPart(spot.Node.Parts[0])?.Thumbnail is { } thumbnail)
            g.Image(thumbnail.GetOrCreateImGuiTexture(Program.LinearClampedSampler), x + 3, y + 3, Side - 6, Side - 6, Paint.Rgb(0xFFFFFF, alpha));
        if (look == State.Done)
        {
            g.Dot(x + Side - 2, y + 2, 8, ResearchHue);
            Mark(g, Icon.Check, x + Side - 8, y - 4, 12, Paint.Rgb(0x0C1118));
        }
        else if (look is State.Ready or State.Short && zoom > 0.45f)
        {
            string cost = $"{spot.Node.ScienceCost:0.#}";
            float cw = Measure(g, 12, cost, true) + 12;
            g.Box(x + (Side - cw) / 2, y + Side - 8, cw, 17, colour, 8);
            Write(g, x + Side / 2, y + Side - 8, 12, Paint.Rgb(0x0C1118), cost, 0.5f, true);
        }
    }

    /// <summary>A node's state in words.</summary>
    private static string Line(CampaignState state, TechNode node, State look) => look switch
    {
        State.Done => "Researched",
        State.Passed or State.Open => "Nothing to research: open once what it requires is",
        State.Ready => $"Can be researched for {node.ScienceCost:0.#} science",
        State.Short => $"{node.ScienceCost:0.#} science; {node.ScienceCost - state.ScienceBalance:0.#} short",
        _ => $"{node.ScienceCost:0.#} science, once what it requires is researched",
    };

    private static bool Matches(TechNode node, string wanted) =>
        node.Title.Contains(wanted, StringComparison.OrdinalIgnoreCase)
        || node.Parts.Any(id => CampaignRuntime.PartName(id).Contains(wanted, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What is left to research before a node and the node itself: what it requires not yet researched, and what that
    /// requires in turn; of a node that needs any one of its requirements, the way that costs the least.
    /// </summary>
    private static HashSet<string> Way(CampaignState state, CampaignContent content, TechNode node)
    {
        var researched = content.Researched(state.UnlockedNodes);
        var known = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> Of(TechNode n, int depth)
        {
            if (researched.Contains(n.Id) || depth > 64) return [];
            if (known.TryGetValue(n.Id, out var done)) return done;
            var left = new HashSet<string>(StringComparer.Ordinal) { n.Id };
            var each = n.Prerequisites.Where(id => content.TryNode(id, out _)).Select(id => Of(content.Node(id), depth + 1)).ToList();
            if (n.AnyPrerequisite && each.Count > 0) left.UnionWith(each.MinBy(set => set.Sum(id => content.Node(id).ScienceCost))!);
            else foreach (var set in each) left.UnionWith(set);
            return known[n.Id] = left;
        }
        return Of(node, 0);
    }

    // ---- The panel ----

    private static void Panel(Paint p, CampaignState state, CampaignContent content, float x, float y, float w, float h)
    {
        if (!byId.TryGetValue(picked, out var spot))
        {
            Overview(p, state, content, x, y, w, h);
            return;
        }
        var node = spot.Node;
        var look = StateOf(state, content, node);
        uint colour = Colour(look);
        bool sandbox = state.Mode == CampaignMode.Sandbox;

        // What it is.
        Inset(p, x, y, 84, 84);
        var icon = spot.Icon.Length > 0 ? TechKspSkin.IconOf(spot.Icon) : null;
        if (icon != null) p.Image(icon.Handle, x + 10, y + 10, 64, 64, 0xFFFFFFFF);
        if (IconButton(p, "unpick", x + w - 36, y - 4, Icon.Close, "Back to the overview", size: 36)) picked = "";
        float at = y;
        foreach (string line in Wrap(p, 22, node.Title, w - 100 - 40).Take(2))
        {
            Write(p, x + 100, at, 22, Text, line, bold: true);
            at += 30;
        }
        Write(p, x + 100, MathF.Max(at + 4, y + 58), 15, colour, Line(state, node, look));
        at = y + 104;
        if (spot.Description.Length > 0) at += Paragraph(p, x, at, w, 15, Sub, spot.Description) + 14;

        // The one act.
        var way = Way(state, content, node);
        double wayCost = way.Sum(id => content.Node(id).ScienceCost);
        if (!sandbox && look is State.Ready or State.Short or State.Out)
        {
            string why = look switch
            {
                State.Short => $"{node.ScienceCost - state.ScienceBalance:0.#} science short.",
                State.Out => "Research what it requires first.",
                _ => "",
            };
            if (Button(p, "research", x, at, w, $"Research for {node.ScienceCost:0.#}", OurUi.Role.Main, look == State.Ready, Icon.Science, ResearchHue, why, 48))
                CampaignRuntime.Purchase(node.Id);
            at += 60;
            if (look == State.Out)
            {
                Mark(p, Icon.Lock, x, at + 2, 16, Warn);
                Paragraph(p, x + 26, at, w - 26, 15, Text, $"{way.Count - 1} more to research before it: {wayCost:0.#} science in all, this one included. The way is lit on the tree.");
                at += 50;
            }
        }
        else if (sandbox)
        {
            Write(p, x, at, 15, Muted, "Sandbox: every technology is open.");
            at += 30;
        }

        // What it requires.
        if (node.Prerequisites.Count > 0)
        {
            at += 6;
            Label(p, x, at, node.Prerequisites.Count == 1 ? "Requires" : node.AnyPrerequisite ? "Requires any one of" : "Requires all of");
            at += 26;
            var researched = content.Researched(state.UnlockedNodes);
            foreach (string id in node.Prerequisites.Where(id => content.TryNode(id, out _)))
            {
                bool met = researched.Contains(id);
                var (click, _) = Row(p, "req" + id, x, at, w, 34, false, ResearchHue);
                if (click) (picked, partsAt) = (id, 0);
                Mark(p, met ? Icon.Check : Icon.Lock, x + 10, at + 9, 16, met ? ResearchHue : Muted);
                Write(p, x + 36, at + 7, 15, met ? Text : Sub, Fit(p, 15, content.Node(id).Title, w - 50));
                at += 38;
            }
        }

        // What it gives: the parts as the game pictures them, named under each.
        var parts = node.Parts.Distinct().ToList();
        var extras = content.SetupGroups.SelectMany(g => g.Setups).Where(s => s.Node == node.Id)
            .Select(s => content.Experiment(s.ExperimentId).Title)
            .Concat(content.Equipment.Where(e => e.Slots?.Upgrades?.Any(u => u.Node == node.Id) == true)
                .Select(e => "Extra slot on " + CampaignRuntime.PartName(e.PartId)))
            .Concat(CampaignWindow.DriveUpgrades(content, node.Id))
            .Distinct().ToArray();
        at += 10;
        Label(p, x, at, "Gives", parts.Count == 1 ? "1 part" : $"{parts.Count} parts");
        at += 28;
        float bottom = y + h - (extras.Length > 0 ? 34 + Math.Min(extras.Length, 4) * 24 : 0);
        const float tile = 146, gap = 8;
        int columns = Math.Max(1, (int)((w + gap) / (tile + gap)));
        float tileW = (w - (columns - 1) * gap - 12) / columns, tileH = tileW + 26;
        bool mine = look is State.Done || sandbox;
        int rows = (parts.Count + columns - 1) / columns;
        Scroll(p, "parts", ref partsAt, x, at, w, bottom - at, rows * (tileH + gap));
        for (int i = 0; i < parts.Count; i++)
        {
            float tx = x + i % columns * (tileW + gap), ty = at + i / columns * (tileH + gap) - partsAt;
            if (ty + tileH < at || ty > bottom) continue;
            bool hot = p.Over("part" + i, tx, ty, tileW, tileH);
            p.Box(tx, ty, tileW, tileH, hot ? Hover : Raised, 4);
            if (CampaignRuntime.FindPart(parts[i])?.Thumbnail is { } thumbnail)
                p.Image(thumbnail.GetOrCreateImGuiTexture(Program.LinearClampedSampler), tx + 8, ty + 6, tileW - 16, tileW - 16, Paint.Rgb(0xFFFFFF, mine || hot ? 1 : 0.7f));
            Write(p, tx + tileW / 2, ty + tileW - 6, 13, hot ? Text : Sub, Fit(p, 13, Title(parts[i]), tileW - 12), 0.5f);
            if (hot) PartTips.PartTip.Show(parts[i], "Ours");
        }
        p.Unclip();
        if (parts.Count == 0) Write(p, x, at, 15, Muted, "No parts.");
        if (extras.Length > 0)
        {
            float ey = bottom + 10;
            Label(p, x, ey, "Also opens");
            foreach (string extra in extras.Take(4))
            {
                ey += 24;
                Write(p, x, ey, 15, Science, Fit(p, 15, extra, w));
            }
        }
    }

    /// <summary>Nothing picked: what can be researched now, cheapest first, and how far each field has come.</summary>
    private static void Overview(Paint p, CampaignState state, CampaignContent content, float x, float y, float w, float h)
    {
        Write(p, x, y, 22, Text, "Pick a technology", bold: true);
        Paragraph(p, x, y + 34, w, 15, Sub, "Its parts and what it takes show here. Drag the tree to move it, the wheel to come closer.");
        float at = y + 100;
        var open = spots.Select(s => (Spot: s, Look: StateOf(state, content, s.Node)))
            .Where(s => s.Look is State.Ready or State.Short).OrderBy(s => s.Spot.Node.ScienceCost).ThenBy(s => s.Spot.Node.Title).ToList();
        Label(p, x, at, "Can be researched next", $"{open.Count}");
        at += 28;
        if (open.Count == 0)
        {
            Write(p, x, at, 15, Muted, state.Mode == CampaignMode.Sandbox ? "Sandbox: every technology is open." : "Everything within reach is researched.");
            return;
        }
        Scroll(p, "ready", ref readyAt, x, at, w, y + h - at, open.Count * 58);
        for (int i = 0; i < open.Count; i++)
        {
            float ry = at + i * 58 - readyAt;
            if (ry + 52 < at || ry > y + h) continue;
            var (spot, look) = open[i];
            var (click, _) = Row(p, "next" + i, x, ry, w - 12, 52, false, ResearchHue);
            if (click)
            {
                (picked, partsAt) = (spot.Node.Id, 0);
                camera = new float2(spot.X + Side / 2, spot.Y + Side / 2);
            }
            var icon = spot.Icon.Length > 0 ? TechKspSkin.IconOf(spot.Icon) : null;
            if (icon != null) p.Image(icon.Handle, x + 10, ry + 8, 36, 36, 0xFFFFFFFF);
            string cost = $"{spot.Node.ScienceCost:0.#}";
            float cw = Measure(p, 16, cost, true) + 26;
            Write(p, x + 58, ry + 6, 16, Text, Fit(p, 16, spot.Node.Title, w - 12 - 70 - cw - 10), bold: true);
            int parts = spot.Node.Parts.Distinct().Count();
            Write(p, x + 58, ry + 28, 13, Sub, parts == 1 ? "1 part" : $"{parts} parts");
            Amount(p, x + w - 12 - 14 - cw, ry + 16, Icon.Science, cost, Colour(look), 16);
        }
        p.Unclip();
    }

    // ---- Names ----

    /// <summary>A part's name for a caption. Stock parts have only ids: those read as their kind and their model.</summary>
    internal static string Title(string partId)
    {
        string name = CampaignRuntime.PartName(partId), kind = Kind(name);
        if (kind.Length > 0) name = $"{kind}  {name[(name.IndexOf("_Prefab_", StringComparison.Ordinal) + 8)..]}";
        return name.Length > 46 ? name[..45] + "." : name;
    }

    /// <summary>The kind of a stock part, read from its id ("CoreFuelTankA_Prefab_..." is a FUEL TANK); empty for a part with a real name.</summary>
    private static string Kind(string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(name, "^Core([A-Za-z]+?)[A-Z]?_Prefab_");
        return match.Success ? System.Text.RegularExpressions.Regex.Replace(match.Groups[1].Value, "(?<=[a-z])(?=[A-Z])", " ").ToUpperInvariant() : "";
    }
}
