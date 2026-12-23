using Brutal.ImGuiApi;
using Campaign.Core;

namespace Campaign.Ksa;

/// <summary>
/// The flag pole as KSP1 draws it: its flag browser, a dialog over the space center (its pictures by
/// tools/port_ksp_flag_ui.py in the mod's flagpole/ui folder; the ZTheme look the same drawn from flagpole/ui-ztheme,
/// the tool's --ztheme). "Choose a Flag" over a list of 445 by 485, a heading a group and six flags of 66 a row, each a
/// toggle with its picture and name; Cancel and Accept below, Accept only once a flag is picked; a double click accepts
/// at once. Beside it, in the same skin, what KSP's has not: the agency's flag large and the flags planted. In KSP's
/// pixels.
/// </summary>
internal sealed class FlagKspSkin(KspTheme theme) : ILook
{
    public string Name => theme.Name;

    // KSP's flag browser: the dialog 455 wide, its scroll list 445 by 485, a grid of 66 by 66 with 4 between, six a row.
    private const float WindowW = 455, ListW = 445, ListH = 485, Cell = 66, Spacing = 4, Columns = 6, LabelH = 20, ButtonW = 90, ButtonH = 30;
    private const float SideW = 360, RowH = 44;
    // The dialog's text: window and label (0.718, 0.996, 0), toggle (0.891), button (0.830, 0.958, 0.993).
    private static readonly uint White = Paint.Rgb(0xFFFFFF), Title = Paint.Rgb(0xB7FE00), Toggle = Paint.Rgb(0xE3E3E3),
        ButtonText = Paint.Rgb(0xD4F4FD), Grey = Paint.Rgb(0xA8A8A8);
    private static readonly string[] Needed =
        ["rect_round_dark_transparent", "rect_round_down_dark_veryTransparent", "rect_round_color", "rect_round_down_dark_transparent", "rect_round_highlight"];

    /// <summary>The mod's flagpole folder, given when the flags are installed: each theme's pictures in its folder there (ui, ui-ztheme).</summary>
    internal static string Folder { get; set; } = "";

    private string? looked;
    private bool present, broken;

    private string Own => theme.In(Folder);

    public bool Ready
    {
        get
        {
            if (looked != Own) (looked, present) = (Own, Folder.Length > 0 && Needed.All(n => File.Exists(Path.Combine(Own, n + ".png"))));
            return present && !broken;
        }
    }

    private float scroll, plantedScroll;

    internal void Draw(Paint p, FlagView view)
    {
        if (!Ready) return;
        Paint.Face = Faces.Ksp;
        try { Screen(p, view); }
        finally { Paint.Face = null; }
    }

    private void Screen(Paint p, FlagView view)
    {
        float height = 34 + ListH + 8 + ButtonH + 10, total = WindowW + 12 + SideW;
        float x = (view.Width - total) / 2, y = (view.Height - height) / 2;
        if (!Nine(p, "rect_round_dark_transparent", x, y, WindowW, height, White)) return;
        Heading(p, x + WindowW / 2, y, "Choose a Flag");
        Browser(p, view, x + 5, y + 34);

        // Cancel and Accept, at the right; the other look at the left.
        float rowY = y + 34 + ListH + 8, right = x + WindowW - 5;
        bool picked = FlagPole.Chosen.Length > 0;
        if (Button(p, "Accept", right - ButtonW, rowY, ButtonW, picked))
        {
            FlagPole.Raise(FlagPole.Chosen);
            FlagPole.Close();
        }
        if (Button(p, "Cancel", right - 2 * ButtonW - 8, rowY, ButtonW, true)) FlagPole.Close();
        if (FlagPole.OtherSkin is { } other && Button(p, other + " look", x + 5, rowY, 110, true)) FlagPole.TurnSkin();

        float sideX = x + WindowW + 12;
        Nine(p, "rect_round_dark_transparent", sideX, y, SideW, height, White);
        Heading(p, sideX + SideW / 2, y, "Agency Flag");
        Agency(p, view, sideX + 5, y + 34, SideW - 10, height - 44);
    }

    /// <summary>A window's title, as the skin's window style sets it: bold, centred at the top.</summary>
    private static void Heading(Paint p, float centre, float y, string text)
    {
        Paint.Face = Faces.KspBold ?? Faces.Ksp;
        p.Text(centre, y + 8, 16, Title, text, 0.5f);
        Paint.Face = Faces.Ksp;
    }

