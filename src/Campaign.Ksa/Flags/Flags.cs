using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Flags planted as KSP has them. A character on EVA, standing on a body, plants the agency's flag a step in front of
/// it (key P, or the button of the hint shown then); the flag is part of the campaign's state (<see cref="PlantedFlag"/>:
/// body, latitude, longitude, saved with the game), drawn whenever a camera is near it, marked on the map, and listed
/// (name, body, who, date) in the Flags window. The model and its cloth are the menu film's (src/Shared/FlagModel.cs).
/// </summary>
internal static class Flags
{
    private const ImGuiKey PlantKey = ImGuiKey.P;
    // How far in front of the character the pole goes (m), and from how far a camera still draws a flag (m).
    private const double Step = 0.9, DrawDistance = 5000;

    private static FlagModel _model = null!;
    private static string _pictures = "";
    private static readonly ImInputString NameBuffer = new(CareerOptions.LongestName, "");
    private static bool _naming, _listOpen;
    internal static bool ListVisible { get => _listOpen; set => _listOpen = value; }
    /// <summary>Where the agency's pictures are: the Flags folder, a sub-folder a group of the rack.</summary>
    internal static string Pictures => _pictures;

    internal static void Install(Harmony harmony, string directory)
    {
        _model = new FlagModel("KsaReprogrammedFlag", "KsaReprogrammed", m => Log.Info(m));
        _pictures = Path.Combine(directory, "Flags");
        FlagKspSkin.Folder = Path.Combine(directory, "flagpole");
        // KSA draws its own EVA kittens right after this for the viewport; the flags go in with them.
        harmony.Patch(AccessTools.Method(typeof(SuperMeshRenderSystem), nameof(SuperMeshRenderSystem.ClearBuckets)),
            postfix: new HarmonyMethod(typeof(Flags), nameof(AfterClearBuckets)));
    }

    // --- where a flag stands -----------------------------------------------------------------------------------------

    private static Celestial? Body(string id) =>
        Universe.CurrentSystem?.Get<Celestial>(id);

    // Body-fixed axes (Ccf: x toward longitude 0, z the north pole) at a latitude and longitude.
    internal static (double3 Up, double3 East, double3 North) Axes(double latitude, double longitude)
    {
        double lat = latitude * Math.PI / 180, lon = longitude * Math.PI / 180;
        var up = new double3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
        var east = new double3(-Math.Sin(lon), Math.Cos(lon), 0);
        return (up, east, double3.Cross(up, east));
    }

    /// <summary>Where a flag's foot is now (Ecl), its pole and its cloth (Cce directions).</summary>
    private static (double3 Foot, double3 Up, double3 Cloth)? Pose(PlantedFlag flag)
    {
        if (Body(flag.Body) is not { } body)
            return null;
        var (up, east, north) = Axes(flag.Latitude, flag.Longitude);
        double heading = flag.Heading * Math.PI / 180;
        doubleQuat ccf2Cce = body.GetCcf2Cce();
        double3 upCce = up.Transform(ccf2Cce);
        double3 cloth = (north * Math.Cos(heading) + east * Math.Sin(heading)).Transform(ccf2Cce);
        return (body.GetPositionEcl() + upCce * flag.Radius, upCce, cloth);
    }

    /// <summary>The character on EVA the player controls, when it stands on the ground of a body.</summary>
    private static (KittenEva Kitten, Celestial Body)? Grounded() =>
        Program.ControlledVehicle is KittenEva { IsControllable: true } kitten
        && kitten.LocomotionState.Mode == LocomotionMode.Grounded
        && kitten.Parent is Celestial body
            ? (kitten, body) : null;

    internal static bool CanPlant => Grounded() is not null && CampaignRuntime.State is not null;

    internal static string DefaultName(CampaignState state)
    {
        string agency = state.Options.Agency.Length > 0 ? state.Options.Agency : "Agency";
        return $"{agency} flag {state.Flags.Length + 1}";
    }

