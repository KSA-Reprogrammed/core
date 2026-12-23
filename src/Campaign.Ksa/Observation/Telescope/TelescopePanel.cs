using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core.Observation.Telescope;
using KSA;

namespace Campaign.Ksa.Observation.Telescope;

/// <summary>The few pieces the telescope's panel and gallery are drawn with; one kit a look.</summary>
internal abstract class ScopeKit(string name) : ILook
{
    internal enum Ink { Normal, Dim, Good, Warn, Title }

    public string Name => name;
    public abstract bool Ready { get; }
    internal abstract void Frame(Paint p, float x, float y, float w, float h);
    internal abstract bool Button(Paint p, string id, string label, float x, float y, float w, float h, bool on = false);
    internal abstract float Text(Paint p, float x, float y, string text, Ink ink = Ink.Normal, float size = 13, float align = 0);
}

/// <summary>Our look: dark glass-free plates, plain type.</summary>
internal sealed class OursKit() : ScopeKit("Ours")
{
    public override bool Ready => true;

    internal override void Frame(Paint p, float x, float y, float w, float h)
    {
        p.Box(x, y, w, h, Paint.Rgb(0x101419, 0.94f), 3);
        p.Frame(x, y, w, h, Paint.Rgb(0x3A4450), 3);
    }

    internal override bool Button(Paint p, string id, string label, float x, float y, float w, float h, bool on = false)
    {
        bool hit = p.Hit(id, x, y, w, h), over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        p.Box(x, y, w, h, Paint.Rgb(down ? 0x1C2128u : on ? 0x2C5A3Cu : over ? 0x3A4654u : 0x262D36u), 2);
        Text(p, x + w / 2, y + (h - 13 * 1.25f) / 2, label, on ? Ink.Good : Ink.Normal, 13, 0.5f);
        return hit;
    }

    internal override float Text(Paint p, float x, float y, string text, Ink ink = Ink.Normal, float size = 13, float align = 0) =>
        p.Text(x, y, size * 1.25f, Paint.Rgb((uint)(ink switch
        {
            Ink.Dim => 0x8A939C, Ink.Good => 0x6CE07A, Ink.Warn => 0xE0C070, Ink.Title => 0xFFFFFF, _ => 0xE2E6EA
        })), text, align);
}

/// <summary>KSP's look, or ZTheme's: its window and button plates (the pop-up's pictures, tools/port_ksp_popup_ui.py) and Noto Sans.</summary>
internal sealed class KspKit(KspTheme theme, string popups) : ScopeKit(theme.Name)
{
    private const float Border = 4.638f, Scale = 100f / 92.75f;
    private static readonly uint Lime = Paint.Rgb(0xB7FE00), ButtonText = Paint.Rgb(0xD4F4FD), Plate = Paint.Rgb(0xE6E6E6);
    private readonly string folder = theme.In(popups);

    public override bool Ready => File.Exists(Path.Combine(folder, "rect_round_dark.png"));

    private ImageTexture? Sprite(string name) => ImageTexture.Of(Path.Combine(folder, name + ".png"));

    internal override void Frame(Paint p, float x, float y, float w, float h)
    {
        if (Sprite("rect_round_dark_transparent") is { } s) p.Nine(s.Handle, x, y, w, h, s.Width, s.Height, Border, Border, Border, Border, Plate, Scale);
    }

    internal override bool Button(Paint p, string id, string label, float x, float y, float w, float h, bool on = false)
    {
        bool hit = p.Hit(id, x, y, w, h), over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        string plate = down || on ? "rect_round_down_dark_transparent" : over ? "rect_round_highlight" : "rect_round_dark";
        if (Sprite(plate) is { } s)
        {
            float border = down || on ? 5f : over ? 5.565f : Border;
            p.Nine(s.Handle, x, y, w, h, s.Width, s.Height, border, border, border, border, Plate, down || on ? 1f : Scale);
        }
        var face = Paint.Face;
        Paint.Face = Faces.KspNotoBold ?? face;
        p.Text(x + w / 2, y + (h - 13 * 1.2531f) / 2, 13 * 1.2531f, on ? Lime : ButtonText, label, 0.5f);
        Paint.Face = face;
        return hit;
    }