    /// <summary>The scroll list: a heading a group of the rack, under it its flags six a row; the wheel or the thumb scrolls it.</summary>
    private void Browser(Paint p, FlagView view, float x, float y)
    {
        const float bar = 15;
        Nine(p, "rect_round_down_dark_veryTransparent", x, y, ListW, ListH, White);
        // Where each heading and flag goes in the list (KSP pixels from its top), and how tall it is.
        var headings = new List<(string Text, float Y)>();
        var places = new List<(string Flag, float X, float Y)>(view.Rack.Count);
        float at = 4;
        int column = 0;
        for (int i = 0; i < view.Rack.Count; i++)
        {
            string flag = view.Rack[i];
            if (i == 0 || FlagModel.Group(flag) != FlagModel.Group(view.Rack[i - 1]))
            {
                if (column > 0) at += Cell + 4;
                else if (i > 0) at += 4 - Spacing;
                headings.Add((FlagPole.Heading(FlagModel.Group(flag)), at));
                at += LabelH + 4;
                column = 0;
            }
            places.Add((flag, 4 + 2 + column * (Cell + Spacing), at));
            if (++column == Columns) (column, at) = (0, at + Cell + Spacing);
        }
        float content = at + (column > 0 ? Cell + 4 : 4 - Spacing) + 4;
        float most = MathF.Max(0, content - ListH);
        bool over = p.MouseX >= x && p.MouseX < x + ListW && p.MouseY >= y && p.MouseY < y + ListH;
        if (over) scroll -= ImGui.GetIO().MouseWheel * (Cell + Spacing);

        // The skin's vertical scrollbar: its track, and a thumb as long as the share of the list in sight.
        float barX = x + ListW - bar;
        Nine(p, "rect_round_down_dark_transparent", barX, y, bar, ListH, White);
        p.Hit("bar", barX, y, bar, ListH);
        float thumb = most > 0 ? MathF.Max(24, ListH * ListH / content) : ListH;
        if (ImGui.IsItemActive() && most > 0) scroll = (p.MouseY - y - thumb / 2) / (ListH - thumb) * most;
        scroll = Math.Clamp(scroll, 0, most);
        Nine(p, "rect_round_color", barX, y + (most > 0 ? (ListH - thumb) * scroll / most : 0), bar, thumb, White);

        if (view.Rack.Count == 0) p.Text(x + 8, y + 8, 13, Toggle, "No flag: the main menu's Flags folder is empty.");
        p.Clip(x, y + 2, ListW - bar, ListH - 4);
        foreach (var (text, hy) in headings)
        {
            float rowY = y + hy - scroll;
            if (rowY + LabelH >= y && rowY <= y + ListH)
            {
                Paint.Face = Faces.KspBold ?? Faces.Ksp;
                p.Text(x + 4, rowY + 2, 14, Title, text);
                Paint.Face = Faces.Ksp;
            }
        }
        for (int i = 0; i < places.Count; i++)
        {
            var (flag, fx, fy) = places[i];
            float cellX = x + fx, cellY = y + fy - scroll;
            if (cellY + Cell < y || cellY > y + ListH) continue;
            ImGui.PushID(i);
            bool clicked = over && p.Hit("flag", cellX, cellY, Cell, Cell);
            bool hovered = over && ImGui.IsItemHovered(), twice = hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
            ImGui.PopID();
            if (clicked) FlagPole.Chosen = flag;
            if (twice)
            {
                FlagPole.Raise(flag);
                FlagPole.Close();
            }
            Flag(p, flag, cellX, cellY, flag == FlagPole.Chosen, hovered);
        }
        p.Unclip();
    }

    /// <summary>One flag, a toggle of the skin: dark plate, sunk when on, lit under the pointer; the picture, the name under it.</summary>
    private void Flag(Paint p, string flag, float x, float y, bool on, bool hovered)
    {
        Nine(p, on ? "rect_round_down_dark_transparent" : hovered ? "rect_round_color" : "rect_round_dark_transparent", x, y, Cell, Cell, White);
        // Inside, 4 in from the sides and 8 from top and bottom: the picture over a name 18 high.
        float pictureH = Cell - 16 - 18, pictureW = MathF.Min(Cell - 8, pictureH * 1.6f);
        Cloth(p, flag, x + (Cell - pictureW) / 2, y + 8, pictureW, pictureH);
        p.Text(x + Cell / 2, y + Cell - 8 - 16, 10, on || hovered ? White : Toggle, Cut(FlagPole.Title(flag), 11), 0.5f);
        if (hovered) ImGui.SetTooltip(FlagPole.Title(flag));
    }

