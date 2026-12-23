using Brutal.ImGuiApi;
using Campaign.Core;
using Campaign.Core.Contracts;
using Campaign.Core.Strategies;
using Campaign.Core.Milestones;
using Campaign.Ksa.UI;

namespace Campaign.Ksa.Milestones;

internal static class MessagesApp
{
    internal const float Width = 366, Height = 443;
    private static readonly uint White = Paint.Rgb(0xEEF4F6), Muted = Paint.Rgb(0xC2D2DE), Blue = Paint.Rgb(0x9DE1FF),
        Funds = Paint.Rgb(0xB4D455), Science = Paint.Rgb(0x6DCFF6), Reputation = Paint.Rgb(0xE0D503);
    private static float scroll;

    internal static bool Visible { get; set; }

    internal static void Open()
    {
        MilestonesBoard.Visible = false;
        Visible = true;
        scroll = 0;
        CampaignRuntime.Enqueue(state => new(MilestoneRules.MarkSeen(state), null));
    }

    internal static bool Button(Paint p, KspLayout layout, KspSprite sprite, CampaignState state, float x, float y, float w, float h)
    {
        bool click = p.Hit("##milestone-messages", x, y, w, h);
        bool over = ImGui.IsItemHovered();
        int unread = state.Milestones.Unseen;
        var root = Node(layout, "Row:ApplicationButton");
        var face = Node(layout, "Row:ApplicationButton/Button");
        if (root?.Picture is { } bg) layout.Picture(p, sprite, bg, x, y, w, h, root.Tint, root.Sliced, root.Scale);
        if (face?.Picture is { } front) layout.Picture(p, sprite, front, x + 3, y + 3, w - 3, h - 3, face.Tint, face.Sliced, face.Scale);
        else p.Slab(x, y, w, h, Paint.Rgb(0x56606A), Paint.Rgb(0x252A2E), 5);
        float icon = MathF.Min(w, h) - 9, ix = x + (w - icon) / 2 + 1, iy = y + (h - icon) / 2 + 1;
        string stateImage = Visible ? "msgsys_icon_blue_active" : over ? "msgsys_icon_blue_over" : "msgsys_icon_blue_normal";
        layout.Picture(p, sprite, stateImage, ix, iy, icon, icon, sliced: false);
        if (unread > 0) layout.Picture(p, sprite, "msgsys_icon_glow", ix, iy, icon, icon, Paint.Rgb(0xFFDE82), sliced: false);
        if (sprite("msgsys_icon_logo_message") is not null)
            layout.Picture(p, sprite, "msgsys_icon_logo_message", ix + 3, iy + 3, icon - 6, icon - 6, sliced: false);
        else
        {
            p.Frame(ix + 5, iy + 9, icon - 10, icon - 18, White, 2);
            p.Line(ix + 5, iy + 9, ix + icon / 2, iy + icon / 2, White);
            p.Line(ix + icon - 5, iy + 9, ix + icon / 2, iy + icon / 2, White);
        }
        if (unread > 0)
        {
            string count = unread > 99 ? "99+" : unread.ToString(System.Globalization.CultureInfo.InvariantCulture);
            float badge = unread < 10 ? 15 : unread < 100 ? 19 : 23;
            p.Box(x + w - badge - 1, y + 1, badge, 15, Paint.Rgb(0xB63B24), 6);
            p.Text(x + w - badge / 2 - 1, y + 1, 10, White, count, 0.5f);
        }
        if (over) ImGui.SetTooltip(KspWords.Of("#autoLOC_8006065", "Dispatches"));
        return click;
    }

