using Brutal.ImGuiApi;
using Brutal.Numerics;
using Campaign.Core;
using KSA;

namespace Campaign.Ksa;

/// <summary>Which links the map shows, as CommNet's display modes.</summary>
internal enum LinkView
{
    /// <summary>None.</summary>
    None,
    /// <summary>The first hop of the vessel's signal.</summary>
    FirstHop,
    /// <summary>The whole way home of the vessel's signal.</summary>
    Path,
    /// <summary>Every link the vessel could use, its way home standing out.</summary>
    VesselLinks,
    /// <summary>Every link there is, between all vessels, that way standing out.</summary>
    Network
}

/// <summary>
/// The link on the map. The space center has its mark where the home station stands; a click on it goes round the
/// views (<see cref="LinkView"/>), which is kept. The vessel the views are about is the one picked in the Tracking
/// Station, else the one flown. A line is a link, green down to red as that link weakens; the way the signal takes
/// is drawn thick, links it could take but does not thin. While the game's own link lines are switched on in its
/// map settings, these stand back: the two show the same network. Reads <see cref="Relays"/>; takes nothing else
/// with it if removed.
/// </summary>
internal static class RelayMap
{
    private const float MarkReach = 14;   // how near the mark the pointer counts as on it, pixels
    private static readonly string[] Titles = ["no links", "first hop", "path home", "vessel links", "whole network"];
    private static readonly List<(Vector3d From, Vector3d To, double Strength)> hops = [];

    /// <summary>The vessel whose link is shown: the Tracking Station's pick while it is open, else the one in hand.</summary>
    internal static Vehicle? Subject => Tracking.TrackingStation.Visible ? Tracking.TrackingStation.chosen : Program.ControlledVehicle;

    internal static void Draw()
    {
        if (!Program.IsLoaded || CampaignRuntime.State is null || Program.MainViewport is not { Mode: CameraMode.Map } viewport)
            return;
        var camera = viewport.GetCamera();
        var list = ImGuiHelper.GetOverlayDrawList(viewport);
        var view = CampaignRuntime.LinkView;
        var subject = Subject is { IsDisposed: false } vessel && vessel is not KittenEva ? vessel : null;

        // The game's own lines are on: only the mark is drawn.
        if (Universe.Rules.RequireSignal && CommsOverlay.ShowLinks) subject = null;
        // Under the way home: what else there is.
        else if (view == LinkView.Network || (view == LinkView.VesselLinks && subject is not null))
        {
            Relays.Links(view == LinkView.Network ? null : subject, hops);
            Lines(viewport, camera, list, hops.Count, 1.5f, 0.6f);
        }
        if (view != LinkView.None && subject is not null)
        {
            Relays.Path(subject, hops);
            Lines(viewport, camera, list, view == LinkView.FirstHop ? Math.Min(1, hops.Count) : hops.Count, 3f, 1f);
        }
        Station(viewport, camera, list, view);
    }

    private static void Lines(IGameViewport viewport, Camera camera, ImDrawListPtr list, int count, float width, float alpha)
    {
        for (int i = 0; i < count; i++)
            if (Screen(viewport, camera, hops[i].From) is { } a && Screen(viewport, camera, hops[i].To) is { } b)
                list.AddLine(a, b, ImGui.GetColorU32(Colour(hops[i].Strength, alpha)), width);
    }

    /// <summary>The space center's mark: a dish on its mast, with its name; under the pointer it says which view is on and what a click does, and takes it.</summary>
    private static void Station(IGameViewport viewport, Camera camera, ImDrawListPtr list, LinkView view)
    {
        if (Universe.CurrentSystem?.HomeBody is not Celestial home || Relays.Station(Universe.GetElapsedSeconds()) is not var (place, dirCcf)
            || !camera.IsVisibleTo((dirCcf * home.MeanRadius).Transform(home.GetCcf2Cce()), home) || Screen(viewport, camera, place) is not { } at)
            return;
        var pointer = ImGui.GetMousePos() - at;
        bool over = !ImGui.GetIO().WantCaptureMouse && pointer.X * pointer.X + pointer.Y * pointer.Y < MarkReach * MarkReach;
        uint ink = ImGui.GetColorU32(over ? new float4(1f, 0.93f, 0.6f, 1f) : new float4(1f, 0.82f, 0.35f, 1f));
        uint shadow = ImGui.GetColorU32(new float4(0, 0, 0, 0.8f));
        // The mast, its foot, and the dish turned up and aside.
        list.AddLine(at, at + new float2(0, -9), ink, 2f);
        list.AddLine(at + new float2(-4, 0), at + new float2(4, 0), ink, 2f);
        list.PathArcTo(at + new float2(1, -12), 6, 0.35f, 0.35f + MathF.PI, 0);
        list.PathStroke(ink, ImDrawFlags.None, 2f);
        list.AddLine(at + new float2(1, -12), at + new float2(5, -18), ink, 1.5f);
        list.AddText(at + new float2(12, -13), shadow, "KSC");
        list.AddText(at + new float2(11, -14), ink, "KSC");
        if (!over) return;
        var next = (LinkView)(((int)view + 1) % Titles.Length);
        ImGui.SetTooltip($"Space center: every signal comes home here.\nLinks shown: {Titles[(int)view]}\nClick: {Titles[(int)next]}");
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) CampaignRuntime.LinkView = next;
    }

    private static float2? Screen(IGameViewport viewport, Camera camera, Vector3d ecliptic)
    {
        float2 at = viewport.Position + camera.EgoToScreen(camera.EclToEgo(new double3(ecliptic.X, ecliptic.Y, ecliptic.Z)));
        return float.IsNaN(at.X) || float.IsNaN(at.Y) ? null : at;
    }

    /// <summary>Green at full signal, through yellow at half, to red at none.</summary>
    internal static float4 Colour(double strength, float alpha = 1f)
    {
        float s = (float)Math.Clamp(strength, 0, 1);
        return new float4(Math.Min(1f, 2 - 2 * s), Math.Min(1f, 2 * s), 0.15f, alpha);
    }
}
