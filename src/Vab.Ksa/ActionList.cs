using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace Vab.Ksa;

/// <summary>
/// The action groups in this mod's own look, in the part list's place and the game's style. One click a change where
/// KSP takes two columns: the groups (each with its key and how many actions it holds, a mark where a picked part has
/// one) beside what is in the group in sight (a click takes an action out) and, under it, every action of the picked
/// parts with a box ticked while it is in that group and the keys of the other groups it is in.
/// </summary>
internal static class ActionList
{
    internal static void Draw(VehicleEditor editor, float height)
    {
        ActionPanel.Frame(editor);
        ActionPanel.Pointed = null;
        float scale = ImGuiHelper.InterfaceScale, gap = 8 * scale;
        int groups = ActionPanel.Groups, held = ActionPanel.Held;

        // As wide as the longest name with its count and the longest key need.
        float pad = 6 * scale, names = 0, keys = 0;
        for (int g = 0; g < groups; g++)
        {
            var (name, key) = ActionPanel.GroupOf(g);
            names = MathF.Max(names, ImGui.CalcTextSize(name + " 99").X);
            keys = MathF.Max(keys, ImGui.CalcTextSize(key).X);
        }
        ImGui.BeginChild("##AgGroups", new float2?(new float2(MathF.Max(150 * scale, pad * 5 + names + keys), height)), ImGuiChildFlags.None, ImGuiWindowFlags.None);
        if (groups == 0) ImGui.TextWrapped("Action groups come with the building's next level.");
        var list = ImGui.GetWindowDrawList();
        uint text = ImGui.GetColorU32(ImGuiCol.Text), dim = ImGui.GetColorU32(ImGuiCol.TextDisabled), mark = ImGui.GetColorU32(ImGuiCol.CheckMark);
        for (int g = 0; g < groups; g++)
        {
            // The group's name and how many actions it holds, its key at the right; a dot where a picked part has an action in it.
            var (name, key) = ActionPanel.GroupOf(g);
            int count = ActionPanel.Counts[g];
            if (ImGui.Selectable($"##ag{g}", g == ActionPanel.Group)) ActionPanel.Group = g;
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            if ((held & (1 << g)) != 0) list.AddCircleFilled(new float2(min.X + pad, (min.Y + max.Y) / 2), 2.5f * scale, mark);
            list.AddText(new float2(min.X + pad * 2.5f, min.Y), text, name);
            if (count > 0) list.AddText(new float2(min.X + pad * 3.5f + ImGui.CalcTextSize(name).X, min.Y), dim, count.ToString());
            list.AddText(new float2(max.X - ImGui.CalcTextSize(key).X - pad, min.Y), dim, key);
        }
        ImGui.EndChild();
        ImGui.SameLine(0, gap);

        ImGui.BeginChild("##AgActions", new float2?(new float2(0, height)), ImGuiChildFlags.None, ImGuiWindowFlags.None);
        if (groups > 0)
        {
            var (name, key) = ActionPanel.GroupOf(ActionPanel.Group);
            ImGui.SeparatorText($"{name} ({key})");
            if (ActionPanel.InGroup.Count == 0) ImGui.TextDisabled("Nothing in this group yet.");
            for (int i = 0; i < ActionPanel.InGroup.Count; i++)
            {
                var row = ActionPanel.InGroup[i];
                if (row.Title)
                {
                    ImGui.TextDisabled(row.Text);
                    if (ImGui.IsItemHovered()) ActionPanel.Pointed = row.Part;
                    continue;
                }
                if (ImGui.Selectable($"  ×  {row.Text}##in{i}")) ActionPanel.Click(row);
                if (ImGui.IsItemHovered())
                {
                    ActionPanel.Pointed = row.Part;
                    ImGui.SetTooltip("Take it out of the group");
                }
            }
        }

        ImGui.SeparatorText("Picked parts");
        if (ActionPanel.Selected.Count == 0) ImGui.TextWrapped("Click a part of the craft to see what it can do; Alt or Shift adds parts.");
        for (int i = 0; i < ActionPanel.Picked.Count; i++)
        {
            var row = ActionPanel.Picked[i];
            if (row.Title)
            {
                ImGui.TextDisabled(row.Text);
                if (ImGui.IsItemHovered()) ActionPanel.Pointed = row.Part;
                continue;
            }
            if (row.Reset)
            {
                if (ImGui.SmallButton($"{row.Text}##reset{i}")) ActionPanel.Click(row);
                continue;
            }
            bool inside = (row.In & (1 << ActionPanel.Group)) != 0;
            if (groups > 0 && ImGui.Checkbox($"{row.Text}##pick{i}", ref inside)) ActionPanel.Click(row);
            if (ImGui.IsItemHovered()) ActionPanel.Pointed = row.Part;
            Others(row.In & ~(1 << ActionPanel.Group), groups);
        }
        ImGui.EndChild();
    }

    /// <summary>The keys of the other groups an action is in, after it.</summary>
    private static void Others(int inGroups, int groups)
    {
        var keys = new List<string>();
        for (int g = 0; g < groups; g++)
            if ((inGroups & (1 << g)) != 0) keys.Add(ActionPanel.GroupOf(g).Key);
        if (keys.Count == 0) return;
        ImGui.SameLine();
        ImGui.TextDisabled("[" + string.Join(" ", keys) + "]");
    }
}