    internal static void Draw(Paint p, CampaignState state, CampaignContent content, float x, float y)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) { Visible = false; return; }
        var previous = Paint.Face;
        try
        {
            Paint.Face = Faces.KspNoto ?? previous;
            DrawFeed(p, state, content, x, y);
        }
        finally { Paint.Face = previous; }
    }

    private static void DrawFeed(Paint p, CampaignState state, CampaignContent content, float x, float y)
    {
        const float row = 85, listHeight = row * 4;
        var entries = state.Milestones.Entries;
        p.Slab(x, y, Width, Height, Paint.Rgb(0x45444E), Paint.Rgb(0x292831), 8);
        p.Frame(x, y, Width, Height, Paint.Rgb(0x64636C), 8);
        p.Box(x + 6, y + 6, Width - 12, 42, Paint.Rgb(0x222129), 5);
        p.Dot(x + 20, y + 27, 5, Paint.Rgb(0x8EE760));
        var regular = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? regular;
        p.Text(x + 34, y + 13, 21, White, MilestoneText.Title);
        if (p.Hit("##close-world-first-feed", x + Width - 44, y + 8, 36, 36)) Visible = false;
        uint cross = ImGui.IsItemHovered() ? Paint.Rgb(0xFFA452) : White;
        p.Line(x + Width - 33, y + 20, x + Width - 19, y + 34, cross, 2);
        p.Line(x + Width - 33, y + 34, x + Width - 19, y + 20, cross, 2);
        float top = y + 55, left = x + 8, wide = Width - 28;
        float max = MathF.Max(0, entries.Length * row - listHeight);
        if (ImGui.IsWindowHovered()) scroll -= ImGui.GetIO().MouseWheel * row;
        scroll = Math.Clamp(scroll, 0, max);
        if (entries.IsEmpty)
            p.Text(x + Width / 2, top + 150, 18, Muted, "No milestones yet", 0.5f);
        p.Clip(left, top, wide, listHeight);
        int first = (int)(scroll / row);
        for (int i = first; i < entries.Length && i * row - scroll < listHeight; i++)
        {
            var entry = entries[entries.Length - 1 - i];
            float at = top + i * row - scroll;
            bool hover = ImGui.IsWindowHovered() && p.MouseX >= left && p.MouseX < left + wide
                && p.MouseY >= Math.Max(top, at) && p.MouseY < Math.Min(top + listHeight, at + row);
            p.Box(left, at, wide, row - 3, Paint.Rgb(hover ? 0x343944u : 0x1D1D25u), 4);
            DrawSymbol(p, left + 31, at + 39, entry);
            string body = entry.ObservedBody ?? entry.Body;
            string title = MilestoneText.TitleOf(entry, content);
            if (entry.Tier > 0) title += "   " + MilestoneText.Format(entry.Kind, entry.Value);
            else if (body.Length > 0) title += "  ·  " + body;
            p.Clip(left + 61, at, wide - 70, row - 3);
            Paint.Face = Faces.KspNotoBold ?? regular;
            p.Text(left + 61, at + 6, 20, White, title);
            Paint.Face = regular;
            p.Text(left + 61, at + 32, 15, Muted, MilestonesBoard.EntryDetails(entry));
            DrawPayout(p, left + 61, at + 53, entry.Paid);
            p.Unclip();
            if (hover) ImGui.SetTooltip(MilestoneText.Headline(entry, content) + "\n" + MilestonesBoard.EntryDetails(entry)
                + (entry.Paid.IsNone ? "" : "\n" + MilestoneText.Paid(entry.Paid)));
        }
        p.Unclip();
        if (max > 0)
        {
            float thumb = MathF.Max(18, listHeight * listHeight / (entries.Length * row));
            float track = left + wide + 3;
            p.Hit("##milestone-scroll", track - 2, top, 14, listHeight);
            if (ImGui.IsItemActive()) scroll = Math.Clamp((p.MouseY - top - thumb / 2) / (listHeight - thumb), 0, 1) * max;
            p.Box(track, top, 7, listHeight, Paint.Rgb(0x17171D), 3);
            p.Box(track, top + (listHeight - thumb) * scroll / max, 7, thumb, ImGui.IsItemHovered() ? White : Muted, 3);
        }

        Paint.Face = Faces.KspNotoBold ?? regular;
        float footer = top + listHeight + 5;
        if (p.Hit("##newest", left, footer, 127, 35)) scroll = 0;
        p.Text(left + 9, footer + 7, 16, ImGui.IsItemHovered() ? White : Muted,
            scroll > 0 ? "Back to latest" : $"{entries.Length} earned");
        if (p.Hit("##all-records", x + Width - 199, footer, 189, 35)) MilestonesBoard.Open(fromMessages: true);
        p.Slab(x + Width - 199, footer, 189, 35, Paint.Rgb(ImGui.IsItemHovered() ? 0x687482u : 0x53535Fu), Paint.Rgb(0x393942), 4);
        p.Text(x + Width - 105, footer + 6, 17, White, "View records   >", 0.5f);
    }

    private static void DrawSymbol(Paint p, float x, float y, MilestoneEntry entry)
    {
        uint ink = entry.Tier > 0 ? Blue : entry.Crewed ? Funds : Reputation;
        p.Box(x - 22, y - 22, 44, 44, Paint.Rgb(0x111119), 6);
        if (entry.Tier > 0)
        {
            p.Arc(x, y + 3, 14, -25, 205, ink, 3);
            p.Line(x, y + 3, x + 8, y - 5, ink, 3);
            p.Dot(x, y + 3, 3, ink);
        }
        else if (entry.Kind is MilestoneKind.Orbit or MilestoneKind.Flyby or MilestoneKind.Rendezvous or MilestoneKind.Docking)
        {
            p.Ring(x, y, 14, ink, 1.5f);
            p.Dot(x, y, 7, ink);
            p.Dot(x + 10, y - 10, 4, ink);
        }
        else if (entry.Kind is MilestoneKind.CrewRecovery or MilestoneKind.ReturnFromOrbit
            or MilestoneKind.ReturnFromFlyby or MilestoneKind.ReturnFromSurface)
        {
            p.Arc(x, y, 14, 0, 180, ink, 2);
            p.Line(x - 14, y, x + 14, y, ink, 2);
            for (int i = -1; i <= 1; i++)
                p.Line(x + i * 14, y, x + i * 3, y + 9, ink);
            p.Box(x - 5, y + 9, 10, 6, ink, 2);
        }
        else if (entry.Kind == MilestoneKind.SurfaceEva)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float footX = x + side * 6, footY = y + side * 5;
                p.Box(footX - 4, footY - 10, 8, 12, ink, 3);
                p.Box(footX - 4, footY + 4, 8, 5, ink, 2);
            }
        }
        else if (entry.Kind == MilestoneKind.Spacewalk)
        {
            p.Ring(x, y - 2, 12, ink, 2);
            p.Box(x - 9, y - 7, 18, 11, ink, 4);
            p.Box(x - 9, y + 11, 18, 3, ink, 1);
            p.Line(x - 6, y - 2, x - 3, y - 5, Paint.Rgb(0x111119), 2);
        }
        else if (entry.Kind == MilestoneKind.Science)
        {
            MilestoneToasts.RewardIcon(p, Currency.Science, Blue, x, y);
        }
        else
        {
            p.Line(x - 7, y - 13, x - 7, y + 12, ink, 2);
            p.Line(x - 13, y + 12, x, y + 12, ink, 2);
            p.List.AddTriangleFilled(p.Pixel(x - 6, y - 13), p.Pixel(x + 13, y - 6), p.Pixel(x - 6, y + 1), ink);
        }
    }

    internal static void DrawPayout(Paint p, float x, float y, Payout pay)
    {
        foreach (var kind in MilestoneToasts.Currencies)
        {
            double amount = MilestoneToasts.Amount(pay, kind);
            if (amount == 0) continue;
            uint color = kind switch { Currency.Funds => Funds, Currency.Science => Science, _ => Reputation };
            MilestoneToasts.RewardIcon(p, kind, color, x + 9, y + 10);
            x += 24 + p.Text(x + 24, y, 16, color, FormattableString.Invariant($"{amount:+#,##0.##;-#,##0.##}")) + 16;
        }
    }

    private static KspLayout.Node? Node(KspLayout layout, string path) =>
        layout.Nodes.FirstOrDefault(node => node.Path == path);
}