    /// <summary>The agency's flag large with its name, then the flags planted, the latest first.</summary>
    private void Agency(Paint p, FlagView view, float x, float y, float w, float h)
    {
        Nine(p, "rect_round_down_dark_veryTransparent", x, y, w, h, White);
        float pictureW = 256, pictureH = 160, at = y + 12;
        if (view.Current.Length > 0) Cloth(p, view.Current, x + (w - pictureW) / 2, at, pictureW, pictureH);
        at += pictureH + 8;
        p.Text(x + w / 2, at, 14, White, view.Current.Length > 0 ? FlagPole.Title(view.Current) : "No flag", 0.5f);
        p.Text(x + w / 2, at + 18, 11, Grey, view.State.Options.Agency.Length > 0 ? view.State.Options.Agency : "Your agency", 0.5f);
        at += 44;

        var flags = view.State.Flags;
        Paint.Face = Faces.KspBold ?? Faces.Ksp;
        p.Text(x + 6, at, 14, Title, $"Planted Flags [{flags.Length}]");
        Paint.Face = Faces.Ksp;
        at += LabelH + 2;
        float listH = y + h - 6 - at, step = RowH + 2;
        if (flags.Length == 0)
        {
            p.Text(x + 6, at + 4, 12, Grey, "None yet. On EVA, on the ground, press P.");
            return;
        }
        bool over = p.MouseX >= x && p.MouseX < x + w && p.MouseY >= at && p.MouseY < at + listH;
        if (over) plantedScroll -= ImGui.GetIO().MouseWheel * step;
        plantedScroll = Math.Clamp(plantedScroll, 0, MathF.Max(0, flags.Length * step - 2 - listH));
        p.Clip(x, at, w, listH);
        for (int i = 0; i < flags.Length; i++)
        {
            PlantedFlag flag = flags[flags.Length - 1 - i];
            float rowY = at + i * step - plantedScroll;
            if (rowY + RowH < at || rowY > at + listH) continue;
            Nine(p, "rect_round_dark_transparent", x + 4, rowY, w - 8, RowH, White);
            Cloth(p, flag.Picture, x + 10, rowY + 6, 51, 32);
            p.Text(x + 68, rowY + 5, 13, White, Cut(flag.Name, 34));
            p.Text(x + 68, rowY + 23, 10, Grey,
                $"{flag.Body}, {Flags.Date(flag.UniverseSeconds)}" + (flag.PlantedBy.Length > 0 ? ", " + flag.PlantedBy : ""));
        }
        p.Unclip();
    }

    /// <summary>A KSP button of the skin: the rounded plate, lit under the pointer and sunk when pressed; greyed when it cannot.</summary>
    private bool Button(Paint p, string label, float x, float y, float w, bool live)
    {
        if (!live)
        {
            Nine(p, "rect_round_color", x, y, w, ButtonH, Paint.Rgb(0x808080, 0.6f));
            p.Text(x + w / 2, y + 7, 14, Paint.Rgb(0xD4F4FD, 0.4f), label, 0.5f);
            return false;
        }
        bool clicked = p.Hit("button" + label, x, y, w, ButtonH);
        bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
        Nine(p, down ? "rect_round_down_dark_transparent" : over ? "rect_round_highlight" : "rect_round_color", x, y, w, ButtonH, White);
        Paint.Face = Faces.KspBold ?? Faces.Ksp;
        p.Text(x + w / 2, y + 7, 14, down ? Paint.Rgb(0xE6E6E6) : over ? White : ButtonText, label, 0.5f);
        Paint.Face = Faces.Ksp;
        return clicked;
    }

    /// <summary>A flag's picture as KSP's browser shows it, on the plate; a dark one while it loads.</summary>
    private void Cloth(Paint p, string flag, float x, float y, float w, float h)
    {
        if (FlagPole.Picture(flag) is not { } picture)
        {
            p.Box(x, y, w, h, Paint.Rgb(0x0C1014, 0.85f));
            return;
        }
        p.Image(picture.Handle, x, y, w, h, White);
    }

    /// <summary>A picture of the skin drawn in nine pieces, its borders 5 of its pixels; false when it is not there.</summary>
    private bool Nine(Paint p, string name, float x, float y, float w, float h, uint tint)
    {
        if (Get(name) is not { } picture) return false;
        p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, 5, 5, 5, 5, tint);
        return true;
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 2)].TrimEnd() + "...";

    /// <summary>A picture, put on the GPU the first time it is drawn and kept. One that will not load turns this look off.</summary>
    private ImageTexture? Get(string name)
    {
        var picture = ImageTexture.Of(Path.Combine(Own, name + ".png"));
        if (picture is null) broken = true;
        return picture;
    }
}
