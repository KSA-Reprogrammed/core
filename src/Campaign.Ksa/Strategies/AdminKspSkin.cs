using System.Globalization;
using Brutal.ImGuiApi;
using Campaign.Core;
using Campaign.Core.Strategies;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Strategies;

/// <summary>
/// The Administration as KSP1 draws it, from its own pictures (tools/port_ksp_strategies.py, installed in the mod's
/// strategies/ui folder): the room behind, the top bar with its exit, and one panel: the department heads over their
/// strategies on the left, the one picked up on the right with how far to commit to it, and the strategies in force
/// along the bottom. Laid out as KSP's screen is, in its pixels. Taking or cancelling a strategy asks first, as in KSP.
/// The "ZTheme" look is this one drawn from the pictures with ZTheme over them (strategies/ui-ztheme): ZTheme changes
/// pictures only, not the layout nor the text colours here.
/// </summary>
internal sealed class AdminKspSkin(KspTheme theme) : ILook
{
    public string Name => theme.Name;

    private const float RowHeight = 54, Gap = 5, Line = 17;
    private static readonly uint White = Paint.Rgb(0xFFFFFF), Green = Paint.Rgb(0xB4D455), Blue = Paint.Rgb(0x6DCFF6), Yellow = Paint.Rgb(0xE0D503);
    // KSP's skin: a window's title, a button's label, a dialog's text.
    private static readonly uint Title = Paint.Rgb(0xFFD000), ButtonText = Paint.Rgb(0xD3F4FD), Label = Paint.Rgb(0xE5E5E5);
    private static readonly uint Orange = Paint.Rgb(0xDB8310), Refused = Paint.Rgb(0xFF7512), Plain = Paint.Rgb(0xCCCCCC), Effect = Paint.Rgb(0xBEC2AE), Pale = Paint.Rgb(0xDCE1CA);
    private static readonly string[] Needed =
    [
        "defaultBackGround", "mainBorder_top", "EditorButtons_exit_0", "EditorButtons_exit_1", "EditorButtons_exit_2",
        "panel8_434750_u_r", "panel4_5c626e_d_r124", "panel4_44484f_d_r", "panel4_2f323c_d_r", "panel4_2f323c_d_r1", "tab_std_normal",
        "rect_round_dark", "rect_round_color", "rect_round_highlight", "rect_round_down_dark_transparent",
        "scrollbarVbg", "scrollbarVknob", "stratBtn", "stratBtn_over", "stratBtn_select", "stratBtn_select_over",
        "stratBtnNA_normal", "stratBtnNA_normal_over", "stratBtnNA_selected", "stratBtnNA_selected_over",
        "activeStrat_normal", "activeStrat_normal_over", "activeStrat_selected", "activeStrat_selected_over",
        "missc_btn_acceptcontract_normal", "missc_btn_acceptcontract_over", "missc_btn_acceptcontract_active", "missc_btn_acceptcontract_disabled",
        "missc_btn_cancelcontract_normal", "missc_btn_cancelcontract_over", "missc_btn_cancelcontract_active", "missc_btn_cancelcontract_disabled",
        "slider_bg2", "slider_markers2", "slider_knob2", "admin_kerbal_border1",
    ];

    private string? seen;
    private bool present;
    /// <summary>The picture folder of the look drawing now; the folders with a picture that would not load.</summary>
    private static string ui = "";
    private static readonly HashSet<string> Broken = new(StringComparer.Ordinal);

    /// <summary>What the last <see cref="Hit"/> answered; both false while the confirmation is up.</summary>
    private static bool hovered, held;

    public bool Ready
    {
        get
        {
            string folder = StrategyRuntime.Folder.Length > 0 ? theme.In(StrategyRuntime.Folder) : "";
            if (Broken.Contains(folder)) return false;
            if (seen != folder) (seen, present) = (folder, folder.Length > 0 && Needed.All(n => File.Exists(Path.Combine(folder, n + ".png"))));
            return present;
        }
    }

    /// <summary>A line of text in pieces of their own colours, set in from the left.</summary>
    private sealed record Run(string Text, uint Colour);
    private sealed record Row(float Indent, Run[] Runs);

    private float listScroll, textScroll;
    /// <summary>The strategy the confirmation asks about, and whether it is to take it or to cancel it; none when it is not up.</summary>
    private static string? asking;
    private static bool taking;

