using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using Vab.Core;

namespace Vab.Ksa;

/// <summary>
/// The editor's part list, drawn in place of the game's: its toolbars above and below as the game draws them, a
/// column of category logos, and the parts of the chosen category, large enough to tell apart, gathered by type
/// under headings that fold, each with its size tags. The game's style and its thumbnails throughout.
/// </summary>
internal static class PartList
{
    private const float LogoSide = 40;
    private static readonly List<EditorTag> NoCategories = [];

    internal static void Draw(VehicleEditor editor, IGameViewport viewport)
    {
        var state = Palette.State;
        var style = ImGui.GetStyle();
        float scale = ImGuiHelper.InterfaceScale;
        float gap = 8 * scale, edge = 20 * scale, line = MathF.Max(1, scale);
        float thumbnail = Math.Clamp(state.ThumbnailSize, 48, 160) * scale;
        float cell = thumbnail + style.FramePadding.X * 2;
        int columns = Math.Clamp(state.Columns, 2, 10);
        float logo = LogoSide * scale;
        float scrollbar = gap + style.ScrollbarSize;
        float toolRow = Game.ToolRowHeight;
        // Wide enough for the grid, and for the game's five tool buttons above it.
        float width = MathF.Max(gap + logo + gap + columns * (cell + gap) - gap + scrollbar + gap, (Game.ToolButtonSize.X + gap) * 5 + gap);
        float top = viewport.Position.Y + edge + ImGui.GetFrameHeight() + style.FramePadding.Y;
        float height = viewport.Position.Y + viewport.Size.Y - edge - top;
        float shift = Shift(state.Place, viewport.Size.X, viewport.Size.Y, width + edge * 2);

        ImGui.SetNextWindowPos(new float2(viewport.Position.X + edge + shift, top), ImGuiCond.Always, (float2?)null);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(gap));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, in ConsoleStyle.Transparent);
        ImGui.PushStyleColor(ImGuiCol.Border, in ConsoleStyle.Transparent);
        ImGui.Begin("##Parts", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings);
        Game.ListRight(ImGui.GetWindowPos().X + ImGui.GetWindowSize().X);
        ConsoleStyle.DrawPanelBezel(ImGui.GetWindowPos(), ImGui.GetWindowSize(), shift > 0 ? ImDrawFlags.RoundCornersAll : ImDrawFlags.RoundCornersRight, raised: false);

        float left = ImGui.GetCursorPosX(), y = ImGui.GetCursorPosY();
        Game.GizmoButtons(editor);
        // The action groups in the list's place (with the campaign mod), and back.
        if (ActionPanel.Ready)
        {
            string mode = ActionPanel.Open ? "Parts" : "Action groups";
            ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.CalcTextSize(mode).X - style.FramePadding.X * 2 - gap);
            if (ImGui.Button(mode)) ActionPanel.Toggle(editor);
        }
        ImGui.SetCursorPos(new float2(left, y + toolRow + gap));
        ImGui.Separator();
        y += toolRow + gap + line + gap;
        ImGui.SetCursorPos(new float2(left, y));
        var bodyMin = ImGui.GetCursorScreenPos();
        var room = ImGui.GetContentRegionAvail();
        float bodyHeight = MathF.Max(0, room.Y - toolRow - (line + gap * 2));

        // A part in hand, dropped on the list, is put away.
        if (editor.Highlighted is { Grabbed: true } held && ImGui.IsMouseHoveringRect(in bodyMin, bodyMin + new float2(room.X, bodyHeight))
            && ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            Game.DeleteGrabbed(editor, held);

        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(gap, gap));
        if (ActionPanel.Open)
        {
            ActionList.Draw(editor, bodyHeight);
            ImGui.PopStyleVar();
            ImGui.End();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar();
            return;
        }
        ImGui.BeginChild("##VabCategories", new float2?(new float2(logo, bodyHeight)), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar);
        Categories(editor, logo);
        ImGui.EndChild();
        ImGui.SameLine(0, gap);
        ImGui.BeginChild("##VabParts", new float2?(new float2(0, bodyHeight)), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        PartListHeader.Draw();
        ImGui.BeginChild("##VabGrid", new float2?(new float2(0, 0)), ImGuiChildFlags.None, ImGuiWindowFlags.AlwaysVerticalScrollbar);
        Grid(editor, thumbnail, cell, columns, gap);
        ImGui.EndChild();
        ImGui.EndChild();
        ImGui.PopStyleVar();

        ImGui.SetCursorPos(new float2(left, y + bodyHeight + gap));
        ImGui.Separator();
        ImGui.SetCursorPos(new float2(left, y + bodyHeight + gap + line + gap));
        Game.SymmetryButtons(editor);
        ImGui.End();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();
    }

    /// <summary>
    /// How far in from the left edge the list stands. Left to itself (a negative place) it stays at the edge, on
    /// any screen width, as KSP's. A chosen place runs from the edge (0) to the middle (1).
    /// </summary>
    internal static float Shift(double place, float screenWidth, float screenHeight, float listWidth)
    {
        float furthest = MathF.Max(0, screenWidth / 2 - listWidth);
        return place >= 0 ? furthest * (float)Math.Min(place, 1) : 0;
    }

    private static void Categories(VehicleEditor editor, float side)
    {
        if (Logo("All", side, Game.Category == EditorTag.All, false)) Game.Category = EditorTag.All;
        foreach (var category in Game.Categories() ?? NoCategories)
        {
            // An empty vehicle starts from a part that can stand alone: categories without one wait.
            bool waits = editor.IsEmpty && !Game.HasRootPart(category);
            if (Logo(category.Tag, side, Game.Category.Hash == category.Hash, waits)) Game.Category = category;
        }
    }

    /// <summary>A category's button: its logo where this mod has one for it, else its first letters.</summary>
    private static bool Logo(string name, float side, bool chosen, bool waits)
    {
        ConsoleStyle.PushDisabled(waits);
        var min = ImGui.GetCursorScreenPos();
        var size = new float2(side);
        bool pressed = ImGui.InvisibleButton(name, in size) && !waits;
        bool hovered = !waits && ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        uint back = chosen ? ConsoleStyle.ActiveToolU32 : hovered ? ConsoleStyle.FrameU32 : ConsoleStyle.InsetU32;
        list.AddRectFilled(in min, min + size, ConsoleStyle.ApplyAlpha(back), ConsoleStyle.FrameRoundingPx, ImDrawFlags.None);
        // The chosen category is lit, as the game lights its chosen tool: dark on light.
        uint ink = ConsoleStyle.ApplyAlpha(chosen ? 0xFF14110Fu : hovered ? ConsoleStyle.TextPrimaryU32 : ConsoleStyle.TextLabelU32);
        if (Icons.Of(name) is { } icon)
        {
            float inset = side * 0.14f;
            list.AddImage(icon, min + new float2(inset), min + size - new float2(inset), (float2?)null, (float2?)null, ink);
        }
        else
        {
            ConsoleStyle.PushLabelFont();
            string letters = name.Length <= 3 ? name.ToUpperInvariant() : name[..3].ToUpperInvariant();
            var text = ImGui.CalcTextSize(letters);
            list.AddText(min + (size - text) * 0.5f, ink, letters);
            ConsoleStyle.PopFont();
        }
        ConsoleStyle.PopDisabled();
        if (hovered) ImGuiHelper.DrawTooltip(name);
        return pressed;
    }

    private static void Grid(VehicleEditor editor, float thumbnail, float cell, int columns, float gap)
    {
        var view = Program.MainViewport;
        var place = editor.EditingSpace.GetMatrixAsmb2Ego(view.GetCamera());
        var inHand = editor.Highlighted is { Grabbed: true } held ? held.Template : null;
        PartTemplate? under = null;
        ImGui.PushStyleColor(ImGuiCol.Button, in ConsoleStyle.Inset);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, in ConsoleStyle.Frame);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, in ConsoleStyle.TextMuted);
        ImGui.PushStyleColor(ImGuiCol.Border, in ConsoleStyle.Frame);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, ConsoleStyle.FrameRoundingPx);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, ConsoleStyle.WindowBorderThicknessPx);
        var groups = Palette.Groups;
        foreach (var (name, parts) in groups)
        {
            // One run of parts needs no heading; among several, the parts filed under nothing are the others.
            bool open = groups.Count == 1 && name.Length == 0 || Heading(name.Length > 0 ? name : "Other", parts.Count, columns * (cell + gap) - gap);
            if (!open) continue;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i % columns != 0) ImGui.SameLine(0, gap);
                if (Cell(editor, parts[i], thumbnail, inHand, in place, view) is { } hovered) under = hovered;
            }
        }
        if (Palette.ShownCount == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, in ConsoleStyle.TextMuted);
            ImGui.TextWrapped(Palette.CategoryCount == 0 ? "No parts here yet." : "No part matches. Clear the search or the filters.");
            ImGui.PopStyleColor();
        }
        Game.SetHovered(editor, under);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(4);
    }

    /// <summary>A type's heading across the grid: its name, a rule, how many parts. A click folds it. Answers whether it is open.</summary>
    private static bool Heading(string name, int count, float width)
    {
        var folded = Palette.State.Folded;
        bool open = !folded.Contains(name);
        var min = ImGui.GetCursorScreenPos();
        ConsoleStyle.PushLabelFont();
        float height = ImGui.GetFontSize() + 6 * ImGuiHelper.InterfaceScale;
        var size = new float2(width, height);
        if (ImGui.InvisibleButton(name, in size))
        {
            if (!folded.Remove(name)) folded.Add(name);
            Palette.Save();
            open = !open;
        }
        bool hovered = ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        uint ink = ConsoleStyle.ApplyAlpha(hovered ? ConsoleStyle.TextPrimaryU32 : ConsoleStyle.TextLabelU32);
        float middle = min.Y + height / 2, text = min.Y + (height - ImGui.GetFontSize()) / 2;
        string label = (open ? "- " : "+ ") + name.ToUpperInvariant(), number = count.ToString();
        float labelWidth = ImGui.CalcTextSize(label).X, numberWidth = ImGui.CalcTextSize(number).X, pad = 6 * ImGuiHelper.InterfaceScale;
        list.AddText(new float2(min.X, text), ink, label);
        list.AddText(new float2(min.X + width - numberWidth, text), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextMutedU32), number);
        list.AddLine(new float2(min.X + labelWidth + pad, middle), new float2(min.X + width - numberWidth - pad, middle), ConsoleStyle.ApplyAlpha(ConsoleStyle.HairlineU32), MathF.Max(1, ImGuiHelper.InterfaceScale));
        ConsoleStyle.PopFont();
        return open;
    }

    /// <summary>One part: the game's thumbnail button and what the game does with it, plus size tags and the favourite mark.
    /// Answers the part when the pointer is on it.</summary>
    private static PartTemplate? Cell(VehicleEditor editor, PartTemplate head, float thumbnail, PartTemplate? inHand, in double4x4 place, IGameViewport view)
    {
        var part = head.HasVariants ? Game.Remembered(head) : head;
        bool waits = editor.IsEmpty && !Game.AllowedAsRoot(editor, part);
        if (waits) ImGui.BeginDisabled();
        Game.ImageButton(part, editor, thumbnail);
        bool pressed = ImGui.IsItemActivated();
        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var list = ImGui.GetWindowDrawList();
        if (hovered) list.AddRect(in min, in max, ConsoleStyle.ApplyAlpha(ConsoleStyle.TextMutedU32), ConsoleStyle.FrameRoundingPx, ImDrawFlags.None, ConsoleStyle.WindowBorderThicknessPx);
        if (inHand is not null && inHand.VariantHead == part.VariantHead)
            list.AddRect(in min, in max, ConsoleStyle.ApplyAlpha(ConsoleStyle.PendingBorderTintU32), ConsoleStyle.FrameRoundingPx, ImDrawFlags.None, ConsoleStyle.ModifiedTickThicknessPx);
        if (part.HasVariants) Game.VariantMarks(list, min, max, part, hovered && !waits);

        string id = part.VariantHead.Id;
        bool favourite = Palette.State.Favourites.Contains(id);
        SizeTags(list, Catalog.Of(part).Sizes, min, max, part.HasVariants);
        if (favourite) list.AddCircleFilled(min + new float2(8 * ImGuiHelper.InterfaceScale), 3.5f * ImGuiHelper.InterfaceScale, ConsoleStyle.ApplyAlpha(ConsoleStyle.PendingU32));
        if (hovered)
        {
            Tip.Show(editor, part, favourite, "ours");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) Palette.ToggleFavourite(id);
        }

        // A click on a side of a part with variants turns to the next one; anywhere else it takes the part in hand.
        int turn = 0;
        if (pressed && part.HasVariants && !waits)
        {
            float strip = 16 * ImGuiHelper.InterfaceScale;
            if (ImGui.IsMouseHoveringRect(in min, new float2(min.X + strip, max.Y))) turn = -1;
            else if (ImGui.IsMouseHoveringRect(new float2(max.X - strip, min.Y), in max)) turn = 1;
        }
        if (turn != 0)
        {
            Game.CycleVariant(part.VariantHead, turn);
            ImGui.Internal.FocusWindow(null);
            ImGui.GetIO().AddMouseButtonEvent(0, down: false);
        }
        else if (pressed) editor.SpawnPart(part, in place, view);
        if (waits) ImGui.EndDisabled();
        return hovered ? part : null;
    }

    /// <summary>The part's sizes along the bottom of its thumbnail, each in its size's colour: a glance tells what fits what.</summary>
    private static void SizeTags(ImDrawListPtr list, IReadOnlyList<string> sizes, float2 min, float2 max, bool variantDots)
    {
        if (sizes.Count == 0) return;
        float scale = ImGuiHelper.InterfaceScale, pad = 3 * scale;
        ConsoleStyle.PushLabelFont();
        float height = ImGui.GetFontSize() + 2 * scale;
        // Above the row of dots a part with variants has along its bottom edge.
        float x = min.X + pad, bottom = max.Y - pad - (variantDots ? 8 * scale : 0);
        foreach (string size in sizes.Take(3))
        {
            string label = SizeTag.Label(size);
            var (r, g, b) = SizeTag.Colour(size);
            float width = ImGui.CalcTextSize(label).X + pad * 2;
            if (x + width > max.X - pad) break;
            // A diameter is a block of its colour; "surface" says little, and stays quiet.
            bool quiet = label == "SRF";
            uint colour = 0xFF000000u | (uint)b << 16 | (uint)g << 8 | r;
            list.AddRectFilled(new float2(x, bottom - height), new float2(x + width, bottom), ConsoleStyle.ApplyAlpha(quiet ? ConsoleStyle.InsetU32 : colour, quiet ? 0.7f : 1), 2 * scale, ImDrawFlags.None);
            list.AddText(new float2(x + pad, bottom - height + scale), ConsoleStyle.ApplyAlpha(quiet ? ConsoleStyle.TextMutedU32 : 0xFF14110Fu), label);
            x += width + 2 * scale;
        }
        ConsoleStyle.PopFont();
    }
}
