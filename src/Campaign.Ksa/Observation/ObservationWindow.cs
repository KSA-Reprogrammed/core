using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core.Observation;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Observation;

/// <summary>Where a tab draws: its top-left on screen and its size in pixels, with the window's unit and font ratio.</summary>
internal readonly record struct ObservationArea(float2 Position, float2 Size, float Unit, float FontRatio);

/// <summary>One page of the Observation window. Other modules add theirs (the telescopes' gallery).</summary>
internal sealed record ObservationTab(string Name, Action<ObservationArea> Draw);

/// <summary>
/// The Observation window: a cartography console. Its first page is the big map of a body (SCANsat's), any layer,
/// with the ground tracks of the vessels scanning it and a readout of the point under the cursor; beside it what is
/// known of the body and the scanners at work there. Opened with Alt+M or the SCAN key in map view.
/// </summary>
internal static partial class ObservationWindow
{
    internal static bool Visible;
    /// <summary>Pages after the map, in the order added.</summary>
    internal static readonly List<ObservationTab> Tabs = [];

    internal static MapLayer Layer = MapLayer.Altimetry;
    internal static bool Overlay;
    internal static string? BodyId;
    internal static readonly MapPicture Picture = new("observation-map");

    private const float Width = 1320, Height = 724, MapX = 16, MapY = 64, MapW = 1024, MapH = 512, SideX = MapX + MapW + 16, SideW = Width - SideX - 16;
    private static int page;
    private static string? resource;
    private static bool tracks = true, grid = true;
    private static float zoom = 1;
    private static float2 centre = new(0.5f, 0.5f);
    private static double trackStamp = double.NegativeInfinity;
    private static readonly List<(string Name, List<float2> Line, float2? Now)> trackCache = [];

    private static readonly uint Green = Paint.Rgb(0x9CFF6A), Soft = Paint.Rgb(0x63B544), Faint = Paint.Rgb(0x2F5A22), Trace = Paint.Rgb(0x16280F);
    private static readonly uint Cream = Paint.Rgb(0xEFE8D6), Amber = Paint.Rgb(0xFFB000), Red = Paint.Rgb(0xFF6A50), Ink = Paint.Rgb(0x0B1207);

