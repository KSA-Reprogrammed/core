using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Ksa.UI;
using KSA;

namespace Campaign.Ksa.Tracking;

internal static partial class TrackingStation
{
    /// <summary>
    /// A look of the station: KSP's layout from a theme's folder (tracking/ui, tracking/ui-ztheme: port_ksp_tracking_ui.py
    /// [--ztheme]). Which one shows is the shared switch's (<see cref="KspLooks{T}"/>); with neither installed, <see cref="Console"/>.
    /// </summary>
    private sealed class Skin(string name, string folder) : ILook
    {
        private KspLayout? layout;
        private bool read;

        public string Name => name;
        internal string Folder => folder;
        internal KspLayout? Layout
        {
            get
            {
                if (!read) (read, layout) = (true, KspLayout.Load(Path.Combine(folder, "layout.json")));
                return layout;
            }
        }
        public bool Ready => Layout != null;
    }

    private static KspLooks<Skin> looks = null!;
    private static KspLayout? stock => looks.Current.Layout;
    private static KspLayout? sized;
    private static float2 lastStockSize;
    private static readonly double[] WarpRates = [1, 5, 10, 50, 100, 1000, 10000, 100000];
    private static readonly HashSet<string> hiddenEmptyKinds = [];

    private static void LoadStock(string directory)
    {
        string folder = Path.Combine(directory, "tracking");
        looks = new(new Skin(KspTheme.Stock.Name, KspTheme.Stock.In(folder)), new Skin(KspTheme.ZTheme.Name, KspTheme.ZTheme.In(folder)));
    }

    private static (ImTextureRef, float, float)? Sprite(string name) =>
        ImageTexture.Of(Path.Combine(looks.Current.Folder, name + ".png")) is { } pic ? (pic.Handle, pic.Width, pic.Height) : null;

    private static void DrawStock(CelestialSystem system, IGameViewport game, float unit)
    {
        var l = stock!;
        var view = ImGui.GetMainViewport();
        var size = view.Size / unit;
        if (!ReferenceEquals(l, sized) || size.X != lastStockSize.X || size.Y != lastStockSize.Y)
        {
            l.Resize(size.X, size.Y);
            (sized, lastStockSize) = (l, size);
        }
        float split = l["headerToggles"].Y;
        var originalFace = Paint.Face;
        Paint.Face = Faces.KspNoto;
        try
        {
            // Only the sidebar and header capture input. The orbital map owns the rest of the viewport.
            for (int i = 0; i < 2; i++)
            {
                bool bar = i == 1;
                using var sheet = new Sheet(bar ? "##TrackingHeader" : "##TrackingFleet", view.Pos + new float2(0, bar ? 0 : split * unit),
                    (bar ? new float2(size.X, split) : new float2(l["Side Bar"].W, size.Y - split)) * unit, unit,
                    Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground);
                if (!sheet.Open) continue;
                var p = new Paint(ImGui.GetWindowDrawList(), view.Pos, unit, Sheet.FontRatio());
                if (bar) StockHeader(p, l, game);
                else StockFleet(p, l, system, game);
            }
        }
        finally { Paint.Face = originalFace; }
    }

    private static bool StockButton(Paint p, KspLayout l, KspLayout.Node n, bool available, string tip, bool hold = false)
    {
        bool clicked = p.Hit(n.Path, n.X, n.Y, n.W, n.H);
        bool over = ImGui.IsItemHovered(), down = ImGui.IsItemActive();
        if (over) ImGui.SetTooltip(tip);
        string? state = !available ? "Disabled" : down ? "Pressed" : over ? "Highlighted" : null;
        l.One(p, Sprite, n, 0, 0, picture: state == null ? null : n.State(state));
        if (hold)
        {
            VesselPanel.Hold(HashCode.Combine(n.Path, chosen), available && down, out bool done);
            return available && done;
        }
        return available && clicked;
    }