    /// <summary>Plants a flag in front of the controlled character; null when done, else why not.</summary>
    internal static string? PlantHere(string name)
    {
        if (CampaignRuntime.State is null)
            return "This universe has no campaign.";
        if (Grounded() is not var (kitten, body))
            return "Only a character on EVA, standing on the ground, can plant a flag.";
        // a step from the character toward the camera, so the player sees it go in; the cloth across that line
        double3 at = kitten.GetPositionCce(), upCce = double3.Normalize(at);
        double3 toCamera = Program.GetCamera().PositionEcl - kitten.GetPositionEcl();
        toCamera -= upCce * double3.Dot(toCamera, upCce);
        if (toCamera.Length() < 1e-3)
            toCamera = double3.Cross(upCce, new double3(0, 0, 1));
        toCamera = double3.Normalize(toCamera);
        doubleQuat cce2Ccf = body.GetCce2Ccf();
        double3 dirCcf = double3.Normalize((at + toCamera * Step).Transform(cce2Ccf));
        double latitude = Math.Asin(Math.Clamp(dirCcf.Z, -1, 1)) * 180 / Math.PI;
        double longitude = Math.Atan2(dirCcf.Y, dirCcf.X) * 180 / Math.PI;
        // the foot on the ground there (the terrain's height, as the character stands on it)
        double3 dirCce = dirCcf.Transform(body.GetCcf2Cce());
        double radius = (body.GetSurfacePositionEclFromDirCce(dirCce) - body.GetPositionEcl()).Length();
        var (_, east, north) = Axes(latitude, longitude);
        double3 clothCcf = double3.Cross(dirCcf, toCamera.Transform(cce2Ccf));
        double heading = Math.Atan2(double3.Dot(clothCcf, east), double3.Dot(clothCcf, north)) * 180 / Math.PI;
        string picture = CampaignRuntime.State.Options.Flag;
        var flag = new PlantedFlag(name, body.Id, latitude, longitude, radius, heading, Universe.GetElapsedSeconds(), picture, kitten.Id);
        CampaignRuntime.Enqueue(s =>
        {
            var outcome = CampaignRules.PlantFlag(s, flag);
            if (outcome.Ok)
                Log.Info($"flag planted: '{outcome.State.Flags[^1].Name}' on {flag.Body} at {latitude:F5}, {longitude:F5} by {flag.PlantedBy}; " +
                         $"character {at.Length() - radius:F2} m above that ground.");
            return outcome;
        });
        return null;
    }

    // --- drawing --------------------------------------------------------------------------------------------------

    internal static int DrawnLastFrame { get; private set; }

    private static void AfterClearBuckets(IViewport viewport)
    {
        if (Program.Editor != null || !viewport.IsMain() || Career.MenuOpen || CampaignRuntime.State is not { Flags.Length: > 0 } state)
            return;
        double3 cam = Program.GetCamera().PositionEcl;
        double now = Universe.GetElapsedSeconds();
        int drawn = 0;
        foreach (PlantedFlag flag in state.Flags)
        {
            if (Pose(flag) is not var (foot, up, cloth) || (foot - cam).Length() > DrawDistance)
                continue;
            // Each its own picture, the one it was planted with; one planted moments ago still going in, as KSP plays it.
            string? picture = FlagModel.Picture(_pictures, flag.Picture);
            if (!_model.Ready(picture))
                return;
            double since = now - flag.UniverseSeconds;
            _model.Draw(viewport, foot - cam, up, cloth, picture, since >= 0 && since < FlagModel.PlantSeconds ? since : null);
            drawn++;
        }
        DrawnLastFrame = drawn;
    }

    // --- interface ------------------------------------------------------------------------------------------------

    internal static void Draw()
    {
        if (!Program.IsLoaded || CampaignRuntime.State is not { } state)
            return;
        DrawHint(state);
        DrawMarkers(state);
        DrawList(state);
    }

