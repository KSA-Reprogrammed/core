using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core.Observation;
using KSA;

namespace Campaign.Ksa.Observation;

/// <summary>
/// The Observation window's KSP look: SCANsat's big map window as its prefab lays it (scansat/ui, scansat/ui-ztheme:
/// tools/port_scansat_ui.py [--ztheme]), drawn bigger for a wide screen, its keys doing what ours do. Which look shows
/// is the shared switch's (<see cref="KspLooks{T}"/>); the version label turns it.
/// </summary>
internal static partial class ObservationWindow
{
    private sealed class Skin(string name, string? folder) : ILook
    {
        private KspLayout? layout;
        private bool read;
        public string Name => name;
        internal string Folder => folder ?? "";
        internal KspLayout? Layout
        {
            get
            {
                if (folder != null && !read) (read, layout) = (true, KspLayout.Load(Path.Combine(folder, "layout.json")));
                return layout;
            }
        }
        public bool Ready => folder == null || Layout != null;
    }

    private static KspLooks<Skin> looks = null!;
    /// <summary>SCANsat's window drawn this much bigger than its prefab (842 x 522), for 1440 lines.</summary>
    private const float KspScale = 1.6f;
    // SCANsat's status bar colours, its settings' track colours per kind.
    private static readonly (string Node, DataKind Kind, uint Colour, string Label)[] StatusBars =
    [
        ("LoSlider", DataKind.AltimetryLo, 0xFFB27300, "LO"), ("HiSlider", DataKind.AltimetryHi, 0xFFB299CC, "HI"),
        ("MultiSlider", DataKind.Biome, 0xFF40E6F2, "MULTI"), ("LoVisSLider", DataKind.VisualLo, 0xFF6BA34F, "VIS LO"),
        ("HiVisSlider", DataKind.VisualHi, 0xFF2E7A1C, "VIS HI"), ("AnomalySlider", DataKind.Anomaly, 0xFF0099E6, "ANOM"),
        ("LoResSlider", DataKind.ResourceLo, 0xFF809900, "RES LO"), ("HiResSlider", DataKind.ResourceHi, 0xFF4FA03A, "RES HI"),
    ];
    private static bool terminator, anomalies = true, flags = true, legend = true, colour = true;

    internal static void Install(string directory)
    {
        string folder = Path.Combine(directory, "scansat");
        looks = new(new Skin("Ours", null), new Skin(KspTheme.Stock.Name, KspTheme.Stock.In(folder)), new Skin(KspTheme.ZTheme.Name, KspTheme.ZTheme.In(folder)));
    }

    private static (ImTextureRef, float, float)? Sprite(string name) =>
        ImageTexture.Of(Path.Combine(looks.Current.Folder, name + ".png")) is { } pic ? (pic.Handle, pic.Width, pic.Height) : null;