    private static void StockHeader(Paint p, KspLayout l, IGameViewport game)
    {
        int start = l.Find("Top Bar");
        l.Draw(p, Sprite, 0, 0, start, l.Nodes[start].End, n => n.Name.StartsWith("Button ") ||
            n.Name is "CommNetVisualisation" or "WarpToMorning" or "TimeWarpBackground", n =>
            n.Name == "Text Time" ? KspUi.Date(Universe.GetElapsedSeconds()) : null);
        int group = l.Find("TrackingFilters (1)");
        for (int i = group + 1; i < l.Nodes[group].End; i = l.Nodes[i].End)
        {
            var n = l.Nodes[i];
            int kind = n.Name switch { "Button Ships" => (int)Kind.Ships, "Button Probes" => (int)Kind.Probes,
                "Button EVA" => (int)Kind.Eva, "Button Debris" => (int)Kind.Debris, _ => -1 };
            bool enabled = kind >= 0 ? shown[kind] : !hiddenEmptyKinds.Contains(n.Name);
            if (StockButton(p, l, n, true, n.Name[7..]))
            {
                if (kind >= 0) shown[kind] = !enabled;
                else if (enabled) hiddenEmptyKinds.Add(n.Name);
                else hiddenEmptyKinds.Remove(n.Name);
                scroll = 0;
            }
            if (kind >= 0 && ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                bool restore = shown[kind] && shown.Count(v => v) == 1;
                for (int k = 0; k < shown.Length; k++) shown[k] = restore || k == kind;
                scroll = 0;
            }
            l.One(p, Sprite, l.In(i, "State"), 0, 0, picture: n.State(enabled ? "On" : "Off"));
            l.One(p, Sprite, l.In(i, "Count"), 0, 0, (kind >= 0 ? counts[kind] : 0).ToString());
        }
        var warp = l["TimeWarpBackground"];
        l.One(p, Sprite, warp, 0, 0);
        var speed = Universe.GetSimulationSpeed();
        int index = Math.Max(0, Array.FindLastIndex(WarpRates, rate => rate <= speed));
        var arrows = l["TimeWarpBackground/Image"];
        l.One(p, Sprite, arrows, 0, 0, picture: arrows.State(index.ToString()));
        for (int i = 0; i < WarpRates.Length; i++)
            if (StockButton(p, l, l["Warp" + i], true, $"Time warp ×{WarpRates[i]}"))
                Universe.SetSimulationSpeed(WarpRates[i], alert: false);
        if (StockButton(p, l, l["WarpToMorning"], true, "Warp to next morning")) WarpToMorning();
        if (StockButton(p, l, l["CommNetVisualisation"], true, CampaignRuntime.LinkView.ToString()))
            CampaignRuntime.LinkView = (LinkView)(((int)CampaignRuntime.LinkView + 1) % Enum.GetValues<LinkView>().Length);
        var comm = l["CommNetMode"];
        l.One(p, Sprite, comm, 0, 0, picture: comm.State(CampaignRuntime.LinkView.ToString()));
        if (StockButton(p, l, l["Button Exit"], true, "Space Center")) Leave(game);
    }

    /// <summary>Warps to the next sunrise over the home station, as KSP's "warp to next morning".</summary>
    internal static void WarpToMorning()
    {
        var system = Universe.CurrentSystem;
        double now = Universe.GetElapsedSeconds();
        if (system?.HomeBody is not Celestial home || system.GetWorldSun() is not { } sun ||
            Relays.Station(now) is not { } site) return;
        double rotation = Math.Tau / Math.Abs(home.GetAngularVelocity());
        if (!double.IsFinite(rotation) || rotation <= 0) return;
        double SunHeight(double seconds)
        {
            var time = new UniverseTime(seconds);
            var up = site.DirCcf.Transform(home.GetCcf2Cce(time));
            var sunlight = OrbitEvents.PositionAt(sun, time) - OrbitEvents.PositionAt(home, time);
            return double3.Dot(up, sunlight);
        }
        // Bracket the next upward horizon crossing, then resolve it to one second.
        double left = now, before = SunHeight(left);
        for (int step = 1; step <= 64; step++)
        {
            double right = now + rotation * step / 32, after = SunHeight(right);
            if (before <= 0 && after > 0)
            {
                while (right - left > 1)
                {
                    double middle = (left + right) / 2;
                    if (SunHeight(middle) > 0) right = middle;
                    else left = middle;
                }
                Universe.AutoWarpTo(new UniverseTime(right));
                return;
            }
            left = right;
            before = after;
        }
    }

