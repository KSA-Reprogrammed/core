using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using Campaign.Core.Contracts;
using KSA;

namespace Campaign.Ksa.Contracts;

/// <summary>
/// The sites of the contracts taken, as KSP's waypoints: a diamond on the ground and the site's name with its contract,
/// on the map and in flight, on the side of its body facing the camera; in flight with the distance from the vessel flown. A site already
/// visited is drawn faint. What is visited is judged against the vessel flown once a second, not every frame.
/// </summary>
internal static class SiteMarkers
{
    private sealed record Mark(Celestial Body, double3 UpCcf, double Radius, string Label, bool Visited);

    private static List<Mark> marks = [];
    private static long next;

    /// <summary>Sites known to the markers, and drawn at the last frame (for proofs).</summary>
    internal static int Count => marks.Count;
    internal static int DrawnLastFrame { get; private set; }
    /// <summary>Of the sites not drawn at the last frame: behind their body, and off the screen (for proofs).</summary>
    internal static (int Behind, int Off) MissedLastFrame { get; private set; }

    internal static void Draw()
    {
        if (!Program.IsLoaded || CampaignRuntime.State is not { } state) return;
        if (Environment.TickCount64 >= next)
        {
            marks = Gather(state);
            next = Environment.TickCount64 + 1000;
        }
        DrawnLastFrame = 0;
        MissedLastFrame = (0, 0);
        if (marks.Count == 0) return;
        IGameViewport viewport = Program.MainViewport;
        Camera camera = viewport.GetCamera();
        bool map = viewport.Mode == CameraMode.Map;
        var list = ImGuiHelper.GetOverlayDrawList(viewport);
        uint shadow = ImGui.GetColorU32(new float4(0, 0, 0, 0.8f));
        foreach (var mark in marks)
        {
            double3 up = mark.UpCcf.Transform(mark.Body.GetCcf2Cce());
            double3 ground = mark.Body.GetPositionEcl() + up * mark.Radius;
            double3 ego = camera.EclToEgo(ground);
            if (!camera.IsVisibleTo(up, mark.Body)) { MissedLastFrame = (MissedLastFrame.Behind + 1, MissedLastFrame.Off); continue; }
            float2 at = viewport.Position + camera.EgoToScreen(ego);
            if (float.IsNaN(at.X) || float.IsNaN(at.Y)) { MissedLastFrame = (MissedLastFrame.Behind, MissedLastFrame.Off + 1); continue; }
            uint ink = ImGui.GetColorU32(mark.Visited ? new float4(0.55f, 0.75f, 0.6f, 0.45f) : new float4(0.45f, 0.95f, 0.75f, 1f));
            list.AddQuadFilled(at + new float2(0, -16), at + new float2(6, -10), at + new float2(0, -4), at + new float2(-6, -10), ink);
            list.AddLine(at + new float2(0, -4), at, ink, 1.5f);
            // In flight, how far the vessel flown is from it, as KSP's waypoints say.
            string text = mark.Label;
            if (!map && Program.ControlledVehicle is { IsDisposed: false } flown)
            {
                double meters = (flown.GetPositionEcl() - ground).Length();
                text += meters < 10_000 ? $"  {meters:0} m" : $"  {meters / 1000:0.0} km";
            }
            list.AddText(at + new float2(10, -17), shadow, text);
            list.AddText(at + new float2(9, -18), ink, text);
            DrawnLastFrame++;
        }
    }

    private static List<Mark> Gather(CampaignState state)
    {
        var result = new List<Mark>();
        if (state.Contracts.Active.IsEmpty) return result;
        var content = CampaignRuntime.Content;
        Sighting? vessel = null;
        bool seen = false;
        foreach (var active in state.Contracts.Active)
        {
            // Sites are placed when a contract is taken, so only a contract of its own has them.
            if (active.Own is not { } own || !Objectives.Walk(own.Goal).Any(o => o is VisitSite { Placed: true })) continue;
            if (!seen)
            {
                vessel = Program.ControlledVehicle is { IsDisposed: false } flown and not KittenEva ? ContractRuntime.Sight(flown, state) : null;
                seen = true;
            }
            foreach (var row in ContractRules.Status(state, content, active, vessel))
            {
                if (row.Objective is not VisitSite { Placed: true } site || Universe.CurrentSystem?.Get<Celestial>(site.Body!) is not { } body) continue;
                double3 up = Flags.Axes(site.Latitude, site.Longitude).Up;
                result.Add(new(body, up, body.MeanRadius + body.GetTerrainHeightFromDirCcf(up), $"Site {Geo.SiteName(site.Site)}: {own.Title}", row.Met));
            }
        }
        return result;
    }
}
