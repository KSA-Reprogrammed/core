using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Core.Milestones;
using Campaign.Core.Strategies;
using KSA;

namespace Campaign.Ksa.Milestones;

internal static class MilestonesBoard
{
    internal enum Page { Records, Timeline, Bodies }

    private static readonly uint Cream = Paint.Rgb(0xF2EBDD), Muted = Paint.Rgb(0xB9BBC4), Ink = Paint.Rgb(0x131318),
        Rule = Paint.Rgb(0x333C55), Gold = Paint.Rgb(0x75DAFF), Crew = Paint.Rgb(0xCFE487), Brass = Paint.Rgb(0x3886AB);

    private const float Width = 1080, Height = 590;
    private static Page selected;
    private static bool returnToMessages;
    private static float scroll;
    private static int columnPage;

    internal static bool Visible { get; set; }

    internal static void Open(Page tab = Page.Records, bool fromMessages = false)
    {
        MessagesApp.Visible = false;
        Visible = true;
        selected = tab;
        scroll = 0;
        columnPage = 0;
        returnToMessages = fromMessages;
        CampaignRuntime.Enqueue(state => new(MilestoneRules.MarkSeen(state), null));
    }

    internal static void Close()
    {
        Visible = false;
        if (returnToMessages) MessagesApp.Visible = true;
        returnToMessages = false;
    }

