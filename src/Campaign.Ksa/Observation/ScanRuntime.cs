using Brutal.Numerics;
using Campaign.Core.Observation;
using KSA;

namespace Campaign.Ksa.Observation;

/// <summary>
/// Maps what switched-on scanners see into the campaign's <see cref="Knowledge"/>, on the main thread after each step.
/// A coasting vessel's ground track is swept from its orbit on a fixed grid of universe time (<see cref="ScanTrack"/>),
/// so warp, frame rate and step length never change what is learnt; one on the ground or under power is marked where
/// it stands. Work is held to <see cref="Budget"/> samples a frame: what does not fit waits, it is never skipped, and an
/// orbit that has shown all it can goes idle, so a fleet of mapped-out satellites costs nothing.
/// </summary>
internal static class ScanRuntime
{
    /// <summary>Most ground-track samples a frame, all vessels together (each a few microseconds).</summary>
    internal const int Budget = 2000;
    /// <summary>The sun is placed once per this much universe time: it moves too little in between to matter.</summary>
    private const double SunBucketSeconds = 3600;

    /// <summary>One vessel's mapping: on what body, along which orbit (none when not coasting), with which sensors.</summary>
    internal sealed class Sweep(Vehicle vessel, Celestial body, (double, double, double, double, double, double)? orbitKey,
        ScannerDefinition[] sensors, ScanBody facts, ScanTrack? track, double from)
    {
        internal readonly Vehicle Vessel = vessel;
        internal readonly Celestial Body = body;
        internal readonly ScannerDefinition[] Sensors = sensors;
        internal readonly ScanBody Facts = facts;
        internal readonly ScanTrack? Track = track;
        internal readonly (double, double, double, double, double, double)? OrbitKey = orbitKey;
        /// <summary>Universe time this sweep began at.</summary>
        internal readonly double From = from;
        /// <summary>Universe time mapped up to, and up to when the scanners were on.</summary>
        internal double Cursor = from, Until = from;
        private (double Bucket, double3 Dir) sun = (double.NaN, default);

        internal bool Behind => Until - Cursor > (Track?.Step ?? 0) * 4;
        internal bool Idle => Track?.Idle == true;

        internal bool Matches(Celestial body, (double, double, double, double, double, double)? key, List<ScannerDefinition> now) =>
            ReferenceEquals(body, Body) && key == OrbitKey && now.SequenceEqual(Sensors);

        internal int Advance(Knowledge knowledge, int budget)
        {
            if (Track is null)
            {
                if (Until <= Cursor) return 0;
                Cursor = Until;
                Stamp(knowledge, Here(Until, ground: true));
                return 1;
            }
            int used = Track.Advance(knowledge, Body.Id, Sensors, Facts, Until, t => Here(t, ground: false), budget);
            Cursor = Track.Cursor;
            return used;
        }

        private void Stamp(Knowledge knowledge, Subpoint p)
        {
            foreach (var s in Sensors)
                if (ScanRules.Radius(s, p.Altitude, Facts) is { } radius)
                    knowledge.Cover(Body.Id, s.Kinds, new(p.LatDeg, p.LonDeg, radius), s.RequireLight ? new Cap(p.SunLatDeg, p.SunLonDeg, 90) : null);
        }

        /// <summary>The point below the vessel at a universe time, its height over the mean (or, on the ground, over the terrain), and the sun's.</summary>
        internal Subpoint Here(double seconds, bool ground)
        {
            var time = new UniverseTime(seconds);
            var toFixed = Body.GetCci2Ccf(time);
            var at = Vessel.GetPositionCci(time).Transform(toFixed);
            double r = at.Length();
            (double lat, double lon) = LatLon(at);
            double altitude = r - Body.MeanRadius;
            if (ground && r > 0) altitude -= Body.GetTerrainHeightFromDirCcf(at / r, accurate: false);
            (double sunLat, double sunLon) = LatLon(Sun(seconds).Transform(toFixed));
            return new(lat, lon, Math.Max(0, altitude), sunLat, sunLon);
        }

        /// <summary>Where the brightest star stands from the body, in the body's inertial frame.</summary>
        private double3 Sun(double seconds)
        {
            double bucket = Math.Floor(seconds / SunBucketSeconds) * SunBucketSeconds;
            if (bucket == sun.Bucket) return sun.Dir;
            var star = Universe.BrightestStar(Body.GetPositionEcl());
            var dir = double3.UnitZ;
            if (star is not null && !ReferenceEquals(star, Body))
            {
                var time = new UniverseTime(bucket);
                dir = (OrbitEvents.PositionAt(star, time) - OrbitEvents.PositionAt(Body, time)).Transform(Body.GetCce2Cci());
            }
            sun = (bucket, dir);
            return dir;
        }
    }

    private static readonly Dictionary<Vehicle, Sweep> sweeps = [];
    private static readonly List<ScannerDefinition> sensors = [];
    private static readonly List<Vehicle> gone = [];

    /// <summary>Vessels mapping now, or catching up on what they saw.</summary>
    internal static IReadOnlyDictionary<Vehicle, Sweep> Sweeps => sweeps;