    /// <summary>Puts the question up for a strategy (to take it, or to cancel it), or takes it down.</summary>
    internal static void Ask(string? id, bool take) => (asking, taking) = (id, take);

    internal void Draw(Paint p, AdminView view)
    {
        if (!Ready) return;
        ui = seen!;
        // KSP's own typeface (Calibri, from its files) where it was ported; the game's otherwise.
        Paint.Face = Faces.Ksp;
        try { Screen(p, view); }
        finally { Paint.Face = null; }
    }

    private void Screen(Paint p, AdminView view)
    {
        float width = view.Width, height = view.Height;

        // The room, filling the screen.
        if (Get("defaultBackGround") is not { } backdrop) return;
        float cover = MathF.Max(width / backdrop.Width, height / backdrop.Height);
        p.Image(backdrop.Handle, (width - backdrop.Width * cover) / 2, (height - backdrop.Height * cover) / 2, backdrop.Width * cover, backdrop.Height * cover, White);

        // The panel: 944 wide, from under the top bar to the bottom.
        float x0 = (width - 944) / 2;
        if (!Nine(p, "panel8_434750_u_r", x0, 10, 944, height - 10, 9, 9, 9, 9, Paint.Rgb(0xFFFFFF, 0.75f))) return;
        float left = x0 + 6, w = 933, top = 42, h = height - top;
        var catalog = view.Content.Strategies;
        if (!StrategyRuntime.Active || catalog.Strategies.Count == 0)
            p.Text(x0 + 472, top + h / 2 - 10, 14, White, "The Administration has no strategies to offer.", 0.5f);
        else
        {
            if (Administration.Chosen.Length > 0 && !catalog.TryGet(Administration.Chosen, out _)) Administration.Chosen = "";
            float upper = h * 0.7f, split = w * 0.6f;
            Heads(p, view, left, top, split - 16);
            Offered(p, view, left, top + 206, split, upper - 206);
            catalog.TryGet(Administration.Chosen, out var strategy);
            Dossier(p, view, strategy, left + split, top, w - split, upper * 0.9f);
            Commitment(p, view, strategy, left + split, top + upper * 0.9f, w - split, upper * 0.1f);
            InForce(p, view, left, top + upper + 5, w, h - upper - 5);
        }

        TopBar(p, view, width);
        if (asking is not null) Confirm(p, view, width, height);
    }

    // ---- The upper left: the heads, and their strategies under them ----

    private static float Column(float stripWidth, int count) => (stripWidth - Gap * (count - 1)) / count;

    /// <summary>The department heads, side by side: a portrait slot each, their name and title under it.</summary>
    private static void Heads(Paint p, AdminView view, float x, float y, float w)
    {
        float h = 198;
        Nine(p, "panel4_2f323c_d_r", x, y, w, h, 5, 5, 5, 5, Paint.Rgb(0xFFFFFF, 0.75f));
        var departments = view.Content.Strategies.Departments;
        if (departments.Count == 0) return;
        float col = Column(w, departments.Count);
        for (int i = 0; i < departments.Count; i++)
        {
            var department = departments[i];
            float ix = x + i * (col + Gap);
            uint colour = Colour(department);
            Nine(p, "panel4_44484f_d_r", ix, y, col, h, 4, 4, 4, 4, White);
            // No portrait to show: the slot stays dark, washed with the department's colour.
            float sx = ix + 4, sy = y + 4, sw = col - 8, sh = h * 0.8f - 8;
            p.Box(sx, sy, sw, sh, Paint.Rgb(0x0C1014, 0.85f));
            p.Box(sx, sy, sw, sh, colour & 0x00FFFFFF | 0x40000000);
            Nine(p, "admin_kerbal_border1", sx, sy, sw, sh, 12, 12, 12, 12, White);
            float ty = y + h * 0.8f + (h * 0.2f - 2 * Line) / 2;
            p.Text(ix + col / 2, ty, 14, colour, department.Head, 0.5f);
            p.Text(ix + col / 2, ty + Line, 14, colour, "(" + department.Title + ")", 0.5f);
        }
    }

