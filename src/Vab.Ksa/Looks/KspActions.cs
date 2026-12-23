using Brutal.ImGuiApi;
using KSA;
using static Vab.Ksa.Looks.Ksp;

namespace Vab.Ksa.Looks;

/// <summary>
/// KSP1's action groups panel (in KSP's pixels and pictures): 432 wide in place of
/// the parts list, under the top bar; three columns headed "Action Groups", "Group Actions", "Selection" between two
/// dividers, each a list that scrolls on the wheel. A group is a plate (green: the one in sight; its name yellow when a
/// picked part has an action in it); the group's actions come part by part, the block of a picked part bright and the
/// others dimmed; the picked parts' other actions below their names, with "Reset" under a part whose actions moved,
/// the first line green. Not drawn: KSP's "action sets" (its override groups) and axis groups, which KSA has not.
/// </summary>
internal static class KspActions
{
    internal const float Width = 432;
    private const float Top = 26, Head = 20, Foot = 20;
    private static readonly uint White = Paint.Rgb(0xFFFFFF), Yellow = Paint.Rgb(0xFFEB04), Green = Paint.Rgb(0x00FF00), Dim = Paint.Rgb(0x8E8E8E);
    private static readonly float[] Scrolls = new float[3];

    internal static void Draw(Paint p, VehicleEditor editor, float height)
    {
        ActionPanel.Frame(editor);
        Image(p, "PartListBackground", 0, Top, Width, height - Top);
        Image(p, "spacer_white", 0, height - Foot, Width, 1.53f);
        Image(p, "spacer", 130, Top, 4, height - Top - Foot);
        Image(p, "spacer", 282, Top, 4, height - Top - Foot);
        Mid(p, 3, Top + 12, 15.95f, White, ActionPanel.Word("#autoLOC_900525", "Action Groups"));
        Mid(p, 138, Top + 12, 15.95f, White, ActionPanel.Word("#autoLOC_900532", "Group Actions"));
        Mid(p, 289, Top + 12, 15.95f, White, ActionPanel.Word("#autoLOC_900526", "Selection"));
        float top = Top + Head, bottom = height - Foot;
        ActionPanel.Pointed = null;
        Groups(p, top, bottom);
        InGroup(p, top, bottom);
        Picked(p, top, bottom);
        Nine(p, "mainBorder_top", 0, 0, Width, 33);
    }

    /// <summary>A column's lines from its scroll, clipped to it; the wheel over it moves it.</summary>
    private static float Scroll(Paint p, int column, float x, float top, float bottom, float w, float content)
    {
        bool over = p.MouseX >= x && p.MouseX < x + w && p.MouseY >= top && p.MouseY < bottom && ImGui.IsWindowHovered();
        if (over) Scrolls[column] -= ImGui.GetIO().MouseWheel * 40;
        Scrolls[column] = Math.Clamp(Scrolls[column], 0, MathF.Max(0, content - (bottom - top)));
        p.Clip(x, top, w, bottom - top);
        return top - Scrolls[column];
    }

    private static void Groups(Paint p, float top, float bottom)
    {
        int count = ActionPanel.Groups, held = ActionPanel.Held;
        float y = Scroll(p, 0, 5, top, bottom, 128, count * 20);
        for (int g = 0; g < count; g++, y += 20)
        {
            if (!Seen(y, top, bottom)) continue;
            bool pressed = p.Hit("##agGroup" + g, 5, y, 128, 18);
            Image(p, "ActionGroupLeft_" + State("Normal", "Over", "Active"), 5, y, 128, 18, g == ActionPanel.Group ? Green : White);
            var (name, key) = ActionPanel.GroupOf(g);
            Text(p, 11, y, 116, (held & (1 << g)) != 0 ? Yellow : White, name);
            if (ImGui.IsItemHovered()) Tip(key);
            if (pressed) ActionPanel.Group = g;
        }
        p.Unclip();
    }

    private static void InGroup(Paint p, float top, float bottom)
    {
        var rows = ActionPanel.InGroup;
        float content = 0;
        foreach (var row in rows) content += row.Title ? 19 : 21;
        float y = Scroll(p, 1, 139, top, bottom, 137, content);
        // KSP's block in sight: a picked part's, else the first.
        Part? bright = rows.Find(r => r.Title && ActionPanel.Selected.Any(s => ActionPanel.Mirrors(s).Contains(r.Part))).Part ?? (rows.Count > 0 ? rows[0].Part : null);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!Seen(y, top, bottom))
            {
                y += row.Title ? 19 : 21;
                continue;
            }
            uint tint = row.Part == bright ? White : Dim;
            bool pressed = p.Hit("##agIn" + i, 139, y, 137, 18);
            if (ImGui.IsItemHovered()) ActionPanel.Pointed = row.Part;
            if (row.Title)
            {
                Image(p, "ActionGroupHeader_" + State("Normal", "Over", "Active"), 139, y, 137, 18, tint);
                Text(p, 141, y, 133, White, row.Text);
                if (pressed) ActionPanel.Pick(row.Part, false);
                y += 19;
                continue;
            }
            Image(p, "ActionGroupRight_" + State("normal", "Over", "active"), 139, y, 137, 18, tint);
            Text(p, 141, y, 104, White, row.Text);
            if (pressed) ActionPanel.Click(row);
            y += 21;
        }
        p.Unclip();
    }

    private static void Picked(Paint p, float top, float bottom)
    {
        // KSP lists only what the group does not hold yet.
        var rows = ActionPanel.Picked.FindAll(r => r.Id is null || (r.In & (1 << ActionPanel.Group)) == 0);
        float y = Scroll(p, 2, 290, top, bottom, 138, rows.Count * 20);
        for (int i = 0; i < rows.Count; i++, y += 20)
        {
            var row = rows[i];
            if (!Seen(y, top, bottom)) continue;
            uint tint = i == 0 ? Green : White;
            bool pressed = p.Hit("##agPick" + i, 290, y, 138, 18);
            if (ImGui.IsItemHovered()) ActionPanel.Pointed = row.Part;
            if (row.Reset)
            {
                Image(p, "ActionGroupFooter_Normal", 290, y, 138, 18, tint);
                Mid(p, 290 + 69, y + 9, 12, White, row.Text, 0.5f);
            }
            else if (row.Title)
            {
                Image(p, "ActionGroupHeader_" + State("Normal", "Over", "Active"), 290, y, 138, 18, tint);
                Text(p, 292, y, 134, White, row.Text);
            }
            else
            {
                Image(p, "ActionGroupLeft_" + State("Normal", "Over", "Active"), 290, y, 138, 18, tint);
                Text(p, 296, y, 132, White, row.Text);
            }
            if (pressed) ActionPanel.Click(row);
        }
        p.Unclip();
    }

    /// <summary>A line is drawn and answers the pointer only where its column shows it.</summary>
    private static bool Seen(float y, float top, float bottom) => y + 18 > top && y < bottom;

    /// <summary>A button's picture for the item just hit: plain, under the pointer, pressed.</summary>
    private static string State(string normal, string over, string active) => ImGui.IsItemActive() ? active : ImGui.IsItemHovered() ? over : normal;

    /// <summary>KSP's 12 px line, left and middle of its row, cut at the row's end.</summary>
    private static void Text(Paint p, float x, float y, float w, uint colour, string text)
    {
        p.Clip(x, y, w, 18);
        Mid(p, x, y + 9, 12, colour, text);
        p.Unclip();
    }
}