    private static void DrawKsp(KspLayout l, CelestialSystem system, Celestial body, SurfaceMap map)
    {
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale * KspScale;
        var root = l.Nodes[0];
        float left = (view.WorkSize.X / unit - root.W) / 2;
        using var sheet = new Sheet("##ObservationKsp", view.WorkPos + new float2(left * unit, 48 * ImGuiHelper.InterfaceScale),
            new float2(root.W * unit, root.H * unit), unit, Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        var face = Paint.Face;
        Paint.Face = Faces.KspNoto ?? face;
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("panel", 0, 0, root.W, root.H);
        KspWindow(sheet.Paint, l, system, body, map);
        Paint.Face = face;
    }

    private static void KspWindow(Paint p, KspLayout l, CelestialSystem system, Celestial body, SurfaceMap map)
    {
        // The chrome as the prefab has it; what SCANsat fills in or swaps at run time is drawn after.
        l.Draw(p, Sprite, 0, 0, 0, l.Nodes.Length, skip: n => n.Name is "RawImage" or "Background" or "Checkmark" or "Fill Area" or "LegendImage"
            || n.Path.Contains("/Resources/ResourceBar", StringComparison.Ordinal) || n.Name == "Resizer");
        const uint text = 0xFFE6E6E6, dim = 0xFF9A9A9A;
        Say(p, l["Window_Title"], "SCANsat Big Map: " + body.Id, text, 13, 0.5f);
        var version = l["Version_Label"];
        if (looks.Other is { } other && Clicked(p, "look", version)) looks.Turn();
        Say(p, version, looks.Other is { } next ? next[..Math.Min(3, next.Length)] : "", dim, 10, 0.5f);
        if (Clicked(p, "close", l["Close_Button"])) Visible = false;
        Say(p, l["Close_Button"], "x", text, 13, 0.5f);

        // Top bar: projection (one), map type, resource, body.
        Say(p, l["Projection_Button/Text"], "Rectangular", text, 11, 0.5f);
        if (Clicked(p, "type", l["Type_Button"])) Layer = (MapLayer)(((int)Layer + 1) % Enum.GetValues<MapLayer>().Length);
        Say(p, l["Type_Button/Text"], Layer.ToString(), text, 11, 0.5f);
        var resources = Resources.ResourceRuntime.Map.ResourcesOf(body.Id);
        if (Clicked(p, "resource", l["Resource_Button"]) && resources.Count > 0)
        {
            resource = resources[(resources.ToList().IndexOf(resource ?? "") + 1) % resources.Count];
            Layer = MapLayer.Resources;
        }
        Say(p, l["Resource_Button/Text"], resource ?? (resources.Count > 0 ? resources[0] : "No resources"), text, 11, 0.5f);
        var bodies = new List<Celestial>();
        foreach (var b in system.All.OfType<Celestial>()) bodies.Add(b);
        int at = Math.Max(0, bodies.FindIndex(b => ReferenceEquals(b, body)));
        var planet = l["Planet_Button"];
        if (Clicked(p, "planet", planet)) BodyId = bodies[(at + 1) % bodies.Count].Id;
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) BodyId = bodies[(at + bodies.Count - 1) % bodies.Count].Id;
        Say(p, l["Planet_Button/Text"], body.Id, text, 11, 0.5f);

        // Toggles: SCANsat's skin swaps their pictures in (off, on).
        Toggle(p, l, "Color_Toggle", ref colour);
        Toggle(p, l, "Terminator_Toggle", ref terminator);
        Toggle(p, l, "Grid_Toggle", ref grid);
        Toggle(p, l, "Orbit_Toggle", ref tracks);
        bool none = false;
        Toggle(p, l, "Waypoint_Toggle", ref none);
        Toggle(p, l, "Anomaly_Toggle", ref anomalies);
        Toggle(p, l, "Flag_Toggle", ref flags);
        Toggle(p, l, "Legend_Toggle", ref legend);
        bool onResources = Layer == MapLayer.Resources;
        if (Toggle(p, l, "Resource_Toggle", ref onResources)) Layer = onResources ? MapLayer.Resources : MapLayer.Altimetry;

        // The map, in SCANsat's frame; the same picture, tracks and readout as ours.
        var raw = l["Map_Box/RawImage"];
        MapIn(p, body, map, raw.X, raw.Y, raw.W, raw.H, out var point);
        if (terminator) Terminator(p, body, raw.X, raw.Y, raw.W, raw.H);

        // Status bar: what is known of the body, kind by kind, in SCANsat's colours.
        var knowledge = CampaignRuntime.State?.Knowledge;
        foreach (var (node, kind, colour, label) in StatusBars)
        {
            var bar = l[node];
            double share = knowledge?.Coverage(body.Id, kind) ?? 0;
            p.Box(bar.X, bar.Y + 2, bar.W, bar.H - 4, 0xFF1E1E1E, 2);
            if (share > 0) p.Box(bar.X, bar.Y + 2, MathF.Max(1, bar.W * (float)share), bar.H - 4, colour, 2);
            // Dark words where a bright fill runs under them (SCANsat's yellow biome bar).
            bool bright = share >= 0.5 && (colour & 0xFF) * 0.3 + (colour >> 8 & 0xFF) * 0.59 + (colour >> 16 & 0xFF) * 0.11 > 150;
            Say(p, bar, $"{label} {share * 100:0}%", bright ? 0xFF141414 : text, 9, 0.5f);
        }

        // Bottom bar: the overlay key lays the map on the planet; the readout says what is under the pointer.
        if (Clicked(p, "overlay", l["Overlay_Button"])) Overlay = !Overlay;
        if (Overlay) p.Frame(l["Overlay_Button"].X, l["Overlay_Button"].Y, l["Overlay_Button"].W, l["Overlay_Button"].H, 0xFF40C0FF, 3, 1.5f);
        Say(p, l["Readout_Text"], Reading(body, map, point) ?? "", text, 10, 0);

        if (legend && Layer is MapLayer.Altimetry or MapLayer.Slope or MapLayer.Resources)
        {
            var bar = l["LegendImage"];
            for (int i = 0; i < 64; i++)
                p.Box(bar.X + bar.W * i / 64, bar.Y + 4, bar.W / 64 + 0.5f, bar.H - 14, Legend(Layer, i / 63f), 0);
            (string a, string b, string c) = Layer switch
            {
                MapLayer.Slope => ("0°", "17°", "35°"),
                MapLayer.Resources => ("0%", "", "max"),
                _ => map.Heights is { } h ? ($"{h.Low:N0} m", $"{(h.Low + h.High) / 2:N0} m", $"{h.High:N0} m") : ("", "", ""),
            };
            Say(p, l["Legend/LegendLabelOne"], a, text, 10, 0.5f);
            Say(p, l["Legend/LegendLabelTwo"], b, text, 10, 0.5f);
            Say(p, l["Legend/LegendLabelThree"], c, text, 10, 0.5f);
        }
    }