    internal static void Draw()
    {
        if (!Visible || !Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) { Close(); return; }
        var viewport = ImGui.GetMainViewport();
        float unit = MathF.Min(ImGuiHelper.InterfaceScale * 0.9f, MathF.Min(viewport.WorkSize.X / (Width + 32), viewport.WorkSize.Y / (Height + 32)));
        var size = new float2(Width, Height) * unit;
        var at = viewport.WorkPos + (viewport.WorkSize - size) * new float2(0.5f, 0.36f);
        using var sheet = new Sheet("##KerbalkindRecord", at, size, unit, Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        var face = Paint.Face;
        Paint.Face = Faces.KspNoto ?? face;
        try { DrawBoard(new Paint(ImGui.GetWindowDrawList(), at, unit, Sheet.FontRatio()), state, CampaignRuntime.Content); }
        finally { Paint.Face = face; }
    }

    private static void DrawBoard(Paint p, CampaignState state, CampaignContent content)
    {
        p.Shell(0, 0, Width, Height - 4, Paint.Rgb(0x50505B), Paint.Rgb(0x2F2E36), Ink, 16, 59);
        foreach (float x in new[] { 15f, Width - 15 })
        {
            p.Screw(x, 15, Ink, Muted);
            p.Screw(x, Height - 19, Ink, Muted);
        }
        p.Dot(40, 43, 6, Crew);
        var regular = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? regular;
        p.Text(57, 22, 31, Cream, "Milestones");
        Paint.Face = regular;
        if (Key(p, returnToMessages ? "Back" : "Close", Width - 124, 26, 90, false)) Close();
        float left = 330;
        foreach (var tab in Enum.GetValues<Page>())
        {
            if (Key(p, tab.ToString(), left, 26, 137, selected == tab) && selected != tab)
                (selected, scroll, columnPage) = (tab, 0, 0);
            left += 145;
        }
        p.Slab(29, 78, Width - 58, Height - 106, Ink, Paint.Rgb(0x19191E), 9);
        p.Hollow(29, 78, Width - 58, Height - 106, 9, 7, 0.45f);
        switch (selected)
        {
            case Page.Records: Records(p, state, content); break;
            case Page.Timeline: Timeline(p, state, content); break;
            case Page.Bodies: Bodies(p, state, content); break;
        }
    }

    private static bool Key(Paint p, string label, float x, float y, float width, bool active)
    {
        bool click = p.Hit(label, x, y, width, 34);
        bool over = ImGui.IsItemHovered();
        p.Slab(x, y, width, 34, Paint.Rgb(active || over ? 0x4C4D57u : 0x383841u), Paint.Rgb(0x24242C), 5);
        p.Frame(x, y, width, 34, active ? Brass : Rule, 5);
        p.Text(x + width / 2, y + 4, 19, active ? Gold : Cream, label, 0.5f);
        if (active) p.Slit(x + 25, y + 28, width - 50, Gold, true);
        return click;
    }

    private readonly record struct Track(MilestoneDefinition Definition, WorldBody Body, IReadOnlyList<double> Tiers)
    {
        public string Key => MilestoneBook.RecordKey(Definition, Body.Id);
        public string Label => Definition.IsGlobal ? Definition.Title : $"{Definition.Title} · {Body.Id}";
    }

    private static Track[] Tracks(CampaignState state, CampaignContent content, IReadOnlyList<WorldBody> world) =>
        content.Achievements.Definitions.Where(d => d.IsRecord).SelectMany(d =>
        {
            var applicable = world.Where(body => d.IsApplicable(body, content.HomeBody));
            string? observed = d.IsGlobal ? state.Milestones.Entries.LastOrDefault(e => e.Id == d.Id)?.ObservedBody : null;
            if (d.IsGlobal) applicable = applicable.OrderByDescending(body => body.Id == (observed ?? content.HomeBody)).Take(1);
            return applicable.Select(body => new Track(d, body, MilestoneRules.RecordThresholds(d, body, content.Milestones)));
        }).Where(track => track.Tiers.Count > 0).ToArray();

    private static void Records(Paint p, CampaignState state, CampaignContent content)
    {
        var world = World(content);
        var tracks = Tracks(state, content, world);
        var firsts = content.Achievements.Definitions.Where(d => d.IsGlobal && !d.IsRecord
            && world.Any(body => d.IsApplicable(body, content.HomeBody))).ToArray();
        const float left = 47, right = Width - 47, top = 95, height = Height - 136, trackRow = 95, firstRow = 66;
        if (tracks.Length == 0 && firsts.Length == 0)
        {
            p.Text(left + 12, top + 8, 15, Muted, "No records for this system");
            return;
        }
        Scroll(p, left, top, right - left, height, tracks.Length * trackRow + (firsts.Length + 2) / 3 * firstRow);
        p.Clip(left, top, right - left, height);
        for (int i = 0; i < tracks.Length; i++)
        {
            float y = top + i * trackRow - scroll;
            if (y + trackRow < top || y >= top + height) continue;
            var track = tracks[i];
            var definition = track.Definition;
            var tiers = track.Tiers;
            int reached = state.Milestones.RecordTiers.GetValueOrDefault(track.Key);
            double best = state.Milestones.BestRecords.GetValueOrDefault(track.Key);
            p.Slab(left, y, right - left, 83, Paint.Rgb(0x31313B), Paint.Rgb(0x22222A), 7);
            float progress = (float)Math.Clamp(best / tiers[^1], 0, 1);
            var display = new Paint(p.List, p.Pixel(left + 8, y + 9), p.Unit * 0.74f, 1);
            ToastDisplay.DrawRecord(display, definition.Event, progress);
            p.Clip(left + 90, y, 157, 80);
            p.Text(left + 90, y + 11, 19, Cream, track.Label);
            p.Text(left + 90, y + 38, 23, Gold, MilestoneText.Format(definition.Event, best));
            p.Unclip();
            if (ImGui.IsWindowHovered() && p.MouseX >= left && p.MouseX < left + 248 && p.MouseY >= Math.Max(top, y)
                && p.MouseY < Math.Min(top + height, y + 83)) ImGui.SetTooltip(track.Label + "\n" + MilestoneText.Format(definition.Event, best));
            const float gaugeX = 302, gaugeW = 457;
            float gap = gaugeW / tiers.Count;
            for (int tier = 0; tier < tiers.Count; tier++)
            {
                float segment = gaugeX + gap * tier;
                bool done = tier < reached;
                double lower = tier == 0 ? 0 : tiers[tier - 1];
                float fraction = done ? 1 : (float)Math.Clamp((best - lower) / (tiers[tier] - lower), 0, 1);
                float margin = MathF.Min(5, gap * 0.15f);
                p.Box(segment, y + 30, gap - margin, 15, Ink, 2);
                p.Box(segment + margin / 2, y + 32, MathF.Max(0, gap - margin * 2) * fraction, 11, done ? Crew : Gold, 1);
                if (gap < 75) continue;
                p.Line(segment + gap - margin, y + 24, segment + gap - margin, y + 48, done ? Gold : Rule);
                p.Text(segment + gap / 2, y + 49, 15, done ? Cream : Muted, MilestoneText.Format(definition.Event, tiers[tier]), 0.5f);
            }
            if (reached >= tiers.Count)
            {
                p.Line(788, y + 41, 795, y + 48, Crew, 3);
                p.Line(795, y + 48, 808, y + 33, Crew, 3);
                p.Text(821, y + 29, 18, Crew, "All marks reached");
                continue;
            }
            p.Text(782, y + 13, 19, Cream, $"Next   {MilestoneText.Format(definition.Event, tiers[reached])}");
            var pay = Estimated(state, content, definition, track.Body, reached + 1, tiers.Count);
            p.Clip(781, y + 43, 248, 32);
            MessagesApp.DrawPayout(p, 782, y + 45, pay);
            p.Unclip();
        }

        for (int i = 0; i < firsts.Length; i++)
        {
            var definition = firsts[i];
            float x = left + i % 3 * 329, y = top + tracks.Length * trackRow + i / 3 * firstRow - scroll;
            if (y + firstRow < top || y >= top + height) continue;
            bool done = state.Milestones.Has(definition.Id);
            p.Slab(x, y, 317, 54, Paint.Rgb(0x373741), Ink, 7);
            p.Frame(x, y, 317, 54, done ? Brass : Rule, 7);
            p.Dot(x + 21, y + 27, 5, done ? Gold : Rule);
            p.Clip(x + 39, y + 8, 195, 40);
            p.Text(x + 39, y + 14, 18, done ? Cream : Muted, definition.Title);
            p.Unclip();
            p.Text(x + 298, y + 17, 15, done ? Crew : Muted, done ? "Earned" : "Open", 1);
        }
        p.Unclip();
    }

    private static void Timeline(Paint p, CampaignState state, CampaignContent content)
    {
        const float left = 47, top = 95, width = Width - 94, height = Height - 136, row = 64;
        var entries = state.Milestones.Entries;
        if (entries.IsEmpty) { p.Text(left + 12, top + 8, 15, Muted, "No milestones yet"); return; }
        Scroll(p, left, top, width, height, entries.Length * row);
        p.Clip(left, top, width, height);
        int first = (int)(scroll / row);
        for (int i = first; i < entries.Length && i * row - scroll < height; i++)
        {
            var entry = entries[entries.Length - 1 - i];
            float y = top + i * row - scroll;
            p.Box(left, y, width, row - 4, Paint.Rgb(i % 2 == 0 ? 0x32323Au : 0x23232Cu), 5);
            p.Clip(left, y, 520, row);
            p.Text(left + 16, y + 5, 18, Cream, MilestoneText.Headline(entry, content));
            p.Text(left + 16, y + 33, 15, Muted, EntryDetails(entry));
            p.Unclip();
            if (entry.Crewed) p.Text(left + 630, y + 20, 15, Crew, "CREWED", 1);
            MessagesApp.DrawPayout(p, left + 665, y + 19, entry.Paid);
        }
        p.Unclip();
    }

    private static void Bodies(Paint p, CampaignState state, CampaignContent content)
    {
        const float left = 47, top = 142, width = Width - 94, height = Height - 204, cell = 42, row = 28, columnX = left + 201;
        const int pageSize = 19;
        var world = World(content);
        var definitions = content.Achievements.Definitions.Where(d => !d.IsGlobal
            && world.Any(body => d.IsApplicable(body, content.HomeBody))).ToArray();
        if (definitions.Length == 0)
        {
            p.Text(left + 12, top - 28, 15, Muted, "No body milestones for this system");
            return;
        }
        int pages = (definitions.Length + pageSize - 1) / pageSize;
        columnPage = Math.Clamp(columnPage, 0, pages - 1);
        if (pages > 1)
        {
            if (Key(p, "Previous", left + 90, 94, 82, false) && columnPage > 0) columnPage--;
            if (Key(p, "Next", left + 175, 94, 63, false) && columnPage + 1 < pages) columnPage++;
            p.Text(left + 245, 104, 12, Muted, $"{columnPage + 1} / {pages}");
        }
        var columns = definitions.Skip(columnPage * pageSize).Take(pageSize).ToArray();
        float heading = pages > 1 ? top - 8 : top - 28;
        float listTop = pages > 1 ? top + 14 : top;
        var tree = new List<(WorldBody Body, int Level)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var branches = world.ToLookup(body => body.Parent, StringComparer.Ordinal);
        void Visit(WorldBody body, int depth)
        {
            if (!visited.Add(body.Id)) return;
            tree.Add((body, depth));
            foreach (var child in branches[body.Id]) Visit(child, depth + 1);
        }
        foreach (var body in world.Where(body => body.Star || body.Parent is null)) Visit(body, 0);
        foreach (var body in world) Visit(body, 0);
        var achieved = state.Milestones.Entries.Where(entry => entry.Body.Length > 0).ToLookup(entry => (entry.Body, entry.Id));
        p.Text(left + 12, heading, 12, Muted, "SYSTEM");
        for (int c = 0; c < columns.Length; c++)
        {
            float x = columnX + c * cell;
            p.Clip(x - cell / 2, heading, cell, 16);
            p.Text(x, heading, 10, Muted, (columns[c].ShortTitle ?? columns[c].Title).ToUpperInvariant(), 0.5f);
            p.Unclip();
        }
        p.Line(left, listTop - 5, left + width, listTop - 5, Rule);
        float listHeight = height + top - listTop;
        Scroll(p, left, listTop, width, listHeight, tree.Count * row);
        p.Clip(left, listTop, width + 15, listHeight);
        string? tip = null;
        int first = (int)(scroll / row);
        for (int i = first; i < tree.Count && i * row - scroll < listHeight; i++)
        {
            var (body, depth) = tree[i];
            float y = listTop + i * row - scroll, label = left + 12 + Math.Min(depth, 4) * 13;
            p.Box(left, y, width, row - 1, Paint.Rgb(i % 2 == 0 ? 0x313139u : 0x25252Cu), 2);
            if (depth > 0) p.Line(label - 10, y + 13, label - 4, y + 13, Muted);
            p.Clip(label, y, columnX - label - cell / 2, row);
            p.Text(label, y + 5, 13, body.Id == content.HomeBody ? Gold : Cream, body.Id);
            p.Unclip();
            for (int c = 0; c < columns.Length; c++)
            {
                var definition = columns[c];
                if (!definition.IsApplicable(body, content.HomeBody)) continue;
                var entry = achieved[(body.Id, definition.Id)].LastOrDefault();
                float x = columnX + c * cell;
                if (entry is null) p.Ring(x, y + 13, 4, Muted);
                else if (definition.IsRecord) p.Text(x, y + 5, 12, entry.Crewed ? Crew : Gold, entry.Tier.ToString(), 0.5f);
                else p.Dot(x, y + 13, 5, entry.Crewed ? Crew : Gold);
                if (p.MouseX < x - cell / 2 || p.MouseX >= x + cell / 2 || p.MouseY < Math.Max(listTop, y)
                    || p.MouseY >= Math.Min(listTop + listHeight, y + row) || !ImGui.IsWindowHovered()) continue;
                string goal = definition.Describe(body.Id);
                if (entry is not null) tip = goal + (entry.Crewed ? "\nAchieved with crew\n" : "\nAchieved\n") + EntryDetails(entry);
                if (definition.IsRecord)
                {
                    var tiers = MilestoneRules.RecordThresholds(definition, body, content.Milestones);
                    int count = state.Milestones.RecordTiers.GetValueOrDefault(MilestoneBook.RecordKey(definition, body.Id));
                    tip = $"{goal}\n{count} / {tiers.Count} marks" + (entry is null ? "" : "\n" + EntryDetails(entry));
                    if (count < tiers.Count) tip += "\n" + MilestoneText.Format(definition.Event, tiers[count]);
                }
                else if (entry is null)
                {
                    var pay = Estimated(state, content, definition, body);
                    tip = goal + (pay.IsNone ? "\nRemaining" : "\nRemaining\n" + MilestoneText.Paid(pay));
                }
            }
        }
        p.Unclip();
        if (tip is not null) ImGui.SetTooltip(tip);
        p.Dot(left + 6, 541, 4, Gold);
        p.Text(left + 17, 531, 15, Muted, "Achieved");
        p.Dot(left + 111, 541, 4, Crew);
        p.Text(left + 122, 531, 15, Muted, "Crewed");
        p.Ring(left + 207, 541, 4, Muted);
        p.Text(left + 218, 531, 15, Muted, "Remaining");
    }

    private static void Scroll(Paint p, float x, float y, float width, float height, float total)
    {
        if (p.MouseX >= x && p.MouseX <= x + width && p.MouseY >= y && p.MouseY <= y + height && ImGui.IsWindowHovered())
            scroll -= ImGui.GetIO().MouseWheel * 56;
        scroll = Math.Clamp(scroll, 0, MathF.Max(0, total - height));
        if (total <= height) return;
        float thumb = MathF.Max(16, height * height / total);
        p.Hit("##board-scroll", x + width, y, 16, height);
        if (ImGui.IsItemActive()) scroll = Math.Clamp((p.MouseY - y - thumb / 2) / (height - thumb), 0, 1) * (total - height);
        p.Box(x + width + 4, y, 7, height, Rule, 2);
        p.Box(x + width + 4, y + (height - thumb) * scroll / (total - height), 7, thumb, Gold, 2);
    }

    private static IReadOnlyList<WorldBody> World(CampaignContent content) => content.Contracts.World.Count > 0
        ? content.Contracts.World : WorldBodies.Snapshot(Universe.CurrentSystem);

    internal static string EntryDetails(MilestoneEntry entry) => Flags.Date(entry.UniverseSeconds)
        + (entry.Vessel.Length == 0 ? "" : "  •  " + entry.Vessel);

    private static Payout Estimated(CampaignState state, CampaignContent content, MilestoneDefinition definition, WorldBody body, int tier = 0, int count = 0)
    {
        if (state.Mode == CampaignMode.Sandbox) return Payout.None;
        WorldBody? target = definition.IsGlobal ? null : body;
        double weight = MilestoneRules.Weight(content, target);
        double Reward(Currency currency) => tier == 0
            ? MilestoneRules.StandardReward(currency, definition, target, content.HomeBody, content.Milestones, weight)
            : MilestoneRules.IntervalReward(currency, definition, target, content.HomeBody, content.Milestones, tier, count, weight);
        var modified = StrategyRules.Modified(state, content, Reason.Progression,
            new(Reward(Currency.Funds) * state.Options.FundsRewards, Reward(Currency.Science), Reward(Currency.Reputation)));
        return new(modified.Funds, modified.Science, content.Economy.Standing(state.Reputation, modified.Reputation) - state.Reputation);
    }

    internal static void Compact(CampaignState state, CampaignContent content)
    {
        foreach (var track in Tracks(state, content, World(content)))
        {
            int reached = state.Milestones.RecordTiers.GetValueOrDefault(track.Key);
            int count = track.Tiers.Count;
            ImGui.ProgressBar((float)Math.Min(reached, count) / count, new float2(190, 0), $"{reached}/{count}");
            ImGui.SameLine();
            ImGui.Text($"{track.Label}   {MilestoneText.Format(track.Definition.Event, state.Milestones.BestRecords.GetValueOrDefault(track.Key))}");
        }
        ImGui.Separator();
        foreach (var entry in state.Milestones.Entries.Reverse().Take(20))
        {
            ImGui.TextWrapped(MilestoneText.Headline(entry, content));
            ImGui.TextDisabled(EntryDetails(entry) + (entry.Paid.IsNone ? "" : "  |  " + MilestoneText.Paid(entry.Paid)));
        }
        if (state.Milestones.Entries.IsEmpty) ImGui.TextDisabled("No milestones yet");
    }
}