    internal static void Reset() => sweeps.Clear();

    internal static void Tick()
    {
        if (CampaignRuntime.State is not { } state || Universe.CurrentSystem is null) return;
        var content = CampaignRuntime.Content;
        double now = Universe.GetElapsedSeconds();
        int budget = Budget;
        var index = EquipmentIndex.ByVessel;

        foreach (var (vessel, parts) in index)
        {
            sensors.Clear();
            foreach (var part in parts)
                if (state.Equipment.TryGetValue(part.Key, out var equipment) && equipment.Scan == ScanStatus.Scanning
                    && content.TryEquipment(equipment.PartId, out var definition) && definition.Scanner is { } scanner)
                    sensors.Add(scanner);
            sweeps.TryGetValue(vessel, out var sweep);
            if (sensors.Count == 0 || vessel.Parent is not Celestial body)
            {
                // Switched off, starved or full: what it saw while it was on is still mapped, then it is let go.
                if (sweep is not null && sweep.Cursor >= sweep.Until) sweeps.Remove(vessel);
                continue;
            }
            var orbit = vessel.Situation == Situation.Freefall ? vessel.Orbit : null;
            var key = orbit is null ? ((double, double, double, double, double, double)?)null
                : (orbit.Period, orbit.Eccentricity, orbit.Inclination, orbit.LongitudeOfAscendingNode, orbit.ArgumentOfPeriapsis, orbit.TimeAtPeriapsis.Seconds());
            if (sweep is null || !sweep.Matches(body, key, sensors))
            {
                // A new orbit carries on from where the last left off; a scanner just switched on starts now.
                double from = sweep is not null && ReferenceEquals(sweep.Body, body) ? Math.Min(sweep.Cursor, now) : now;
                sweeps[vessel] = sweep = New(vessel, body, orbit, key, [.. sensors], from);
            }
            sweep.Until = now;
        }

        // Oldest backlog first, so a budget shared by many never starves one.
        foreach (var sweep in sweeps.Count < 2 ? (IEnumerable<Sweep>)sweeps.Values : sweeps.Values.OrderBy(s => s.Cursor))
        {
            if (budget <= 0) break;
            if (!index.ContainsKey(sweep.Vessel)) { gone.Add(sweep.Vessel); continue; }
            budget -= sweep.Advance(state.Knowledge, budget);
        }
        foreach (var vessel in gone) sweeps.Remove(vessel);
        gone.Clear();
    }

    private static Sweep New(Vehicle vessel, Celestial body, Orbit? orbit, (double, double, double, double, double, double)? key,
        ScannerDefinition[] list, double from)
    {
        var home = Universe.CurrentSystem?.HomeBody as Celestial ?? body;
        double soi = body.SphereOfInfluence > body.MeanRadius ? body.SphereOfInfluence - body.MeanRadius : double.PositiveInfinity;
        var facts = new ScanBody(body.MeanRadius, home.MeanRadius, soi);
        if (orbit is null) return new(vessel, body, key, list, facts, null, from);

        // The narrowest swath the orbit gives any sensor in its range sets how finely the track is sampled.
        double lowest = Math.Max(0, orbit.Periapsis - body.MeanRadius), narrowest = ScanRules.MostFov;
        foreach (var s in list)
            narrowest = Math.Min(narrowest, ScanRules.Radius(s, Math.Max(lowest, s.MinAltitude), facts) ?? s.FovDeg);
        double spin = body.GetAngularVelocity();
        double motion = orbit.GetMeanMotion();
        bool bound = orbit.Eccentricity < 1 && double.IsFinite(orbit.Period) && orbit.Period > 0;
        double step = ScanRules.Step(narrowest, motion, bound ? orbit.Eccentricity : 0, spin);
        int idle = bound ? ScanRules.IdleAfter(narrowest, orbit.Period, SolarDay(body, spin)) : 0;
        return new(vessel, body, key, list, facts, new ScanTrack(from, step, bound ? orbit.Period : 0, idle), from);
    }

    /// <summary>Length of a day by the sun on this body: its spin against the year of whichever of its parents circles the star.</summary>
    private static double SolarDay(Celestial body, double spin)
    {
        IParentBody? at = body;
        for (int depth = 0; depth < 8 && at is Celestial c && c.Parent is not StellarBody; depth++) at = c.Parent;
        double year = at is Celestial planet && planet.Period > 0 ? planet.Period : double.PositiveInfinity;
        double relative = Math.Abs(spin) - 2 * Math.PI / year;
        return Math.Abs(relative) > 1e-12 ? 2 * Math.PI / Math.Abs(relative) : double.PositiveInfinity;
    }

    internal static (double Lat, double Lon) LatLon(double3 ccf)
    {
        double r = ccf.Length();
        if (!(r > 0)) return (0, 0);
        return (Math.Asin(Math.Clamp(ccf.Z / r, -1, 1)) * 180 / Math.PI, Math.Atan2(ccf.Y, ccf.X) * 180 / Math.PI);
    }
}
