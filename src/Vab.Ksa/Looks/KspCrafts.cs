using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static Vab.Ksa.Looks.Ksp;

namespace Vab.Ksa.Looks;

/// <summary>
/// What <see cref="Crafts"/> has up, as KSP1 draws it over its editor: the craft browser (its
/// layout, pictures and words by tools/port_ksp_browser_ui.py, in the look's "browser" folder) and the pop-ups of
/// its skin for the questions. KSP's rows show a craft's parts, stages and price; its tabs the hall it was built
/// in; its search the name. A click picks a craft, a second one or Load puts it in the editor, Merge beside the
/// one there. KSA's saves are one folder, so the tree at the left has the one entry and no folder buttons; no
/// Steam tab. In KSP's pixels.
/// </summary>
internal static class KspCrafts
{
    private sealed record Kit(KspLayout Layout, Dictionary<string, float[]> Sizes, string Folder)
    {
        internal readonly Dictionary<string, (ImTextureRef, float, float)?> Pictures = new(StringComparer.Ordinal);
    }

    private const float Wide = 700, Tall = 500, RowTall = 50;
    private const string Good = "<color=#b4d455>", Short = "<color=#db6227>";
    private static readonly Regex Plural = new(@"<<n:(\d)\[([^/\]]*)/([^/\]]*)/([^\]]*)\]>>"), Tag = new("<[^>]+>");
    private static readonly string[] Drawn = ["SubfolderSearch", "AllGameSearch", "SearchInput", "Toggles", "Scrollbar Vertical", "Scrollbar Horizontal", "Footer",
        "btnMerge", "btnCancel", "btnLoad", "btnDelete", "SteaM Listing Loading Holder", "Content"];

    private static readonly Dictionary<string, Kit?> Kits = new(StringComparer.Ordinal);
    private static readonly ImInputString Search = new(64);
    private static Kit? kit;
    private static List<VehicleSave> rows = [];
    private static (int Version, string Hall, string Search) listed = (-1, "", "");
    private static VehicleSave? chosen;
    private static string hall = "vab";
    private static float scroll;
    private static bool wasUp, wasBrowsing;

    /// <summary>Draws from then on with a theme's browser; false when it was not ported: the game's own windows are the way.</summary>
    internal static bool Use(KspTheme theme)
    {
        string folder = Path.Combine(theme.In(Root), "browser");
        if (!Kits.TryGetValue(folder, out kit)) Kits[folder] = kit = Read(folder);
        if (kit is { } k) Crafts.Word = (key, ours) => k.Layout.Words.GetValueOrDefault(key, ours);
        return kit is not null;
    }

    private static Kit? Read(string folder)
    {
        string file = Path.Combine(folder, "layout.json");
        try
        {
            if (KspLayout.Load(file) is not { } layout) return null;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            return new Kit(layout, doc.RootElement.GetProperty("Sprites").Deserialize<Dictionary<string, float[]>>() ?? [], folder);
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException)
        {
            Log.Error($"the craft browser in {folder} could not be read: {e.Message}");
            return null;
        }
    }

    private static (ImTextureRef Handle, float Width, float Height)? Sprite(string name)
    {
        if (kit is not { } k) return null;
        if (k.Pictures.TryGetValue(name, out var picture)) return picture;
        return k.Pictures[name] = k.Sizes.TryGetValue(name, out float[]? s) && s.Length >= 2 && ImageTexture.Of(Path.Combine(k.Folder, name + ".png"))?.Handle is { } handle
            ? (handle, s[0], s[1]) : null;
    }

    /// <summary>The browser and the question, when up, in a window over the whole editor and in front of it.</summary>
    internal static void Draw(VehicleEditor editor)
    {
        bool up = kit is not null && (Crafts.Asked is not null || Crafts.Browsing);
        if (!up)
        {
            wasUp = wasBrowsing = false;
            return;
        }
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale, width = view.WorkSize.X / unit, height = view.WorkSize.Y / unit;
        if (!wasUp) ImGui.SetNextWindowFocus();
        using var sheet = new Sheet("##KspCrafts", view.WorkPos, view.WorkSize, unit, Still);
        ImGui.Internal.BringWindowToDisplayFront(ImGui.Internal.GetCurrentWindow());
        if (!sheet.Open) return;
        var p = sheet.Paint;
        if (Crafts.Browsing)
        {
            // Under a question the browser is seen and waits.
            ImGui.BeginDisabled(Crafts.Asked is not null);
            Browser(p, editor, MathF.Round((width - Wide) / 2), MathF.Round((height - Tall) / 2), view.WorkPos, unit);
            ImGui.EndDisabled();
        }
        if (Crafts.Asked is { } asked)
        {
            int picked = KspPopup.Draw(p, Sprite, width, height, asked.Title, asked.Text, [.. asked.Buttons.Select(b => Tag.Replace(b.Label, ""))]);
            if (picked >= 0) Crafts.Answer(picked);
        }
        (wasUp, wasBrowsing) = (true, Crafts.Browsing);
    }

