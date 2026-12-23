using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Colonies;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Colonies;

/// <summary>
/// A place on a body the game's camera can follow, as it follows a vessel: a colony's core, or the ground by a
/// landed vessel while its builders choose where a core goes. The camera then floats over it, turned, tilted
/// and zoomed by the game's own orbit controls.
/// </summary>
internal sealed class ColonyFocus(Celestial body, double3 dirCcf, string id) : IFollowable
{
    public OrbitView OrbitView { get; } = new(CameraReferenceFrame.Surface) { DistancePower = 9, Elevation = -0.6 };
    public string Id => id;
    public KeyHash Hash => KeyHash.Make(Id);
    public string Class => "IFollowable";
    public double MeanRadius => 100.0;
    public bool ShowAxes { get; set; }
    internal Celestial Body => body;
    internal double3 DirCcf => dirCcf;
    internal double3 Up => dirCcf.Transform(body.GetCcf2Cce());

    public bool IsMoon() => false;
    public bool IsStar() => false;
    public bool HasOrbit() => false;
    public double3 GetPositionEcl() => body.GetSurfacePositionEclFromCce(Up);
    public double3 GetPositionEclFromCce(double3 positionCce) => GetPositionEcl() + positionCce;
    public double3 GetPositionCceFromEcl(double3 positionEcl) => positionEcl - GetPositionEcl();
    public double3 GetVelocityEcl() => body.GetVelocityEcl();
    public double3 GetBodyRates() => double3.Zero;
    public void DrawAxes(IViewport viewport) { }

    /// <summary>As a vehicle standing here: its X axis up, the way the game places one on a pad.</summary>
    public doubleQuat GetBodyFixed2Ecl()
    {
        double3 up = Up, pole = double3.UnitZ.Transform(body.GetCci2Cce());
        return Vehicle.ComputeBody2Cce(up, double3.Cross(double3.Cross(pole, up), up).Normalized());
    }
}

/// <summary>
/// A colony as a center, the way the space center is one: the player goes to it from the game's bar along the
/// top (Colonies), the camera floats over its site, its buildings are named on the ground, and a new building
/// that takes ground is put down by pointing at the ground and clicking. The same view, over a landed vessel,
/// is how its builders choose where a colony's core goes.
/// </summary>
internal static class ColonyCenter
{
    /// <summary>The colony the player is at, or null.</summary>
    internal static string? At { get; private set; }
    /// <summary>The kind of building being put down, or null.</summary>
    internal static string? Placing { get; private set; }
    /// <summary>The look it is put down in (a variant of its kind; null: its kind's own), the core's too while founding.</summary>
    internal static string? Variant { get; private set; }
    /// <summary>The vessel whose builders are choosing where a core goes, or null.</summary>
    internal static Vehicle? Founder { get; private set; }

