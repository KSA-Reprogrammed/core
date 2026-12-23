using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace Campaign.Ksa.Tracking;

/// <summary>
/// How the view gets between the space center and the station's map. Flown: the camera travels all the way, from
/// wherever the map was. Teleport: it only travels between the space center and the home body; from anything
/// further the map is put on the home body at once. Fade: no travelling, through black. None: at once.
/// </summary>
internal enum Transit { Fly, Teleport, Fade, None }

/// <summary>The ways of getting there that are not the flight: the black, the map put somewhere at once.</summary>
internal static partial class TrackingStation
{
    // The black: -1 when there is none, 0 to 1 darkening, 1 to 2 clearing. What it hides is done at 1.
    private const double VeilSeconds = 0.3;
    private static double veil = -1.0;
    private static bool veilShuts;

    /// <summary>True once the picture is black (it is set darkening if it was not).</summary>
    private static bool Dark()
    {
        if (veil < 0.0) veil = 0.0;
        else if (veil > 1.0) veil = 2.0 - veil;   // clearing: dark again from where it is
        return veil == 1.0;
    }

    /// <summary>One frame of the black, over everything; at its darkest the station is shut, if that is what it hides.</summary>
    private static void Veil()
    {
        if (veil < 0.0) return;
        if (!Program.IsLoaded)
        {
            (veil, veilShuts) = (-1.0, false);
            return;
        }
        // Black with the station asked for and not yet open: held until it is (the next frame).
        if (!(veil == 1.0 && Visible && !open && !veilShuts))
        {
            double before = veil;
            veil += Math.Clamp(Program.GetPlayerDeltaTime(), 0.0, 0.05) / VeilSeconds;
            if (before < 1.0 && veil >= 1.0)
            {
                veil = 1.0;
                if (veilShuts)
                {
                    veilShuts = false;
                    Shut(Program.MainViewport);
                }
            }
        }
        if (veil >= 2.0)
        {
            veil = -1.0;
            return;
        }
        double dark = veil <= 1.0 ? veil : 2.0 - veil;
        var view = ImGui.GetMainViewport();
        float2 from = view.Pos, to = view.Pos + view.Size;
        ImGui.GetForegroundDrawList().AddRectFilled(in from, in to, Paint.Rgb(0x000000, (float)(dark * dark * (3.0 - 2.0 * dark))), 0, ImDrawFlags.None);
    }

    /// <summary>The station shut at once, the picture this frame already the main camera's.</summary>
    private static void Shut(IGameViewport game)
    {
        Close();
        // The game worked out each camera's view before the interface (here): the main camera's is from when it
        // last showed.
        game.OrbitController.OnFrame(game, 0.0);
        game.BaseCamera.OnFrame(0.0);
    }

    /// <summary>
    /// Puts the map's camera where the map will have it from now on (its angles and distance about what it follows),
    /// this frame: following a thing only drops the camera near it, and the picture under way is made from it.
    /// </summary>
    private static void Stand(MapController map, Camera camera, IFollowable about)
    {
        double3 side = MapSide(map.OrbitView.Azimuth, map.OrbitView.Elevation);
        camera.PositionEcl = about.GetPositionEcl() + side * map.Scope;
        camera.LocalRotation = Camera.LookAtRotation(-side, double3.UnitZ);
        camera.OnFrame(0.0);
    }

    /// <summary>The map put on the home body at once, at its usual view from the space center's side; the way down is then flown.</summary>
    private static void Jump(IGameViewport game, IFollowable home)
    {
        var map = Program.GetMapController();
        game.MapCamera.SetFollow(home, tidalLocking: false, changeControl: false, alert: false);
        map.LastFollowing = home;   // or the map takes it for a new thing to look at and puts its usual angles back
        Over(map, game, home);
        map.Scope = home.MeanRadius * 8.0;
        Stand(map, game.MapCamera, home);
        (Program.DrawUI, hidUi) = (false, true);
        chosen = null;
        (leaving, chained) = (true, false);
    }
}
