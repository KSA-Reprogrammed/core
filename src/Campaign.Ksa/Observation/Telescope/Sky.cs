using System.Text.Json;
using Brutal.Numerics;
using Campaign.Core.Observation.Telescope;
using KSA;

namespace Campaign.Ksa.Observation.Telescope;

/// <summary>A possible target as seen from the telescope now.</summary>
/// <param name="OffDeg">Angle between the view's centre and the target's.</param>
/// <param name="Hidden">Behind a nearer body.</param>
/// <param name="Counts">In the picture by Tarsier's rule, and not hidden.</param>
internal readonly record struct Sighting(string Id, string Title, bool Sky, double3 Direction, double Distance, double Radius,
    double OffDeg, double WidthDeg, bool Hidden, bool Counts);

/// <summary>
/// What a telescope can look at: every body of the system but the one it orbits, and the sky targets of
/// &lt;mod&gt;/sky/sky.json (Tarsier's galaxies, tools/port_tarsier_sky.py; none without it). Pictures load on first use.
/// </summary>
internal static class Sky
{
    private static string folder = "";

    internal static IReadOnlyList<SkyTarget> Targets { get; private set; } = [];
    private static readonly List<(Celestial Body, double3 Dir, double Distance)> Bodies = [];

    internal static void Load(string modDirectory)
    {
        folder = Path.Combine(modDirectory, "sky");
        string file = Path.Combine(folder, "sky.json");
        try { Targets = File.Exists(file) ? JsonSerializer.Deserialize<List<SkyTarget>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { Log.Error($"telescope: {file}: {e.Message}"); }
        Log.Info($"telescope: {Targets.Count} sky target(s)");
    }

    internal static ImageTexture? Picture(SkyTarget target) => ImageTexture.Of(Path.Combine(folder, target.Picture));

    internal static double3 Direction(SkyTarget t) => new double3(t.Direction[0], t.Direction[1], t.Direction[2]).Normalized();

    /// <summary>
    /// Every target from <paramref name="eye"/> looking along <paramref name="forward"/> with a field of
    /// <paramref name="fovDeg"/>, nearest the centre first. A body behind another nearer one is hidden; a sky target
    /// behind any body is.
    /// </summary>
    internal static void Look(double3 eye, double3 forward, double fovDeg, IParentBody? orbited, List<Sighting> into)
    {
        into.Clear();
        if (Universe.CurrentSystem is not { } system) return;
        var bodies = Bodies;
        bodies.Clear();
        foreach (var body in system.All.OfType<Celestial>())
        {
            double3 to = body.GetPositionEcl() - eye;
            double distance = to.Length();
            if (distance > body.MeanRadius) bodies.Add((body, to / distance, distance));
        }
        bool Behind(double3 dir, double distance, Celestial? self)
        {
            foreach (var (other, odir, odistance) in bodies)
                if (!ReferenceEquals(other, self) && odistance < distance
                    && Angle(dir, odir) < Math.Asin(Math.Min(1, other.MeanRadius / odistance))) return true;
            return false;
        }
        foreach (var (body, dir, distance) in bodies)
        {
            if (ReferenceEquals(body, orbited)) continue;
            Add(into, body.Id, body.Id, false, dir, distance, body.MeanRadius, forward, fovDeg, Behind(dir, distance, body));
        }
        foreach (var target in Targets)
        {
            double3 dir = Direction(target);
            double radius = Math.Tan(target.RadiusDeg * Math.PI / 180);
            Add(into, target.Id, target.Title, true, dir, 1, radius, forward, fovDeg, Behind(dir, double.MaxValue, null));
        }
        into.Sort((a, b) => a.OffDeg.CompareTo(b.OffDeg));
    }

    private static void Add(List<Sighting> into, string id, string title, bool sky, double3 dir, double distance, double radius,
        double3 forward, double fovDeg, bool hidden)
    {
        double off = Angle(forward, dir) * 180 / Math.PI, width = Optics.WidthDeg(radius, distance);
        into.Add(new(id, title, sky, dir, distance, radius, off, width, hidden, !hidden && Optics.InPicture(off, width, fovDeg)));
    }

    /// <summary>The angle between two unit vectors, exact near zero (atan2 of cross and dot).</summary>
    internal static double Angle(double3 a, double3 b) => Math.Atan2(double3.Cross(a, b).Length(), double3.Dot(a, b));
}