    /// <summary>The strategies not in force, in a column under their department's head.</summary>
    private void Offered(Paint p, AdminView view, float x, float y, float w, float h)
    {
        var (state, content) = (view.State, view.Content);
        var departments = content.Strategies.Departments;
        var columns = departments.Select(d => content.Strategies.Strategies.Where(s => s.Department == d.Id && !state.Strategies.ContainsKey(s.Id)).ToList()).ToList();
        float length = (columns.Count == 0 ? 0 : columns.Max(c => c.Count)) * RowHeight;
        var (ix, iy, iw, ih) = Scrolled(p, "offered", x, y, w, h, length, RowHeight, ref listScroll);
        if (departments.Count == 0) return;
        float col = Column(w - 16, departments.Count);
        bool live = Over(p, ix, iy, iw, ih);
        p.Clip(ix, iy, iw, ih);
        for (int i = 0; i < columns.Count; i++)
        {
            float cx = x + i * (col + Gap);
            Nine(p, "panel4_44484f_d_r", cx, iy - listScroll, col, MathF.Max(ih, length), 4, 4, 4, 4, White);
            for (int j = 0; j < columns[i].Count; j++)
            {
                float ry = iy + j * RowHeight - listScroll;
                if (ry + RowHeight < iy || ry > iy + ih) continue;
                Offer(p, view, columns[i][j], cx, ry, col, live);
            }
        }
        p.Unclip();
    }

    /// <summary>One strategy on offer: KSP's button, greyed when it cannot be taken now, with its icon and title.</summary>
    private static void Offer(Paint p, AdminView view, StrategyDefinition strategy, float x, float y, float w, bool live)
    {
        bool clicked = live && Hit(p, "offer" + strategy.Id, x, y, w, RowHeight);
        bool over = live && hovered, mine = strategy.Id == Administration.Chosen;
        bool refused = StrategyRules.Refusal(view.State, view.Content, strategy.Id, Administration.Factor(strategy.Id)) is not null;
        string face = refused
            ? (mine ? "stratBtnNA_selected" : "stratBtnNA_normal") + (over ? "_over" : "")
            : mine ? (over ? "stratBtn_select_over" : "stratBtn_select") : over ? "stratBtn_over" : "stratBtn";
        Nine(p, face, x, y, w, RowHeight, 8, 8, 8, 8, White);
        Icon(p, strategy, x + 4, y + 4, 48);
        // Our face is wider than KSP's: a title whose longest word would not fit is set smaller, never cut.
        float room = w - 60, size = 14;
        float widest = 0;
        foreach (string word in strategy.Title.Split(' ')) widest = MathF.Max(widest, p.Measure(size, word));
        if (widest > room) size *= room / widest;
        var lines = Wrap(p, strategy.Title, size, room);
        float ty = y + (RowHeight - lines.Count * Line) / 2;
        foreach (string line in lines)
        {
            p.Text(x + 56, ty, size, White, line);
            ty += Line;
        }
        if (clicked) Pick(strategy.Id);
    }

    // ---- The upper right: the one picked up ----