    internal override float Text(Paint p, float x, float y, string text, Ink ink = Ink.Normal, float size = 13, float align = 0)
    {
        var face = Paint.Face;
        Paint.Face = (ink == Ink.Title ? Faces.KspNotoBold : Faces.KspNoto) ?? face;
        float w = p.Text(x, y, size * 1.2531f, ink switch
        {
            Ink.Dim => Paint.Rgb(0x9DB08A), Ink.Good => Lime, Ink.Warn => Paint.Rgb(0xFFC800), Ink.Title => Lime, _ => Paint.Rgb(0xE0E0E0)
        }, text, align);
        Paint.Face = face;
        return w;
    }
}

/// <summary>The telescope's panel beside the round field: zoom, servo, what is in view, pointing, the picture, the gallery.</summary>
internal static class TelescopePanel
{
    private const float W = 300, Pad = 10, Row = 26, Gap = 6;
    private static KspLooks<ScopeKit>? looks;
    private static bool pictures;
    private static int opened = -1;
    private static float scroll;

    /// <summary>The panel's page: the gallery (and the picture opened there, -1 for the list) or the telescope's.</summary>
    internal static void Show(bool gallery, int picture = -1) => (pictures, opened) = (gallery, picture);

    internal static void Install(string modDirectory)
    {
        string popups = Path.Combine(modDirectory, "popup");
        looks = new(new OursKit(), new KspKit(KspTheme.Stock, popups), new KspKit(KspTheme.ZTheme, popups));
        ObservationWindow.Tabs.Add(new("Telescopes", Tab));
    }