    internal static void Draw()
    {
        var io = ImGui.GetIO();
        if (!io.WantTextInput && io.KeyAlt && ImGui.IsKeyPressed(ImGuiKey.M, false)) Visible = !Visible;
        if (Program.MainViewport is { Mode: CameraMode.Map } && !Visible) MapKey();
        // The overlay keeps the picture current in map view with the window closed.
        bool overlay = Overlay && Program.MainViewport is { Mode: CameraMode.Map };
        if (!(Visible || overlay) || !Program.IsLoaded || Program.Editor is not null || Universe.CurrentSystem is not { } system) return;
        var body = Chosen(system);
        if (body is null) return;
        var map = MapPicture.Map(body);
        var picked = page == 0 ? MapLayer.Resources == Layer ? Resource(body) : null : null;
        Picture.Update(map, Layer, picked, ImGui.GetTime());
        if (!Visible) return;
        if (looks.Current.Layout is { } layout && page == 0)
        {
            DrawKsp(layout, system, body, map);
            return;
        }

        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        float left = (view.WorkSize.X / unit - Width) / 2;
        using var sheet = new Sheet("##Observation", view.WorkPos + new float2(left * unit, 60 * unit), new float2(Width * unit, Height * unit), unit,
            Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        ImGui.SetNextItemAllowOverlap();
        sheet.Paint.Hit("panel", 0, 0, Width, Height);
        Console(sheet.Paint, system, body, map, unit);
    }

    /// <summary>The body shown: the one chosen, else the one the controlled vessel is at, else home.</summary>
    private static Celestial? Chosen(CelestialSystem system)
    {
        if (BodyId is not null && system.Get(BodyId) is Celestial named) return named;
        var body = Program.ControlledVehicle?.Parent as Celestial ?? system.HomeBody as Celestial;
        BodyId = body?.Id;
        return body;
    }

    private static string? Resource(Celestial body)
    {
        var list = Resources.ResourceRuntime.Map.ResourcesOf(body.Id);
        if (list.Count == 0) return null;
        if (resource is null || !list.Contains(resource)) resource = list.Contains("Ore") ? "Ore" : list[0];
        return resource;
    }

    private static void MapKey()
    {
        var view = ImGui.GetMainViewport();
        float unit = ImGuiHelper.InterfaceScale;
        // Clear of the Tracking Station's panel down the left of the map.
        float left = MathF.Max(view.WorkSize.X / 2 - 520 * unit, Tracking.TrackingStation.Visible ? 540 * unit : 0);
        using var sheet = new Sheet("##ObservationKey", view.WorkPos + new float2(left, view.WorkSize.Y - 64 * unit), new float2(96 * unit, 44 * unit), unit,
            ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        if (sheet.Open && Key(new Paint(ImGui.GetWindowDrawList(), ImGui.GetWindowPos(), unit, 1), "open", "SCAN", 2, 2, 92, false)) Visible = true;
    }

    private static void Console(Paint p, CelestialSystem system, Celestial body, SurfaceMap map, float unit)
    {
        // The rack: dark olive, moulded and screwed down, as the tracking station's.
        p.Slab(0, 0, Width, Height, Paint.Rgb(0x262B20, 0.97f), Paint.Rgb(0x15180F, 0.97f), 12);
        p.Grain(4, 4, Width - 8, Height - 8, (int)(Width * Height / 420), 83);
        p.Line(12, 1, Width - 12, 1, Paint.Rgb(0xFFFFFF, 0.45f), 1);
        foreach (float x in (float[])[14, Width - 14])
            foreach (float y in (float[])[14, Height - 14])
                p.Screw(x, y, Paint.Rgb(0x0A0C08), Paint.Rgb(0x3B4132));

        Paint.Face = Faces.Stamp;
        p.Text(32, 16, 28, Cream, "CARTOGRAPHY");
        Paint.Face = null;

        // Pages: the map, then whatever others added.
        float tabX = 250;
        if (Key(p, "page0", "MAP", tabX, 14, 88, page == 0)) page = 0;
        for (int i = 0; i < Tabs.Count; i++)
            if (Key(p, "page" + (i + 1), Tabs[i].Name.ToUpperInvariant(), tabX + 96 * (i + 1), 14, 88, page == i + 1)) page = i + 1;
        if (Key(p, "close", "CLOSE", Width - 30 - 84, 14, 84, false)) Visible = false;
        if (looks.Other is { } other && Key(p, "look", other.ToUpperInvariant(), Width - 30 - 84 - 96, 14, 88, false)) looks.Turn();
        if (page > 0 && page <= Tabs.Count)
        {
            Well(p, MapX, MapY, Width - 32, Height - MapY - 16);
            Tabs[page - 1].Draw(new(p.Pixel(MapX, MapY), new float2((Width - 32) * unit, (Height - MapY - 16) * unit), unit, Sheet.FontRatio()));
            return;
        }

        // Body: back and forth through the bodies with a surface.
        var bodies = new List<Celestial>();
        foreach (var b in system.All.OfType<Celestial>()) bodies.Add(b);
        int at = Math.Max(0, bodies.FindIndex(b => ReferenceEquals(b, body)));
        if (Key(p, "prev", "<", Width - 520, 14, 36, false)) BodyId = bodies[(at + bodies.Count - 1) % bodies.Count].Id;
        p.Text(Width - 390, 24, 16, Green, body.Id.ToUpperInvariant(), 0.5f, glow: true);
        if (Key(p, "next", ">", Width - 296, 14, 36, false)) BodyId = bodies[(at + 1) % bodies.Count].Id;

        MapWell(p, body, map, unit);
        Side(p, body, map);
    }

    // ------------------------------------------------------------------ the map

    private static void MapWell(Paint p, Celestial body, SurfaceMap map, float unit)
    {
        Well(p, MapX - 4, MapY - 4, MapW + 8, MapH + 8);
        MapIn(p, body, map, MapX, MapY, MapW, MapH, out var point);
        Readout(p, body, map, point);
    }

    /// <summary>
    /// The map in a rect (panel units): the picture, grid, tracks and anomalies, zoomed and panned; a wheel zooms about
    /// the pointer and a drag pans. <paramref name="point"/> is the place under the pointer, if it is over the map.
    /// </summary>
    private static void MapIn(Paint p, Celestial body, SurfaceMap map, float x0, float y0, float w, float h, out (double Lat, double Lon)? point)
    {
        p.Clip(x0, y0, w, h);
        p.Box(x0, y0, w, h, Paint.Rgb(0x050804, 0.85f), 0);
        float2 uv0 = centre - new float2(0.5f / zoom), uv1 = centre + new float2(0.5f / zoom);
        float2 ToMap(double lat, double lon) => new(
            x0 + ((float)((lon + 180) / 360) - uv0.X) / (uv1.X - uv0.X) * w,
            y0 + ((float)((90 - lat) / 180) - uv0.Y) / (uv1.Y - uv0.Y) * h);

        if (Picture.Texture is { } texture) p.Image(texture.Handle, x0, y0, w, h, uv0, uv1, 0xFFFFFFFF);
        if (grid)
            for (int g = -150; g <= 180; g += 30)
            {
                var a = ToMap(90, g);
                p.Line(a.X, y0, a.X, y0 + h, Paint.Rgb(0x9CFF6A, g == 0 ? 0.22f : 0.10f), 1);
                if (g > -90 && g < 90) { var c = ToMap(g, -180); p.Line(x0, c.Y, x0 + w, c.Y, Paint.Rgb(0x9CFF6A, g == 0 ? 0.22f : 0.10f), 1); }
            }
        if (tracks) Tracks(p, body, ToMap);
        Anomalies(p, body, ToMap);
        p.Unclip();

        if (!map.Ready)
        {
            p.Box(x0 + w / 2 - 150, y0 + h / 2 - 18, 300, 36, Paint.Rgb(0x000000, 0.6f), 6);
            p.Text(x0 + w / 2, y0 + h / 2 - 8, 13, Green, $"SURVEYING TERRAIN {map.Progress * 100:0}%", 0.5f, glow: true);
        }

        ImGui.SetNextItemAllowOverlap();
        p.Hit("map", x0, y0, w, h);
        bool over = ImGui.IsItemHovered();
        float mx = Math.Clamp((p.MouseX - x0) / w, 0, 1), my = Math.Clamp((p.MouseY - y0) / h, 0, 1);
        var under = uv0 + new float2(mx, my) * (uv1 - uv0);
        if (over)
        {
            float wheel = ImGui.GetIO().MouseWheel;
            if (wheel != 0)
            {
                float next = Math.Clamp(zoom * MathF.Pow(1.25f, wheel), 1, 12);
                centre = under - (under - centre) * (zoom / next);
                zoom = next;
            }
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                centre -= ImGui.GetIO().MouseDelta / p.Unit / new float2(w, h) / zoom;
        }
        float half = 0.5f / zoom;
        centre = new(Math.Clamp(centre.X, half, 1 - half), Math.Clamp(centre.Y, half, 1 - half));
        point = over ? (90 - under.Y * 180, under.X * 360 - 180) : null;
    }

    private static void Tracks(Paint p, Celestial body, Func<double, double, float2> toMap)
    {
        double now = Universe.GetElapsedSeconds();
        if (now - trackStamp > 2 || now < trackStamp)
        {
            trackStamp = now;
            trackCache.Clear();
            foreach (var sweep in ScanRuntime.Sweeps.Values)
            {
                if (!ReferenceEquals(sweep.Body, body)) continue;
                var line = new List<float2>();
                float2? here = null;
                if (sweep.Track is not null && sweep.Vessel.Orbit is { } orbit && orbit.Period is > 0 and < double.PositiveInfinity)
                    for (int k = 0; k <= 240; k++)
                    {
                        var s = sweep.Here(now + orbit.Period * k / 240, ground: false);
                        line.Add(new((float)s.LatDeg, (float)s.LonDeg));
                    }
                var at = sweep.Here(now, ground: sweep.Track is null);
                here = new((float)at.LatDeg, (float)at.LonDeg);
                trackCache.Add((sweep.Vessel.Id, line, here));
            }
        }
        foreach (var (name, line, here) in trackCache)
        {
            for (int k = 1; k < line.Count; k++)
            {
                if (MathF.Abs(line[k].Y - line[k - 1].Y) > 180) continue;
                var a = toMap(line[k - 1].X, line[k - 1].Y); var b = toMap(line[k].X, line[k].Y);
                p.Line(a.X, a.Y, b.X, b.Y, Paint.Rgb(0xFFB000, 0.55f), 1.4f);
            }
            if (here is { } h)
            {
                var c = toMap(h.X, h.Y);
                p.Ring(c.X, c.Y, 6, Amber, 2);
                p.Dot(c.X, c.Y, 2, Amber);
                p.Text(c.X + 9, c.Y - 7, 11, Amber, name.ToUpperInvariant());
            }
        }
    }

    /// <summary>Flags planted on the body: anomalies of a kind, seen once an anomaly scan covered them, named once seen up close.</summary>
    private static void Anomalies(Paint p, Celestial body, Func<double, double, float2> toMap)
    {
        if (CampaignRuntime.State is not { } state || !flags) return;
        foreach (var flag in state.Flags)
        {
            if (flag.Body != body.Id || !state.Knowledge.Known(body.Id, DataKind.Anomaly, flag.Latitude, flag.Longitude)) continue;
            var c = toMap(flag.Latitude, flag.Longitude);
            p.List.AddTriangleFilled(p.Pixel(c.X, c.Y - 7), p.Pixel(c.X + 6, c.Y + 4), p.Pixel(c.X - 6, c.Y + 4), Red);
            if (state.Knowledge.Known(body.Id, DataKind.AnomalyDetail, flag.Latitude, flag.Longitude))
                p.Text(c.X + 9, c.Y - 7, 11, Cream, flag.Name.ToUpperInvariant());
        }
    }

    /// <summary>Under the map: what is known of the point under the pointer, each figure only as far as its kind is.</summary>
    private static void Readout(Paint p, Celestial body, SurfaceMap map, (double Lat, double Lon)? point)
    {
        float y = MapY + MapH + 12;
        Well(p, MapX - 4, y, MapW + 8, 56);
        if (Figures(body, map, point) is not { } figures)
        {
            p.Text(MapX + 12, y + 20, 13, Faint, "POINT AT THE MAP FOR A READING. WHEEL ZOOMS, DRAG PANS.");
            return;
        }
        float x = MapX + 12;
        foreach (var (label, value) in figures)
        {
            p.Text(x, y + 9, 10, Soft, label);
            float w = p.Text(x, y + 25, 14, Green, value.ToUpperInvariant(), glow: true);
            x += MathF.Max(90, w + 26);
        }
    }

    /// <summary>The readout on one line, as SCANsat's.</summary>
    private static string? Reading(Celestial body, SurfaceMap map, (double Lat, double Lon)? point) =>
        Figures(body, map, point) is { } figures ? string.Join("   ", figures.Select(f => $"{f.Label[0]}{f.Label[1..].ToLowerInvariant()}: {f.Value}")) : null;

    /// <summary>What is known of a point: each figure only as far as its kind is.</summary>
    private static (string Label, string Value)[]? Figures(Celestial body, SurfaceMap map, (double Lat, double Lon)? point)
    {
        if (point is not { } at || CampaignRuntime.State is not { } state) return null;
        var k = state.Knowledge;
        bool Has(DataKind kind) => k.Known(body.Id, kind, at.Lat, at.Lon);
        string altitude = Has(DataKind.AltimetryHi) && map.HeightAt(at.Lat, at.Lon) is { } h ? $"{h:N0} m"
            : Has(DataKind.AltimetryLo) && map.HeightAt(Math.Floor(at.Lat) + 0.5, Math.Floor(at.Lon) + 0.5) is { } hl ? $"~{Math.Round(hl / 500) * 500:N0} m" : "--";
        string slope = Has(DataKind.AltimetryHi) && map.SlopeAt(at.Lat, at.Lon) is { } s ? $"{s:0.0}°" : "--";
        string biome = Has(DataKind.Biome) ? map.BiomeAt(at.Lat, at.Lon) ?? "--" : "--";
        string ore = "--";
        if (resource is not null && (Has(DataKind.ResourceHi) || Has(DataKind.ResourceLo)))
        {
            bool analysed = map.BiomeAt(at.Lat, at.Lon) is { } b && state.Isru.IsAnalysed(body.Id, b);
            double value = Resources.ResourceRuntime.Map.Abundance(body.Id, resource, at.Lat, at.Lon, estimate: !analysed || !Has(DataKind.ResourceHi));
            ore = Has(DataKind.ResourceHi) ? $"{resource} {value * 100:0.0}%{(analysed ? "" : " est")}"
                : $"{resource} {(value < 0.01 ? "poor" : value < 0.05 ? "fair" : "rich")}";
        }
        return [("LAT", $"{at.Lat:0.00}°"), ("LON", $"{at.Lon:0.00}°"), ("ALT", altitude), ("SLOPE", slope), ("BIOME", biome), ("RESOURCE", ore), ("SUN", Sun(body, at.Lat, at.Lon))];
    }

    /// <summary>The point the sun stands over now (degrees), if the system has a star.</summary>
    private static (double Lat, double Lon)? SunPoint(Celestial body)
    {
        var star = Universe.BrightestStar(body.GetPositionEcl());
        if (star is null) return null;
        var time = new UniverseTime(Universe.GetElapsedSeconds());
        var dir = (OrbitEvents.PositionAt(star, time) - OrbitEvents.PositionAt(body, time)).Transform(body.GetCce2Ccf(time));
        return dir.Length() > 0 ? ScanRuntime.LatLon(dir) : null;
    }

    /// <summary>The sun's height over the horizon at a point now.</summary>
    private static string Sun(Celestial body, double lat, double lon)
    {
        if (SunPoint(body) is not var (sunLat, sunLon)) return "--";
        double s = Math.Sin(lat * Math.PI / 180) * Math.Sin(sunLat * Math.PI / 180)
                   + Math.Cos(lat * Math.PI / 180) * Math.Cos(sunLat * Math.PI / 180) * Math.Cos((lon - sunLon) * Math.PI / 180);
        double elevation = Math.Asin(Math.Clamp(s, -1, 1)) * 180 / Math.PI;
        return elevation > 0 ? $"up {elevation:0}°" : "night";
    }

    // ------------------------------------------------------------------ the side column

    private static readonly (DataKind Kind, string Name)[] Kinds =
    [
        (DataKind.AltimetryLo, "ALTIMETRY LO"), (DataKind.AltimetryHi, "ALTIMETRY HI"), (DataKind.Biome, "BIOME"),
        (DataKind.Anomaly, "ANOMALY"), (DataKind.VisualLo, "VISUAL LO"), (DataKind.VisualHi, "VISUAL HI"),
        (DataKind.ResourceLo, "RESOURCE LO"), (DataKind.ResourceHi, "RESOURCE HI"),
    ];

    private static void Side(Paint p, Celestial body, SurfaceMap map)
    {
        float x = SideX, y = MapY;
        p.Text(x, y, 10, Soft, "LAYER");
        y += 14;
        var layers = Enum.GetValues<MapLayer>();
        float each = (SideW - 6) / 2;
        for (int i = 0; i < layers.Length; i++)
            if (Key(p, "layer" + i, layers[i].ToString().ToUpperInvariant(), x + i % 2 * (each + 6), y + i / 2 * 44, each, Layer == layers[i]))
                Layer = layers[i];
        if (Layer == MapLayer.Resources && resource is not null
            && Key(p, "resource", resource.ToUpperInvariant(), x + each + 6, y + 88, each, false))
        {
            var list = Resources.ResourceRuntime.Map.ResourcesOf(body.Id);
            resource = list[(list.ToList().IndexOf(resource) + 1) % list.Count];
        }
        y += 140;
        if (Key(p, "tracks", "TRACKS", x, y, (SideW - 12) / 3, tracks)) tracks = !tracks;
        if (Key(p, "grid", "GRID", x + (SideW - 12) / 3 + 6, y, (SideW - 12) / 3, grid)) grid = !grid;
        if (Key(p, "overlay", "OVERLAY", x + 2 * ((SideW - 12) / 3 + 6), y, (SideW - 12) / 3, Overlay)) Overlay = !Overlay;
        y += 56;

        p.Text(x, y, 10, Soft, body.Id.ToUpperInvariant() + " COVERAGE");
        y += 16;
        var knowledge = CampaignRuntime.State?.Knowledge;
        foreach (var (kind, name) in Kinds)
        {
            double share = knowledge?.Coverage(body.Id, kind) ?? 0;
            p.Text(x, y, 11, share > 0 ? Green : Faint, name);
            p.Text(x + SideW, y, 11, share > 0 ? Green : Faint, $"{share * 100:0.0}%", 1);
            p.Box(x, y + 15, SideW, 4, Trace, 2);
            if (share > 0) p.Box(x, y + 15, MathF.Max(2, (float)(SideW * share)), 4, Soft, 2);
            y += 25;
        }
        y += 8;
        Scanners(p, body, x, y);
    }

    /// <summary>The vessels with scanners at this body: what each is doing, and a key to switch them all on or off.</summary>
    private static void Scanners(Paint p, Celestial body, float x, float y)
    {
        p.Text(x, y, 10, Soft, "SCANNERS");
        y += 16;
        if (CampaignRuntime.State is not { } state) return;
        var content = CampaignRuntime.Content;
        int shown = 0;
        foreach (var (vessel, parts) in EquipmentIndex.ByVessel)
        {
            if (!ReferenceEquals(vessel.Parent, body) || y > Height - 60) continue;
            var scanners = parts.Where(part => state.Equipment.TryGetValue(part.Key, out var e) && content.TryEquipment(e.PartId, out var d) && d.Scanner is not null).ToArray();
            if (scanners.Length == 0) continue;
            var states = scanners.Select(s => state.Equipment[s.Key]).ToArray();
            bool on = states.Any(s => s.ScannerEnabled);
            string status = !on ? "OFF"
                : states.Any(s => s.Scan == ScanStatus.DriveFull) ? "DRIVE FULL"
                : states.All(s => s.Scan == ScanStatus.NoPower || !s.ScannerEnabled) ? "NO POWER"
                : ScanRuntime.Sweeps.TryGetValue(vessel, out var sweep) ? sweep.Idle ? "ORBIT MAPPED" : sweep.Behind ? "CATCHING UP" : InRange(sweep) ? "SCANNING" : "OUT OF RANGE"
                : "STARTING";
            p.Text(x, y + 4, 12, Cream, Cut(vessel.Id.ToUpperInvariant(), 18));
            p.Text(x, y + 20, 11, status is "SCANNING" or "ORBIT MAPPED" ? Green : status is "OFF" or "STARTING" or "CATCHING UP" ? Soft : Red, status);
            if (Key(p, "scan" + vessel.Id, on ? "STOP" : "START", x + SideW - 70, y, 70, on))
                foreach (var s in scanners)
                    CampaignRuntime.Enqueue(st => ScanRules.SetEnabled(st, content, s.Key, !on));
            y += 46;
            shown++;
        }
        if (shown == 0) p.Text(x, y + 4, 11, Faint, "NONE AT THIS BODY");
    }

    private static bool InRange(ScanRuntime.Sweep sweep)
    {
        var at = sweep.Here(Universe.GetElapsedSeconds(), ground: sweep.Track is null);
        return sweep.Sensors.Any(s => ScanRules.Radius(s, at.Altitude, sweep.Facts) is not null);
    }

    // ------------------------------------------------------------------ parts

    /// <summary>A window of dark glass let into the rack.</summary>
    private static void Well(Paint p, float x, float y, float w, float h)
    {
        p.Slab(x, y, w, h, Paint.Rgb(0x050804), Paint.Rgb(0x0C1209), 8);
        p.Hollow(x, y, w, h, 8, 7, 0.55f);
        p.Line(x + 8, y + h + 1, x + w - 8, y + h + 1, Paint.Rgb(0xFFFFFF, 0.10f), 1);
    }

    /// <summary>A moulded key; lit (phosphor green) when its option is on. True when pressed.</summary>
    private static bool Key(Paint p, string id, string label, float x, float y, float w, bool lit)
    {
        const float height = 38;
        bool clicked = p.Hit("obs" + id, x, y, w, height);
        bool down = ImGui.IsItemActive(), over = ImGui.IsItemHovered();
        float sink = VesselPanel.Travel(HashCode.Combine(id, 0x5CA7), down, lit, over, 4);
        var (top, bottom, skirtTop, skirtBottom, legend) = lit
            ? (Paint.Rgb(0xB8FF8A), Paint.Rgb(0x6FCF45), Paint.Rgb(0x3E7A22), Paint.Rgb(0x1F3E10), Ink)
            : (Paint.Rgb(0x353B2D), Paint.Rgb(0x24281D), Paint.Rgb(0x14170F), Paint.Rgb(0x090B06), Green);
        float faceY = p.Cap(x, y, w, height, sink, top, bottom, skirtTop, skirtBottom, 6);
        p.Text(x + w / 2, faceY + 8.5f, 12, legend, label, 0.5f);
        return clicked;
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 3)].TrimEnd() + "...";
}
