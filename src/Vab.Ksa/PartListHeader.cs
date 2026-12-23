using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using Vab.Core;

namespace Vab.Ksa;

/// <summary>
/// What stays above the part grid while it scrolls: the search box, then the order, the filters, favourites,
/// recent parts and the list's own settings, each a small button, and how many parts are shown.
/// </summary>
internal static class PartListHeader
{
    private static readonly (PartSort Sort, string Name)[] Orders =
    [
        (PartSort.Default, "By type"), (PartSort.Name, "Name"), (PartSort.Mass, "Mass"), (PartSort.Size, "Size"),
        (PartSort.Cost, "Cost"), (PartSort.Tech, "Tech level"), (PartSort.Mod, "Mod"),
    ];

    private static float right;

    internal static void Draw()
    {
        var style = ImGui.GetStyle();
        float width = ImGui.GetContentRegionAvail().X;
        right = ImGui.GetCursorScreenPos().X + width;
        ConsoleStyle.PushWidgetStyle();

        // Search. Ctrl+F jumps to it from anywhere in the editor.
        if (ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false)) ImGui.SetKeyboardFocusHere();
        float clear = Palette.Search.IsEmpty ? 0 : ImGui.GetFrameHeight() + style.ItemSpacing.X;
        ImGui.SetNextItemWidth(width - clear);
        if (ImGui.InputTextWithHint("##VabSearch", "Search all parts (Ctrl+F)", Palette.Search)) Palette.Changed();
        if (!Palette.Search.IsEmpty)
        {
            ImGui.SameLine();
            if (ImGui.Button("x##VabClear", new float2(ImGui.GetFrameHeight())))
            {
                Palette.Search.Clear();
                Palette.Changed();
            }
        }

        var state = Palette.State;
        string order = Orders.First(o => o.Sort == state.Sort).Name;
        if (Switch($"{order}{(state.Descending && state.Sort != PartSort.Default ? " v" : "")}##VabOrder", state.Sort != PartSort.Default, "Order of the parts.", first: true))
            ImGui.OpenPopup("VabOrderMenu");
        int filters = Palette.Sizes.Count + (Palette.Mod.Length > 0 ? 1 : 0);
        if (Switch(filters > 0 ? $"Filter {filters}##VabFilter" : "Filter##VabFilter", filters > 0, "Show only some sizes, or one mod.")) ImGui.OpenPopup("VabFilterMenu");
        if (Switch("Fav##VabFav", Palette.FavouritesOnly, "Favourites only. Right-click a part to make it one."))
        {
            Palette.FavouritesOnly = !Palette.FavouritesOnly;
            Palette.Changed();
        }
        if (Switch("Recent##VabRecent", Palette.RecentOnly, "The parts used last, most recent first."))
        {
            Palette.RecentOnly = !Palette.RecentOnly;
            Palette.Changed();
        }
        if (Switch("View##VabView", false, "Part size, parts per row, where the list stands.")) ImGui.OpenPopup("VabViewMenu");
        if (EditorLooks.Looks.Count(l => l.Ready) > 1 && Switch("Look##VabLook", false, "The next look of the editor.")) EditorLooks.Next();
        OrderMenu();
        FilterMenu();
        ViewMenu();

