using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace Campaign.Ksa.Observation;

/// <summary>
/// The map window's picture laid over its body in map view, see-through: the sphere cut into tiles of a few degrees,
/// each a textured quad on the overlay draw list, those on the far side left out. Only while OVERLAY is on.
/// </summary>
internal static class PlanetOverlay
{
    private const int Step = 6;
    private const uint Tint = 0xA8FFFFFF;
    private static readonly float2[] corners = new float2[4];

    internal static void Draw()
    {
        if (!ObservationWindow.Overlay || ObservationWindow.Picture.Texture is not { } texture) return;
        if (Program.MainViewport is not { Mode: CameraMode.Map } viewport || Universe.CurrentSystem is not { } system) return;
        if (ObservationWindow.BodyId is not { } id || system.Get(id) is not Celestial body) return;
        var camera = viewport.GetCamera();
        var list = ImGuiHelper.GetOverlayDrawList(viewport);
        var toEcliptic = body.GetCcf2Cce();
        var centre = body.GetPositionEcl();
        double radius = body.MeanRadius * 1.002;

        for (int lat = -90; lat < 90; lat += Step)
            for (int lon = -180; lon < 180; lon += Step)
            {
                if (!Corner(0, lat + Step, lon) || !Corner(1, lat + Step, lon + Step) || !Corner(2, lat, lon + Step) || !Corner(3, lat, lon)) continue;
                float u0 = (lon + 180) / 360f, u1 = (lon + Step + 180) / 360f, v0 = (90 - lat - Step) / 180f, v1 = (90 - lat) / 180f;
                list.AddImageQuad(texture.Handle, in corners[0], in corners[1], in corners[2], in corners[3],
                    new float2(u0, v0), new float2(u1, v0), new float2(u1, v1), new float2(u0, v1), Tint);
            }

        bool Corner(int k, double lat, double lon)
        {
            var dir = SurfaceMap.Dir(lat, lon);
            if (!camera.IsVisibleTo(dir.Transform(toEcliptic), body)) return false;
            var ecl = centre + (dir * radius).Transform(toEcliptic);
            var screen = viewport.Position + camera.EgoToScreen(camera.EclToEgo(ecl));
            if (float.IsNaN(screen.X) || float.IsNaN(screen.Y)) return false;
            corners[k] = screen;
            return true;
        }
    }
}