    /// <summary>The strategy picked up: its title, what stands in the way, what it is, what it does, what it costs.</summary>
    private void Dossier(Paint p, AdminView view, StrategyDefinition? strategy, float x, float y, float w, float h)
    {
        var state = view.State;
        float bodyW = w - 16 - 4 - 16;
        var rows = new List<Row>();
        bool active = false;
        double factor = 0;
        if (strategy is not null)
        {
            active = state.Strategies.TryGetValue(strategy.Id, out double taken);
            factor = active ? taken : Administration.Factor(strategy.Id);
            if (!active && StrategyRules.Refusal(state, view.Content, strategy.Id, factor) is { } refusal)
            {
                Text(p, rows, refusal, Refused, 0, bodyW);
                rows.Add(new(0, []));
            }
            Text(p, rows, strategy.Description, Plain, 0, bodyW);
            rows.Add(new(0, []));
            rows.Add(new(0, [new("Effects:", Orange)]));
            Effects(p, rows, strategy, factor, state, 0, bodyW);
            rows.Add(new(0, []));
            var cost = StrategyRules.SetupCost(strategy, factor);
            if (!active && (cost.Funds != 0 || cost.Science != 0 || cost.Reputation != 0))
            {
                rows.Add(new(0, [new("Setup Cost:", Orange)]));
                var runs = new List<Run>(3);
                if (cost.Funds != 0) runs.Add(new("F " + F(cost.Funds, "#,0"), Green));
                if (cost.Science != 0) runs.Add(new("S " + F(cost.Science, "0.#"), Blue));
                if (cost.Reputation != 0) runs.Add(new("R " + F(cost.Reputation, "0"), Yellow));
                rows.Add(new(0, [.. runs]));
            }
        }
        float length = strategy is null ? 0 : 55 + rows.Count * Line + 8;
        var (ix, iy, iw, ih) = Scrolled(p, "dossier", x, y, w, h, length, Line * 3, ref textScroll);
        if (strategy is null)
        {
            p.Text(ix + iw / 2, iy + ih / 2 - 10, 14, White, "Nothing selected", 0.5f);
            return;
        }
        p.Clip(ix, iy, iw, ih);
        float at = iy - textScroll;
        Icon(p, strategy, ix + 4, at + 2.5f, 50);
        var title = Wrap(p, strategy.Title, 14, iw * 0.8f - 8);
        float ty = at + (55 - title.Count * Line) / 2;
        foreach (string line in title)
        {
            // Bold, as KSP sets it.
            Paint.Face = Faces.KspBold ?? Faces.Ksp;
            p.Text(ix + iw * 0.2f, ty, 14, Green, line);
            Paint.Face = Faces.Ksp;
            ty += Line;
        }
        Lines(p, rows, ix + 8, at + 55);
        p.Unclip();
    }

    /// <summary>
    /// Under the text: the button that takes or cancels the strategy and, for one not in force, how far to commit to it
    /// (whole percent, set by a click or a drag on the slider).
    /// </summary>
    private void Commitment(Paint p, AdminView view, StrategyDefinition? strategy, float x, float y, float w, float h)
    {
        Nine(p, "panel4_2f323c_d_r", x, y, w, h, 5, 5, 5, 5, Paint.Rgb(0xFFFFFF, 0.75f));
        if (strategy is null) return;
        bool active = view.State.Strategies.ContainsKey(strategy.Id);
        double factor = Administration.Factor(strategy.Id);
        bool refused = !active && StrategyRules.Refusal(view.State, view.Content, strategy.Id, factor) is not null;
        float mid = y + h / 2;

        // The button: 48 by 50, its centre 24 in from the right and 2 below the middle.
        float bw = 48, bh = 50, bx = x + w - 24 - bw / 2, by = mid + 2 - bh / 2;
        string kind = active ? "missc_btn_cancelcontract" : "missc_btn_acceptcontract";
        if (refused) Image(p, kind + "_disabled", bx, by, bw, bh);
        else
        {
            bool clicked = Hit(p, "act", bx, by, bw, bh);
            Image(p, kind + (held ? "_active" : hovered ? "_over" : "_normal"), bx, by, bw, bh);
            if (clicked) Ask(strategy.Id, !active);
        }
        if (active) return;

        int percent = Math.Clamp((int)Math.Round(factor * 100), 1, 100);
        float centre = x + (w - 66) / 2;
        p.Text(centre, mid - 15 - 10, 16, Pale, $"Commitment: {percent}%", 0.5f);
        float sw = 182, sx = centre - sw / 2, knob = 13, travel = sw - knob;
        Hit(p, "commitment", sx, mid + 8 - 13, sw, 26);
        if (held)
        {
            percent = Math.Clamp((int)MathF.Round(1 + (p.MouseX - sx - knob / 2) / travel * 99), 1, 100);
            Administration.SetFactor(strategy.Id, percent / 100.0);
        }
        Nine(p, "slider_bg2", sx, mid + 8 - 8, sw, 16, 4, 0, 4, 0, White);
        Image(p, "slider_markers2", centre - 92, mid + 18 - 5, 184, 10);
        Image(p, "slider_knob2", sx + travel * (percent - 1) / 99f, mid + 8 - 13, knob, 26);
    }

    // ---- The lower part: the strategies in force ----