        ImGui.PushStyleColor(ImGuiCol.Text, in ConsoleStyle.TextMuted);
        ImGui.Text(Palette.ShownCount == Palette.CategoryCount ? $"{Palette.CategoryCount} parts" : $"{Palette.ShownCount} of {Palette.CategoryCount} parts");
        ImGui.PopStyleColor();
        // In a paid career: what the craft costs against the funds in hand, at the line's right end; red when short.
        if (KscCareer.Active && !KscCareer.Sandbox)
        {
            double cost = KscCareer.CraftCost, funds = KscCareer.Funds;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            string bill = $"COST {cost.ToString("#,0", invariant)} / {Math.Floor(funds).ToString("#,0", invariant)}";
            ImGui.SameLine(Math.Max(ImGui.GetCursorPosX(), width - ImGui.CalcTextSize(bill).X));
            if (cost > funds) ImGui.TextColored(new float4(0.95f, 0.35f, 0.25f, 1), bill);
            else ImGui.Text(bill);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Parts and propellant, paid at launch.\nRecovering the vessel pays most of it back.");
        }
        ConsoleStyle.PopWidgetStyle();
        ImGui.Separator();
    }

    /// <summary>A small button that stays lit while on. Buttons flow onto the same line while they fit.</summary>
    private static bool Switch(string label, bool on, string hint = "", bool first = false)
    {
        var style = ImGui.GetStyle();
        float width = ImGui.CalcTextSize(label, true).X + style.FramePadding.X * 2;
        if (!first && ImGui.GetItemRectMax().X + style.ItemSpacing.X + width <= right) ImGui.SameLine();
        if (on) ImGui.PushStyleColor(ImGuiCol.Button, in ConsoleStyle.ActiveTool);
        bool pressed = ImGui.Button(label);
        if (on) ImGui.PopStyleColor();
        if (hint.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(hint);
        return pressed;
    }

    private static void Set(Action change)
    {
        change();
        Palette.Save();
        Palette.Changed();
    }

    private static void OrderMenu()
    {
        if (!ImGui.BeginPopup("VabOrderMenu")) return;
        foreach (var (sort, name) in Orders)
            if (ImGui.Selectable(name, Palette.State.Sort == sort)) Set(() => Palette.State.Sort = sort);
        ImGui.Separator();
        bool descending = Palette.State.Descending;
        if (ImGui.Checkbox("Largest first", ref descending)) Set(() => Palette.State.Descending = descending);
        ImGui.EndPopup();
    }

    private static void FilterMenu()
    {
        if (!ImGui.BeginPopup("VabFilterMenu")) return;
        ImGui.TextDisabled("SIZE");
        foreach (var (name, count) in Palette.Facets.Sizes)
        {
            bool on = Palette.Sizes.Contains(name);
            // The size's colour, as on the parts' tags.
            var (r, g, b) = SizeTag.Colour(name);
            var at = ImGui.GetCursorScreenPos();
            float side = ImGui.GetFrameHeight(), bar = 4 * ImGuiHelper.InterfaceScale;
            ImGui.GetWindowDrawList().AddRectFilled(in at, at + new float2(bar, side), 0xFF000000u | (uint)b << 16 | (uint)g << 8 | r);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + bar * 2);
            if (!ImGui.Checkbox($"{name}   ({count})##VabSize", ref on)) continue;
            if (on) Palette.Sizes.Add(name); else Palette.Sizes.Remove(name);
            Palette.Sizes = [.. Palette.Sizes];  // A new set, so the change is seen.
            Palette.Changed();
        }
        if (Palette.Facets.Sizes.Count == 0) ImGui.TextDisabled("none in this category");
        ImGui.Separator();
        ImGui.TextDisabled("MOD");
        foreach (var (name, count) in Palette.Facets.Mods)
        {
            bool on = Palette.Mod == name;
            if (!ImGui.Checkbox($"{name}   ({count})##VabMod", ref on)) continue;
            Palette.Mod = on ? name : "";
            Palette.Changed();
        }
        if (Palette.Sizes.Count > 0 || Palette.Mod.Length > 0)
        {
            ImGui.Separator();
            if (ImGui.Selectable("Clear filters"))
            {
                Palette.Sizes = [];
                Palette.Mod = "";
                Palette.Changed();
            }
        }
        ImGui.EndPopup();
    }

    private static void ViewMenu()
    {
        if (!ImGui.BeginPopup("VabViewMenu")) return;
        var state = Palette.State;
        ImGui.SetNextItemWidth(180 * ImGuiHelper.InterfaceScale);
        int size = state.ThumbnailSize;
        if (ImGui.SliderInt("Part size", ref size, 56, 144)) Set(() => state.ThumbnailSize = size);
        ImGui.SetNextItemWidth(180 * ImGuiHelper.InterfaceScale);
        int columns = state.Columns;
        if (ImGui.SliderInt("Parts per row", ref columns, 3, 8)) Set(() => state.Columns = columns);
        bool auto = state.Place < 0;
        if (ImGui.Checkbox("Place the list for me", ref auto)) Set(() => state.Place = auto ? -1 : 0);
        if (!auto)
        {
            ImGui.SetNextItemWidth(180 * ImGuiHelper.InterfaceScale);
            float place = (float)state.Place;
            if (ImGui.SliderFloat("Edge to middle", ref place, 0, 1)) Set(() => state.Place = place);
        }
        ImGui.EndPopup();
    }
}