    // On EVA on the ground: a line saying so, the key or the button opens the name of the flag.
    private static void DrawHint(CampaignState state)
    {
        if (!CanPlant)
        {
            _naming = false;
            return;
        }
        var io = ImGui.GetIO();
        if (!_naming && !io.WantTextInput && ImGui.IsKeyPressed(PlantKey, false))
            Open(state);
        float2 size = io.DisplaySize;
        ImGui.SetNextWindowPos(new float2(size.X * 0.5f, size.Y * 0.82f), ImGuiCond.Always, new float2(0.5f, 0.5f));
        ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoCollapse;
        if (ImGui.Begin("Plant flag##KsaReprogrammedFlag", flags))
        {
            if (!_naming)
            {
                if (ImGui.Button("Plant flag [P]"))
                    Open(state);
            }
            else
            {
                ImGui.Text("Name this flag");
                ImGui.SetNextItemWidth(320);
                if (ImGui.IsWindowAppearing())
                    ImGui.SetKeyboardFocusHere();
                bool enter = ImGui.InputText("##flagname", NameBuffer, ImGuiInputTextFlags.EnterReturnsTrue);
                if (enter || ImGui.Button("Plant"))
                {
                    // The field measures its text only when it answers true, and with this flag that is on Enter alone.
                    NameBuffer.EvaluateLength();
                    string name = NameBuffer.ToString().Trim();
                    if (PlantHere(name.Length > 0 ? name : DefaultName(state)) is { } why)
                        Log.Info("no flag: " + why);
                    _naming = false;
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel") || ImGui.IsKeyPressed(ImGuiKey.Escape, false))
                    _naming = false;
            }
        }
        ImGui.End();
    }

    private static void Open(CampaignState state)
    {
        NameBuffer.SetValue(DefaultName(state));
        _naming = true;
    }

    // A mark and the name of each flag, in the map and in flight, on the side of its body that faces the camera.
    private static void DrawMarkers(CampaignState state)
    {
        if (state.Flags.Length == 0)
            return;
        IGameViewport viewport = Program.MainViewport;
        Camera camera = viewport.GetCamera();
        bool map = viewport.Mode == CameraMode.Map;
        var list = ImGuiHelper.GetOverlayDrawList(viewport);
        foreach (PlantedFlag flag in state.Flags)
        {
            if (Pose(flag) is not var (foot, up, _) || Body(flag.Body) is not { } body)
                continue;
            double3 ego = camera.EclToEgo(foot);
            double distance = ego.Length();
            // in flight only once the flag itself is too far to see; in the map always
            if (!map && distance < 2000)
                continue;
            if (!camera.IsVisibleTo(up, body))
                continue;
            float2 at = viewport.Position + camera.EgoToScreen(ego);
            if (float.IsNaN(at.X) || float.IsNaN(at.Y))
                continue;
            uint ink = ImGui.GetColorU32(new float4(1f, 0.82f, 0.35f, 1f)), shadow = ImGui.GetColorU32(new float4(0, 0, 0, 0.8f));
            // a little pennant: the pole and the cloth
            list.AddLine(at, at + new float2(0, -14), ink, 2f);
            list.AddTriangleFilled(at + new float2(0, -14), at + new float2(10, -10.5f), at + new float2(0, -7), ink);
            list.AddText(at + new float2(13, -15), shadow, flag.Name);
            list.AddText(at + new float2(12, -16), ink, flag.Name);
        }
    }

    private static void DrawList(CampaignState state)
    {
        if (!_listOpen)
            return;
        ImGui.SetNextWindowSize(new float2(560, 300), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Flags", ref _listOpen))
        {
            if (state.Flags.Length == 0)
                ImGui.TextWrapped("No flag planted yet. On EVA, standing on the ground, press P.");
            else if (ImGui.BeginTable("flags", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn("Name");
                ImGui.TableSetupColumn("Body");
                ImGui.TableSetupColumn("Planted by");
                ImGui.TableSetupColumn("Date");
                ImGui.TableHeadersRow();
                foreach (PlantedFlag flag in state.Flags.Reverse())
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.Text(flag.Name);
                    ImGui.TableNextColumn(); ImGui.Text($"{flag.Body}  {Degrees(flag.Latitude, 'N', 'S')} {Degrees(flag.Longitude, 'E', 'W')}");
                    ImGui.TableNextColumn(); ImGui.Text(flag.PlantedBy);
                    ImGui.TableNextColumn(); ImGui.Text(Date(flag.UniverseSeconds));
                }
                ImGui.EndTable();
            }
        }
        ImGui.End();
    }

    private static string Degrees(double value, char plus, char minus) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(value):0.00}°{(value >= 0 ? plus : minus)}");

    // As the game's own clock counts (Program's time rollers): years of 365 days of 24 hours, from year 0.
    internal static string Date(double seconds)
    {
        var t = new UniverseTime(seconds);
        return string.Create(CultureInfo.InvariantCulture,
            $"Y{(int)t.Years} D{(int)t.Days % 365:000} {(int)t.Hours % 24:00}:{(int)t.Minutes % 60:00}");
    }
}