    private static void InForce(Paint p, AdminView view, float x, float y, float w, float h)
    {
        var (state, content) = (view.State, view.Content);
        Nine(p, "tab_std_normal", x, y, 180, 24, 5, 4, 26, 4, White);
        p.Text(x + 5, y + 3, 14, White, "Active Strategies");
        double most = StrategyRules.MostActive(state, content);
        p.Text(x + 185, y + 3, 14, Pale, $"Active Strategies: {state.Strategies.Count}" + (double.IsInfinity(most) ? "" : $" [Max: {F(most, "0")}]"));
        float py = y + 24, ph = h - 24 - 5;
        Nine(p, "panel4_2f323c_d_r1", x, py, w, ph, 5, 5, 5, 5, Paint.Rgb(0xFFFFFF, 0.75f));
        float ix = x + 2, iy = py + 2, iw = w - 4, ih = ph - 4;
        float itemW = MathF.Max(176, iw / 5);
        var active = state.Strategies.Keys.Order(StringComparer.Ordinal)
            .Select(id => content.Strategies.TryGet(id, out var s) ? s : null).OfType<StrategyDefinition>().ToList();
        p.Clip(ix, iy, iw, ih);
        for (int i = 0; i < active.Count; i++)
        {
            var strategy = active[i];
            float sx = ix + i * itemW;
            bool clicked = Hit(p, "force" + strategy.Id, sx, iy, itemW, ih);
            bool mine = strategy.Id == Administration.Chosen;
            Nine(p, (mine ? "activeStrat_selected" : "activeStrat_normal") + (hovered ? "_over" : ""), sx, iy, itemW, ih, 5, 5, 5, 5, White);
            p.Clip(sx, iy, itemW, ih);
            Icon(p, strategy, sx + 5, iy + 2.5f, 50);
            var title = Wrap(p, strategy.Title + ":", 14, itemW * 0.7f - 5);
            float ty = iy + (55 - title.Count * Line) / 2;
            foreach (string line in title)
            {
                p.Text(sx + itemW * 0.3f, ty, 14, Orange, line);
                ty += Line;
            }
            var rows = new List<Row> { new(0, [new("Effects:", Orange)]) };
            Effects(p, rows, strategy, state.Strategies[strategy.Id], state, 0, itemW - 20);
            Lines(p, rows, sx + 10, iy + 56);
            p.Unclip();
            if (clicked) Pick(strategy.Id);
        }
        p.Unclip();
    }

    // ---- The top bar, and the question before acting ----

    private static void TopBar(Paint p, AdminView view, float width)
    {
        Nine(p, "mainBorder_top", 0, 0, width, 38, 1, 0, 1, 0, White);
        var state = view.State;
        float at = 12;
        foreach (var (text, colour) in new[]
        {
            ("Funds " + F(state.Funds, "#,0"), Green), ("Science " + F(state.ScienceBalance, "0.#"), Blue), ("Reputation " + F(state.Reputation, "0"), Yellow)
        })
            at += p.Text(at, 17 - 9, 14, colour, text) + 24;
        // The exit: 48 wide, its centre 22 in from the right and 17 down.
        if (Get("EditorButtons_exit_0") is { } exit)
        {
            float w = 48, h = w * exit.Height / exit.Width, x = width - 22 - w / 2, y = MathF.Max(0, 17 - h / 2);
            bool clicked = Hit(p, "exit", x, y, w, h);
            string look = held ? "EditorButtons_exit_2" : hovered ? "EditorButtons_exit_1" : "EditorButtons_exit_0";
            if (Get(look) is { } face) p.Image(face.Handle, x, y + h - w * face.Height / face.Width, w, w * face.Height / face.Width, White);
            if (clicked) Administration.Close();
        }
        if (Administration.OtherSkin is { } other && Button(p, asking is null ? "skin" : null, other + " look", width - 56 - 96, 5, 96, 24)) Administration.TurnSkin();
    }