    private static void Browser(Paint p, VehicleEditor editor, float dx, float dy, float2 origin, float unit)
    {
        KspLayout l = kit!.Layout;
        if (!wasBrowsing)
        {
            // Opened: on the hall's own craft, nothing picked, nothing searched.
            (hall, chosen, scroll) = (Ksc.EditorHall == "sph" ? "sph" : "vab", null, 0);
            Search.SetValue("");
        }
        l.Draw(p, Sprite, dx, dy, 0, l.Find("Row:CraftBrowserWidget"), static n => Drawn.Contains(n.Name), n => n.Name == "Title" ? Crafts.Word("Title", n.Text ?? "") : null);

        // The tree: KSA keeps every craft in the one folder.
        KspLayout.Node tree = l["DirectoryStructure/Scroll View/Viewport"];
        int folder = l.Find("Row:Folder:DirectoryGroup");
        p.Clip(dx + tree.X, dy + tree.Y, tree.W, tree.H);
        l.Draw(p, Sprite, dx + tree.X + 2, dy + tree.Y + 2, folder, l.Nodes[folder].End, static n => n.Name is "ExpansionIcon" or "Content",
            static n => n.Name == "LabelText" ? Crafts.Word("CurrentGame", "Saved craft") : null);
        p.Unclip();

        KspLayout.Node box = l["SearchInput"];
        if (KspWidgets.Search(p, Sprite, "##KspCraftSearch", dx + box.X, dy + box.Y, box.W, box.H, Search, l.In(l.Find("SearchInput"), "Placeholder").Text ?? "", Italic)) scroll = 0;

        foreach (var (name, built) in new[] { ("ToggleVAB", "vab"), ("ToggleSPH", "sph") })
        {
            // A tab: its plate, its word, and over them while it is the one on, the pressed plate and the word lit.
            int at = l.Find(name);
            KspLayout.Node tab = l.Nodes[at], mask = l["ToggleMask"];
            bool on = hall == built;
            if (p.Hit("##craft" + name, dx + tab.X, dy + mask.Y, tab.W, mask.H)) (hall, chosen, scroll) = (built, null, 0);
            p.Clip(dx + mask.X, dy + mask.Y, mask.W, mask.H);
            l.One(p, Sprite, l.Nodes[at + 1], dx, dy, picture: !on && ImGui.IsItemHovered() ? tab.State("Highlighted") : null);
            if (on) l.One(p, Sprite, l.Nodes[at + 3], dx, dy);
            l.One(p, Sprite, l.Nodes[at + (on ? 4 : 2)], dx, dy);
            p.Unclip();
        }

        string search = Search.ToString().Trim();
        if (listed != (Crafts.Version, hall, search))
        {
            (listed, rows) = ((Crafts.Version, hall, search), Crafts.Listed(hall, search));
            if (chosen is not null && !rows.Contains(chosen)) chosen = null;
        }
        VehicleSave? load = List(l, dx, dy, origin, unit);

        if (Button(p, l, "btnMerge", dx, dy, chosen is not null && !editor.IsEmpty)) Crafts.Load(editor, chosen!, merge: true);
        if (Button(p, l, "btnDelete", dx, dy, chosen is not null)) Crafts.Delete(chosen!);
        if (Button(p, l, "btnCancel", dx, dy, true) || ImGui.IsKeyPressed(ImGuiKey.Escape, false)) Crafts.Close();
        if (Button(p, l, "btnLoad", dx, dy, chosen is not null)) load = chosen;
        if (load is not null) Crafts.Load(editor, load, merge: false);
    }

