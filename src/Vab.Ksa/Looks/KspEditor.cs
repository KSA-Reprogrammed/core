using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using Vab.Core;
using static Vab.Ksa.Looks.Ksp;

namespace Vab.Ksa.Looks;

/// <summary>
/// The editor's part list as KSP1's (from its own pictures by tools/port_ksp_editor_ui.py), in KSP's pixels: the
/// bar with the search box, the column of categories (the arrow brings out a second, of what to list), the parts
/// three abreast under the four orders, the foot with the craft's cost, symmetry and angle snap, the tools beside
/// the list, and KSP's bar across the top of the screen (the craft's name, new, open, save, launch, leave). What the
/// list shows and what a part does are <see cref="Palette"/>'s and the game's, as in this mod's own look.
/// </summary>
internal sealed class KspEditor : IEditorLook
{
    private const float Wide = 298, Foot = 80, Column = 34, Row = 35, Cell = 67, Pitch = 71;
    private static readonly uint White = Paint.Rgb(0xFFFFFF);
    // KSP's column of categories: a button's plate in its filter's colour, its logo at 70%.
    private static readonly uint Custom = Paint.Rgb(0xD8D0C0), Logo = Paint.Rgb(0xFFFFFF, 0.7f);
    private static uint Function => Colour("EditorCategoryButtonColor", Paint.Rgb(0x9AC8E0));
    /// <summary>KSP's logo for each of the game's categories that has one there.</summary>
    private static readonly Dictionary<string, string> Logos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["All"] = "function", ["Aero"] = "aerodynamics", ["Booster"] = "propulsion", ["Capsules"] = "pods", ["Cargo"] = "cargo",
        ["Communication"] = "communication", ["Control"] = "cmdctrl", ["Coupling"] = "coupling", ["Electrical"] = "electrical", ["Engines"] = "engine",
        ["Fuel Tanks"] = "fueltank", ["Landing"] = "ground", ["Payload"] = "payload", ["RCS"] = "propulsion", ["Resources"] = "resource",
        ["Robotics"] = "robotics", ["Science"] = "science", ["Structural"] = "structural", ["Thermal"] = "thermal", ["Utility"] = "utility",
    };
    private static readonly (PartSort Sort, string Name, float X, float Text)[] Orders =
        [(PartSort.Name, "Name", 0, 32), (PartSort.Mass, "Mass", 60, 32), (PartSort.Cost, "Cost", 120, 32), (PartSort.Size, "Size", 180, 26)];
    private static readonly string[] Filters = ["Function", "Favourites", "Recent"];
    private static readonly string[] ToolPictures = ["place", "move", "rotate", "reroot"], ToolNames = ["Place", "Move", "Rotate", "Scale"];

    // KSP's "advanced mode": the column of filters is out.
    internal static bool advanced;
    /// <summary>KSP's order of its categories, by their logos; the game's own that KSP has not come after, as the game orders them.</summary>
    private static readonly string[] Order = ["function", "pods", "fueltank", "engine", "propulsion", "cmdctrl", "structural", "robotics", "coupling", "payload",
        "aerodynamics", "ground", "thermal", "electrical", "communication", "science", "cargo", "resource", "utility"];
    private static float categoryScroll, gridScroll, gridScrollMost;
    private static float? gridScrollTo;

    /// <summary>KSP's editor in a theme: KSP's own pictures, or ZTheme's over them.</summary>
    public KspEditor(KspTheme theme) => this.theme = theme;

    private readonly KspTheme theme;
    public string Name => theme.Name;
    public bool Ready => Has(theme);

    public void Draw(VehicleEditor editor, IGameViewport viewport)
    {
        Use(theme);
        // Under the game's own menu bar, which stays in front of everything.
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, ratio = Sheet.FontRatio(), height = view.WorkSize.Y / unit;
        // KSP's action groups panel stands in the list's place, wider.
        bool actions = ActionPanel.Open;
        float panel = actions ? KspActions.Width : Wide;
        var corner = view.WorkPos + new float2(PartList.Shift(Palette.State.Place, view.WorkSize.X, view.WorkSize.Y, panel * unit), 0);
        float slide = advanced ? 0 : -35;  // KSP's "Simple" state of the panel.
        Game.ListRight(corner.X + (actions ? panel : 329 + slide + 222) * unit);  // past the tools beside the list
        try
        {
            Paint.Face = Regular;
            using (var sheet = new Sheet("##KspParts", corner, new float2(panel * unit, view.WorkSize.Y), unit, Still))
            {
                listFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
                var p = new Paint(ImGui.GetWindowDrawList(), corner, unit, ratio);
                if (sheet.Open && actions) KspActions.Draw(p, editor, height);
                else if (sheet.Open) List(p, editor, corner + new float2(slide * unit, 0), height, unit, ratio);
            }
            Around(editor, view, corner, unit, ratio, panel);
            if (!actions) Tools(editor, corner + new float2((329 + slide) * unit, 59 * unit), unit, ratio);
            KspCrafts.Draw(editor);
        }
        finally { Paint.Face = null; }
    }

    /// <summary>The list and its bar; everything under the bar slides a column to the left while the filters are away.</summary>
    private void List(Paint p, VehicleEditor editor, float2 slid, float height, float unit, float ratio)
    {
        var body = new Paint(p.List, slid, unit, ratio);
        Image(body, "PartListBackground", 0, 26, Wide, height - 26);
        var min = body.Pixel(0, 26);
        if (editor.Highlighted is { Grabbed: true } held && ImGui.IsMouseHoveringRect(in min, body.Pixel(Wide, height))
            && ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            Game.DeleteGrabbed(editor, held);  // A part in hand, dropped on the list, is put away.
        Categories(body, editor, height);
        Sorting(body);
        Grid(body, editor, height, unit, ratio, theme.Name);
        // The foot stands over the parts: a child window begun after theirs.
        ImGui.SetCursorScreenPos(body.Pixel(0, height - Foot - 16));
        ImGui.BeginChild("##KspFoot", new float2?(new float2(Wide * unit, (Foot + 16) * unit)), ImGuiChildFlags.None,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground);
        Footer(new Paint(ImGui.GetWindowDrawList(), slid, unit, ratio), editor, height);
        ImGui.EndChild();
        Bar(p, unit, ratio);
    }

    /// <summary>What stands around the list or the action groups: the rest of the top bar with its keys, the craft's name and description.</summary>
    private void Around(VehicleEditor editor, ImGuiViewportPtr view, float2 corner, float unit, float ratio, float panel)
    {
        // From just inside the list's right edge, so the list's own bar keeps its clicks.
        float listX = (corner.X - view.WorkPos.X) / unit;
        if (listX > 0) Nine(new Paint(ImGui.GetBackgroundDrawList(), view.WorkPos, unit, ratio), "mainBorder_top", 0, 0, listX, 33);
        // As tall as the craft's description hangs while it is out: it is drawn first, from under the bar.
        float hangs = SlideDescription(editor, view, unit);
        using var sheet = new Sheet("##KspTop", corner + new float2(290 * unit, 0),
            new float2(view.WorkSize.X - (listX + 290) * unit, MathF.Max(48, hangs) * unit), unit, Still);
        OverList();
        if (!sheet.Open) return;
        var top = new Paint(ImGui.GetWindowDrawList(), view.WorkPos, unit, ratio);
        ShipDescription(top, editor, view.WorkSize.X / unit);
        TopBar(top, editor, listX, view.WorkSize.X / unit, panel);
    }

    private static bool listFocused;

    /// <summary>
    /// The windows in their order (list, bar, tools) as KSP's canvas: a click lifts the list over the bar's keys, so
    /// while it has the focus the bar and the tools are put back in front of it.
    /// </summary>
    private static void OverList()
    {
        if (listFocused) ImGui.Internal.BringWindowToDisplayFront(ImGui.Internal.GetCurrentWindow());
    }

    // KSP's ship description: a plate 280 by 100, its middle 63 right of the screen's
    // and 20 above its top, so under the bar, until the pointer is on it or on the craft's name, or its words are being
    // typed (and no part is in hand); then 76 below the top; back 0.7 s after. KSP keeps the words in the craft
    // file; KSA's vehicles have none, so the editor's settings keep them by name.
    private static readonly KspSlide Description = new(new float2(63.2f, 20), new float2(63.2f, -76), 15, 0.7f);
    private static readonly ImInputString DescriptionText = new(1024);
    private static string? described;
    internal static bool describing;

    /// <summary>Moves the description a frame on; returns how far down its foot is while it is out (0 when tucked away).</summary>
    private static float SlideDescription(VehicleEditor editor, ImGuiViewportPtr view, float unit)
    {
        float middle = MathF.Round(view.WorkSize.X / unit / 2);
        float mouseX = (ImGui.GetMousePos().X - view.WorkPos.X) / unit, mouseY = (ImGui.GetMousePos().Y - view.WorkPos.Y) / unit;
        float left = middle + Description.At.X - 140, foot = 50 - Description.At.Y;
        bool onName = MathF.Abs(mouseX - middle - 63) <= 140 && mouseY is >= 0 and <= 33;
        bool onPlate = Description.Open && mouseX >= left && mouseX <= left + 280 && mouseY >= 0 && mouseY <= foot;
        Description.Step((onName || onPlate || describing) && editor.Highlighted is not { Grabbed: true }, ImGui.GetIO().DeltaTime);
        return Description.Open ? 50 - Description.At.Y : 0;
    }

    private static void ShipDescription(Paint p, VehicleEditor editor, float width)
    {
        string craft = editor.EditingSpace.Id;
        if (craft != described)
        {
            described = craft;
            DescriptionText.SetValue(Palette.State.Descriptions.GetValueOrDefault(craft, "").AsSpan());
        }
        if (!Description.Open) return;
        float left = MathF.Round(width / 2) + Description.At.X - 140, top = -Description.At.Y - 50, unit = p.Pixel(1, 0).X - p.Pixel(0, 0).X;
        if (Of("ShipNameBackground") is { } plate)
            p.Nine(plate.Handle, left + 7.63f, top - 4.82f, 264.74f, 104.83f, plate.Width, plate.Height, plate.Left, plate.Top, plate.Right, plate.Bottom,
                Paint.Rgb(0xFFFFFF, 0.784f), 0.593f);
        // As KSP's: the words at 13 in lime, its hint in olive while empty.
        float x = left + 16, y = top + 8.85f, size = 13 * LineEm;
        ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), size * unit / Sheet.FontRatio());
        var none = new float4(0, 0, 0, 0);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, in none);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, in none);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, in none);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, in none);
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(0.8621f, 1, 0, 1));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.SetCursorScreenPos(p.Pixel(x, y));
        ImGui.InputTextMultiline("##KspShipText", DescriptionText, new float2(247.9f * unit, 82.7f * unit));
        describing = ImGui.IsItemActive();
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            string words = DescriptionText.ToString().Trim();
            if (words.Length > 0) Palette.State.Descriptions[craft] = words;
            else Palette.State.Descriptions.Remove(craft);
            Palette.Save();
        }
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(5);
        ImGui.PopFont();
        if (DescriptionText.IsEmpty && !describing) p.Text(x, y, size, Paint.Rgb(0xB8C565), "Enter ship description...");
    }

    /// <summary>The bar over the list: the arrow that brings the filters out, and the search box.</summary>
    private static void Bar(Paint p, float unit, float ratio)
    {
        Nine(p, "mainBorder_top", 0, 0, Wide, 33);
        if (p.Hit("advanced", 5, 0, 34, 24)) advanced = !advanced;
        Image(p, (advanced ? "edcat_arrowLeft_" : "edcat_arrowRight_") + (ImGui.IsItemActive() ? "active" : ImGui.IsItemHovered() ? "over" : "normal"), 5, 0, 34, 24);
        if (ImGui.IsItemHovered()) Tip(advanced ? "Simple Mode" : "Advanced Mode");

        Nine(p, "gen_bg_textfield", 47, 3, 237, 20);
        ImGui.PushFont(Regular ?? ImGui.GetFont(), 14 * LineEm * unit / ratio);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, in ConsoleStyle.Transparent);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, in ConsoleStyle.Transparent);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, in ConsoleStyle.Transparent);
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(0.918f, 0.918f, 0.918f, 1));
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, new float4(0.624f, 0.624f, 0.624f, 0.69f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0, MathF.Max(0, (20 * unit - ImGui.GetFontSize()) / 2)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.SetCursorScreenPos(p.Pixel(51, 3));
        ImGui.SetNextItemWidth(229 * unit);
        // Ctrl+F jumps to it from anywhere in the editor.
        if (ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false)) ImGui.SetKeyboardFocusHere();
        if (ImGui.InputTextWithHint("##KspSearch", "", Palette.Search)) Palette.Changed();
        bool typing = ImGui.IsItemActive();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(5);
        ImGui.PopFont();
        if (!Palette.Search.IsEmpty || typing) return;
        // KSP's words in the empty box, in its italic.
        Paint.Face = Italic;
        Mid(p, 51, 13.5f, 14, Paint.Rgb(0x9F9F9F, 0.69f), "Search all parts...");
        Paint.Face = Regular;
    }

    /// <summary>Two columns of buttons: what to list (every part, the favourites, the parts used last), and the categories.</summary>
    private static void Categories(Paint p, VehicleEditor editor, float height)
    {
        float top = 26, bottom = height - Foot;
        p.Clip(0, top, Column * 2, bottom - top);
        for (float y = top; y < bottom; y += Row)
        {
            Image(p, "edcat_bg", 0, y, Column, Row);
            Image(p, "edcat_bg", Column, y, Column, Row);
        }
        int filter = Palette.FavouritesOnly ? 1 : Palette.RecentOnly ? 2 : 0;
        for (int i = 0; advanced && i < Filters.Length; i++)
            if (Button(p, Filters[i], i == 0 ? "All" : "", 0, top + i * Row, filter == i, false))
            {
                (Palette.FavouritesOnly, Palette.RecentOnly) = (i == 1, i == 2);
                Palette.Changed();
            }

        var categories = (Game.Categories() ?? []).OrderBy(c => Logos.TryGetValue(c.Tag, out string? logo) && Array.IndexOf(Order, logo) is >= 0 and var at ? at : Order.Length).ToList();
        var from = p.Pixel(Column, top);
        if (ImGui.IsMouseHoveringRect(in from, p.Pixel(Column * 2, bottom)) && ImGui.IsWindowHovered()) categoryScroll -= ImGui.GetIO().MouseWheel * Row;
        categoryScroll = Math.Clamp(categoryScroll, 0, MathF.Max(0, (categories.Count + 1) * Row - (bottom - top)));
        for (int i = -1; i < categories.Count; i++)
        {
            float y = top + (i + 1) * Row - categoryScroll;
            if (y < top - 16 || y > bottom - 16) continue;
            if (i < 0)
            {
                if (Button(p, "All", "All", Column, y, Game.Category == EditorTag.All, false)) Game.Category = EditorTag.All;
                continue;
            }
            // An empty vehicle starts from a part that can stand alone: categories without one wait.
            var category = categories[i];
            if (Button(p, category.Tag, category.Tag, Column, y, Game.Category.Hash == category.Hash, editor.IsEmpty && !Game.HasRootPart(category))) Game.Category = category;
        }
        p.Unclip();
    }

    /// <summary>A button of a column: its logo where the mod has one for it, else its first letters.</summary>
    private static bool Button(Paint p, string name, string logo, float x, float y, bool chosen, bool waits)
    {
        bool pressed = p.Hit($"column{x}{name}", x, y, Column, 32) && !waits;
        bool hovered = !waits && ImGui.IsItemHovered();
        // The plate in its filter's colour; the logo dark, and white when it is the one on or under the pointer.
        Image(p, "edcat_btn_generic_" + (waits ? "disabled" : chosen ? "active" : hovered ? "over" : "normal"), x, y, Column, 32, x < Column && name != "Function" ? Custom : Function);
        bool lit = chosen || hovered;
        uint ink = Paint.Rgb(lit ? 0xFFFFFFu : 0x000000u, waits ? 0.3f : 0.7f);
        if (Logos.TryGetValue(logo, out string? known) && Of("cat_" + known + (lit ? "_selected" : "")) is { } stock)
            p.Image(stock.Handle, x, y, 32, 32, waits ? Paint.Rgb(0xFFFFFF, 0.3f) : Logo);
        else if (logo.Length > 0 && Icons.Of(logo) is { } picture) p.Image(picture, x + 4, y + 4, 24, 24, ink);
        else
        {
            Paint.Face = Bold;
            Mid(p, x + 17, y + 16, 10, ink, name[..Math.Min(3, name.Length)].ToUpperInvariant(), 0.5f);
            Paint.Face = Regular;
        }
        if (hovered) Tip(name);
        return pressed;
    }

    /// <summary>The four orders over the parts. A press on the one in force turns it round.</summary>
    private static void Sorting(Paint p)
    {
        var state = Palette.State;
        foreach (var (sort, name, at, text) in Orders)
        {
            float x = 69 + at;
            bool on = state.Sort == sort;
            if (p.Hit("order" + name, x, 30, 52, 17))
            {
                (state.Sort, state.Descending) = (sort, on && !state.Descending);
                Palette.Save();
                Palette.Changed();
            }
            if (on) Image(p, state.Descending ? "toggleBtn_sort_down" : "toggleBtn_sort_up", x - 0.5f, 31.5f, 13, 17);
            if (ImGui.IsItemHovered()) Tip("Sort by " + name);
            Mid(p, x + text, 39.25f, 12, White, name, 0.5f);
        }
    }

    /// <summary>The parts, three abreast, and the bar that scrolls them.</summary>
    private static void Grid(Paint p, VehicleEditor editor, float height, float unit, float ratio, string look)
    {
        float top = 48, tall = height - Foot - top;
        Nine(p, "panel4_5c626e_d_r124", 69, top, 213, tall, Paint.Rgb(0xFFFFFF, 0.39f));
        ImGui.SetCursorScreenPos(p.Pixel(71, top + 2));
        ImGui.BeginChild("##KspGrid", new float2?(new float2(209 * unit, (tall - 4) * unit)), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground);
        if (gridScrollTo is { } to) ImGui.SetScrollY(to * unit);
        gridScrollTo = null;
        var g = new Paint(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos(), unit, ratio);
        var view = Program.MainViewport;
        var place = editor.EditingSpace.GetMatrixAsmb2Ego(view.GetCamera());
        var inHand = editor.Highlighted is { Grabbed: true } held ? held.Template : null;
        PartTemplate? under = null;
        int i = 0;
        foreach (var (_, parts) in Palette.Groups)
            foreach (var part in parts)
            {
                if (Part(g, editor, part, i % 3 * Pitch, i / 3 * Pitch, inHand, in place, view, look) is { } hovered) under = hovered;
                i++;
            }
        if (i == 0) Mid(g, 104.5f, 20, 12, Paint.Rgb(0xBFC0C2), Palette.CategoryCount == 0 ? "No parts here yet." : "No part matches.", 0.5f);
        Game.SetHovered(editor, under);
        (gridScroll, gridScrollMost) = (ImGui.GetScrollY() / unit, ImGui.GetScrollMaxY() / unit);
        ImGui.EndChild();

        float dragged = gridScroll;
        KspWidgets.Scrollbar(p, Picture, "gridbar", false, 282, top, 16, tall, tall / (tall + gridScrollMost), gridScrollMost, ref dragged, least: 48);
        if (dragged != gridScroll) gridScrollTo = dragged;
    }

    /// <summary>One part: its plate, its picture, turning under the pointer, and the mark that
    /// changes its variant. A press takes it in hand, the right button makes it a favourite. Answers the part when the pointer is on it.</summary>
    private static PartTemplate? Part(Paint p, VehicleEditor editor, PartTemplate head, float x, float y, PartTemplate? inHand, in double4x4 place, IGameViewport view, string look)
    {
        var part = head.HasVariants ? Game.Remembered(head) : head;
        bool waits = editor.IsEmpty && !Game.AllowedAsRoot(editor, part);
        p.Hit("part" + head.Id, x, y, Cell, Cell);
        bool pressed = ImGui.IsItemActivated() && !waits, hovered = ImGui.IsItemHovered();
        Image(p, waits ? "PartItem_Disabled" : hovered ? "PartItem_Over" : "PartItem_Normal", x, y, Cell, Cell);
        if (inHand is not null && inHand.VariantHead == part.VariantHead) Nine(p, "NodeHighlighter", x - 2, y - 2, Cell + 4, Cell + 4);

        var sampler = Program.LinearClampedSampler;
        bool turning = hovered && !waits && editor.DynamicThumbnail is { } spun && spun.IsReadyFor(part);
        ImTextureRef? picture = turning ? editor.DynamicThumbnail!.GetOrCreateImGuiTexture(sampler) : part.Thumbnail?.GetOrCreateImGuiTexture(sampler);
        // KSP's icon grows by a tenth under the pointer.
        float side = hovered && !waits ? 64 * 1.1f : 64, inset = (Cell - side) / 2;
        if (picture is { } shown) p.Image(shown, x + inset, y + inset, side, side, Paint.Rgb(0xFFFFFF, waits ? 0.4f : 1));

        string id = part.VariantHead.Id;
        bool favourite = Palette.State.Favourites.Contains(id);
        bool onMark = false;
        if (part.HasVariants)
        {
            var from = p.Pixel(x + 4, y + Cell - 17);
            onMark = ImGui.IsMouseHoveringRect(in from, p.Pixel(x + 20, y + Cell - 1));
            Image(p, "Icon_TextureSwitch", x + 6, y + Cell - 17, 12.5f, 16, Paint.Rgb(onMark && hovered ? 0xB2B2B2u : 0xFFFFFFu));
        }
        if (hovered)
        {
            Tip.Show(editor, part, favourite, look);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) Palette.ToggleFavourite(id);
        }
        if (pressed && onMark)
        {
            Game.CycleVariant(part.VariantHead, 1);
            ImGui.Internal.FocusWindow(null);
            ImGui.GetIO().AddMouseButtonEvent(0, down: false);
        }
        else if (pressed) editor.SpawnPart(part, in place, view);
        return hovered ? part : null;
    }

    /// <summary>The foot of the list: what the craft costs in a paid career, symmetry (the right button goes back) and angle snap.</summary>
    private static void Footer(Paint p, VehicleEditor editor, float height)
    {
        float top = height - Foot;
        Nine(p, "partListFooter2", 0, top, Wide, Foot);
        // What the craft costs, hung 17.4 under the foot's top, and in a paid career the agency's funds 21 over its
        // bottom, both 120 in; the cost grey where money does not count.
        bool paid = KscCareer.Active && !KscCareer.Sandbox;
        double cost = KscCareer.Active ? KscCareer.CraftCost : 0, funds = paid ? KscCareer.Funds : 0;
        KspWidgets.Cost(p, Picture, 120, top + 17.4f, cost, Paint.Rgb(!paid ? 0x8A939Cu : cost > funds ? 0xFEB200u : 0xB8CA72u));
        if (paid)
        {
            Paint.Face = Bold;
            KspWidgets.Funds(p, Picture, 120, top + Foot - 21, funds, Colour("tumblerColorPositive", Paint.Rgb(0x000000)));
            Paint.Face = Regular;
        }
        // The three markers. Mass shows the game's own centre of mass markers (lit when on, brighter under the mouse);
        // thrust and lift have none in this game, so they stand switched off.
        bool mass = Game.ShowMass;
        if (p.Hit("mass", 207.8f, top - 4, 32, 32)) Game.ShowMass = mass = !mass;
        bool overMass = ImGui.IsItemHovered();
        Image(p, $"EditorButtons_viewOptions_CoM{(mass ? 0 : 1)}{(overMass ? 3 : 2)}_0", 207.8f, top - 4, 32, 32);
        if (overMass) Tip("Center of Mass: grey dry, blue wet");
        string[] markers = ["CoT12", "CoL13"];
        for (int i = 0; i < markers.Length; i++) Image(p, $"EditorButtons_viewOptions_{markers[i]}_0", 207.8f + (i + 1) * 30.1f, top - 4, 32, 32);

        float x = 232.8f, y = top + 56;
        if (p.Hit("symmetry", x - 28, y - 28, 56, 56)) Game.StepSymmetry(editor, 1);
        bool hovered = ImGui.IsItemHovered();
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) Game.StepSymmetry(editor, -1);
        int sym = Game.Symmetry(editor);
        bool mirror = sym == 1 && Game.MirrorSymmetry;
        string symMap = mirror && Of("EditorButtons_MirrorSymmetry_stateMap_1") is not null
            ? "EditorButtons_MirrorSymmetry_stateMap_1"
            : "EditorButtons_Symmetry_stateMap_" + sym;
        Image(p, "EditorButtons_Symmetry_" + (ImGui.IsItemActive() ? "act" : hovered ? "hover" : "norm") + "_0", x - 28, y - 28, 56, 56);
        Image(p, symMap, x - 36, y - 39, 72, 72);
        if (hovered) Tip(mirror ? "Symmetry: Mirror" : "Symmetry Mode");

        (x, y) = (279.8f, top + 47);
        if (p.Hit("snap", x - 19, y - 19, 38, 38)) editor.RotationSnapping = !editor.RotationSnapping;
        hovered = ImGui.IsItemHovered();
        Image(p, "EditorButtons_Symmetry_" + (ImGui.IsItemActive() ? "act" : hovered ? "hover" : "norm") + "_0", x - 19, y - 19, 38, 38);
        Image(p, editor.RotationSnapping ? "angleSnaps_stateMap00" : "angleSnaps_stateMap01", x - 24, y - 25.7f, 48, 48);
        if (hovered) Tip("Toggle Angle Snap");
    }

    /// <summary>
    /// KSP's bar across the top: the three panels' keys beside the list (parts and action groups turn
    /// the list's place over to each other; crew opens the game's crew window), the craft's name on its plate 63
    /// right of the middle, and at the right new, open, save, launch and leave, where KSP has them.
    /// </summary>
    private void TopBar(Paint p, VehicleEditor editor, float list, float width, float panel)
    {
        // The bar itself, either side of the list's own stretch of it.
        Nine(p, "mainBorder_top", list + panel, 0, width - list - panel, 33);

        // The panel in sight has its key dark (KSP switches it off); the others are lit. Without the campaign mod's
        // action groups, theirs stays dark.
        bool actions = ActionPanel.Open;
        if (!actions) Image(p, "VAB_construction_disabled", list + 293, -8, 48, 48);
        else if (Key(p, "VAB_construction_", ["normal", "over", "active"], list + 293, "Construction")) ActionPanel.Toggle(editor);
        if (actions || !ActionPanel.Ready) Image(p, "VAB_actiongroup_disabled", list + 332, -8, 48, 48);
        else if (Key(p, "VAB_actiongroup_", ["normal", "over", "active"], list + 332, ActionPanel.Word("#autoLOC_900525", "Action Groups"))) ActionPanel.Toggle(editor);
        if (Key(p, "VAB_Crew_", ["Normal", "Over", "Active"], list + 371, "Crew")) CrewAssignmentWindow.Toggle();

        float middle = MathF.Round(width / 2) + 63;
        // The plate: KSP draws it 640 wide squeezed to 0.438 across, its borders shrunk to fit 34 of height; the name
        // in a box 260 wide, 18 high at most and smaller (13 at least) when it is long.
        if (Of("ShipNameBackground") is { } plate)
            p.Nine(plate.Handle, middle - 140, -1, 280, 34, plate.Width, plate.Height, plate.Left, plate.Top, plate.Right, plate.Bottom, White, 0.708f * 0.438f, 0.708f);
        // With KSP's craft browser ported, the name's words and the keys are KSP's (Crafts); without, the keys open what the game has for it.
        bool ksp = KspCrafts.Use(theme);
        ShipName(p, editor, middle);
        if (Key(p, "EditorButtons_New_", ["0", "1", "2"], width - 221, "New") && !editor.IsEmpty)
        {
            if (ksp) Crafts.New(editor);
            else Game.NewVehicle(editor);
        }
        if (Key(p, "EditorButtons_Load_", ["0", "1", "2"], width - 182, "Open"))
        {
            if (ksp) Crafts.Browse(editor);
            else VehicleSaves.Toggle();
        }
        if (Key(p, "EditorButtons_save_", ["0", "1", "2"], width - 143, "Save") && !editor.IsEmpty)
        {
            if (ksp) Crafts.Save(editor);
            else VehicleSaves.Toggle();
        }
        if (Key(p, "EditorButtons_Launch_", ["0", "1", "2"], width - 95, "Launch") && editor.ExistingVehicle is null) Game.Launch(editor);
        if (Key(p, "EditorButtons_exit_", ["0", "1", "2"], width - 47, "Exit"))
        {
            if (ksp) Crafts.Leave(editor);
            else editor.RequestExit();
        }
    }

    private static readonly ImInputString NameText = new(SaveName.MAX_LENGTH + 1);
    private static bool naming, nameFocus, typed;

    /// <summary>
    /// The craft's name on its plate: in a box 260 wide about <paramref name="middle"/>, 18 high
    /// at most and smaller (13 at least) when it is long; a click types in it, and Enter or a click elsewhere names the craft.
    /// </summary>
    private static void ShipName(Paint p, VehicleEditor editor, float middle)
    {
        string name = naming ? NameText.ToString() : Crafts.Name(editor);
        float size = 18, unit = p.Unit;
        for (; size > 13 && Measure(size, name) > 260; size--) { }
        uint ink = Paint.Rgb(0xFFBC00);
        if (!naming)
        {
            p.Clip(middle - 130, 0, 260, 30);
            Mid(p, middle, 13.9f, size, ink, name, 0.5f);
            p.Unclip();
            // The craft of a vessel being changed keeps the vessel's name.
            if (editor.ExistingVehicle is null && p.Hit("shipname", middle - 130, 0, 260, 30, ImGuiMouseCursor.TextInput))
            {
                (naming, nameFocus) = (true, true);
                NameText.SetValue(name);
            }
        }
        else
        {
            // Typed where it is read: from where the words, centred, start.
            float wide = MathF.Min(260, Measure(size, name));
            ImGui.PushFont(Paint.Face ?? ImGui.GetFont(), size * LineEm * unit / Sheet.FontRatio());
            var none = new float4(0, 0, 0, 0);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, in none);
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, in none);
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, in none);
            ImGui.PushStyleColor(ImGuiCol.Text, new float4(1, 0.737f, 0, 1));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(0));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
            ImGui.SetCursorScreenPos(p.Pixel(middle - wide / 2, 13.9f - size * LineEm / 2));
            ImGui.SetNextItemWidth((130 + wide / 2) * unit);
            if (nameFocus) ImGui.SetKeyboardFocusHere();
            bool entered = ImGui.InputText("##KspShipName", NameText, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
            if (entered || (!nameFocus && !ImGui.IsItemActive()))
            {
                naming = false;
                Crafts.Rename(editor, NameText.ToString());
            }
            nameFocus = false;
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(4);
            ImGui.PopFont();
        }
        // The editor's own keys (delete, undo...) wait while a name is typed, as with the game's own name field.
        if (naming || typed) editor.IsUserTyping = naming;
        typed = naming;
    }

    /// <summary>A key of the top bar, 48 across with its middle 16 down: its picture plain, under the pointer, pressed. True when clicked.</summary>
    private static bool Key(Paint p, string picture, string[] states, float x, string says)
    {
        bool pressed = p.Hit(picture, x, 0, 48, 40);
        Image(p, picture + states[ImGui.IsItemActive() ? 2 : ImGui.IsItemHovered() ? 1 : 0], x, -8, 48, 48);
        if (ImGui.IsItemHovered()) Tip(says);
        return pressed;
    }

    /// <summary>Beside the list: KSP's four tools (its re-root stands for the game's scale), the frame the move and turn
    /// tools work in, and the way back to this mod's own look.</summary>
    private static void Tools(VehicleEditor editor, float2 beside, float unit, float ratio)
    {
        using var sheet = new Sheet("##KspTools", beside, new float2(222 * unit, 62 * unit), unit, Still);
        OverList();
        if (!sheet.Open) return;
        var p = new Paint(ImGui.GetWindowDrawList(), beside, unit, ratio);
        int tool = Game.Tool(editor);
        for (int i = 0; i < ToolPictures.Length; i++)
        {
            if (p.Hit("tool" + i, i * 30, 0, 32, 32)) Game.SetTool(editor, i);
            Image(p, "UiElements_" + ToolPictures[i] + (tool == i ? "On" : "Off"), i * 30, 0, 32, 32);
            if (ImGui.IsItemHovered()) Tip(ToolNames[i]);
        }
        if (Plate(p, "look", EditorLooks.Following == "Ours" ?"Our look" : EditorLooks.Following + " look", 130, 4, 90)) EditorLooks.Next();
        if (tool is 1 or 2 && Plate(p, "frame", editor.GizmoIsASMBFrame ? "Absolute" : "Local", 0, 36, 120)) editor.GizmoIsASMBFrame = !editor.GizmoIsASMBFrame;
    }

    /// <summary>KSP's plain button with a word on it.</summary>
    private static bool Plate(Paint p, string id, string text, float x, float y, float w)
    {
        bool pressed = p.Hit(id, x, y, w, 25);
        Nine(p, "TrackingStation_Button_" + (ImGui.IsItemActive() ? "Down" : ImGui.IsItemHovered() ? "Over" : "Normal"), x, y, w, 25);
        Mid(p, x + w / 2, y + 12.5f, 14, White, text, 0.5f);
        return pressed;
    }
}
