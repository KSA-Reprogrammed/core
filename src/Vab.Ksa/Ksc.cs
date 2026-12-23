using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;
using KSA.Rendering.Lighting;

namespace Vab.Ksa;

/// <summary>
/// A place on the ground the camera can orbit with no vehicle there: the space center. The game's orbit camera
/// follows anything that is an <see cref="IFollowable"/>; this one sits on a location of a body and turns with it.
/// </summary>
internal sealed class KscSite(Celestial body, LocationReference location) : IFollowable
{
    // The camera's distance is DistancePower x MeanRadius and the game never lets DistancePower under 0.5:
    // a small radius lets the camera come close to a building; the site as a whole is seen from further out.
    public OrbitView OrbitView { get; } = new(CameraReferenceFrame.Surface)
    {
        DistancePower = Math.Clamp(1.2 * (location.GetStaticObject()?.FootprintRadius ?? 100.0) / 100.0, 3.0, 60.0),
        Elevation = -0.3,
    };
    public string Id => "Space Center";
    public KeyHash Hash => KeyHash.Make(Id);
    public string Class => "IFollowable";
    public double MeanRadius => 100.0;
    public bool ShowAxes { get; set; }

    /// <summary>From the site's centre to a point so far east, north and up of it.</summary>
    internal double3 To(double east, double north, double up)
    {
        location.GetAxesCcf(out double3 upCcf, out double3 eastCcf, out double3 northCcf);
        return (upCcf * up + eastCcf * east + northCcf * north).Transform(body.GetCcf2Cce());
    }

    /// <summary>The building the camera turns about; none, the site's own centre.</summary>
    internal KscBuilding? Focus;
    /// <summary>The middle of the site's buildings (east, north, up of its centre): what the camera turns about with no focus.</summary>
    internal double3 Middle;
    // Where the camera turns about now (east, north, up of the centre), and the trip it is on: from where to where,
    // how far along in time (1: there) and how long it takes.
    private double3 about, from, to;
    private double along = 1.0, seconds = 1.0;
    // A trip that changes how far out the camera is, as the path below has it: the ground seen across at its start
    // and end (metres), how far the trip is over the ground, the path's own start and length.
    private bool zooming, panning;
    private double sight0, sight1, way, path0, pathLength;

    // How much the path favours drawing back over a long slide (van Wijk's rho; maps use 1.4), and how much ground
    // the camera sees across for its distance: more of either and a hop between buildings draws back further.
    private const double Curve = 0.6, SightPerDistance = 2.0, Pace = 1.3;

    /// <summary>On a trip that changes how far out the camera is: Ksc.Draw then sets that distance itself, each frame.</summary>
    internal bool Zooming => zooming && along < 1.0;
    internal double Along => along;

    private double3 Target => Focus is { } f ? new double3(f.East + f.Look.Y, f.North + f.Look.Z, f.Up + f.Look.X) : Middle;

    /// <summary>
    /// Sends the camera to a building (none: the middle of the site), to end so far out (none: as far as it is).
    /// <para>
    /// Moving over the ground and coming nearer are not two movements laid side by side: nearer, the same metres
    /// over the ground cross more of the screen. Done each at its own even pace the camera seems to come in first
    /// and slide over after, the building clicked staying at the edge of the picture until the end. The path taken
    /// here is the one that looks even on the screen (van Wijk and Nuij, "Smooth and efficient zooming and panning",
    /// 2003; the fly-to of maps, d3.interpolateZoom): it slides while still far, comes in as it nears, and between
    /// two buildings far apart for how near the camera is, draws back on the way.
    /// </para>
    /// </summary>
    internal void FlyTo(KscBuilding? focus, double? zoom)
    {
        diving = false;
        Focus = focus;
        from = about;
        to = Target;
        along = 0.0;
        way = Math.Sqrt((to - from).LengthSquared());
        zooming = zoom != null;
        seconds = 0.6;
        if (zoom is not { } end) return;
        sight0 = OrbitView.DistancePower * MeanRadius * SightPerDistance;
        sight1 = end * MeanRadius * SightPerDistance;
        panning = way > 1.0;
        if (panning)
        {
            double curve2 = Curve * Curve, curve4 = curve2 * curve2;
            double b0 = (sight1 * sight1 - sight0 * sight0 + curve4 * way * way) / (2.0 * sight0 * curve2 * way);
            double b1 = (sight1 * sight1 - sight0 * sight0 - curve4 * way * way) / (2.0 * sight1 * curve2 * way);
            path0 = Math.Log(Math.Sqrt(b0 * b0 + 1.0) - b0);
            pathLength = (Math.Log(Math.Sqrt(b1 * b1 + 1.0) - b1) - path0) / Curve;
        }
        else pathLength = Math.Log(sight1 / sight0) / Curve;
        seconds = Math.Clamp(Math.Abs(pathLength) * Curve / Math.Sqrt(2.0) * Pace, 1.0, 2.8);
    }

    /// <summary>There at once, as when coming into the space center.</summary>
    internal void Arrive()
    {
        along = 1.0;
        about = Target;
        if (zooming) OrbitView.DistancePower = sight1 / (MeanRadius * SightPerDistance);
    }

    // The way in from the main menu: from wherever the camera was, it turns about the site and comes in to the site's
    // usual view in one eased move. Its distance is eased on a log scale (the same share nearer each moment: a zoom
    // that looks even), its angles alongside. Where it set off and where it ends: azimuth, elevation, distance power.
    private bool diving;
    private double az0, az1, el0, el1, power0, power1, outer, soft0;

    /// <summary>On the way in from the menu: Ksc.Draw keeps its window and the cursor's highlight out of the picture.</summary>
    internal bool Diving => diving;
    /// <summary>Not on the way in (any more): the interface can show again, fading in as the camera stops.</summary>
    internal bool Landed => !diving;

    /// <summary>From a camera at that azimuth, elevation and distance power about the site, in so many seconds, to the view it has now.</summary>
    internal void Dive(double azimuth, double elevation, double power, double time)
    {
        az1 = OrbitView.Azimuth;
        el1 = OrbitView.Elevation;
        power1 = OrbitView.DistancePower;
        az0 = az1 + Math.IEEERemainder(azimuth - az1, Math.Tau);   // the short way round
        el0 = elevation;
        power0 = power;
        // Seen from under the site's horizon (the site on the far side of the planet), the camera stays out of the
        // planet on its way up over the edge: further from the site than the planet is deep along that line (a chord,
        // 2R sin elevation), of a planet grown by up to a fiftieth (its mountains), but by no more than half the room
        // it had at the start. Through a smooth maximum whose softness goes with the elevation: none at the horizon,
        // where the line no longer goes through the planet.
        outer = soft0 = 0.0;
        if (elevation > 0.0)
        {
            double start = power * MeanRadius, sin = Math.Sin(elevation), room = start - 2.0 * body.MeanRadius * sin;
            outer = body.MeanRadius + Math.Clamp(room / (4.0 * sin), 0.0, body.MeanRadius / 50.0);
            soft0 = Math.Max(start - 2.0 * outer * sin, 1.0) / 8.0;
        }
        seconds = time;
        along = 0.0;
        zooming = false;
        diving = true;
        Dived(0.0);
    }

    private void Dived(double t)
    {
        // Eased: gathering speed from rest, at its quickest half way, then a gentle coming in (speed 30 t^2 (1-t)^2).
        // Off at once (12 t (1-t)^2) it does not seem to ease in; with a longer coming in (60 t^2 (1-t)^3) it seems to
        // stand still for a while at the end.
        double p = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
        OrbitView.Azimuth = az0 + (az1 - az0) * p;
        OrbitView.Elevation = el0 + (el1 - el0) * p;
        double metres = power0 * MeanRadius * Math.Pow(power1 / power0, p);
        if (outer > 0.0 && OrbitView.Elevation > 0.0)
        {
            double least = 2.0 * outer * Math.Sin(OrbitView.Elevation), soft = soft0 * OrbitView.Elevation / el0, over = (metres - least) / soft;
            if (over < 30.0) metres = least + soft * Math.Log(1.0 + Math.Exp(over));
        }
        OrbitView.DistancePower = t >= 1.0 ? power1 : metres / MeanRadius;
    }

    /// <summary>The camera's trip, a frame further.</summary>
    internal void Glide(double dt)
    {
        if (diving)
        {
            along = Math.Min(1.0, along + dt / seconds);
            Dived(along);
            diving = along < 1.0;
            return;
        }
        if (along >= 1.0)
        {
            // There. Should the building's middle move (another level stands), the camera follows it over.
            if ((Target - about).LengthSquared() > 1.0) FlyTo(Focus, null);
            else about = Target;
            return;
        }
        along = Math.Min(1.0, along + dt / seconds);
        // Setting off and arriving gently: time itself is eased, the path is followed at that pace. A sine: quick to
        // pick up, and at its fastest only half again the even pace (a cubic dawdles, then runs at three times it).
        double eased = 0.5 - 0.5 * Math.Cos(Math.PI * along);
        if (along >= 1.0 || !zooming)
        {
            about = from + (to - from) * eased;
            if (along >= 1.0 && zooming) OrbitView.DistancePower = sight1 / (MeanRadius * SightPerDistance);
            return;
        }
        double at = eased * pathLength, sight;
        if (panning)
        {
            double done = sight0 / (Curve * Curve * way) * (Math.Cosh(path0) * Math.Tanh(Curve * at + path0) - Math.Sinh(path0));
            about = from + (to - from) * done;
            sight = sight0 * Math.Cosh(path0) / Math.Cosh(Curve * at + path0);
        }
        else
        {
            about = from + (to - from) * eased;
            sight = sight0 * Math.Exp(Curve * at);
        }
        OrbitView.DistancePower = sight / (MeanRadius * SightPerDistance);
    }
    internal double3 Up => location.ForwardCcf.Transform(body.GetCcf2Cce());
    internal LocationReference Location => location;
    internal Celestial Body => body;
    /// <summary>The site's centre on the ground, whatever the camera looks at.</summary>
    internal double3 Centre => body.GetSurfacePositionEclFromCce(Up);

    public bool IsMoon() => false;
    public bool IsStar() => false;
    public bool HasOrbit() => false;
    public double3 GetPositionEcl() => Centre + To(about.X, about.Y, about.Z);
    public double3 GetPositionEclFromCce(double3 positionCce) => GetPositionEcl() + positionCce;
    public double3 GetPositionCceFromEcl(double3 positionEcl) => positionEcl - GetPositionEcl();
    public double3 GetVelocityEcl() => body.GetVelocityEcl();
    public double3 GetBodyRates() => double3.Zero;
    public void DrawAxes(IViewport viewport) { }

    /// <summary>The orbit camera's frame about the site (Ksc.Frame gives it to the game): it turns about the site's own vertical.</summary>
    internal doubleQuat Frame2Ecl => doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(double3.UnitY, Math.PI / 2.0), GetBodyFixed2Ecl());

    /// <summary>The camera's turn where the way in ends, as the game's orbit camera makes it from an azimuth and elevation (OrbitController).</summary>
    internal doubleQuat Arrival
    {
        get
        {
            doubleQuat frame = Frame2Ecl;
            double3 z = double3.UnitZ.Transform(frame), heading = double3.UnitX.Transform(frame).Transform(QuaternionEx.AngleAxis(az1, z));
            double3 right = double3.Cross(heading, z).Normalized(), look = heading.Transform(QuaternionEx.AngleAxis(el1, right));
            return Camera.LookAtRotation(look, double3.Cross(right, look).Normalized());
        }
    }

    /// <summary>The orbit camera's azimuth here that looks along a compass heading (degrees, east of north).</summary>
    internal double AzimuthOf(double heading)
    {
        doubleQuat frame = Frame2Ecl;
        double3 x = double3.UnitX.Transform(frame), z = double3.UnitZ.Transform(frame);
        double3 along = To(Math.Sin(heading * Math.PI / 180.0), Math.Cos(heading * Math.PI / 180.0), 0);
        double azimuth = Math.Atan2(double3.Dot(along, double3.Cross(z, x)), double3.Dot(along, x));
        return double3.Dot(x.Transform(QuaternionEx.AngleAxis(azimuth, z)), along) < 0.99 ? -azimuth : azimuth;
    }

    /// <summary>As a vehicle standing here: its X axis up, the way the game places one on a pad.</summary>
    public doubleQuat GetBodyFixed2Ecl()
    {
        double3 up = Up;
        double3 pole = double3.UnitZ.Transform(body.GetCci2Cce());
        return Vehicle.ComputeBody2Cce(up, double3.Cross(double3.Cross(pole, up), up).Normalized());
    }
}

