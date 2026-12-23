using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa.Colonies;

/// <summary>
/// Static objects standing anywhere on a body: the game draws one only where a launch pad's landmark names it, so
/// these are handed to it every frame, the way it does its pads (and the space center its buildings).
/// Drawn only: nothing collides with them.
/// </summary>
internal static class SiteStatics
{
    /// <summary>A static object's id, where its origin is (metres from the body's centre, in its turning frame),
    /// which way is up for it and which way its second axis points (the model's "east").</summary>
    internal sealed record Piece(Celestial Body, string Id, double3 PositionCcf, double3 UpCcf, double3 AlongCcf);

    internal static readonly List<Piece> Pieces = [];

    // Thread-safe snapshot of Pieces for physics workers (Tyres.cs), refreshed on the main thread when Pieces changes.
    private static volatile Piece[] _snapshot = [];
    private static volatile int _version;

    internal static (Piece[] Pieces, int Version) Snapshot() => (_snapshot, _version);

    /// <summary>Publishes the current <see cref="Pieces"/> list to worker threads if anything changed. Main thread only.</summary>
    internal static void SyncSnapshot()
    {
        var current = _snapshot;
        if (current.Length == Pieces.Count)
        {
            bool same = true;
            for (int i = 0; i < current.Length; i++)
                if (current[i] != Pieces[i]) { same = false; break; }
            if (same) return;
        }
        _snapshot = [.. Pieces];
        _version++;
    }

    /// <summary>Frames a piece was handed to the game, and frames it was left out as behind the horizon.</summary>
    internal static int Drawn, Hidden;

    private static bool installed;

    internal static void Install(Harmony harmony)
    {
        if (installed) return;
        installed = true;
        harmony.Patch(AccessTools.Method(typeof(Celestial), nameof(Celestial.UpdateRenderData), [typeof(IViewport), typeof(int)]),
            postfix: new HarmonyMethod(typeof(SiteStatics), nameof(Draw)));
    }

    private static void Draw(Celestial __instance, IViewport viewport, int frameIndex)
    {
        SyncSnapshot();
        foreach (var piece in Pieces)
        {
            if (piece.Body != __instance || StaticObject.Find(piece.Id) is not { } model) continue;
            var toCce = __instance.GetCcf2Cce();
            var camera = viewport.GetCamera();
            double3 place = piece.PositionCcf.Transform(toCce);
            // Only the far side of the body hides a piece. Not the game's Camera.IsVisibleTo: that asks whether the
            // camera is above the ground as it was before any levelling, and hid a runway cut into a slope from
            // anyone standing on it.
            if (double3.Dot(place, camera.PositionEcl - __instance.GetPositionEcl()) < 0) { Hidden++; continue; }
            Drawn++;
            double3 up = piece.UpCcf.Transform(toCce), east = piece.AlongCcf.Transform(toCce), north = double3.Cross(up, east);
            double3 at = camera.EclToEgo(__instance.GetPositionEcl() + place);
            var matrix = new double4x4(up.X, up.Y, up.Z, 0.0, east.X, east.Y, east.Z, 0.0, north.X, north.Y, north.Z, 0.0, at.X, at.Y, at.Z, 1.0);
            model.UpdateRenderData(viewport, frameIndex, in matrix);
        }
    }
}