    private static void StockFleet(Paint p, KspLayout l, CelestialSystem system, IGameViewport game)
    {
        l.Draw(p, Sprite, 0, 0, 0, l.Nodes[0].End, n => n.Name is "TrackingStationWidget" or "Handle" || n.Name.StartsWith("Button "));
        int row = l.Find("TrackingStationWidget");
        var first = l.Nodes[row];
        var port = l["ScrollRect"];
        bool over = p.MouseX >= port.X && p.MouseX < port.X + port.W && p.MouseY >= port.Y && p.MouseY < port.Y + port.H;
        if (over) scroll -= ImGui.GetIO().MouseWheel * first.H;
        float content = listed.Count * first.H, limit = Math.Max(0, content - port.H);
        if (chosen != null && !ReferenceEquals(chosen, shownChosen))
        {
            shownChosen = chosen;
            int index = listed.IndexOf(chosen);
            if (index >= 0) scroll = Math.Clamp(scroll, Math.Min(index * first.H, (index + 1) * first.H - port.H), index * first.H);
        }
        scroll = Math.Clamp(scroll, 0, limit);
        var track = l["Sliding Area"];
        float thumb = track.H * Math.Min(1, port.H / Math.Max(1, content));
        if (p.Hit("scroll-list", track.X, track.Y, track.W, track.H) || ImGui.IsItemActive())
            scroll = limit * Math.Clamp((p.MouseY - track.Y - thumb / 2) / Math.Max(1, track.H - thumb), 0, 1);
        var handle = l["Handle"];
        l.Picture(p, Sprite, handle.Picture!, track.X, track.Y + (limit > 0 ? scroll / limit * (track.H - thumb) : 0),
            track.W, thumb, handle.Tint, handle.Sliced, handle.Scale);
        p.Clip(port.X, port.Y, port.W, port.H);
        for (int i = (int)(scroll / first.H); i < listed.Count; i++)
        {
            var vessel = listed[i];
            float dy = first.H * i - scroll, y = first.Y + dy;
            if (y >= port.Y + port.H) break;
            if (over && p.Hit("track-" + i, first.X, Math.Max(y, port.Y), first.W, Math.Min(y + first.H, port.Y + port.H) - Math.Max(y, port.Y)))
            {
                if (ReferenceEquals(chosen, vessel) && ImGui.GetTime() - clickedAt < 0.4) Fly(game, vessel);
                else Pick(game, vessel);
                clickedAt = ImGui.GetTime();
            }
            l.Draw(p, Sprite, 0, dy, row+1, first.End, n => n.Name == "vesselIcon" || n.Name == "enabled" && !ReferenceEquals(chosen, vessel),
                n => n.Name switch { "Header" => vessel.Id, "StatsField" => Doing(vessel) + " · " + (vessel.Parent as Celestial)?.Id,
                    "MsgField" => vessel.HasLaunched ? "MET: " + KspUi.Delta(Universe.GetElapsedSeconds() - vessel.LaunchGameTime.Seconds()) : "", _ => null });
            var icon = l.In(row, "vesselIcon");
            l.One(p, Sprite, icon, 0, dy, picture: icon.State(Of(vessel) switch { Kind.Ships => "7", Kind.Probes => "3", Kind.Eva => "11", _ => "0" }));
        }
        p.Unclip();
        var v = chosen;
        bool recover = v != null && Recoverable(system, v);
        if (StockButton(p, l, l["Button Fly"], v != null, "Fly") && v != null) Fly(game, v);
        if (StockButton(p, l, l["Button Delete"], v != null && !recover, "Hold to terminate", true) && v != null) End(system, v);
        if (StockButton(p, l, l["Button Recover"], recover, "Hold to recover", true) && v != null) End(system, v);
    }
}