    private static uint Legend(MapLayer layer, float t) => layer switch
    {
        MapLayer.Slope => SurfaceMap.SlopeColour(t * 35),
        MapLayer.Resources => SurfaceMap.AbundanceColour(t) | 0xFF000000,
        _ => SurfaceMap.LandColour(t),
    } is var c ? (c & 0xFF00FF00) | ((c >> 16) & 0xFF) | ((c & 0xFF) << 16) : 0;

    /// <summary>The night side shaded: each column's cells under a sun below the horizon, in strips.</summary>
    private static void Terminator(Paint p, Celestial body, float x, float y, float w, float h)
    {
        if (SunPoint(body) is not var (sunLat, sunLon)) return;
        const int columns = 120, rows = 60;
        for (int i = 0; i < columns; i++)
            for (int j = 0; j < rows; j++)
            {
                double lat = 90 - (j + 0.5) * 180 / rows, lon = -180 + (i + 0.5) * 360 / columns;
                double s = Math.Sin(lat * Math.PI / 180) * Math.Sin(sunLat * Math.PI / 180)
                           + Math.Cos(lat * Math.PI / 180) * Math.Cos(sunLat * Math.PI / 180) * Math.Cos((lon - sunLon) * Math.PI / 180);
                if (s < 0) p.Box(x + w * i / columns, y + h * j / rows, w / columns + 0.3f, h / rows + 0.3f, Paint.Rgb(0x000010, 0.38f), 0);
            }
    }

    private static bool Toggle(Paint p, KspLayout l, string name, ref bool on)
    {
        int index = l.Find(name);
        var node = l.Nodes[index];
        var box = l.In(index, "Background");
        bool clicked = Clicked(p, name, node);
        bool over = ImGui.IsItemHovered();
        if (clicked) on = !on;
        l.Picture(p, Sprite, on ? over ? "SCAN_Toggle_On_Hover_Border" : "SCAN_Toggle_Border" : over ? "SCAN_Toggle_Hover_Border" : "toggle_border", box.X, box.Y, box.W, box.H);
        if (on) l.One(p, Sprite, l.In(index, "Checkmark"), 0, 0);
        return clicked;
    }

    private static bool Clicked(Paint p, string id, KspLayout.Node node) => p.Hit("ksp" + id, node.X, node.Y, node.W, node.H);

    private static void Say(Paint p, KspLayout.Node node, string words, uint colour, float size, float align)
    {
        float x = node.X + (align == 0.5f ? node.W / 2 : align == 1 ? node.W : 4);
        p.Text(x, node.Y + (node.H - size * 1.25f) / 2, size, colour, words, align);
    }
}