    /// <summary>KSP's question before a strategy is taken or cancelled, over a dimmed screen; nothing else answers while it is up.</summary>
    private void Confirm(Paint p, AdminView view, float width, float height)
    {
        if (asking is not { } id || !view.Content.Strategies.TryGet(id, out var strategy))
        {
            asking = null;
            return;
        }
        float w = 380, pad = 12, textW = w - 2 * pad;
        var rows = new List<Row>();
        if (taking)
        {
            string[] ask = KspWords.Of(strategy.Instant ? "#autoLOC_8003399" : "#autoLOC_439838",
                "Activate this strategy?\n\n" + (strategy.Instant ? "It takes effect at once." : "It stays as set once active.")).Split("\n\n", 2);
            Text(p, rows, ask[0], Label, 0, textW);
            Text(p, rows, ask[^1], Label, 0, textW);
            var cost = StrategyRules.SetupCost(strategy, Administration.Factor(id));
            var parts = new List<string>(3);
            if (cost.Funds != 0) parts.Add(F(cost.Funds, "#,0") + " Funds");
            if (cost.Science != 0) parts.Add(F(cost.Science, "0.#") + " Science");
            if (cost.Reputation != 0) parts.Add(F(cost.Reputation, "0") + " Reputation");
            if (parts.Count > 0)
            {
                rows.Add(new(0, []));
                Text(p, rows, "Setup Cost:", Label, 0, textW);
                Text(p, rows, string.Join(" ", parts), Label, 0, textW);
            }
        }
        else Text(p, rows, KspWords.Of("#autoLOC_439854", "End this strategy?").Trim(), Label, 0, textW);
        rows.Add(new(0, []));
        Text(p, rows, "No Refunds.", Label, 0, textW);

        // As KSP's own dialogs: the dark rounded window, the title in yellow in the middle,
        // and the answers one under the other, each as wide as the text.
        float keyH = 28, keyGap = 4;
        float h = pad + 20 + 8 + rows.Count * Line + 10 + 2 * keyH + keyGap + pad;
        float x = (width - w) / 2, y = (height - h) / 2;
        p.Box(0, 0, width, height, Paint.Rgb(0x000000, 0.5f));
        ImGui.SetNextItemAllowOverlap();
        p.Hit("modal", 0, 0, width, height);
        Nine(p, "rect_round_dark", x, y, w, h, 5, 5, 5, 5, White);
        p.Text(x + w / 2, y + pad, 16, Title, "Confirmation Needed", 0.5f);
        Lines(p, rows, x + pad, y + pad + 20 + 8);
        float keyY = y + h - pad - 2 * keyH - keyGap;
        if (Button(p, "yes", "Yes", x + pad, keyY, textW, keyH))
        {
            if (taking) Administration.Take(id);
            else Administration.Leave(id);
            asking = null;
        }
        if (Button(p, "no", "No", x + pad, keyY + keyH + keyGap, textW, keyH)) asking = null;
    }

    /// <summary>
    /// A button as KSP's skin draws them: the rounded plate, lit under the pointer and sunk when pressed, its label in
    /// the middle. Without an id it is drawn and answers nothing. True when clicked.
    /// </summary>
    private static bool Button(Paint p, string? id, string label, float x, float y, float w, float h)
    {
        bool clicked = id is not null && p.Hit(id, x, y, w, h);
        bool over = id is not null && ImGui.IsItemHovered(), down = id is not null && ImGui.IsItemActive();
        Nine(p, down ? "rect_round_down_dark_transparent" : over ? "rect_round_highlight" : "rect_round_color", x, y, w, h, 5, 5, 5, 5, White);
        p.Text(x + w / 2, y + (h - Line) / 2 + 1, 14, ButtonText, label, 0.5f);
        return clicked;
    }

    // ---- Helpers ----

    /// <summary>Picks a strategy up, or puts it down when it is the one already picked.</summary>
    private static void Pick(string id) => Administration.Chosen = Administration.Chosen == id ? "" : id;

    /// <summary>A list panel with its scrollbar, scrolled with the wheel or the knob; returns the inside of the panel.</summary>
    private static (float X, float Y, float W, float H) Scrolled(Paint p, string id, float x, float y, float w, float h, float length, float step, ref float scroll)
    {
        float listW = w - 16, innerH = h - 4;
        Nine(p, "panel4_5c626e_d_r124", x, y, listW, h, 4, 4, 4, 4, Paint.Rgb(0xFFFFFF, 0.39f));
        float most = MathF.Max(0, length - innerH);
        if (Over(p, x, y, w, h)) scroll -= ImGui.GetIO().MouseWheel * step;

        // The scrollbar: its knob as long as the share of the list in sight, dragged to scroll.
        float barX = x + w - 16;
        Nine(p, "scrollbarVbg", barX, y, 16, h, 1, 4, 2, 4, White);
        Hit(p, "bar" + id, barX, y, 16, h);
        float knob = most > 0 ? MathF.Max(24, h * innerH / (innerH + most)) : h;
        if (held && most > 0) scroll = (p.MouseY - y - knob / 2) / (h - knob) * most;
        scroll = Math.Clamp(scroll, 0, most);
        Nine(p, "scrollbarVknob", barX, y + (most > 0 ? (h - knob) * scroll / most : 0), 16, knob, 0, 12, 0, 12, White);
        return (x + 2, y + 2, listW - 4, innerH);
    }