    internal static void Draw()
    {
        if (looks is null || Program.MainViewport is not { } viewport) return;
        float unit = ImGuiHelper.InterfaceScale;
        float2 size = new(viewport.Size.X, viewport.Size.Y);
        // Beside the field, on its right, top aligned with it.
        float x = (size.X / 2 + size.Y * 0.48f) / unit + 24, y = size.Y * 0.04f / unit;
        float h = pictures ? 620 : 470;
        using var sheet = new Sheet("##TelescopePanel", viewport.Position + new float2(x, y) * unit, new float2(W, h) * unit, unit, Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        var kit = looks.Current;
        kit.Frame(sheet.Paint, 0, 0, W, h);
        if (pictures) Pictures(sheet.Paint, kit, h); else Scope(sheet.Paint, kit);
    }

    private static void Header(Paint p, ScopeKit kit, string title)
    {
        kit.Text(p, Pad, Pad, title, ScopeKit.Ink.Title, 15);
        if (looks!.Other is { } other && kit.Button(p, "##scopeLook", other, W - Pad - 98, Pad - 2, 64, 22)) looks.Turn();
        if (kit.Button(p, "##scopeClose", "X", W - Pad - 28, Pad - 2, 28, 22)) TelescopeView.Close();
    }

    private static void Scope(Paint p, ScopeKit kit)
    {
        Header(p, kit, "Telescope");
        float y = Pad + 30;
        // Zoom: Tarsier's steps.
        if (kit.Button(p, "##zoomOut", "-", Pad, y, 34, Row)) TelescopeView.ZoomBy(-1);
        if (kit.Button(p, "##zoomIn", "+", W - Pad - 34, y, 34, Row)) TelescopeView.ZoomBy(1);
        kit.Text(p, W / 2, y + 4, $"Zoom {TelescopeView.Zoom}   field {TelescopeView.Angle(TelescopeView.FovDeg)}", ScopeKit.Ink.Normal, 13, 0.5f);
        y += Row + Gap;
        // Servo: a fraction of the field a frame while held, Tarsier's 0.005 of it a tick.
        float b = (W - 2 * Pad - 5 * 4) / 6;
        double step = TelescopeView.FovDeg * 0.01;
        string[] keys = ["<", "^", "v", ">"];
        (double, double)[] moves = [(-step, 0), (0, step), (0, -step), (step, 0)];
        for (int i = 0; i < 4; i++)
        {
            kit.Button(p, "##servo" + i, keys[i], Pad + i * (b + 4), y, b, Row);
            if (ImGui.IsItemActive()) TelescopeView.Nudge(moves[i].Item1, moves[i].Item2);
        }
        if (kit.Button(p, "##servoCentre", "Centre", Pad + 4 * (b + 4), y, b, Row)) TelescopeView.Centre();
        if (kit.Button(p, "##servoLock", "Lock", Pad + 5 * (b + 4), y, b, Row, TelescopeView.Locked)) TelescopeView.Locked = !TelescopeView.Locked;
        y += Row + Gap + 4;
        // In view: the nearest to the centre first; a click picks one.
        kit.Text(p, Pad, y, "Targets", ScopeKit.Ink.Dim);
        y += 20;
        int rows = 0;
        foreach (var s in TelescopeView.Sightings)
        {
            if (rows == 8) break;
            if (s.OffDeg > 60 && s.Id != TelescopeView.Selected) continue;
            bool picked = s.Id == TelescopeView.Selected;
            if (p.Hit("##target" + s.Id, Pad, y, W - 2 * Pad, 20)) TelescopeView.Selected = picked ? null : s.Id;
            if (picked || ImGui.IsItemHovered()) p.Box(Pad - 2, y, W - 2 * Pad + 4, 20, Paint.Rgb(0xFFFFFF, picked ? 0.12f : 0.06f), 2);
            kit.Text(p, Pad + 4, y + 2, s.Title, picked ? ScopeKit.Ink.Title : ScopeKit.Ink.Normal);
            var (word, ink) = s.Hidden ? ("hidden", ScopeKit.Ink.Dim)
                : s.Counts ? ($"in view, {Percent(s)}", ScopeKit.Ink.Good)
                : s.OffDeg < TelescopeView.FovDeg / 2 ? ($"too small, {Percent(s)}", ScopeKit.Ink.Warn)
                : ($"{TelescopeView.Angle(s.OffDeg)} off", ScopeKit.Ink.Dim);
            kit.Text(p, W - Pad - 4, y + 2, word, ink, 12, 1);
            y += 21;
            rows++;
        }
        y = MathF.Max(y, 330);
        // Pointing: the vessel turns to put the axis on the target picked; the servo's lock does the last degree.
        if (TelescopeView.Selected is null) kit.Text(p, Pad, y + 4, "Pick a target to point at it.", ScopeKit.Ink.Dim, 12);
        else if (kit.Button(p, "##point", TelescopeView.Tracking ? "Pointing at target" : "Point vessel at target", Pad, y, W - 2 * Pad, Row, TelescopeView.Tracking))
        {
            TelescopeView.Tracking = !TelescopeView.Tracking;
            TelescopeView.Locked = TelescopeView.Tracking;
        }
        y += Row + Gap;
        if (kit.Button(p, "##capture", Gallery.Busy ? "..." : "Take picture", Pad, y, W - 2 * Pad - 96, Row + 6)) TelescopeView.Capture();
        if (kit.Button(p, "##pictures", $"Pictures {Gallery.Shots.Count}", W - Pad - 90, y, 90, Row + 6)) (pictures, opened) = (true, -1);
        y += Row + 6 + Gap;
        p.Clip(Pad, y, W - 2 * Pad, 40);
        kit.Text(p, Pad, y, TelescopeView.Said, ScopeKit.Ink.Dim, 12);
        p.Unclip();
    }

    private static string Percent(Sighting s) => $"{s.WidthDeg / TelescopeView.FovDeg * 100:0.#} %";

    private static void Pictures(Paint p, ScopeKit kit, float h)
    {
        Header(p, kit, "Pictures");
        float y = Pad + 30;
        if (kit.Button(p, "##back", opened >= 0 ? "List" : "Telescope", Pad, y, 90, Row)) { if (opened >= 0) opened = -1; else pictures = false; }
        Browse(p, kit, Pad, y, W - 2 * Pad, h - y - Pad, 3);
    }

    /// <summary>
    /// The gallery in a region: thumbnails, newest first, three or more across (the wheel scrolls); a click opens one
    /// large with what it shows, from where, when, and where its science is. Its first row is the keys' (y given).
    /// </summary>
    private static void Browse(Paint p, ScopeKit kit, float x, float y, float w, float h, int columns)
    {
        var shots = Gallery.Shots;
        float bottom = y + h;
        if (opened >= shots.Count) opened = -1;
        if (opened >= 0)
        {
            if (kit.Button(p, "##prev", "<", x + w - 74, y, 34, Row)) opened = (opened + shots.Count - 1) % shots.Count;
            if (kit.Button(p, "##next", ">", x + w - 34, y, 34, Row)) opened = (opened + 1) % shots.Count;
            y += Row + Gap;
            var shot = shots[opened];
            float side = MathF.Min(w, bottom - y - 80);
            if (Gallery.Picture(shot, thumbnail: false) is { } picture) p.Image(picture.Handle, x, y, side, side, 0xFFFFFFFF);
            y += side + Gap;
            string status = Gallery.Status(shot);
            kit.Text(p, x, y, shot.Title.Length > 0 ? shot.Title : "(no target)", ScopeKit.Ink.Title);
            kit.Text(p, x, y + 20, $"{shot.Vessel}, at {shot.Body}", ScopeKit.Ink.Normal, 12);
            kit.Text(p, x, y + 38, $"{KspUi.Date(shot.Ut)}   zoom {shot.Zoom}, {TelescopeView.Angle(shot.FovDeg)}", ScopeKit.Ink.Dim, 12);
            kit.Text(p, x, y + 56, status, status == "On board" ? ScopeKit.Ink.Warn : ScopeKit.Ink.Good, 12);
            return;
        }
        y += Row + Gap;
        if (shots.Count == 0) { kit.Text(p, x, y, "No pictures yet.", ScopeKit.Ink.Dim); return; }
        float cell = (w + 5) / columns, tile = cell - 5, top = y;
        int lines = (shots.Count + columns - 1) / columns;
        if (ImGui.IsWindowHovered()) scroll -= ImGui.GetIO().MouseWheel * cell;
        scroll = Math.Clamp(scroll, 0, MathF.Max(0, lines * (cell + 18) - (bottom - top)));
        p.Clip(x, top, w, bottom - top);
        for (int i = shots.Count - 1, n = 0; i >= 0; i--, n++)
        {
            float tx = x + n % columns * cell, ty = top + n / columns * (cell + 18) - scroll;
            if (ty + cell + 18 < top || ty > bottom) continue;
            if (p.Hit("##shot" + i, tx, ty, tile, tile)) opened = i;
            bool over = ImGui.IsItemHovered();
            if (Gallery.Picture(shots[i], thumbnail: true) is { } thumb) p.Image(thumb.Handle, tx, ty, tile, tile, 0xFFFFFFFF);
            if (over) p.Frame(tx, ty, tile, tile, Paint.Rgb(0xFFFFFF, 0.6f));
            kit.Text(p, tx, ty + tile + 1, shots[i].Target.Length > 0 ? shots[i].Target : "-", ScopeKit.Ink.Dim, 11);
        }
        p.Unclip();
    }

    /// <summary>The Observation window's page: the vessel's telescopes, each to look through, and the gallery beside.</summary>
    private static void Tab(ObservationArea area)
    {
        if (looks is null) return;
        var p = new Paint(ImGui.GetWindowDrawList(), area.Position, area.Unit, area.FontRatio);
        var kit = looks.Current;
        float w = area.Size.X / area.Unit, h = area.Size.Y / area.Unit;
        kit.Frame(p, 0, 0, w, h);
        kit.Text(p, Pad, Pad, "Telescopes", ScopeKit.Ink.Title, 15);
        if (looks.Other is { } other && kit.Button(p, "##tabLook", other, 300 - Pad - 64, Pad - 2, 64, 22)) looks.Turn();
        float y = Pad + 30;
        if (Program.ControlledVehicle is not { } vessel) kit.Text(p, Pad, y, "No vessel in flight.", ScopeKit.Ink.Dim);
        else
        {
            int n = 0;
            foreach (var (part, scope) in TelescopeView.Scopes(vessel))
            {
                string name = CampaignRuntime.State?.Equipment.GetValueOrDefault(part.Key)?.PartId is { } id ? CampaignRuntime.PartName(id) : "Telescope";
                kit.Text(p, Pad, y + 4, name, ScopeKit.Ink.Normal);
                kit.Text(p, Pad, y + 22, $"zoom up to {scope.MaxZoom}, {TelescopeView.Angle(Optics.FovDeg(scope.MaxZoom))}", ScopeKit.Ink.Dim, 12);
                if (kit.Button(p, "##look" + n, "Look", 300 - Pad - 70, y + 4, 70, Row))
                {
                    TelescopeView.Open(vessel, part, scope);
                    ObservationWindow.Visible = false;
                }
                y += 46;
                n++;
            }
            if (n == 0) kit.Text(p, Pad, y, "This vessel has no telescope.", ScopeKit.Ink.Dim);
        }
        kit.Text(p, 320, Pad, $"Pictures ({Gallery.Shots.Count})", ScopeKit.Ink.Title, 15);
        Browse(p, kit, 320, Pad + 30, w - 320 - Pad, h - Pad * 2 - 30, Math.Max(3, (int)((w - 330) / 150)));
    }
}