/// <summary>A building of the site: where it stands from the site's centre (metres), its size, what a click opens.</summary>
internal sealed record KscBuilding(string Id, string Label, string Opens, double East, double North, double BuildingRadius, double Height,
    double Up = 0, List<KscTier>? Tiers = null, KscSlave? Slave = null)
{
    /// <summary>Which of its levels stands, from 1. A building with levels is drawn by this mod, level by level.</summary>
    internal int Level = 1;
    internal KscTier? Tier => Tiers is { Count: > 0 } ? Tiers[Math.Clamp(Level, 1, Tiers.Count) - 1] : null;
    internal double Reach => Tier?.Radius ?? BuildingRadius;
    internal double Top => Tier?.Height ?? Height;
    /// <summary>The middle of what stands there (up, east, north of where the building is), and how far that reaches from it.</summary>
    internal double3 Middle => Tier?.Bounds.Middle ?? new double3(Height / 2, 0, 0);
    internal double Span => Tier?.Bounds.Span ?? Math.Max(BuildingRadius, Height / 2);
    /// <summary>
    /// What the camera turns about there (up, east, north of where the building is) and how much it is to show: the
    /// building whole, but of a runway the end where planes are put, as its middle is a kilometre from anything.
    /// </summary>
    internal double3 Look => Id == "runway" && Tier?.Spawn is { } spot ? new double3(spot.Up + 5.0, spot.East, spot.North) : Middle;
    internal double LookSpan => Id == "runway" && Tier?.Spawn != null ? 70.0 : Span;
    /// <summary>Half its size (up, east, north).</summary>
    internal double3 Half => Tier?.Bounds.Half ?? new double3(Height / 2, BuildingRadius, BuildingRadius);
    /// <summary>How lit up the building is, 0 to 1: under the cursor, or the one the camera is at.</summary>
    internal double Glow;
}

/// <summary>A building with no level of its own (lawns, roads, the crawlerway, the flag pole): it follows the buildings beside it.</summary>
internal sealed record KscSlave(List<string> Neighbours, int Levels);

/// <summary>A point of a building: east, north and up of where the building is.</summary>
internal sealed record KscSpot(double East, double North, double Up);

/// <summary>One upgrade level of a building: the static object that is the building at that level, and its inside if it has one.</summary>
/// <param name="Pick">What the cursor can point at: boxes about the standing pieces, each its centre then three
/// half-edges, all (up, east, north) from where the building is. Radius counts the lawn too, far wider.</param>
/// <param name="InteriorEast">Where the inside stands from where the building is, east and north: the middle of its hall.</param>
/// <param name="InteriorTurn">How the inside is turned to face as the building does: degrees about the vertical, east towards north.</param>
/// <param name="Spawn">Where vehicles are put there, of a launch pad or a runway.</param>
internal sealed record KscTier(int Tier, string Object, double Radius, double Height, string? Interior = null, List<double[]>? Pick = null,
    double InteriorEast = 0, double InteriorNorth = 0, double InteriorTurn = 0, KscSpot? Spawn = null)
{
    private (double3 Middle, double Span, double3 Half)? bounds;
    internal (double3 Middle, double Span, double3 Half) Bounds => bounds ??= Measure();

    private (double3, double, double3) Measure()
    {
        if (Pick is not { Count: > 0 })
        {
            double reach = Math.Min(Radius, Math.Max(Height, 30.0));
            return (new double3(Height / 2, 0, 0), reach, new double3(Height / 2, reach, reach));
        }
        Span<double> low = [double.MaxValue, double.MaxValue, double.MaxValue], high = [double.MinValue, double.MinValue, double.MinValue];
        foreach (double[] box in Pick)
            for (int i = 0; i < 3; i++)
            {
                double reach = Math.Abs(box[3 + i]) + Math.Abs(box[6 + i]) + Math.Abs(box[9 + i]);
                low[i] = Math.Min(low[i], box[i] - reach);
                high[i] = Math.Max(high[i], box[i] + reach);
            }
        var size = new double3(high[0] - low[0], high[1] - low[1], high[2] - low[2]);
        return (new double3(low[0] + high[0], low[1] + high[1], low[2] + high[2]) / 2, Math.Sqrt(size.LengthSquared()) / 2, size / 2);
    }
}

/// <summary>
/// The space center as a state of the game: the camera orbits the site, the building there can be clicked, and
/// clicking it opens the vehicle editor standing at that building instead of out in space. The game is in the space
/// center exactly while its camera follows a <see cref="KscSite"/>.
/// </summary>
internal static class Ksc
{
    // The mod's own site when its content is there (content/ksc.xml), else the game's pad.
    private const string Named = "KSC", Own = "KSC Stand-in", Location = "CCSFS LC-39A";
    private const string Interior = "Ksc_VabInterior";
    // How far over the floor a new vehicle's root part hangs in the editor.
    private const double EditorHeight = 10.0;
    private static System.Reflection.FieldInfo? enclosureField;
    private static readonly System.Reflection.FieldInfo? deckField = AccessTools.Field(typeof(LocationReference), "_staticObject");
    private static int deckLevel;

    private static IFollowable? before;
    private static VehicleEditor? editor;
    private static KscSite? editorSite;
    private static KscBuilding? editorBuilding;

    /// <summary>The building whose editor is open (its level gates the editor's action groups), the assembly building when none is known.</summary>
    internal static string EditorHall => editorBuilding?.Id ?? "vab";
    // With no list of buildings (the stand-in content), the site is one building one can go into.
    internal static List<KscBuilding> buildings = [new("vab", "Vehicle Assembly", "editor", 0, 0, 60, 0)];
    // What stands on the site whatever the levels: ground, roads (static object ids).
    private static List<string> scenery = [];
    private static string statePath = "";
    // Taller than anything on a site: what still shows over the horizon from the ground.
    private const double Tallest = 200.0;
    private static double speedBefore, siteRadius, siteSpan;
    private static double3 siteMiddle;
    // How far over the ground the site's buildings are drawn: a building's own lawn is not to fight the planet's.
    private const double Lift = 0.3;
    // How far over that a building's inside is drawn: its floor is over the lawns and roads that run under the
    // building, and the ground KSP1 put outside its doors (0.4 m under the floor) is under the planet's.
    private const double Floor = 0.05;
    internal static KscBuilding? hovered;
    // The player's choice (the window's tick box, kept with the buildings' levels): into and out of a building
    // through black, or without. Without, going in is a plain cut and coming out is the camera's own trip.
    private static bool fade;
    // The game's own camera-trip time, to put back once the camera has settled after leaving a building, and how
    // long until then.
    private static float? jumpBefore;
    private static double settle;
    // Leaving without the fade: the editing space just left, kept in the hall while the camera travels from it, and
    // how long that trip is given (the game's own 0.6 s is a dash across half the site).
    private static VehicleEditingSpace? left;
    private const float LeaveJump = 1.4f;
    private static bool closing;

    // The curtain: how black the picture is (0 to 1), and where it is in its fall, wait and rise.
    private static double curtain;
    private static int curtainStep, curtainWait;
    private static Action? behind;
    private const double FallSeconds = 0.22, RiseSeconds = 0.5;

    /// <summary>Does something behind the curtain: the picture goes to black, it is done, the picture comes back. With no fade asked for, it is done at once.</summary>
    private static void Through(Action act)
    {
        if (!fade)
        {
            act();
            return;
        }
        if (curtainStep is 1 or 2) return;  // Already on the way to something.
        behind = act;
        curtainStep = 1;
    }

    /// <summary>The curtain, a frame on: over everything, the game's windows too.</summary>
    private static void Curtain(double dt)
    {
        dt = Math.Clamp(dt, 0.0, 0.05);
        switch (curtainStep)
        {
            case 1:
                if ((curtain += dt / FallSeconds) >= 1.0)
                {
                    curtain = 1.0;
                    curtainStep = 2;
                    curtainWait = 0;
                    Action? act = behind;
                    behind = null;
                    act?.Invoke();
                }
                break;
            case 2:
                // Black for the frames the game takes to make the change (it closes its editor a frame late), and a
                // few more for the first, slow frames of what comes after.
                if (++curtainWait > 8) curtainStep = 3;
                break;
            case 3:
                if ((curtain -= dt / RiseSeconds) <= 0.0)
                {
                    curtain = 0.0;
                    curtainStep = 0;
                }
                break;
        }
        if (curtain <= 0.0) return;
        var screen = ImGui.GetMainViewport();
        ImGui.GetForegroundDrawList().AddRectFilled(screen.Pos, screen.Pos + screen.Size, Ink(float3.Zero, curtain * curtain * (3.0 - 2.0 * curtain)), 0f, ImDrawFlags.None);
    }

    /// <summary>
    /// Leaving a building without the fade, the game's camera travels from the editing space to what it follows next,
    /// measuring from that space every frame. The space must be in the hall at the very instant the camera reads
    /// where the vehicle is: a frame's difference, at the speed the planet goes round the sun, is hundreds of
    /// metres, and no two frames last the same. So it is put there right before the camera works, not after the windows.
    /// </summary>
    private static void Hall()
    {
        if (left != null && editorSite is { } site && !failed) Pin(left, site);
    }

    private static bool failed, said;

    /// <summary>
    /// The game checks that the children of a content element carry different keys by walking back from each
    /// child over all the earlier ones, in a list that itself walks from its start at every step back: fine for a
    /// part's handful of children, a minute for the site's five thousand objects, and it does it twice. The same
    /// answer in one pass; only content that does have a duplicate goes through the game's own check, for its report.
    /// </summary>
    private static bool UniqueKeys(System.Xml.Linq.XElement flat) => HasDuplicateKey(flat);

    private static bool HasDuplicateKey(System.Xml.Linq.XElement parent)
    {
        HashSet<string>? seen = null;
        foreach (var child in parent.Elements())
        {
            if ((string?)child.Attribute("Key") is { Length: > 0 } key && !(seen ??= new(StringComparer.OrdinalIgnoreCase)).Add(key)) return true;
            if (HasDuplicateKey(child)) return true;
        }
        return false;
    }