    /// <summary>The mouse is over a region, and nothing is in front of it.</summary>
    private static bool Over(Paint p, float x, float y, float w, float h) =>
        asking is null && p.MouseX >= x && p.MouseX < x + w && p.MouseY >= y && p.MouseY < y + h;

    /// <summary>An unseen button, as <see cref="Paint.Hit"/>; while the confirmation is up it is not there at all.</summary>
    private static bool Hit(Paint p, string id, float x, float y, float w, float h)
    {
        if (asking is not null) return hovered = held = false;
        bool clicked = p.Hit(id, x, y, w, h);
        (hovered, held) = (ImGui.IsItemHovered(), ImGui.IsItemActive());
        return clicked;
    }

    /// <summary>A strategy's effects as KSP lists them: a star a line, what follows set in under the first.</summary>
    private static void Effects(Paint p, List<Row> rows, StrategyDefinition strategy, double factor, CampaignState state, float indent, float width)
    {
        float star = p.Measure(14, "* ");
        foreach (var effect in strategy.Effects)
        {
            bool first = true;
            foreach (string part in StrategyRules.Describe(effect, factor, state).Split('\n'))
                foreach (string line in Wrap(p, first ? "* " + part : part, 14, width - (first ? 0 : star)))
                {
                    rows.Add(new(indent + (first ? 0 : star), [new(line, Effect)]));
                    first = false;
                }
        }
    }

    private static void Text(Paint p, List<Row> rows, string text, uint colour, float indent, float width)
    {
        foreach (string line in Wrap(p, text, 14, width - indent)) rows.Add(new(indent, [new(line, colour)]));
    }

    /// <summary>Rows of 14 px text, a line each, the pieces of a line a space apart.</summary>
    private static void Lines(Paint p, List<Row> rows, float x, float y)
    {
        float space = p.Measure(14, " ");
        foreach (var row in rows)
        {
            float at = x + row.Indent;
            foreach (var run in row.Runs) at += p.Text(at, y, 14, run.Colour, run.Text) + space * 2;
            y += Line;
        }
    }

    /// <summary>Text broken into lines no wider than a width, at a size, between words.</summary>
    private static List<string> Wrap(Paint p, string text, float size, float width)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && p.Measure(size, longer) > width)
            {
                lines.Add(line);
                line = word;
            }
            else line = longer;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    private static uint Colour(Department department) =>
        uint.TryParse(department.Color, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb) ? Paint.Rgb(rgb) : White;

    private static string F(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>A strategy's icon from the strategies' icons folder; none drawn when it has none.</summary>
    private static void Icon(Paint p, StrategyDefinition strategy, float x, float y, float size)
    {
        if (strategy.Icon.Length > 0 && ImageTexture.Of(Path.Combine(StrategyRuntime.Icons, strategy.Icon)) is { } picture) p.Image(picture.Handle, x, y, size, size, White);
    }

    private static void Image(Paint p, string name, float x, float y, float w, float h)
    {
        if (Get(name) is { } picture) p.Image(picture.Handle, x, y, w, h, White);
    }

    /// <summary>A picture drawn in nine pieces, its borders in its own pixels; false when it is not there.</summary>
    private static bool Nine(Paint p, string name, float x, float y, float w, float h, float left, float top, float right, float bottom, uint tint)
    {
        if (Get(name) is not { } picture) return false;
        p.Nine(picture.Handle, x, y, w, h, picture.Width, picture.Height, left, top, right, bottom, tint);
        return true;
    }

    /// <summary>One of KSP's pictures, put on the GPU the first time it is drawn and kept. One that will not load turns this look off.</summary>
    private static ImageTexture? Get(string name)
    {
        var picture = ImageTexture.Of(Path.Combine(ui, name + ".png"));
        if (picture is null) Broken.Add(ui);
        return picture;
    }
}