    /// <summary>The craft of the list, in KSP's scroll view; the one clicked twice, to be loaded.</summary>
    private static VehicleSave? List(KspLayout l, float dx, float dy, float2 origin, float unit)
    {
        KspLayout.Node view = l["DirectoryContent/Scroll View/Viewport"], bar = l["DirectoryContent/Scroll View/Scrollbar Vertical"];
        int row = l.Find("Row:CraftBrowserWidget");
        float most = MathF.Max(0, rows.Count * RowTall + 4 - view.H);
        VehicleSave? twice = null;
        var corner = origin + new float2((dx + view.X) * unit, (dy + view.Y) * unit);
        ImGui.SetCursorScreenPos(corner);
        ImGui.BeginChild("##KspCraftList", new float2?(new float2(view.W * unit, view.H * unit)), ImGuiChildFlags.None,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground);
        if (ImGui.IsWindowHovered()) scroll = Math.Clamp(scroll - ImGui.GetIO().MouseWheel * RowTall, 0, most);
        var p = new Paint(ImGui.GetWindowDrawList(), corner, unit, Sheet.FontRatio());
        for (int i = (int)(scroll / RowTall); i < rows.Count && 2 + i * RowTall - scroll < view.H; i++)
        {
            VehicleSave save = rows[i];
            float x = 2, y = 2 + i * RowTall - scroll;
            if (p.Hit("##craft" + save.Id, x, y, l.Nodes[row].W, RowTall))
            {
                chosen = save;
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) twice = save;
            }
            bool picked = ReferenceEquals(chosen, save);
            l.One(p, Sprite, l.Nodes[row + 1], x, y, picture: ImGui.IsItemActive() ? l.Nodes[row].State("Pressed") : ImGui.IsItemHovered() ? l.Nodes[row].State("Highlighted") : null);
            if (picked) l.One(p, Sprite, l.Nodes[row + 3], x, y);
            KspLayout.Node head = l.Nodes[row + (picked ? 4 : 2)];
            Paint.Face = Bold;
            l.One(p, Sprite, head, x, y, p.Fit(head.Size * KspLayout.Em, save.Id, head.W));
            Paint.Face = Regular;
            Crafts.Info info = Crafts.Of(save);
            if (info.Parts >= 0) l.One(p, Sprite, l.Nodes[row + 6], x, y, Lingo(Crafts.Word("Stats", "<<1>> parts, <<2>> stages"), info.Parts, Math.Max(0, info.Stages)));
            if (info.Cost >= 0)
                l.One(p, Sprite, l.Nodes[row + 7], x, y, (info.Cost <= KscCareer.Funds ? Good : Short)
                    + Lingo(Crafts.Word("Cost", "Cost: <<1>>"), info.Cost.ToString("N2", CultureInfo.InvariantCulture)));
            // KSA keeps no picture of a craft: KSP's own for one without, at its size against the row's right.
            KspLayout.Node thumb = l.Nodes[row + 12];
            if (Sprite(thumb.Picture ?? "") is { } generic) p.Image(generic.Handle, x + thumb.X - generic.Width, y + (RowTall - generic.Height) / 2, generic.Width, generic.Height, 0xFFFFFFFF);
        }
        ImGui.EndChild();
        var whole = new Paint(ImGui.GetWindowDrawList(), origin, unit, Sheet.FontRatio());
        KspWidgets.Scrollbar(whole, Sprite, "##KspCraftBar", false, dx + bar.X, dy + bar.Y, bar.W, bar.H, view.H / (view.H + most), most, ref scroll);
        return twice;
    }

    /// <summary>A button of the dialog: its plate by its state (KSP's sprite swap), its word whole once it can be pressed. True when clicked.</summary>
    private static bool Button(Paint p, KspLayout l, string name, float dx, float dy, bool enabled)
    {
        int at = l.Find(name);
        KspLayout.Node plate = l.Nodes[at], word = l.Nodes[at + 1];
        bool clicked = enabled && p.Hit("##craft" + name, dx + plate.X, dy + plate.Y, plate.W, plate.H);
        l.One(p, Sprite, plate, dx, dy, picture: !enabled ? plate.State("Disabled") : ImGui.IsItemActive() ? plate.State("Pressed") : ImGui.IsItemHovered() ? plate.State("Highlighted") : null);
        uint ink = word.Ink;
        if (enabled) word.Ink |= 0xFF000000;
        l.One(p, Sprite, word, dx, dy);
        word.Ink = ink;
        return clicked;
    }

    /// <summary>A line of KSP's with its values in: "&lt;&lt;1&gt;&gt;" a value, "&lt;&lt;n:1[one/one/many]&gt;&gt;" the word for its count.</summary>
    private static string Lingo(string line, params object[] values)
    {
        line = Plural.Replace(line, m => values[m.Groups[1].Value[0] - '1'] is 1 ? m.Groups[2].Value : m.Groups[4].Value);
        for (int i = 0; i < values.Length; i++) line = line.Replace($"<<{i + 1}>>", Convert.ToString(values[i], CultureInfo.InvariantCulture));
        return line;
    }
}