    private static ColonyFocus? focus;
    private static IFollowable? before;
    private static readonly uint Ink = Paint.Rgb(0xF2F0EA), Soft = Paint.Rgb(0xF2F0EA, 0.55f), Go = Paint.Rgb(0x38E1B8), Red = Paint.Rgb(0xFF4A32), Ground = Paint.Rgb(0x0D0E10, 0.92f);

    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(OrbitController), "GetFrame2Ecl"), postfix: new HarmonyMethod(typeof(ColonyCenter), nameof(Frame)));

    /// <summary>The orbit camera turns about the site's own vertical, as it does about a vehicle in the editor.</summary>
    private static void Frame(IFollowable focused, ref doubleQuat __result)
    {
        if (focused is ColonyFocus site)
            __result = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(double3.UnitY, Math.PI / 2.0), site.GetBodyFixed2Ecl());
    }

    /// <summary>Goes to a colony: the camera over its core, this far from it (in hundreds of metres; the game allows no nearer than 0.5).</summary>
    internal static bool Enter(string colonyId, double distance = 9)
    {
        if (CampaignRuntime.State?.Colonies.Find(colonyId) is not { } colony || Universe.CurrentSystem?.Get(colony.Body) is not Celestial body) return false;
        var site = new ColonyFocus(body, ColonySite.Direction(body, colony, 0, 0), "Colony " + colony.Name);
        site.OrbitView.DistancePower = distance;
        Follow(site);
        (At, Founder, Placing) = (colonyId, null, null);
        return true;
    }

    /// <summary>The view over a landed vessel in which its builders choose where a core goes.</summary>
    internal static void Survey(Vehicle vessel)
    {
        if (vessel.Parent is not Celestial body) return;
        var dir = vessel.GetPositionCci(Universe.GetElapsedTime()).Transform(body.GetCci2Ccf()).Normalized();
        Follow(new ColonyFocus(body, dir, "Survey by " + vessel.Id));
        (At, Founder, Placing) = (null, vessel, null);
        Variant = Choices(CampaignRuntime.Content.Colonies.Find(CampaignRuntime.Content.Colonies.Core)).FirstOrDefault()?.Id;
    }

    /// <summary>Starts putting a building down at the colony the player is at (going there first).</summary>
    internal static void Place(string colonyId, string type, string? variant = null)
    {
        if (At != colonyId && !Enter(colonyId)) return;
        Placing = type;
        Variant = variant ?? Choices(CampaignRuntime.Content.Colonies.Find(type)).FirstOrDefault()?.Id;
    }

    /// <summary>The looks a kind can be put down in: its variants whose model is installed (a variant with no model
    /// of its own uses its kind's).</summary>
    internal static List<BuildingVariant> Choices(BuildingType? kind) =>
        kind?.Variants?.Where(v => (v.Model ?? kind.Model) is { Length: > 0 } model && StaticObject.Find(model) is not null).ToList() ?? [];

    /// <summary>The next (or, step -1, the last) look of what is being put down.</summary>
    internal static void Cycle(int step)
    {
        var settings = CampaignRuntime.Content.Colonies;
        var choices = Choices(Founder is not null ? settings.Find(settings.Core) : Placing is null ? null : settings.Find(Placing));
        if (choices.Count < 2) return;
        int at = Math.Max(choices.FindIndex(v => v.Id == Variant), 0);
        Variant = choices[((at + step) % choices.Count + choices.Count) % choices.Count].Id;
    }

    /// <summary>The model of what is being put down, standing where the pointer is.</summary>
    private static SiteStatics.Piece? ghost;

    private static void Ghost(SiteStatics.Piece? piece)
    {
        if (ghost is not null) SiteStatics.Pieces.Remove(ghost);
        ghost = piece;
        if (piece is not null) SiteStatics.Pieces.Add(piece);
    }

    internal static void Leave()
    {
        var camera = Program.MainViewport?.GetCamera();
        if (camera is not null && ReferenceEquals(camera.Following, focus))
        {
            if (before is not null) camera.SetFollow(before, tidalLocking: false);
            else camera.Unfollow();
        }
        (focus, before, At, Founder, Placing) = (null, null, null, null, null);
        Ghost(null);
    }

    private static void Follow(ColonyFocus site)
    {
        var camera = Program.MainViewport.GetCamera();
        if (!ReferenceEquals(camera.Following, focus) || focus is null) before = camera.Following;
        focus = site;
        Program.SetCameraMode(CameraMode.Orbit);
        camera.SetFollow(site, tidalLocking: false, changeControl: true, alert: false);
    }

    internal static void Draw()
    {
        if (!Program.IsLoaded || Program.Editor is not null || !ColonyRuntime.Active || CampaignRuntime.State is not { } state) return;
        Bar(state);
        if (focus is null)
        {
            Ghost(null);
            return;
        }
        var view = Program.MainViewport;
        var camera = view.GetCamera();
        // Gone another way (a vessel picked, the space center entered): no longer at this center.
        if (!ReferenceEquals(camera.Following, focus) || (At is not null && state.Colonies.Find(At) is null) || Founder is { IsDisposed: true })
        {
            (focus, before, At, Founder, Placing) = (null, null, null, null, null);
            Ghost(null);
            return;
        }
        var settings = CampaignRuntime.Content.Colonies;
        var list = ImGuiHelper.GetOverlayDrawList(view);
        var colony = At is null ? null : state.Colonies.Find(At);
        float unit = ImGuiHelper.InterfaceScale;

        if (colony is not null)
            foreach (var building in colony.Buildings)
            {
                if (settings.Kind(building) is not { } type || (type.Footprint <= 0 && type.Id != settings.Core)) continue;
                if (type.Id == settings.Core && building.Ready <= colony.Clock && colony.Buildings.Length > 6) continue;
                var dir = ColonySite.Direction(focus.Body, colony, building.East, building.North);
                bool done = building.Ready <= colony.Clock;
                if (type.Footprint > 0 && !done) Ring(list, view, camera, focus.Body, dir, type.Footprint, Paint.Rgb(0xFFB000, 0.9f), 2 * unit);
                string text = type.Name.ToUpperInvariant() + (done ? "" : $"  {(building.Ready - colony.Clock) / settings.DaySeconds:0.0} d");
                Name(list, view, camera, focus.Body, dir, text, done ? Ink : Paint.Rgb(0xFFB000));
            }

        string? hint = null;
        bool clear = false;
        double3 spot = default;
        if (Placing is not null || Founder is not null)
        {
            var kind = (Founder is not null ? settings.Find(settings.Core) : settings.Find(Placing!))?.As(Variant);
            double radius = kind is { Footprint: > 0 } ? kind.Footprint : 25;
            if (kind is null) Placing = null;
            else if (Pointed(view, camera, focus.Body) is { } dir)
            {
                spot = dir;
                string? blocked;
                if (Founder is not null) blocked = ColonyRuntime.Refused(Founder, dir);
                else
                {
                    var (east, north) = Offset(focus.Body, colony!, dir);
                    blocked = ColonyRules.Blocked(colony!, settings, kind, east, north)
                        ?? ((kind.Cost ?? new Dictionary<string, double>()).FirstOrDefault(c => colony!.Stock(c.Key) + 1e-9 < c.Value) is { Key: not null } lacking
                            ? $"Needs {lacking.Value:0} kg of {ColonyRuntime.Label(lacking.Key)}." : null);
                }
                clear = blocked is null;
                Ring(list, view, camera, focus.Body, dir, radius, clear ? Go : Red, 2.5f * unit);
                if (kind.Model is { Length: > 0 } model && !kind.LaunchSite && StaticObject.Find(model) is { } stands)
                    Ghost(new(focus.Body, model, dir * (focus.Body.MeanRadius + focus.Body.GetTerrainHeightFromDirCcf(dir, true) + stands.GroundOffset), dir,
                        double3.Cross(double3.UnitZ, dir).Normalized()));
                else Ghost(null);
                hint = blocked ?? (Founder is not null ? "Click: the core is built here" : $"Click: the {kind.Name.ToLowerInvariant()} is built here");
            }
            else
            {
                hint = "Point at the ground";
                Ghost(null);
            }
        }
        else Ghost(null);
        Hint = hint;
        Strip(colony, hint, clear, unit);

        var io = ImGui.GetIO();
        if (Placing is null && Founder is null) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || (ImGui.IsMouseClicked(ImGuiMouseButton.Right) && !io.WantCaptureMouse))
        {
            if (Founder is not null) Leave();
            else Placing = null;
        }
        else if (ImGui.IsKeyPressed(ImGuiKey.Tab, false) && !io.WantCaptureKeyboard) Cycle(io.KeyShift ? -1 : 1);
        else if (clear && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !io.WantCaptureMouse) Put(spot);
    }

    /// <summary>Builds what is being put down at this point of the ground.</summary>
    internal static void Put(double3 dirCcf)
    {
        if (focus is null) return;
        if (Founder is { } vessel)
        {
            string name = (vessel.Parent?.Id ?? "New") + " Base";
            if (ColonyRuntime.Found(vessel, name, dirCcf, Variant) is { } refused) CampaignRuntime.Say(refused);
            else Leave();
        }
        else if (Placing is { } type && At is { } id && CampaignRuntime.State?.Colonies.Find(id) is { } colony)
        {
            var (east, north) = Offset(focus.Body, colony, dirCcf);
            ColonyRuntime.Order(id, type, east, north, Variant);
            Placing = null;
        }
    }

    /// <summary>Metres east and north of a colony's core of a point of its body: what <see cref="ColonySite.Direction"/> undoes.</summary>
    internal static (double East, double North) Offset(Celestial body, Colony colony, double3 dirCcf)
    {
        var core = ColonySite.Direction(body, colony, 0, 0);
        var toEast = double3.Cross(double3.UnitZ, core).Normalized();
        var flat = dirCcf * (body.MeanRadius / Math.Max(double3.Dot(dirCcf, core), 1e-9));
        return (double3.Dot(flat, toEast), double3.Dot(flat, double3.Cross(core, toEast)));
    }

    /// <summary>The point of the body's ground under the pointer, as a direction in its turning frame, or null.</summary>
    private static double3? Pointed(IGameViewport view, Camera camera, Celestial body) =>
        Aim ?? (ImGui.GetIO().WantCaptureMouse || Program.IsModalOpen() ? null : Under(camera, body, Cursor.GetEgoRay(view)));

    /// <summary>What the strip last said the pointer would do (null: nothing being put down).</summary>
    internal static string? Hint { get; private set; }

    /// <summary>For the proofs: a point of the ground (direction in the body's turning frame) taken as the pointer's.</summary>
    internal static double3? Aim { get; set; }

    /// <summary>
    /// For the proofs: how far (m) the ground found under a point of the screen is from the point of the ground
    /// that was drawn there, this far east and north of the colony the player is at. Null when either is not to be had.
    /// </summary>
    internal static double? Probe(double east, double north)
    {
        if (focus is null || At is null || CampaignRuntime.State?.Colonies.Find(At) is not { } colony) return null;
        var view = Program.MainViewport;
        var camera = view.GetCamera();
        var dir = ColonySite.Direction(focus.Body, colony, east, north);
        if (Screen(view, camera, focus.Body, dir) is not { } at || Under(camera, focus.Body, camera.ScreenToEgoRay(at - view.Position)) is not { } found) return null;
        return focus.Body.MeanRadius * Math.Acos(Math.Clamp(double3.Dot(dir, found), -1, 1));
    }

    /// <summary>The point of the body's ground a ray from the camera meets, as a direction in its turning frame, or null.</summary>
    private static double3? Under(Camera camera, Celestial body, Ray ray)
    {
        double3 centre = camera.EclToEgo(body.GetPositionEcl()), along = ray.Direction.Normalized(), from = ray.Origin - centre;
        var toCcf = body.GetCce2Ccf();
        // The ground is a sphere at the height the ground has where the ray last met it: a few rounds settle it.
        double height = body.GetTerrainHeightFromDirCcf(focus!.DirCcf);
        double3? hit = null;
        for (int round = 0; round < 5; round++)
        {
            double radius = body.MeanRadius + height, b = double3.Dot(from, along), c = double3.Dot(from, from) - radius * radius, under = b * b - c;
            if (under < 0) return null;
            double t = -b - Math.Sqrt(under);
            if (t <= 0) return null;
            var dir = (from + along * t).Transform(toCcf).Normalized();
            height = body.GetTerrainHeightFromDirCcf(dir);
            hit = dir;
        }
        return hit;
    }

    /// <summary>Where a point of the ground (direction in its body's turning frame) is on the desktop, as the pointer gives it, or null.</summary>
    internal static float2? Screen(IGameViewport view, Camera camera, Celestial body, double3 dirCcf, double over = 0)
    {
        double3 ego = camera.EclToEgo(body.GetPositionEcl() + (dirCcf * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(dirCcf) + over)).Transform(body.GetCcf2Cce()));
        var at = camera.EgoToScreen(ego);
        return float.IsNaN(at.X) || float.IsNaN(at.Y) ? null : view.Position + at;
    }

    /// <summary>A circle lying on the ground about a point, this many metres across its radius.</summary>
    private static void Ring(ImDrawListPtr list, IGameViewport view, Camera camera, Celestial body, double3 dirCcf, double radius, uint colour, float thick)
    {
        var east = double3.Cross(double3.UnitZ, dirCcf).Normalized();
        var north = double3.Cross(dirCcf, east);
        float2? last = null;
        for (int i = 0; i <= 48; i++)
        {
            double a = i * Math.PI / 24;
            var at = Screen(view, camera, body, (dirCcf * body.MeanRadius + east * (radius * Math.Cos(a)) + north * (radius * Math.Sin(a))).Normalized(), 0.5);
            if (last is { } from && at is { } to) list.AddLine(from, to, colour, thick);
            last = at;
        }
    }

    private static void Name(ImDrawListPtr list, IGameViewport view, Camera camera, Celestial body, double3 dirCcf, string text, uint colour)
    {
        if (Screen(view, camera, body, dirCcf, 12) is not { } at) return;
        var size = ImGui.CalcTextSize(text);
        var corner = at - new float2(size.X / 2 + 8, size.Y + 10);
        list.AddRectFilled(corner, corner + size + new float2(16, 8), Ground);
        list.AddRectFilled(corner, corner + new float2(3, size.Y + 8), colour);
        list.AddText(corner + new float2(10, 4), colour, text);
    }

    /// <summary>The center's own strip along the top of the view: where the player is, what the pointer would do, and the ways out.</summary>
    private static void Strip(Colony? colony, string? hint, bool clear, float unit)
    {
        var screen = ImGui.GetMainViewport();
        const float Width = 900, Height = 44;
        using var sheet = new Sheet("##ColonyCenter", screen.WorkPos + new float2((screen.WorkSize.X - Width * unit) / 2, 40 * unit), new float2(Width * unit, Height * unit), unit,
            Sheet.Fixed | ImGuiWindowFlags.NoSavedSettings);
        if (!sheet.Open) return;
        var p = sheet.Paint;
        p.Box(0, 0, Width, Height, Ground);
        p.Box(0, 0, 4, Height, Go);
        var settings = CampaignRuntime.Content.Colonies;
        var kind = Founder is not null ? settings.Find(settings.Core) : Placing is null ? null : settings.Find(Placing);
        var choices = Choices(kind);
        float title = p.Text(18, 7, 13.5f, Ink, colony is not null ? colony.Name.ToUpperInvariant() : "CHOOSING A SITE");
        if (choices.Count >= 2)
        {
            // The look it is put down in: arrows or Tab (Shift+Tab back) go through those installed.
            int at = Math.Max(choices.FindIndex(v => v.Id == Variant), 0);
            p.Text(18 + title + 16, 7, 13.5f, Go, $"{kind!.Name.ToUpperInvariant()}: {choices[at].Name.ToUpperInvariant()}  {at + 1}/{choices.Count}  TAB");
        }
        p.Text(18, 25, 11.5f, hint is null ? Soft : clear ? Go : Red, hint ?? (colony is not null ? $"{colony.Body}   colony center" : ""));
        float x = Width - 12;
        if (Key(p, "leave", Founder is not null ? "CANCEL" : "LEAVE", x -= 84, 8, 84)) Leave();
        else if (colony is not null && Placing is not null && Key(p, "stop", "CANCEL", x -= 92, 8, 84)) Placing = null;
        else if (choices.Count >= 2 && Key(p, "next", ">", x -= 40, 8, 32)) Cycle(1);
        else if (choices.Count >= 2 && Key(p, "last", "<", x -= 40, 8, 32)) Cycle(-1);
        else if (colony is not null && Key(p, "board", ColonyBoard.Visible ? "HIDE BOARD" : "BOARD", x -= 112, 8, 104))
        {
            ColonyBoard.ColonyId = colony.Id;
            ColonyBoard.Visible = !ColonyBoard.Visible;
        }
    }

    private static bool Key(Paint p, string id, string label, float x, float y, float w)
    {
        bool clicked = p.Hit("center" + id, x, y, w, 28), over = ImGui.IsItemHovered();
        if (over) p.Box(x, y, w, 28, Paint.Rgb(0xF2F0EA, ImGui.IsItemActive() ? 0.32f : 0.14f));
        p.Frame(x, y, w, 28, over ? Ink : Soft, 0, 1.3f);
        p.Text(x + w / 2, y + 7, 11.5f, Ink, label, 0.5f);
        return clicked;
    }

    private static readonly System.Reflection.FieldInfo? BarField = AccessTools.Field(typeof(Program), "_isMenuBarVisible");

    /// <summary>The way in: a menu in the game's own bar along the top, one line a colony, and founding one from the vessel flown.</summary>
    private static void Bar(CampaignState state)
    {
        try
        {
            if (BarField?.GetValue(BarField.IsStatic ? null : Program.Instance) is not true) return;
        }
        catch (Exception) { return; }
        var colonies = state.Colonies.Colonies;
        var flown = Program.ControlledVehicle is { IsDisposed: false } vessel ? vessel : null;
        ConsoleStyle.PushWidgetStyle();
        // A window of the same name is the same window: this adds to the bar the game has just drawn.
        if (ImGui.Begin("Menu Bar", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.MenuBar) && ImGui.BeginMenuBar())
        {
            if (ImGui.BeginMenu("Colonies"))
            {
                foreach (var colony in colonies)
                    if (ImGui.MenuItem($"{colony.Name}  ({colony.Body})", "", At == colony.Id)) Enter(colony.Id);
                if (colonies.IsDefaultOrEmpty) ImGui.MenuItem("No colony yet", "", false, false);
                ImGui.Separator();
                if (ImGui.MenuItem("Found a colony here...", "", false, flown is not null && ColonyRuntime.Refused(flown, null) is null)) Survey(flown!);
                if (flown is not null && ColonyRuntime.Refused(flown, null) is { } why) ImGui.MenuItem(why, "", false, false);
                if (focus is not null && ImGui.MenuItem("Leave the colony")) Leave();
                ImGui.EndMenu();
            }
            ImGui.EndMenuBar();
        }
        ImGui.End();
        ConsoleStyle.PopWidgetStyle();
    }
}