    internal static void Install(Harmony harmony)
    {
        var keys = AccessTools.Method(AccessTools.TypeByName("KSA.ChildMerge"), "CollectDuplicateKeys");
        if (keys is null) Log.Error("space center: content loads the slow way, this game version checks keys another way.");
        else harmony.Patch(keys, prefix: new HarmonyMethod(typeof(Ksc), nameof(UniqueKeys)));
        var frame = AccessTools.Method(typeof(OrbitController), "GetFrame2Ecl");
        if (frame is null) { failed = true; Log.Error("space center off: this game version's orbit camera is not the one this mod knows."); return; }
        harmony.Patch(frame, postfix: new HarmonyMethod(typeof(Ksc), nameof(Frame)));
        if (AccessTools.Method(typeof(Program), "DrawFps") is { } everyFrame)
        {
            // After the main menu's own work there (it closes from it): a game it starts is entered that same frame.
            harmony.Patch(everyFrame, postfix: new HarmonyMethod(typeof(Ksc), nameof(Unseen)) { priority = Priority.Last });
            unseenPatched = true;
        }
        else Log.Error("space center: the game's interface stays up on the way in from the menu, this game version draws another way.");
        if (AccessTools.Method(typeof(Camera), nameof(Camera.OnFrame)) is { } placed) harmony.Patch(placed, prefix: new HarmonyMethod(typeof(Ksc), nameof(Steer)) { priority = Priority.Last });
        else Log.Error("space center: the way in from the menu starts with a jump, this game version places its camera another way.");
        if (AccessTools.Method(typeof(OrbitController), nameof(OrbitController.OnFrame)) is { } works) harmony.Patch(works, prefix: new HarmonyMethod(typeof(Ksc), nameof(Hall)));
        else Log.Error("space center: the camera stutters on its way out of a building, this game version moves it another way.");
        // The building's inside around the editor, in place of the grey box the game puts there.
        var around = AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.UpdateRenderData));
        var box = AccessTools.Method(typeof(GenericMeshRenderer), nameof(GenericMeshRenderer.AddInstance));
        enclosureField = AccessTools.Field(typeof(VehicleEditor), "_enclosureMesh");
        if (around is null || box is null || enclosureField is null) Log.Error("space center: the editor keeps its grey box, this game version draws it another way.");
        else
        {
            harmony.Patch(around, postfix: new HarmonyMethod(typeof(Ksc), nameof(Inside)));
            harmony.Patch(box, prefix: new HarmonyMethod(typeof(Ksc), nameof(NoBox)));
        }
        // Where the game hands over a landmark's own static object, each frame: ours go in with it.
        var statics = AccessTools.Method(typeof(LocationReference), nameof(LocationReference.UpdateStaticObjectRenderData));
        if (statics is null) Log.Error("space center: buildings with levels are not drawn, this game version draws static objects another way.");
        else harmony.Patch(statics, postfix: new HarmonyMethod(typeof(Ksc), nameof(Stand)));
        // The world outside the building's doors: with its editor open the game draws stars and the vehicle alone.
        var stripped = AccessTools.Method(typeof(Program), "RenderEditor");
        renderWorld = AccessTools.Method(typeof(Program), "RenderGame");
        if (stripped is null || renderWorld is null) Log.Error("space center: stars outside the buildings' doors, this game version draws its editor another way.");
        else harmony.Patch(stripped, prefix: new HarmonyMethod(typeof(Ksc), nameof(World)));
        // Daylight on the buildings seen from inside one: the game lights nothing by the sun while its editor is open.
        foreach (string pass in new[] { "WriteCommands", "WriteCommandsBlended" })
        {
            if (AccessTools.Method(typeof(StaticObjectRenderer), pass) is not { } draw) { Log.Error($"space center: buildings dark from inside, this game version has no StaticObjectRenderer.{pass}."); continue; }
            harmony.Patch(draw, prefix: new HarmonyMethod(typeof(Ksc), nameof(Daylight)), finalizer: new HarmonyMethod(typeof(Ksc), nameof(DaylightOver)));
        }
        var zones = AccessTools.Method(typeof(GroundClutterPlacementData), "PopulateLaunchPadExclusionZones");
        if (zones is null) Log.Error("space center: trees stay on the site, this game version places them another way.");
        else harmony.Patch(zones, prefix: new HarmonyMethod(typeof(Ksc), nameof(ClearTrees)));
    }

    private static System.Reflection.MethodInfo? renderWorld;

    /// <summary>
    /// The game takes "an editor is open" to mean "no sun" where it lights static objects; for the time it draws
    /// them, the editor opened in a building is not there to be seen, so the site outside its doors is in daylight.
    /// </summary>
    private static void Daylight(out VehicleEditor? __state)
    {
        __state = Program.Editor is { } open && open == editor && !failed ? open : null;
        if (__state != null) Program.Editor = null;
    }

    private static void DaylightOver(VehicleEditor? __state)
    {
        if (__state != null) Program.Editor = __state;
    }

    /// <summary>
    /// The editor opened in a building stands on the planet, not out in space: the frame is drawn the way the game
    /// draws flight (planet, sky, ground), which draws the editor's vehicle and the building's inside just the same.
    /// </summary>
    private static bool World(Program __instance, object[] __args)
    {
        if (failed || Program.Editor is not { } open || open != editor) return true;
        renderWorld!.Invoke(__instance, __args);
        return false;
    }

    /// <summary>
    /// The buildings that have levels, each at the level it is at, and the site's scenery: the game draws a static
    /// object only where a launch pad's landmark names one, one object for good, so these the mod hands it itself,
    /// every frame, the way the game does its pads (LocationReference.UpdateStaticObjectRenderData).
    /// </summary>
    private static void Stand(LocationReference __instance, IViewport viewport, Celestial celestial, int frameIndex)
    {
        if (failed || __instance.Key is not (Named or Own) || scenery.Count == 0 && !buildings.Exists(b => b.Tiers != null)) return;
        LocationReference location = __instance;
        Celestial home = celestial;
        Deck(location);
        // In a building, its inside stands for it; the rest of the site is there outside its doors.
        KscBuilding? within = Program.Editor is { } open && open == editor && InsideOf(editorBuilding) != null ? editorBuilding : null;
        Camera camera = viewport.GetCamera();
        doubleQuat ccf2Cce = home.GetCcf2Cce();
        double3 dir = location.ForwardCcf.Transform(ccf2Cce);
        // Over the horizon, nothing to draw. The game's own test (Camera.IsVisibleTo) asks whether the camera is above
        // the flat plane through the site's centre: right for one small object, but a site is kilometres wide, and a
        // camera on the ground at the pad is under that plane by the planet's curve. So the plane is lowered by what
        // the ground drops out to the site's edge, and by the height of what stands on it.
        double3 origin = home.GetSurfacePositionEclFromCce(dir);
        if (double3.Dot((origin - home.GetPositionEcl()).Normalized(), camera.PositionEcl - origin) < -(siteRadius * siteRadius / (2.0 * home.MeanRadius) + Tallest)) return;
        double3 ground = camera.EclToEgo(origin);
        location.GetAxesCcf(out double3 upCcf, out double3 eastCcf, out double3 northCcf);
        double3 up = upCcf.Transform(ccf2Cce), east = eastCcf.Transform(ccf2Cce), north = northCcf.Transform(ccf2Cce);

        void Put(string id, double e, double n, double u)
        {
            if (StaticObject.Find(id) is not { } model) return;
            double3 at = ground + up * (u + Lift) + east * e + north * n;
            var place = new double4x4(up.X, up.Y, up.Z, 0.0, east.X, east.Y, east.Z, 0.0, north.X, north.Y, north.Z, 0.0, at.X, at.Y, at.Z, 1.0);
            model.UpdateRenderData(viewport, frameIndex, in place);
        }
        foreach (string id in scenery) Put(id, 0, 0, 0);
        foreach (KscBuilding b in buildings)
            if (b.Tier is { } tier && b != within) Put(tier.Object, b.East, b.North, b.Up);
        // The building pointed at, lit a little from above: the highlight is on the building itself. A long one (the
        // runway is 2.7 km by 190 m) has a row of lamps along it, each as wide as the building is across: one lamp
        // wide enough for all of it would light the whole site.
        foreach (KscBuilding b in buildings)
        {
            if (b.Glow < 0.02 || within != null) continue;
            double3 middle = b.Middle, half = b.Half;
            bool alongEast = half.Y >= half.Z;
            double longHalf = Math.Max(half.Y, half.Z), across = Math.Max(Math.Min(half.Y, half.Z), 15.0);
            int lamps = Math.Clamp((int)Math.Ceiling(longHalf / (across * 1.5)), 1, 16);
            double reach = Math.Max(across * 1.3, longHalf / lamps * 1.1), height = Math.Max(reach * 1.6, 40.0);
            float wide = (float)Math.Atan(reach * 1.15 / height);
            for (int i = 0; i < lamps; i++)
            {
                double along = ((i + 0.5) / lamps * 2.0 - 1.0) * longHalf;
                double3 lamp = ground + up * (b.Up + middle.X + half.X + height) + east * (b.East + middle.Y + (alongEast ? along : 0.0))
                    + north * (b.North + middle.Z + (alongEast ? 0.0 : along));
                Program.LightSystem.CreateLightInstance(Light.CreateSpotLight(lamp, -up, (float)(height + 2.0 * half.X + 20.0) * 1.3f, wide, wide * 0.55f,
                    HighlightColour, (float)(LampPower * b.Glow * height * height)), viewport);
            }
        }
        if (!said)
        {
            said = true;
            int missing = buildings.Count(b => b.Tier is { } t && StaticObject.Find(t.Object) is null);
            Log.Info($"space center: {buildings.Count(b => b.Tier != null)} building(s) with levels, {missing} without their static object, {scenery.Count} piece(s) of scenery.");
            // How level the ground is under the site: the planet's own height at the centre and under each building.
            double Ground(double e, double n) => home.GetTerrainHeightFromDirCcf((location.ForwardCcf + (eastCcf * e + northCcf * n) / home.MeanRadius).Normalized());
            double centre = Ground(0, 0);
            Log.Info($"space center ground: {centre:F1} m at the centre; against it " + string.Join(", ", buildings.Where(b => b.Slave is null).Select(b => $"{b.Id} {Ground(b.East, b.North) - centre:+0.0;-0.0}")) + $"; 3 km east {Ground(3000, 0) - centre:+0.0;-0.0}, 3 km north {Ground(0, 3000) - centre:+0.0;-0.0}.");
        }
    }

    /// <summary>The site's landmark, under the name it has with a levelled site or the stand-in's.</summary>
    internal static LocationReference? SiteOf(Celestial body) => body.GetLocation(Named) ?? body.GetLocation(Own);

    /// <summary>
    /// What a launched vehicle stands on: the game puts it on its launch-pad landmark's static object and collides
    /// with that alone. The pad the mod draws has levels, so the landmark is given the deck of the level the pad is
    /// at (the Ksc1Deck_L objects of tools/port_ksp1_ksc.py: a slab, nothing to see). A vehicle already standing
    /// there keeps the deck it has until it is next loaded: the game looks its pads up once per physics bubble.
    /// </summary>
    private static void Deck(LocationReference location)
    {
        if (buildings.Find(b => b.Id == "launchpad") is not { Tiers: not null } pad || pad.Level == deckLevel) return;
        deckLevel = pad.Level;
        if (StaticObject.Find($"Ksc1Deck_L{Math.Clamp(pad.Level, 1, pad.Tiers.Count)}") is { } deck) deckField?.SetValue(location, deck);
    }

    /// <summary>The static object that is the inside of a building, if it has one that is loaded.</summary>
    private static StaticObject? InsideOf(KscBuilding? building) =>
        StaticObject.Find(building is { Tiers: not null } ? building.Tier?.Interior ?? "" : Interior);

    /// <summary>The inside of the building the editor was opened in, its floor <see cref="EditorHeight"/> under the vehicle's root.</summary>
    private static void Inside(VehicleEditor __instance, ref readonly double4x4 matrixVehicleAsmb2Ego, IViewport viewport, int frameIndex)
    {
        if (__instance != editor || InsideOf(editorBuilding) is not { } inside) return;
        // The inside is built like a vehicle standing there: X up, its floor at 0.
        double4x4 place = double4x4.CreateTranslation(new double3(-EditorHeight, 0.0, 0.0)) * matrixVehicleAsmb2Ego;
        if (editorSite is { } site && editorBuilding is { Tier: { } tier } b)
        {
            // A building of the site: its inside stands where the building does and faces as it does, so that what is
            // outside its doors is what is outside the building's.
            double turn = tier.InteriorTurn * Math.PI / 180.0, cos = Math.Cos(turn), sin = Math.Sin(turn);
            double3 up = site.To(0, 0, 1), east = site.To(cos, sin, 0), north = site.To(-sin, cos, 0);
            double3 at = viewport.GetCamera().EclToEgo(site.Centre + site.To(b.East + tier.InteriorEast, b.North + tier.InteriorNorth, b.Up + Lift + Floor));
            place = new double4x4(up.X, up.Y, up.Z, 0.0, east.X, east.Y, east.Z, 0.0, north.X, north.Y, north.Z, 0.0, at.X, at.Y, at.Z, 1.0);
        }
        inside.UpdateRenderData(viewport, frameIndex, in place);
    }

    private static bool NoBox(MeshReference mesh) =>
        !(Program.Editor is { } open && open == editor && InsideOf(editorBuilding) != null && ReferenceEquals(mesh, enclosureField?.GetValue(open)));

    /// <summary>
    /// No trees on the site. The game keeps them off its launch pads only, a few of a body, each as far as the pad's
    /// footprint, and stops with an error at one pad more: here the site takes the first place, as wide as the whole
    /// site, the pads the rest, and a pad too many (a colony's) keeps its trees.
    /// </summary>
    private static bool ClearTrees(ref GroundClutterGpuResources.ExclusionZoneArray zones, Celestial ____celestial)
    {
        const int Most = ClutterCubeCellGrid.MAX_LAUNCH_PAD_EXCLUSION_ZONES;
        var site = SiteOf(____celestial);
        var clear = new List<(LocationReference At, double Radius)>();
        if (site is not null) clear.Add((site, siteRadius > 0 ? siteRadius : site.GetStaticObject()?.FootprintRadius ?? 0.0));
        foreach (var location in ____celestial.BodyTemplate?.Locations ?? [])
            if (location is LandmarkReference { IsLaunchPad: true } pad && !ReferenceEquals(pad, site)) clear.Add((pad, pad.GetStaticObject()?.FootprintRadius ?? 0.0));
        int n = 0;
        foreach (var (at, radius) in clear)
            if (n < Most && radius > 0) zones[n++] = new float4(float3.Pack(at.ForwardCcf), (float)((radius + 50.0) / ____celestial.MeanRadius));
        while (n < Most) zones[n++] = float4.Zero;
        return false;
    }

    /// <summary>The orbit camera turns about the site's own vertical, as it does about a vehicle in the editor.</summary>
    private static void Frame(IFollowable focused, ref doubleQuat __result)
    {
        if (focused is KscSite site)
            __result = site.Frame2Ecl;
    }

    /// <summary>
    /// Asks for the space center to be entered at the next frame it can be (the main menu sets it, by reflection, when
    /// a new game starts, so that a new career starts in the space center).
    /// </summary>
    public static bool EnterNext;
    /// <summary>With EnterNext: straight to the site's view, no way in from the sky (a save loaded as the game starts, behind its loading screen).</summary>
    public static bool EnterAtOnce;

    // KSP1's space-center ambience (content/ksc-sounds.xml): birds by day, night sounds by night, while the camera is
    // at the site. Absent sounds (not ported) leave the site quiet.
    private static IChannel? ambience;
    private static bool ambienceNight;

    private static readonly KeyHash HeightHash = KeyHash.Make("Height");

    /// <summary>The height over the site from which the ambience is silent (the Height param's InMax in content/ksc-sounds.xml).</summary>
    private const double SilentAbove = 2000.0;

    /// <summary>The building the player is inside, by its id, or none: each has its own sound (KscMusic), and none the outdoors'.</summary>
    private static string? Indoors => Program.Editor != null ? editorBuilding?.Id ?? "vab"
        : Contracts?.GetValue(null) is true ? "mission" : Flag?.GetValue(null) is true ? "flagpole" : Crew?.GetValue(null) is true ? "astronaut" : Strategies?.GetValue(null) is true ? "admin" : TechTree?.GetValue(null) is true ? "rnd" : null;

    /// <summary>Under the main menu: no building's sound, and the home site's birds where the camera is near enough to hear them.</summary>
    private static void Outdoors(CelestialSystem system, Camera camera)
    {
        KscMusic.Tick(null);
        if (camera.Following is KscSite at) menuSite = at;
        else if (system.HomeBody is not Celestial home) menuSite = null;
        else if (menuSite?.Body != home) menuSite = SiteOf(home) is { } location ? new KscSite(home, location) : null;
        Birds(menuSite, camera);
    }

    private static KscSite? menuSite;

    /// <summary>
    /// Faded out with the camera's height over the site (Height param in content/ksc-sounds.xml), and not played at
    /// all from where that leaves it silent.
    /// </summary>
    private static void Birds(KscSite? site, Camera? camera = null)
    {
        double height = site != null && camera != null ? double3.Dot(camera.PositionEcl - site.Centre, site.Up.Normalized()) : 0.0;
        if (height >= SilentAbove)
        {
            ambience?.Stop(stopImmediate: true);
            ambience = null;
            return;
        }
        bool? night = site is null ? null : Night(site);
        if (ambience != null && (night != ambienceNight || !ambience.IsPlaying()))
        {
            ambience.Stop();
            ambience = null;
        }
        if (night is not { } dark) return;
        if (ambience == null)
        {
            if (!ModLibrary.TryGet(dark ? "KsaReprogrammed.KscAmbienceNight" : "KsaReprogrammed.KscAmbienceDay", out SoundReference? sound) || sound is null) return;
            GameAudio.PlaySound(sound, out ambience);
            ambienceNight = dark;
            Log.Info($"space center: ambience '{sound.Id}' {(ambience?.IsPlaying() == true ? "playing" : "did not start")}.");
        }
        if (camera != null) ambience?.SetParameter(HeightHash, (float)height);
    }

    /// <summary>The sun under the site's horizon.</summary>
    private static bool Night(KscSite site)
    {
        IParentBody? star = site.Body.Parent;
        while (star is Celestial { } c && !c.IsStar()) star = c.Parent;
        if (star is not Astronomical sun) return false;
        return double3.Dot(sun.GetPositionEcl() - site.Centre, site.Up) < 0.0;
    }

    internal static void Draw(double dt)
    {
        if (failed || Universe.CurrentSystem is not { } system) return;
        try
        {
            IGameViewport view = Program.MainViewport;
            Camera camera = view.BaseCamera;
            TextureRoom.Tell();
            Levels();
            // Under a main menu (the KSAMainMenu mod), nothing of the space center's but its birds, as near as the camera is.
            if (KscCareer.MenuOpen) { Outdoors(system, camera); return; }
            KscMusic.Tick(Indoors);
            Curtain(dt);
            if (Program.Editor is { } open)
            {
                Birds(null);
                // Opened by the game's own menus ("New vehicle", "Open in editor"): in the assembly building too, not its grey box.
                if (open != editor && open.ExistingVehicle is null && system.HomeBody is Celestial home && SiteOf(home) is { } yard
                    && buildings.Find(b => b.Opens == "editor") is { } hall) MoveIn(open, new KscSite(home, yard), hall, after: 1.0);
                if (open == editor && editorSite is { } at) Pin(open.EditingSpace, at);
                // Told to close (launch, or leave) with the fade asked for: kept open while the curtain falls, closed behind it.
                if (open == editor && !Program.EditorFlag && fade && !closing)
                {
                    closing = true;
                    Program.EditorFlag = true;
                    Through(() => Program.EditorFlag = false);
                }
                return;
            }
            if (editor != null)
            {
                // Out of the building, the game's camera travels from the editor's place to what it follows next: the
                // vehicle just launched, or the site. Behind the curtain that is a cut. In plain sight it is a trip
                // one can follow, from a hall that stays where it is (Hall).
                jumpBefore ??= GameSettings.Current.Interface.CameraJumpTime;
                if (fade)
                {
                    GameSettings.Current.Interface.CameraJumpTime = 0.01f;
                    settle = 0.4;
                }
                else
                {
                    GameSettings.Current.Interface.CameraJumpTime = Math.Max(jumpBefore.Value, LeaveJump);
                    left = editor.EditingSpace;
                    settle = LeaveJump + 0.5;
                }
                closing = false;
                editor = null;
                Universe.SetSimulationSpeed(speedBefore, alert: false);
                // Left without launching, the game's camera is back on the site, but as far out as the editor's size
                // made it: back to the building the editor was in.
                if (camera.Following is KscSite back) Go(back, editorBuilding ?? back.Focus);
            }
            // The camera is where it was going: the game's own camera-trip time is the player's again.
            if (jumpBefore is { } usual && (settle -= Math.Clamp(dt, 0.0, 0.1)) <= 0.0)
            {
                GameSettings.Current.Interface.CameraJumpTime = usual;
                jumpBefore = null;
                left = null;
            }
            var site = camera.Following as KscSite;
            site = ComeIn(system, camera) ?? site;
            // A KSP look of the space center (KscLook) stands for this window once at the site; its way in stays.
            if (site?.Landed != false && !Tracked && (site is null || !KscLook.Shown)) site = Window(system, camera, site);
            // Inside a building (its screen over the view) the outdoors is not heard: it fades out, and back in on leaving.
            Birds(Indoors != null ? null : site, camera);
            if (site is null)
            {
                foreach (KscBuilding b in buildings) b.Glow = 0;
                return;
            }
            site.Glide(Math.Clamp(dt, 0.0, 0.1));
            if (site.Zooming || site.Diving) Steady(view.OrbitController, site.OrbitView, site.Diving);
            if (!site.Landed) return;
            // What the list in the window points at counts as much as what the cursor does.
            KscBuilding? pointed = hovered ?? Point(view, site, Math.Clamp(dt, 0.0, 0.1));
            hovered = null;
            double ease = 1.0 - Math.Exp(-Math.Clamp(dt, 0.0, 0.1) * 14.0);
            foreach (KscBuilding b in buildings)
                b.Glow += ((b == pointed ? 1.0 : b == site.Focus ? FocusGlow : 0.0) - b.Glow) * ease;
            if (KscLook.Shown) Overlay(view, site, pointed);
            else Mark(view, site, pointed);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error("space center stopped after an error. " + e);
        }
    }

    // The game's own colour for what the cursor is on (its settings, Interface): the buildings' highlight is that.
    private static float3 HighlightColour
    {
        get
        {
            float4 c = GameSettings.Current.Interface.MouseHoverHighlightColor.ToFloat4();
            return new float3(c.X, c.Y, c.Z);
        }
    }

    // How strong the lamp over a lit building is, per square metre of its height; how lit the camera's building stays.
    private const double LampPower = 2.5, FocusGlow = 0.3;

    private static uint Ink(float3 colour, double alpha) =>
        (uint)(Math.Clamp(alpha, 0, 1) * 255) << 24 | (uint)(colour.Z * 255) << 16 | (uint)(colour.Y * 255) << 8 | (uint)(colour.X * 255);

    private static readonly System.Reflection.FieldInfo? wheelGoal = AccessTools.Field(typeof(OrbitController), "_prevViewDistancePower"),
        wheelSpeed = AccessTools.Field(typeof(OrbitController), "_distancePowerVel"),
        tiltGoal = AccessTools.Field(typeof(OrbitController), "_prevViewElevation"),
        tiltSpeed = AccessTools.Field(typeof(OrbitController), "_elevationVel"),
        turnGoal = AccessTools.Field(typeof(OrbitController), "_prevViewAzimuth"),
        turnSpeed = AccessTools.Field(typeof(OrbitController), "_azimuthVel");

    /// <summary>
    /// The camera exactly as far out as a trip has it. The game brings the camera to the distance asked for with a
    /// spring that every change of that distance kicks: right for the notches of a mouse wheel, but a distance changing
    /// every frame winds it up, and the camera trails behind the move, then swings past its end. So for the length
    /// of a trip the spring is given nothing to do: it is already there, at rest. Coming in from the menu, the same
    /// for the camera's turn about the site.
    /// </summary>
    private static void Steady(OrbitController controller, OrbitView view, bool turn)
    {
        controller.DistancePower = view.DistancePower;
        wheelGoal?.SetValue(controller, view.DistancePower);
        wheelSpeed?.SetValue(controller, 0.0);
        if (!turn) return;
        controller.Elevation = view.Elevation;
        tiltGoal?.SetValue(controller, view.Elevation);
        tiltSpeed?.SetValue(controller, 0.0);
        controller.Azimuth = view.Azimuth;
        turnGoal?.SetValue(controller, view.Azimuth);
        turnSpeed?.SetValue(controller, 0.0);
    }

    // With the game's interface hidden (Program.DrawUI) it calls no mod's GUI hook, Draw included, but still its
    // DrawFps: the way in goes on from there, and the interface comes back once in.
    private static bool hidUi, unseenPatched;

    // The interface does not pop back at the end of the way in: everything ImGui draws (the game's windows and bar,
    // this mod's) comes in over a moment, by the style's own alpha.
    // How far in it is (1: there, the alpha its own again) and the alpha to come back to.
    private static double uiIn = 1.0;
    private static float uiAlpha = 1f;
    private const double UiInSeconds = 0.7;

    private static void UiFade(double dt)
    {
        if (uiIn >= 1.0) return;
        uiIn = Math.Min(1.0, uiIn + Math.Clamp(dt, 0.0, 0.1) / UiInSeconds);
        ImGui.GetStyle().Alpha = uiAlpha * (float)Math.Max(0.02, uiIn * uiIn * (3.0 - 2.0 * uiIn));
    }

    private static void Unseen()
    {
        if (failed) return;
        try
        {
            UiFade(Program.GetPlayerDeltaTime());
            if (KscCareer.MenuOpen)
            {
                // Draw, which has the ambience otherwise, is not called under the menu (the interface is hidden).
                if (Universe.CurrentSystem is { } under) Outdoors(under, Program.MainViewport.BaseCamera);
                menuGap = MenuGapFrames;
                return;
            }
            if (menuGap > 0) menuGap--;
            IGameViewport view = Program.MainViewport;
            // The menu just closed and the space center may be next (a load takes a few frames): none of the game's
            // interface in between, and the space center entered from here, where its hiding does not stop the frame.
            if ((EnterNext || menuGap > 0) && Program.DrawUI)
            {
                Program.DrawUI = false;
                hidUi = true;
            }
            if (Universe.CurrentSystem is { } system) ComeIn(system, view.BaseCamera);
            if (!hidUi) return;
            if (view.BaseCamera.Following is KscSite { Diving: true } site)
            {
                if (Program.DrawUI) return;   // shown again by the player: Draw has the way in
                double dt = Program.GetPlayerDeltaTime();
                Curtain(dt);
                site.Glide(Math.Clamp(dt, 0.0, 0.1));
                Steady(view.OrbitController, site.OrbitView, true);
                Birds(site, view.BaseCamera);   // heard nearer and nearer on the way down
                if (!site.Landed) return;
            }
            else if (EnterNext || menuGap > 0) return;
            hidUi = false;
            Program.DrawUI = true;
            if (uiIn >= 1.0 && view.BaseCamera.Following is KscSite)
            {
                uiAlpha = ImGui.GetStyle().Alpha;
                uiIn = 0.0;
                UiFade(0.0);
            }
        }
        catch (Exception e)
        {
            failed = true;
            hidUi = false;
            Program.DrawUI = true;
            if (uiIn < 1.0) ImGui.GetStyle().Alpha = uiAlpha;
            uiIn = 1.0;
            Log.Error("space center stopped after an error on the way down. " + e);
        }
    }

    // The menu's last view (where the camera was from the home planet's centre, and its turn), kept for the way in;
    // held on screen after the menu closes until the space center is entered (a load takes a few frames), and the
    // view turned from it to the site's over the whole way.
    private static bool kept, turning;
    private static double3 keptOffset;
    private static doubleQuat keptTurn, turnFrom;
    private static int menuGap;
    private const int MenuGapFrames = 8;

    /// <summary>Camera.OnFrame, after the game's camera controller placed the camera and before the picture is made from it.</summary>
    private static void Steer(Camera __instance)
    {
        if (failed || !ViewportRegistry.IsMainCamera(__instance)) return;
        try
        {
            var home = Universe.CurrentSystem?.HomeBody as Celestial;
            if (KscCareer.MenuOpen)
            {
                // The main menu's camera as the menu has just placed it (its patch runs before this one): the way in
                // sets off from its last view.
                if (!EnterNext && home != null)
                {
                    keptOffset = __instance.PositionEcl - home.GetPositionEcl();
                    keptTurn = __instance.LocalRotation;
                    kept = true;
                }
            }
            else if (kept && (EnterNext || menuGap > 0) && home != null)
            {
                __instance.PositionEcl = home.GetPositionEcl() + keptOffset;
                __instance.LocalRotation = keptTurn;
            }
            else if (turning && __instance.Following is KscSite site && site.Diving)
            {
                // One turn, the short way, from the menu's view to the one the way in ends on, at the very pace of the
                // way in (as the way out does, MenuScene.Rise). Turned onto the site first and then round it with the
                // camera, the view turned one way and then back.
                double w = site.Along;
                __instance.LocalRotation = Slerp(turnFrom, site.Arrival, w * w * w * (w * (w * 6.0 - 15.0) + 10.0));
            }
            else turning = false;
            Fov(__instance);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error("space center stopped after an error steering the camera in. " + e);
        }
    }

    /// <summary>
    /// A game just started or loaded from the main menu opens at the space center, as a career does (EnterNext),
    /// coming down to it from the sky. The site entered, if that was now.
    /// </summary>
    private static KscSite? ComeIn(CelestialSystem system, Camera camera)
    {
        if (!EnterNext || !Program.IsLoaded) return null;
        EnterNext = false;
        bool atOnce = EnterAtOnce;
        EnterAtOnce = false;
        if (camera.Following is KscSite || Enter(system, camera) is not { } entered) return null;
        if (!atOnce) return FromSky(entered, camera);
        // The game's own camera trip to the site cut to nothing, as FromSky does.
        jumpBefore ??= GameSettings.Current.Interface.CameraJumpTime;
        GameSettings.Current.Interface.CameraJumpTime = 0.01f;
        settle = 0.4;
        return entered;
    }

    private static doubleQuat Slerp(doubleQuat a, doubleQuat b, double t)
    {
        double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W, sign = dot < 0.0 ? -1.0 : 1.0;
        double angle = Math.Acos(Math.Min(1.0, Math.Abs(dot))), wa = 1.0 - t, wb = t;
        if (angle > 1e-4)
        {
            wa = Math.Sin(wa * angle) / Math.Sin(angle);
            wb = Math.Sin(wb * angle) / Math.Sin(angle);
        }
        wb *= sign;
        return new doubleQuat(a.X * wa + b.X * wb, a.Y * wa + b.Y * wb, a.Z * wa + b.Z * wb, a.W * wa + b.W * wb);
    }

    /// <summary>
    /// A game just started or loaded comes into the space center from where the camera was (the menu's last view):
    /// one eased move about the site and in to its usual view (KscSite.Dive), with the game's interface hidden.
    /// </summary>
    private static KscSite FromSky(KscSite site, Camera camera)
    {
        double3 at = kept && Universe.CurrentSystem?.HomeBody is Celestial home ? home.GetPositionEcl() + keptOffset : camera.PositionEcl;
        turnFrom = kept ? keptTurn : camera.LocalRotation;
        kept = false;
        turning = true;
        // The camera put at once where it already is about the site, not sent there on the game's own trip from
        // what it followed before.
        jumpBefore ??= GameSettings.Current.Interface.CameraJumpTime;
        GameSettings.Current.Interface.CameraJumpTime = 0.01f;
        settle = 0.4;
        // The game's interface hidden all the way in (its toggle-UI key).
        if (unseenPatched && Program.DrawUI)
        {
            Program.DrawUI = false;
            hidUi = true;
        }
        // Where the camera is about the site, as the orbit camera there has it (Frame): azimuth about its up, then
        // elevation, the camera looking at the site from that far. Each angle checked against the game's own turn.
        doubleQuat frame = site.Frame2Ecl;
        double3 x = double3.UnitX.Transform(frame), z = double3.UnitZ.Transform(frame), look = site.GetPositionEcl() - at;
        double metres = Math.Max(Math.Sqrt(look.LengthSquared()), 1.0);
        double3 forward = look / metres, flat = forward - z * double3.Dot(forward, z);
        double azimuth = site.OrbitView.Azimuth, elevation = Math.Asin(Math.Clamp(double3.Dot(forward, z), -1.0, 1.0));
        if (flat.LengthSquared() > 1e-12)
        {
            flat = flat.Normalized();
            azimuth = Math.Atan2(double3.Dot(flat, double3.Cross(z, x)), double3.Dot(flat, x));
            if (double3.Dot(x.Transform(QuaternionEx.AngleAxis(azimuth, z)), flat) < 0.99) azimuth = -azimuth;
        }
        double3 heading = x.Transform(QuaternionEx.AngleAxis(azimuth, z));
        if (double3.Dot(heading.Transform(QuaternionEx.AngleAxis(elevation, double3.Cross(heading, z).Normalized())), forward) < 0.99) elevation = -elevation;
        // Longer for a longer way in, counted in how many times nearer it ends.
        double seconds = Math.Clamp(2.5 + 0.35 * Math.Log(metres / (site.OrbitView.DistancePower * site.MeanRadius)), 4.0, 8.0);
        site.Dive(azimuth, elevation, metres / site.MeanRadius, seconds);
        Log.Info($"space center: coming in from {metres / 1000.0:F0} km out, elevation {elevation * 180.0 / Math.PI:F0} deg, over {seconds:F1} s.");
        return site;
    }

    /// <summary>The buildings one can go to: not the lawns and roads between, nor what only follows its neighbours.</summary>
    private static IEnumerable<KscBuilding> Listed => buildings.Where(b => !b.Id.StartsWith("grounds_") && b.Slave is null);

    internal static void Go(KscSite site, KscBuilding? building) =>
        // Near enough to see the building whole; the site, from where one came in.
        site.FlyTo(building, Math.Clamp((building?.LookSpan * 3.2 ?? (kspView ? KspZoom : siteSpan * 1.15)) / site.MeanRadius, 0.8, 60.0));

    // KSP1's own view of its space center: the camera
    // turns about a point 360 m west, 160 m south and 64 m up of the origin of KSP's space center (then
    // raised by the ground's height over the sea there, about 65 m), 683 m out, 30 degrees up, looking along
    // heading 41.02, seen at the flight camera's 60 degrees.
    private static bool kspView;
    private const double KspHeading = 41.02, KspElevation = 30.0, KspZoom = 683.0;
    private const float KspFieldOfView = 60f;

    // KSP1's site (and the editor of its buildings) at KSP1's field of view, anywhere else at the player's own. Never
    // switched: eased from the one to the
    // other over the way in at its own pace, otherwise over the game's camera trip. Under the main menu, the menu's:
    // KSAMainMenu eases it back on its way up (MenuScene.Rise).
    private static float fovFrom, fovTo;
    private static double fovAlong = 1.0, fovSeconds;

    private static void Fov(Camera camera)
    {
        if (KscCareer.MenuOpen)
        {
            (fovTo, fovAlong) = (0f, 1.0);
            return;
        }
        float target = kspView && (camera.Following is KscSite || Program.Editor != null) ? KspFieldOfView : GameSettings.Current.FieldOfView;
        if (target != fovTo)
        {
            (fovFrom, fovTo, fovAlong) = (camera.GetFieldOfView() * 180f / MathF.PI, target, 0.0);
            fovSeconds = Math.Max(GameSettings.Current.Interface.CameraJumpTime, 0.01);
        }
        if (fovAlong >= 1.0) return;   // there: the player's PageUp and PageDown are theirs
        fovAlong = camera.Following is KscSite { Diving: true } site ? site.Along
            : Math.Min(1.0, fovAlong + Math.Clamp(Program.GetPlayerDeltaTime(), 0.0, 0.1) / fovSeconds);
        double w = fovAlong;
        camera.SetFieldOfView((float)(fovFrom + (fovTo - fovFrom) * (w * w * w * (w * (w * 6.0 - 15.0) + 10.0))));
    }

    private static readonly System.Reflection.FieldInfo? barShown = AccessTools.Field(typeof(Program), "_isMenuBarVisible");

    /// <summary>Whether the game drew its bar along the top this frame (it can hide it until the mouse goes up there).</summary>
    private static bool BarShown()
    {
        try
        {
            return barShown?.GetValue(barShown.IsStatic ? null : Program.Instance) is true;
        }
        catch
        {
            // A game version without that field: count the bar as hidden rather than fail the frame.
            return false;
        }
    }

    /// <summary>
    /// The space center's window, in the game's own console style: outside, the way in; inside, the buildings to go
    /// to, and for the one the camera is at its level and what there is to do there.
    /// </summary>
    private static KscSite? Window(CelestialSystem system, Camera camera, KscSite? site)
    {
        float unit = ImGuiHelper.InterfaceScale;
        var screen = ImGui.GetMainViewport();
        float left = 16 * unit;  // the whole width is the screen's: at its left, as KSP's
        ImGui.SetNextWindowPos(screen.WorkPos + new float2(left, 64 * unit), ImGuiCond.FirstUseEver);
        if (site is null && BarShown())
        {
            // The way in stands in the game's own bar along the top, after its menus: a small window of its own (below,
            // for when that bar is hidden) lies under the flight instruments on a 16:9 screen, where a click never
            // reaches it. A window of the same name is the same window: this adds to the bar the game has just drawn.
            ConsoleStyle.PushWidgetStyle();
            if (ImGui.Begin("Menu Bar", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.MenuBar) && ImGui.BeginMenuBar())
            {
                if (ImGui.MenuItem("Space Center")) site = Enter(system, camera);
                ImGui.EndMenuBar();
            }
            ImGui.End();
            ConsoleStyle.PopWidgetStyle();
            return site;
        }
        if (site is null)
        {
            if (ImGui.Begin("##KscDoor", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground))
            {
                ConsoleStyle.PushWidgetStyle();
                if (ConsoleWidgets.Button("Space Center")) site = Enter(system, camera);
                ConsoleStyle.PopWidgetStyle();
            }
            ImGui.End();
            return site;
        }

        bool stay = true;
        float width = 300 * unit;
        if (ConsoleStyle.BeginWindow("Ksc", "SPACE CENTER", "KSC", ref stay, new float2(width + 2 * ConsoleStyle.ContentPaddingPx, 320 * unit), ImGuiWindowFlags.AlwaysAutoResize))
        {
            ConsoleStyle.PushWidgetStyle();
            ImGui.Dummy(new float2(width, 0));
            bool career = KscCareer.Active, paid = career && !KscCareer.Sandbox;
            if (paid)
            {
                // What there is to spend, as the game's own readouts: a small label over each figure.
                float[] column = [0f, 0.36f, 0.74f];
                float2 at = ImGui.GetCursorScreenPos();
                var ledger = ImGui.GetWindowDrawList();
                (string, string)[] figures = [("FUNDS", Figure(KscCareer.Funds)), ("REPUTATION", Figure(KscCareer.Reputation)), ("SCIENCE", KscCareer.Science.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))];
                for (int i = 0; i < figures.Length; i++)
                {
                    ConsoleStyle.PushLabelFont();
                    ledger.AddText(at + new float2(column[i] * width, 0), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextMutedU32), figures[i].Item1);
                    float label = ImGui.GetFontSize();
                    ConsoleStyle.PopFont();
                    ledger.AddText(at + new float2(column[i] * width, label + 2 * unit), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextPrimaryU32), figures[i].Item2);
                }
                ImGui.Dummy(new float2(width, ImGui.GetFontSize() * 2 + 6 * unit));
            }
            ConsoleWidgets.RegionHeader("Facilities");
            var list = ImGui.GetWindowDrawList();
            float pip = MathF.Round(7 * unit), gap = MathF.Round(3 * unit);
            foreach (KscBuilding b in Listed)
            {
                float2 row = ImGui.GetCursorScreenPos();
                if (ImGui.Selectable($"{b.Label}##{b.Id}", site.Focus == b, ImGuiSelectableFlags.None, new float2?(new float2(width, 0)))) Go(site, b);
                if (ImGui.IsItemHovered()) hovered = b;
                // Its level, as KSP's pips: one square a level, filled up to the one it is at.
                if (b.Tiers is not { Count: > 1 } levels) continue;
                float y = row.Y + (ImGui.GetFontSize() - pip) / 2;
                for (int i = 0; i < levels.Count; i++)
                {
                    var min = new float2(row.X + width - (levels.Count - i) * (pip + gap), y);
                    if (i < b.Level) list.AddRectFilled(in min, min + new float2(pip), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextLabelU32), 0f, ImDrawFlags.None);
                    else list.AddRect(in min, min + new float2(pip), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextMutedU32), 0f, ImDrawFlags.None, 1f);
                }
            }
            if (site.Focus is { } here)
            {
                ConsoleWidgets.RegionHeader(here.Label);
                if (here.Tiers is { Count: > 1 } tiers && here.Slave is null)
                {
                    int level = here.Level;
                    bool known = career && KscCareer.Level(here.Id) > 0;
                    ImGui.TextColored(in ConsoleStyle.TextLabel, $"Level {level} of {tiers.Count}");
                    if (known && KscCareer.Allows(here.Id, level) is { Length: > 0 } now) ImGui.TextColored(in ConsoleStyle.TextPrimary, now);
                    if (known && paid)
                    {
                        // A campaign buys its levels, one at a time, and keeps them.
                        double cost = KscCareer.UpgradeCost(here.Id), short_ = cost - KscCareer.Funds;
                        if (double.IsNaN(cost) || level >= tiers.Count) ImGui.TextColored(in ConsoleStyle.TextMuted, "At its highest level.");
                        else
                        {
                            if (HoldButton(short_ > 0 ? $"Upgrade   {Figure(cost)}" : $"Hold to upgrade   {Figure(cost)}", "upgrade-" + here.Id, short_ <= 0, width))
                                KscCareer.Upgrade(here.Id);
                            string next = KscCareer.Allows(here.Id, level + 1);
                            if (short_ > 0) ImGui.TextColored(in ConsoleStyle.TextMuted, $"{Figure(short_)} funds short.");
                            if (next.Length > 0) ImGui.TextColored(in ConsoleStyle.TextMuted, $"Level {level + 1}: {char.ToLowerInvariant(next[0])}{next[1..]}.");
                        }
                    }
                    else
                    {
                        ConsoleStyle.PushDisabled(level <= 1);
                        if (ConsoleWidgets.Button("Downgrade") && level > 1) level--;
                        ConsoleStyle.PopDisabled();
                        ImGui.SameLine();
                        ConsoleStyle.PushDisabled(level >= tiers.Count);
                        if (ConsoleWidgets.Button("Upgrade") && level < tiers.Count) level++;
                        ConsoleStyle.PopDisabled();
                        if (level != here.Level)
                        {
                            // A sandbox's levels are the career's too, set freely; with no career they are this mod's own.
                            if (known) KscCareer.SetLevel(here.Id, level);
                            else { here.Level = level; Follow(); SaveLevels(); }
                        }
                    }
                }
                Offer(system, camera, site, here, width, unit);
                ConsoleWidgets.Rule();
                if (ConsoleWidgets.Button("Whole site")) Go(site, null);
            }
            else
            {
                ConsoleWidgets.Rule();
                ImGui.TextColored(in ConsoleStyle.TextMuted, "Click a building to go to it.");
            }
            if (KscLook.Other is { } other && ConsoleWidgets.Button(other + " look")) KscLook.Turn();
            bool faded = fade;
            ImGui.Checkbox("Fade in and out of buildings", ref fade);
            if (fade != faded) SaveLevels();
            ConsoleStyle.PopWidgetStyle();
            ConsoleStyle.EndWindow();
        }
        if (!stay)
        {
            Leave(camera);
            return null;
        }
        // Gone to fly a vehicle from the list: no longer at the space center.
        return camera.Following == site ? site : null;
    }

    // The button being held, for how long, and whether it has acted (it acts once, however long it is held on).
    private static string heldButton = "";
    private static double heldButtonFor;
    private static bool heldButtonActed;
    private const double SpendHold = 0.9;

    /// <summary>
    /// A button for what is not taken back (spending funds): it acts when held, not when clicked. It is a bar the
    /// game's amber fills from the left while the mouse button is down, and it acts when full. Let go before, and
    /// nothing has happened. True the one frame it acts.
    /// </summary>
    private static bool HoldButton(string label, string id, bool enabled, float width)
    {
        ConsoleStyle.PushLabelFont();
        float2 text = ImGui.CalcTextSize(label);
        var size = new float2(width, ImGui.GetFontSize() + ConsoleWidgets.ButtonVerticalPaddingPx * 2f);
        ConsoleStyle.PopFont();
        float2 min = ImGui.GetCursorScreenPos(), max = min + size;
        ImGui.InvisibleButton("##" + id, in size);
        bool over = enabled && ImGui.IsItemHovered(), down = enabled && ImGui.IsItemActive(), acts = false;
        if (down)
        {
            if (heldButton != id) (heldButton, heldButtonFor, heldButtonActed) = (id, 0.0, false);
            heldButtonFor += Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
            if (heldButtonFor >= SpendHold && !heldButtonActed) acts = heldButtonActed = true;
        }
        else if (heldButton == id) heldButton = "";
        float full = down ? (float)Math.Clamp(heldButtonFor / SpendHold, 0.0, 1.0) : 0f;

        var list = ImGui.GetWindowDrawList();
        float round = ConsoleStyle.FrameRoundingPx, split = min.X + size.X * full;
        uint amber = ConsoleStyle.ApplyAlpha(ConsoleStyle.PendingU32), quiet = ConsoleStyle.ApplyAlpha(ConsoleStyle.TextMutedU32);
        list.AddRectFilled(in min, in max, ConsoleStyle.ApplyAlpha(ConsoleStyle.InsetU32), round);
        if (over && !down) list.AddRectFilled(in min, in max, ConsoleStyle.ApplyAlpha(ConsoleStyle.ButtonHoverLightenU32), round);
        float2 at = min + (size - text) * 0.5f;
        ConsoleStyle.PushLabelFont();
        // The label twice, each cut at where the fill has got to: dark on the amber, amber on what is still empty.
        if (full > 0f)
        {
            list.PushClipRect(in min, new float2(split, max.Y), true);
            list.AddRectFilled(in min, in max, amber, round);
            list.AddText(in at, ConsoleStyle.ApplyAlpha(ConsoleStyle.PanelU32), label);
            list.PopClipRect();
        }
        list.PushClipRect(new float2(split, min.Y), in max, true);
        list.AddText(in at, enabled ? amber : quiet, label);
        list.PopClipRect();
        ConsoleStyle.PopFont();
        list.AddRect(in min, in max, enabled ? amber : ConsoleStyle.ApplyAlpha(ConsoleStyle.FrameU32), round, ImDrawFlags.None, ConsoleStyle.WindowBorderThicknessPx);
        return acts;
    }

    /// <summary>An amount of funds, as "112,000".</summary>
    private static string Figure(double amount) => Math.Max(0.0, Math.Ceiling(amount - 1e-6)).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What a building is for: "editor" (build vehicles), or the building's own id where the mod knows a use for it.</summary>
    private static string Role(KscBuilding b) => b.Opens == "editor" ? "editor" : b.Id;

    /// <summary>What a click on the building the camera is at does, in words for under its name; nothing, "".</summary>
    private static string Verb(KscBuilding b) => Role(b) switch
    {
        "editor" => "Click to enter",
        "rnd" when TechTree != null => "Click to open the tech tree",
        "mission" when Contracts != null => "Click to open the contracts",
        "astronaut" when Crew != null => "Click to see the crew",
        "admin" when Strategies != null => "Click to see the strategies",
        "tracking" when Tracking != null => "Click to open the tracking station",
        "flagpole" when Flag != null => "Click to change the flag",
        "launchpad" or "runway" when KscCareer.Launch != null => "Click to launch",
        _ => "",
    };

    /// <summary>The same, as what holding the button on the building does from anywhere: "enter", "open the tech tree".</summary>
    private static string HoldVerb(KscBuilding b) => Verb(b).Replace("Click to ", "");

    /// <summary>A click on the building the camera is at.</summary>
    internal static void Act(KscSite site, KscBuilding b)
    {
        if (Role(b) == "editor") Build(site, b);
        else if (Role(b) == "rnd") TechTree?.SetValue(null, true);
        else if (Role(b) == "mission") Contracts?.SetValue(null, true);
        else if (Role(b) == "astronaut") Crew?.SetValue(null, true);
        else if (Role(b) == "admin") Strategies?.SetValue(null, true);
        else if (Role(b) == "tracking") Tracking?.SetValue(null, true);
        else if (Role(b) == "flagpole") Flag?.SetValue(null, true);
        else if (Role(b) is "launchpad" or "runway") Launch(site, b);
    }

    /// <summary>The career's launch dialog for a pad or a runway: the craft saved for it, and the way onto it.</summary>
    private static void Launch(KscSite site, KscBuilding b)
    {
        KscSpot spot = b.Tier?.Spawn ?? new(0, 0, 0);
        KscCareer.Launch?.Invoke(b.Id, site.Body, () => site.Centre + site.To(b.East + spot.East, b.North + spot.North, b.Up + Lift + spot.Up),
            v => Fly(Program.GetCamera(), v), (hall, craft) =>
            {
                if ((buildings.Find(h => h.Id == hall && h.Opens == "editor") ?? buildings.Find(h => h.Opens == "editor")) is not { } at) return;
                Through(() =>
                {
                    Open(site, at);
                    editor?.LoadVehicle(craft);
                });
            });
    }

    // The science mod's screens (Campaign.Ksa, another mod of this project, there or not): each shown while its flag is set.
    private static readonly Dictionary<string, System.Reflection.FieldInfo?> screens = [];
    private static System.Reflection.FieldInfo? TechTree => Screen("Campaign.Ksa.UI.TechGraph");
    private static System.Reflection.FieldInfo? Contracts => Screen("Campaign.Ksa.Contracts.MissionControl");
    private static System.Reflection.FieldInfo? Crew => Screen("Campaign.Ksa.Crew.AstronautComplex");
    private static System.Reflection.FieldInfo? Strategies => Screen("Campaign.Ksa.Strategies.Administration");
    // The flag pole follows other buildings for its level (a slave), but is clicked like one: it opens the flags.
    private static System.Reflection.FieldInfo? Flag => Screen("Campaign.Ksa.FlagPole");
    private static System.Reflection.FieldInfo? Launching => Screen("Campaign.Ksa.Launch.LaunchSite");

    /// <summary>A screen of the science mod is over the whole view (tech tree, contracts, crew, flags): nothing behind it is pointed at or heard.</summary>
    private static bool Covered => TechTree?.GetValue(null) is true || Contracts?.GetValue(null) is true || Crew?.GetValue(null) is true || Strategies?.GetValue(null) is true || Flag?.GetValue(null) is true || Launching?.GetValue(null) is true || Tracked;

    // The tracking station is the game's map with a panel beside it: this window stands aside while it is open.
    private static System.Reflection.FieldInfo? Tracking => Screen("Campaign.Ksa.Tracking.TrackingStation");
    private static bool Tracked => Tracking?.GetValue(null) is true;

    private static System.Reflection.FieldInfo? Screen(string type)
    {
        if (screens.TryGetValue(type, out var known)) return known;
        var flag = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Campaign.Ksa")
            ?.GetType(type)?.GetField("Visible", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        return screens[type] = flag?.FieldType == typeof(bool) ? flag : null;
    }

    /// <summary>The vehicles there are to fly: not kittens out on their own, not debris.</summary>
    private static List<Vehicle> Fleet(CelestialSystem system)
    {
        fleet.Clear();
        foreach (Vehicle v in system.All.OfType<Vehicle>())
            if (v is not KittenEva && !v.IsDebris && !v.IsDisposed) fleet.Add(v);
        return fleet;
    }

    private static readonly List<Vehicle> fleet = [];

    private static string Far(double metres) => Math.Abs(metres) switch
    {
        < 1e3 => $"{metres:F0} m",
        < 1e6 => $"{metres / 1e3:F0} km",
        _ => $"{metres / 1e6:F1} Mm",
    };

    /// <summary>Where a vehicle is, in a few words: on the ground of what, or its orbit's low and high points.</summary>
    private static string Status(Vehicle v)
    {
        string around = (v.Parent as Celestial)?.Id ?? "nowhere";
        if (v.Situation.HasAnyContact())
            return v.Situation switch { Situation.Sailing or Situation.Floating => "Afloat", Situation.Bottomed => "Sunk", Situation.Rolling => "Rolling", _ => "Landed" } + " on " + around;
        Orbit orbit = v.Orbit;
        if (orbit.Eccentricity >= 1.0) return "Leaving " + around;
        if (orbit.PeriapsisAltitude < 0.0) return $"Falling to {around}, top {Far(orbit.ApoapsisAltitude)}";
        return $"Orbit {Far(orbit.PeriapsisAltitude)} x {Far(orbit.ApoapsisAltitude)}, {around}";
    }

    /// <summary>Whether a vehicle stands at the site's launch pad: on the ground within a few tens of metres of its landmark.</summary>
    private static bool OnPad(KscSite site, Vehicle v)
    {
        if (v.Parent != site.Body || !v.Situation.HasAnyContact()) return false;
        double3 from = v.GetPositionEcl() - site.Centre, up = site.To(0, 0, 1);
        double high = double3.Dot(from, up);
        return (from - up * high).LengthSquared() < 40.0 * 40.0 && Math.Abs(high) < 200.0;
    }

    /// <summary>A vehicle as a row of two lines, its name over where it is; true when clicked.</summary>
    private static bool Row(Vehicle v, float width, float unit)
    {
        float line = ImGui.GetFontSize(), inset = 4 * unit;
        var size = new float2(width, MathF.Round(line * 2 + 6 * unit));
        float2 at = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.Selectable($"##fly{v.Id}", false, ImGuiSelectableFlags.None, new float2?(size));
        bool over = ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        // What a click does, at the right while the cursor is on the row; the name and place stop short of it.
        float verb = over ? ImGui.CalcTextSize("FLY").X + 2 * inset : 0f;
        list.PushClipRect(at, at + new float2(width - verb, size.Y), true);
        list.AddText(at + new float2(inset, 2 * unit), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextPrimaryU32), v.Id);
        list.AddText(at + new float2(inset, 2 * unit + line), ConsoleStyle.ApplyAlpha(ConsoleStyle.TextMutedU32), Status(v));
        list.PopClipRect();
        if (over) list.AddText(at + new float2(width - verb + inset, (size.Y - line) / 2), Ink(HighlightColour, 1.0), "FLY");
        return clicked;
    }

    /// <summary>Flies a vehicle: the camera and the controls go to it, and the space center is left behind.</summary>
    private static void Fly(Camera camera, Vehicle v)
    {
        before = null;
        camera.SetFollow(v, tidalLocking: false);
    }

    /// <summary>In the window, what there is to do at the building the camera is at.</summary>
    private static void Offer(CelestialSystem system, Camera camera, KscSite site, KscBuilding here, float width, float unit)
    {
        const int most = 8;
        switch (Role(here))
        {
            case "editor":
                if (ConsoleWidgets.PrimaryButton("Enter and build", new float2(width, 0))) Build(site, here);
                break;
            case "rnd" when TechTree is { } tree:
                bool shown = (bool)tree.GetValue(null)!;
                if (ConsoleWidgets.PrimaryButton(shown ? "Close the tech tree" : "Open the tech tree", new float2(width, 0))) tree.SetValue(null, !shown);
                break;
            case "rnd":
                ImGui.TextColored(in ConsoleStyle.TextMuted, "The tech tree comes with the science mod.");
                break;
            case "mission" when Contracts is { } desk:
                bool open = (bool)desk.GetValue(null)!;
                if (ConsoleWidgets.PrimaryButton(open ? "Close the contracts" : "Open the contracts", new float2(width, 0))) desk.SetValue(null, !open);
                break;
            case "astronaut" when Crew is { } complex:
                bool inside = (bool)complex.GetValue(null)!;
                if (ConsoleWidgets.PrimaryButton(inside ? "Close the crew" : "See the crew", new float2(width, 0))) complex.SetValue(null, !inside);
                break;
            case "admin" when Strategies is { } office:
                bool seated = (bool)office.GetValue(null)!;
                if (ConsoleWidgets.PrimaryButton(seated ? "Close the strategies" : "See the strategies", new float2(width, 0))) office.SetValue(null, !seated);
                break;
            case "tracking" when Tracking is { } station:
                if (ConsoleWidgets.PrimaryButton("Open the tracking station", new float2(width, 0))) station.SetValue(null, true);
                break;
            case "tracking":
            {
                // The vehicles there are, each where it is: a click flies it.
                List<Vehicle> all = Fleet(system);
                ConsoleWidgets.RegionHeader($"Vehicles  {all.Count}");
                if (all.Count == 0) ImGui.TextColored(in ConsoleStyle.TextMuted, "Nothing is flying.");
                for (int i = 0; i < Math.Min(all.Count, most); i++)
                    if (Row(all[i], width, unit)) Fly(camera, all[i]);
                if (all.Count > most)
                {
                    ImGui.TextColored(in ConsoleStyle.TextMuted, $"and {all.Count - most} more");
                    ImGui.SameLine();
                    if (ConsoleWidgets.Button("All of them") && !UniverseManifest.IsOpen) UniverseManifest.Toggle();
                }
                break;
            }
            case "launchpad":
            {
                // What stands on the pad, to go and fly; and the way to put something there.
                bool any = false;
                foreach (Vehicle v in Fleet(system))
                {
                    if (!OnPad(site, v)) continue;
                    if (!any) ConsoleWidgets.RegionHeader("On the pad");
                    any = true;
                    if (Row(v, width, unit)) Fly(camera, v);
                }
                if (!any) ImGui.TextColored(in ConsoleStyle.TextMuted, "The pad is clear.");
                if (KscCareer.Launch != null && ConsoleWidgets.PrimaryButton("Launch a craft", new float2(width, 0))) Launch(site, here);
                if (buildings.Find(b => b.Opens == "editor") is { } hall && ConsoleWidgets.PrimaryButton("Build for this pad", new float2(width, 0))) Build(site, hall);
                break;
            }
            case "runway" when KscCareer.Launch != null:
                if (ConsoleWidgets.PrimaryButton("Launch a craft", new float2(width, 0))) Launch(site, here);
                break;
            default:
                ImGui.TextColored(in ConsoleStyle.TextMuted, "Nothing to do in here yet.");
                break;
        }
    }

    internal static KscSite? Enter(CelestialSystem system, Camera camera)
    {
        if (system.HomeBody is not Celestial home || (SiteOf(home) ?? home.GetLocation(Location)) is not { } location)
        {
            Log.Error($"space center: no '{Location}' on the home body.");
            return null;
        }
        Log.Info($"space center at '{location.Key}', building {(location.GetStaticObject() is null ? "missing" : "there")}.");
        var site = new KscSite(home, location);
        if (siteSpan > 0)
        {
            // Straight to the view of the whole site, no glide on the way in.
            site.Middle = siteMiddle;
            if (kspView)
            {
                site.OrbitView.Azimuth = site.AzimuthOf(KspHeading);
                site.OrbitView.Elevation = -KspElevation * Math.PI / 180.0;
            }
            Go(site, null);
            site.Arrive();
        }
        before = camera.Following;
        Program.SetCameraMode(CameraMode.Orbit);
        // From where it is: the game's SetFollow puts the camera 250 m from the site at once, and the frame under
        // way would be drawn from there (a frame from somewhere else as the way in from the menu starts).
        double3 at = camera.PositionEcl;
        camera.SetFollow(site, tidalLocking: false, changeControl: true, alert: false);
        camera.PositionEcl = at;
        return site;
    }

    private static void Leave(Camera camera)
    {
        if (before != null) camera.SetFollow(before, tidalLocking: false);
        else camera.Unfollow();
        before = null;
    }

    /// <summary>The site's own directions as the camera has them, and where its centre is from the camera.</summary>
    private readonly record struct Axes(double3 Origin, double3 East, double3 North, double3 Up)
    {
        internal Axes(Camera camera, KscSite site) : this(camera.EclToEgo(site.Centre), site.To(1, 0, 0), site.To(0, 1, 0), site.To(0, 0, 1)) { }
        /// <summary>A point (up, east, north) of a building, from the camera.</summary>
        internal double3 At(KscBuilding b, double up, double east, double north) => Origin + Up * (b.Up + Lift + up) + East * (b.East + east) + North * (b.North + north);
        /// <summary>A direction as (up, east, north).</summary>
        internal double3 In(double3 v) => new(double3.Dot(v, Up), double3.Dot(v, East), double3.Dot(v, North));
    }

    /// <summary>
    /// The building under the cursor, and what a click on it does: a first click brings the camera to the building,
    /// a click on the building the camera is at goes in, where there is an inside.
    /// </summary>
    private static KscBuilding? Point(IGameViewport view, KscSite site, double dt)
    {
        if (Program.IsModalOpen() || Covered || !CursorTarget.IsHitTestViewport(view))
        {
            pressed = null;
            return null;
        }
        Camera camera = view.GetCamera();
        var axes = new Axes(camera, site);
        var ray = Cursor.GetEgoRay(view);
        // The ray as the site has it: from its centre on the ground, (up, east, north).
        double3 from = axes.In(ray.Origin - axes.Origin), along = axes.In(ray.Direction);
        KscBuilding? hit = Under(from, along);
        if (hit != null) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (KscLook.Shown) return Tap(site, hit, dt);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            pressed = hit;
            pressedFor = 0.0;
            acted = false;
        }
        if (pressed is null) return hit;
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            // Held on a building one can go into: a ring about the cursor closes, then in it goes, wherever the camera is.
            if (hit != pressed) pressed = null;
            else if (!acted && Verb(pressed).Length > 0)
            {
                pressedFor += dt;
                if (pressedFor >= Hold)
                {
                    acted = true;
                    Act(site, pressed);
                }
            }
        }
        else
        {
            // Let go before the ring closed: a click. It goes to the building; on the one the camera is at, it acts.
            if (!acted && hit == pressed)
            {
                if (site.Focus != hit && buildings.Count > 1) Go(site, hit);
                else Act(site, hit);
            }
            pressed = null;
        }
        return hit;
    }

    // The building the mouse button went down on, for how long it has been held there, whether that has done its work.
    private static KscBuilding? pressed;
    private static double pressedFor;
    private static bool acted;
    // How long holding takes to go in, and how long before the frame starts to close (a plain click shows nothing): seconds.
    private const double Hold = 0.55, HoldStart = 0.12;

    /// <summary>How far the frame about the held building has closed, 0 to 1: its corners reach out along its sides until they meet.</summary>
    private static double Closing(KscBuilding b) =>
        b == pressed && !acted && Verb(b).Length > 0 ? Math.Clamp((pressedFor - HoldStart) / (Hold - HoldStart), 0.0, 1.0) : 0.0;

    /// <summary>The first building a ray meets; the ray as the site has it, from its centre on the ground, (up, east, north).</summary>
    private static KscBuilding? Under(double3 from, double3 along)
    {
        KscBuilding? hit = null;
        double nearest = double.PositiveInfinity;
        foreach (KscBuilding b in buildings)
        {
            if (b.Id.StartsWith("grounds_")) continue;  // Lawns and roads between buildings: nothing to point at.
            double3 start = from - new double3(b.Up + Lift, b.East, b.North);
            double far = Math.Sqrt((b.Middle - start).LengthSquared());
            // A few pixels' grace, as far away a thin thing (the flag pole) is under a pixel wide.
            double grace = 0.5 + far * 0.004, reach = double.PositiveInfinity;
            if (b.Tier?.Pick is { Count: > 0 } boxes)
            {
                foreach (double[] box in boxes) reach = Math.Min(reach, Enters(box, start, along, grace));
            }
            else
            {
                // Nothing known of its shape: a ball about its middle.
                double3 to = b.Middle - start;
                double on = double3.Dot(to, along);
                if (on > 0 && to.LengthSquared() - on * on < b.Span * b.Span) reach = on;
            }
            if (reach >= nearest) continue;
            hit = b;
            nearest = reach;
        }
        return hit;
    }

    /// <summary>How far along a ray it enters a box (centre, three half-edges), grown by a margin; never, infinity.</summary>
    private static double Enters(double[] box, double3 from, double3 along, double margin)
    {
        var to = new double3(box[0], box[1], box[2]) - from;
        double enter = 0.0, leave = double.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            var edge = new double3(box[3 + 3 * i], box[4 + 3 * i], box[5 + 3 * i]);
            double half = Math.Sqrt(edge.LengthSquared());
            if (half < 1e-3)
            {
                // A piece with no thickness: across the other two edges.
                int j = (i + 1) % 3, k = (i + 2) % 3;
                edge = double3.Cross(new double3(box[3 + 3 * j], box[4 + 3 * j], box[5 + 3 * j]), new double3(box[3 + 3 * k], box[4 + 3 * k], box[5 + 3 * k]));
                double length = Math.Sqrt(edge.LengthSquared());
                if (length < 1e-9) return double.PositiveInfinity;
                edge /= length;
                half = 0.0;
            }
            else edge /= half;
            half += margin;
            double centre = double3.Dot(edge, to), speed = double3.Dot(edge, along);
            if (Math.Abs(speed) < 1e-12)
            {
                if (Math.Abs(centre) > half) return double.PositiveInfinity;
                continue;
            }
            double a = (centre - half) / speed, b = (centre + half) / speed;
            enter = Math.Max(enter, Math.Min(a, b));
            leave = Math.Min(leave, Math.Max(a, b));
            if (enter > leave) return double.PositiveInfinity;
        }
        return enter;
    }

    /// <summary>
    /// Marks on the screen for the lit buildings: corner brackets about each, in the game's highlight colour, as
    /// strong as the building is lit; the one pointed at says its name and what a click does.
    /// </summary>
    private static void Mark(IGameViewport view, KscSite site, KscBuilding? pointed)
    {
        Camera camera = view.GetCamera();
        var axes = new Axes(camera, site);
        var overlay = ImGuiHelper.GetOverlayDrawList(view);
        float unit = ImGuiHelper.InterfaceScale;
        float3 colour = HighlightColour;
        Span<double> signs = [-1, 1];
        foreach (KscBuilding b in buildings)
        {
            double3 middle = b.Middle;
            if (b.Glow < 0.02) continue;
            if (camera.IsSphereOutsideFrustum(axes.At(b, middle.X, middle.Y, middle.Z), b.Span)) continue;
            // The building's outline on the screen, near enough: the frame about its boxes' corners.
            float2 min = new(float.MaxValue), max = new(float.MinValue);
            void Corner(double up, double east, double north)
            {
                float2 at = camera.EgoToScreen(axes.At(b, up, east, north), ignoreBehind: false);
                min = new float2(MathF.Min(min.X, at.X), MathF.Min(min.Y, at.Y));
                max = new float2(MathF.Max(max.X, at.X), MathF.Max(max.Y, at.Y));
            }
            if (b.Tier?.Pick is { Count: > 0 } boxes)
            {
                foreach (double[] k in boxes)
                    foreach (double i in signs) foreach (double j in signs) foreach (double l in signs)
                        Corner(k[0] + i * k[3] + j * k[6] + l * k[9], k[1] + i * k[4] + j * k[7] + l * k[10], k[2] + i * k[5] + j * k[8] + l * k[11]);
            }
            else
            {
                foreach (double i in signs) foreach (double j in signs) foreach (double l in signs)
                    Corner(middle.X + i * b.Span, middle.Y + j * b.Span, middle.Z + l * b.Span);
            }
            float2 pad = new(6 * unit);
            min = view.Position + min - pad;
            max = view.Position + max + pad;
            float arm = Math.Clamp(MathF.Min(max.X - min.X, max.Y - min.Y) * 0.16f, 8 * unit, 26 * unit);
            // Held to go in: the corners reach out along the sides, and the frame is whole as it goes in.
            float closing = (float)Closing(b);
            closing = closing * closing * (3f - 2f * closing);
            float wide = arm + MathF.Max(0f, (max.X - min.X) / 2 - arm) * closing, tall = arm + MathF.Max(0f, (max.Y - min.Y) / 2 - arm) * closing;
            uint shade = Ink(float3.Zero, 0.45 * b.Glow), ink = Ink(colour, 0.95 * b.Glow);
            foreach ((float thick, uint with) in new[] { ((3.5f + closing) * unit, shade), ((1.5f + closing) * unit, ink) })
                foreach (float x in new[] { 0f, 1f }) foreach (float y in new[] { 0f, 1f })
                {
                    var corner = new float2(x == 0 ? min.X : max.X, y == 0 ? min.Y : max.Y);
                    overlay.AddLine(corner, corner + new float2(x == 0 ? wide : -wide, 0), with, thick);
                    overlay.AddLine(corner, corner + new float2(0, y == 0 ? tall : -tall), with, thick);
                }
            if (b != pointed) continue;
            // Its name over the frame, and under the name what a click does.
            string does = site.Focus != b && buildings.Count > 1 ? "Click to go there" + (Verb(b).Length > 0 ? ", hold to " + HoldVerb(b) : "") : Verb(b);
            ConsoleStyle.PushLabelFont();
            float2 name = ImGui.CalcTextSize(b.Label);
            float line = ImGui.GetFontSize();
            var top = new float2((min.X + max.X - name.X) / 2, min.Y - (does.Length > 0 ? 2.3f : 1.2f) * line);
            // A building half off the screen still says its name on it.
            var work = ImGui.GetMainViewport();
            top = new float2(Math.Clamp(top.X, work.WorkPos.X + 8 * unit, MathF.Max(work.WorkPos.X + 8 * unit, work.WorkPos.X + work.WorkSize.X - name.X - 8 * unit)),
                MathF.Max(top.Y, work.WorkPos.Y + 8 * unit));
            overlay.AddText(top + new float2(1f), Ink(float3.Zero, 0.8 * b.Glow), b.Label);
            overlay.AddText(top, Ink(new float3(1f, 1f, 1f), b.Glow), b.Label);
            ConsoleStyle.PopFont();
            if (does.Length == 0) continue;
            float2 hint = ImGui.CalcTextSize(does);
            var under = new float2(top.X + (name.X - hint.X) / 2, top.Y + line * 1.1f);
            overlay.AddText(under + new float2(1f), Ink(float3.Zero, 0.8 * b.Glow), does);
            overlay.AddText(under, Ink(colour, b.Glow), does);
        }
    }

    // The KSP look's clicks on buildings, as in KSP: down and up on the same one within half a
    // second. The building right-clicked so, for its facility menu this frame.
    private static KscBuilding? tapLeft, tapRight, opened;
    private static double tapLeftFor, tapRightFor;
    private const double TapTime = 0.5;

    /// <summary>
    /// The KSP look's way with clicks: a left tap goes in, a right tap opens KSP's facility menu;
    /// none while that menu is open, as KSP's input lock. No travel to the building first.
    /// </summary>
    private static KscBuilding? Tap(KscSite site, KscBuilding? hit, double dt)
    {
        pressed = null;
        (tapLeftFor, tapRightFor) = (tapLeftFor + dt, tapRightFor + dt);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) (tapLeft, tapLeftFor) = (KscLook.Busy ? null : hit, 0.0);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) (tapRight, tapRightFor) = (KscLook.Busy ? null : hit, 0.0);
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            if (tapLeft != null && hit == tapLeft && tapLeftFor <= TapTime) Act(site, tapLeft);
            tapLeft = null;
        }
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Right))
        {
            if (tapRight != null && hit == tapRight && tapRightFor <= TapTime) opened = tapRight;
            tapRight = null;
        }
        return hit;
    }

    /// <summary>
    /// The KSP look's overlay (KscLook) in place of the window and the marks: the buildings handed over with their
    /// levels, where each is on the screen, the one pointed at and the one right-clicked; what the picker points at is
    /// lit next frame as the window's list lights it.
    /// </summary>
    private static void Overlay(IGameViewport view, KscSite site, KscBuilding? pointed)
    {
        Camera camera = view.GetCamera();
        var axes = new Axes(camera, site);
        float2? Place(string id, float up)
        {
            if (buildings.Find(b => b.Id == id) is not { } b) return null;
            double3 at = axes.At(b, up, 0, 0);
            return camera.IsSphereOutsideFrustum(at, 1.0) ? null : view.Position + camera.EgoToScreen(at, ignoreBehind: false);
        }
        string? lit = KscLook.Draw([.. Listed.Select(b => b.Id)], Facts, Place, pointed?.Id, opened?.Id, Covered,
            id => { if (buildings.Find(b => b.Id == id) is { } b) Act(site, b); }, Upgrade, () => Leave(camera));
        opened = null;
        hovered = lit is null ? null : buildings.Find(b => b.Id == lit);
    }

    /// <summary>A building's level (from 1), its highest, its next level's price (not a number: free or none), what it allows now and next.</summary>
    private static (int, int, double, string, string) Facts(string id)
    {
        if (buildings.Find(b => b.Id == id) is not { } b) return (1, 1, double.NaN, "", "");
        bool known = KscCareer.Active && KscCareer.Level(id) > 0;
        int level = Math.Max(1, b.Level), top = b.Tiers is { Count: > 1 } tiers && b.Slave is null ? tiers.Count : level;
        double cost = known && !KscCareer.Sandbox && level < top ? KscCareer.UpgradeCost(id) : double.NaN;
        return (level, top, cost, known ? KscCareer.Allows(id, level) : "", known && level < top ? KscCareer.Allows(id, level + 1) : "");
    }

    /// <summary>The menu's Upgrade, as the window's: a campaign buys the level (when it has the funds), a sandbox sets it, with no career the level is this mod's own.</summary>
    private static void Upgrade(string id)
    {
        if (buildings.Find(b => b.Id == id) is not { } b || b.Tiers is not { Count: > 1 } tiers || b.Slave != null || b.Level >= tiers.Count) return;
        bool known = KscCareer.Active && KscCareer.Level(id) > 0;
        if (known && !KscCareer.Sandbox)
        {
            if (KscCareer.UpgradeCost(id) <= KscCareer.Funds) KscCareer.Upgrade(id);
        }
        else if (known) KscCareer.SetLevel(id, b.Level + 1);
        else
        {
            b.Level++;
            Follow();
            SaveLevels();
        }
    }

    /// <summary>The game's editor, as "Build New Vehicle" opens it, but standing in the building with time stopped.</summary>
    internal static void Build(KscSite site, KscBuilding building) => Through(() => Open(site, building));

    private static void Open(KscSite site, KscBuilding building)
    {
        // What is built here is launched from here: the site, if it is a launch pad, is the editor's first choice.
        if (site.Location is LandmarkReference { IsLaunchPad: true }) VehicleEditor.StartingLocation = site.Location.Key;
        Program.Editor = new VehicleEditor(Program.ControlledVehicle, newVehicle: true);
        Program.ControlledVehicle = null;
        Program.EditorFlag = true;
        MoveIn(Program.Editor, site, building, after: Universe.GetSimulationSpeed());
    }

    /// <summary>
    /// An editor just opened stands in the building, with time stopped; how fast it runs again after is the caller's to
    /// say, as the game has already stopped it for an editor its own menus opened.
    /// </summary>
    private static void MoveIn(VehicleEditor opened, KscSite site, KscBuilding building, double after)
    {
        (editor, editorSite, editorBuilding) = (opened, site, building);
        KscCareer.Enter(building.Id);
        speedBefore = after;
        Universe.SetSimulationSpeed(0.0, alert: false);
        Pin(opened.EditingSpace, site);
    }

    private static void Pin(VehicleEditingSpace space, KscSite site)
    {
        KscBuilding b = editorBuilding ?? buildings[0];
        space.Asmb2Ecl = site.GetBodyFixed2Ecl();
        space.PositionEcl = b.Tier is { } tier
            ? site.Centre + site.To(b.East + tier.InteriorEast, b.North + tier.InteriorNorth, b.Up + Lift + Floor + EditorHeight)
            : site.Centre + site.To(b.East, b.North, b.Up + EditorHeight);
    }

    /// <summary>
    /// The buildings of the site, from the files a porter left beside the mod: facilities.json for buildings with
    /// levels, each its own static object (tools/port_ksp1_ksc.py), else buildings.json for a site that is one
    /// static object on its landmark (tools/port_ksp2_ksc.py). The levels the buildings
    /// are at are the player's, kept in <paramref name="state"/>.
    /// </summary>
    internal static void Load(string folder, string state)
    {
        statePath = state;
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower };
        string levelled = Path.Combine(folder, "facilities.json"), flat = Path.Combine(folder, "buildings.json"), whole = Path.Combine(folder, "site.json");
        if (File.Exists(levelled))
        {
            using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(levelled));
            if (System.Text.Json.JsonSerializer.Deserialize<List<KscBuilding>>(file.RootElement.GetProperty("facilities"), options) is { Count: > 0 } read) buildings = read;
            // The buildings one can go into first.
            buildings = [.. buildings.OrderBy(b => b.Opens == "editor" ? 0 : 1)];
            if (file.RootElement.TryGetProperty("scenery", out var fixedThings)) Names(fixedThings, scenery);
            foreach (KscBuilding b in buildings) siteRadius = Math.Max(siteRadius, Math.Sqrt(b.East * b.East + b.North * b.North) + b.Reach);
            // The middle of the buildings one can go to, and how far they reach from it: the view of the whole site.
            var listed = Listed.ToList();
            if (listed.Count > 0)
            {
                siteMiddle = new double3((listed.Min(b => b.East) + listed.Max(b => b.East)) / 2, (listed.Min(b => b.North) + listed.Max(b => b.North)) / 2, 0);
                siteSpan = listed.Max(b => Math.Sqrt(Math.Pow(b.East - siteMiddle.X, 2) + Math.Pow(b.North - siteMiddle.Y, 2)) + b.Span);
            }
            // KSP1's site: seen as KSP1 does, about its own point (the porter wrote down where its origin is).
            if (file.RootElement.GetProperty("site").TryGetProperty("ksc_prefab_origin_from_site", out var prefab))
            {
                siteMiddle = new double3(prefab.GetProperty("east").GetDouble() - 360.0, prefab.GetProperty("north").GetDouble() - 160.0, prefab.GetProperty("up").GetDouble() + 64.0 + 65.0);
                kspView = true;
            }
            if (File.Exists(state) && System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(state)) is { } levels)
            {
                foreach (KscBuilding b in buildings) if (levels.TryGetValue(b.Id, out int level)) b.Level = level;
                fade = levels.TryGetValue("_fade", out int asked) && asked != 0;
            }
        }
        else if (File.Exists(flat))
        {
            if (System.Text.Json.JsonSerializer.Deserialize<List<KscBuilding>>(File.ReadAllText(flat), options) is { Count: > 0 } read) buildings = read;
            // Beside it, the site as a whole: how far it reaches from its centre.
            if (File.Exists(whole))
            {
                using var site = System.Text.Json.JsonDocument.Parse(File.ReadAllText(whole));
                if (site.RootElement.TryGetProperty("radius_without_terrain", out var reach)) siteRadius = reach.GetDouble();
            }
        }
        Follow();
    }

    /// <summary>Every static object named somewhere in a piece of the porter's file, whatever shape it gave it.</summary>
    private static void Names(System.Text.Json.JsonElement element, List<string> into)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.String when element.GetString() is { } text && text.StartsWith("Ksc"): into.Add(text); break;
            case System.Text.Json.JsonValueKind.Array: foreach (var item in element.EnumerateArray()) Names(item, into); break;
            case System.Text.Json.JsonValueKind.Object: foreach (var item in element.EnumerateObject()) Names(item.Value, into); break;
        }
    }

    /// <summary>
    /// The buildings that follow others take the level those are at, by KSP's own rule: the mean
    /// of the neighbours' levels, each from 0 at its first to 1 at its last, cut into as many steps as the follower has.
    /// </summary>
    internal static void Follow()
    {
        foreach (KscBuilding b in buildings)
        {
            if (b.Slave is not { Neighbours.Count: > 0 } slave) continue;
            double mean = slave.Neighbours.Average(id => buildings.Find(o => o.Id == id) is { Tiers: { Count: > 1 } tiers } o ? (Math.Clamp(o.Level, 1, tiers.Count) - 1.0) / (tiers.Count - 1) : 0.0);
            b.Level = 1 + Math.Clamp((int)Math.Floor(mean * slave.Levels), 0, slave.Levels - 1);
        }
    }

    /// <summary>
    /// With a career running (the science mod's), the buildings stand at the levels it has them at: bought there,
    /// saved with the game. Each frame, as a load or a new game changes them all at once.
    /// </summary>
    private static void Levels()
    {
        if (!KscCareer.Active) return;
        bool changed = false;
        foreach (KscBuilding b in buildings)
        {
            if (b.Tiers is not { Count: > 1 } tiers || b.Slave != null || KscCareer.Level(b.Id) is not (> 0 and var level)) continue;
            level = Math.Min(level, tiers.Count);
            changed |= level != b.Level;
            b.Level = level;
        }
        if (changed) Follow();
    }

    private static void SaveLevels()
    {
        if (statePath.Length == 0) return;
        var kept = buildings.Where(b => b.Tiers != null && b.Slave is null).ToDictionary(b => b.Id, b => b.Level);
        kept["_fade"] = fade ? 1 : 0;
        File.WriteAllText(statePath, System.Text.Json.JsonSerializer.Serialize(kept));
    }
}
