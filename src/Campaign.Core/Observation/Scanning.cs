namespace Campaign.Core.Observation;

/// <summary>
/// An orbital (or ground) scanner on a part, as SCANsat's module has it: what it learns (<c>SensorType</c>, SCANsat's
/// bits), its swath half-width in degrees, the altitudes it works between and the one it sees best from, whether the
/// ground under it must be lit, and its draw. <c>Experiment</c> is the science its coverage feeds, through the
/// coverage of <c>ExperimentKind</c> (SCANsat's own pairing); none for a pure mapper such as the stock survey scanner.
/// </summary>
public sealed record ScannerDefinition(int SensorType, double FovDeg, double MinAltitude, double MaxAltitude, double BestAltitude,
    bool RequireLight, double EcPerSecond, string? Experiment = null, int ExperimentKind = 0)
{
    public DataKind Kinds => (DataKind)SensorType & DataKind.All;
    public DataKind ScienceKind => (DataKind)ExperimentKind;

    /// <summary>Why this cannot be used, or null.</summary>
    public string? Problem(ISet<string> experiments)
    {
        if (Kinds == 0 || ((DataKind)SensorType & ~DataKind.All) != 0) return "senses nothing SCANsat knows";
        if (!(FovDeg > 0) || !double.IsFinite(FovDeg)) return "needs a positive field of view";
        if (!(MinAltitude >= 0) || !(MaxAltitude > MinAltitude) || !double.IsFinite(MaxAltitude) || !(BestAltitude >= 0)) return "needs altitudes min < max";
        if (!(EcPerSecond >= 0) || !double.IsFinite(EcPerSecond)) return "needs a finite EC rate";
        if (Experiment is not null && (!experiments.Contains(Experiment) || !System.Numerics.BitOperations.IsPow2(ExperimentKind)
            || ((DataKind)ExperimentKind & DataKind.All) == 0)) return $"feeds unknown experiment '{Experiment}' or no single kind";
        return null;
    }
}

/// <summary>What a scanner is doing, as the step that last ran it found. Range and daylight are the map's to tell.</summary>
public enum ScanStatus { Off, Scanning, NoPower, DriveFull }

/// <summary>The body a vessel scans: its radius, the home body's, and how high its sphere of influence reaches (m).</summary>
public readonly record struct ScanBody(double Radius, double HomeRadius, double SoiAltitude);

/// <summary>Where a vessel is over its body at one instant, and where the sun stands overhead (degrees, body-fixed).</summary>
public readonly record struct Subpoint(double LatDeg, double LonDeg, double Altitude, double SunLatDeg, double SunLonDeg);

/// <summary>How far a sensor reaches, by SCANsat's rules (BSD licence, NOTICES.txt).</summary>
public static class ScanRules
{
    /// <summary>Widest swath half-width there is, degrees.</summary>
    public const double MostFov = 20;

    /// <summary>
    /// The swath half-width (degrees) of a sensor at this altitude, or null out of its range. Below its best altitude
    /// it narrows in proportion; on a body smaller than home it widens by the square root of the ratio.
    /// </summary>
    public static double? Radius(ScannerDefinition s, double altitude, ScanBody body)
    {
        double soi = body.SoiAltitude > 0 ? body.SoiAltitude : double.PositiveInfinity;
        double min = Math.Max(0, Math.Min(s.MinAltitude, soi - 100000)), max = Math.Min(s.MaxAltitude, soi);
        if (!(altitude >= min) || altitude > max) return null;
        double fov = s.FovDeg, best = Math.Min(s.BestAltitude, soi);
        if (altitude < best) fov *= altitude / best;
        fov *= Math.Sqrt(Math.Max(1, body.HomeRadius / body.Radius));
        return Math.Min(fov, MostFov);
    }

    /// <summary>
    /// Time between two samples of a ground track so that consecutive swaths overlap: half the narrowest swath
    /// (widened as <see cref="Knowledge.Cover"/> widens it) over the fastest the point below can move.
    /// </summary>
    /// <param name="meanMotion">Orbit's mean motion, rad/s.</param>
    /// <param name="spin">Body's rotation rate, rad/s (either sign).</param>
    public static double Step(double narrowestDeg, double meanMotion, double eccentricity, double spin)
    {
        double e = Math.Clamp(eccentricity, 0, 0.999);
        double fastest = meanMotion * (1 + e) * (1 + e) / Math.Pow(1 - e * e, 1.5) + Math.Abs(spin);
        return 0.5 * (Math.Max(narrowestDeg, 0) + 0.5) * Math.PI / 180 / Math.Max(fastest, 1e-9);
    }

    /// <summary>
    /// Revolutions without anything new after which an orbit has shown all it can: one full drift of the ground
    /// track across its own swath, plus a solar day for what needs light.
    /// </summary>
    public static int IdleAfter(double narrowestDeg, double periodSeconds, double solarDaySeconds) =>
        (int)Math.Ceiling(360 / (2 * (Math.Max(narrowestDeg, 0) + 0.5)))
        + (double.IsFinite(solarDaySeconds) && periodSeconds > 0 ? (int)Math.Ceiling(Math.Abs(solarDaySeconds) / periodSeconds) : 0) + 2;

    /// <summary>
    /// Megabytes of a scanner experiment's subject that may be stored now (Kerbalism's SCANsat rule): coverage of its
    /// kind times its data, less what was ever credited or sits on a drive. Without a ledger: lost data comes back.
    /// </summary>
    public static double Pending(CampaignContent content, CampaignState campaign, SubjectId subject, double coverage, double storedAnywhere)
    {
        var experiment = content.Experiment(subject.ExperimentId);
        double credited = experiment.DataMb * Math.Clamp(campaign.Credited(subject) / content.SubjectValue(subject), 0, 1);
        return Math.Max(0, Math.Clamp(coverage, 0, 1) * experiment.DataMb - credited - storedAnywhere);
    }

    public static SubjectId Subject(ScannerDefinition s, string body) => new(s.Experiment!, body, ScienceSituation.InSpaceHigh, "");

    /// <summary>The player's switch on a part's scanner.</summary>
    public static Outcome SetEnabled(CampaignState state, CampaignContent content, PartKey part, bool enabled)
    {
        if (!state.Equipment.TryGetValue(part, out var equipment)) return new(state, "That part no longer exists.");
        if (!content.TryEquipment(equipment.PartId, out var definition) || definition.Scanner is null)
            return new(state, "That part carries no scanner.");
        if (equipment.ScannerEnabled == enabled) return new(state, null);
        return new(state with { Equipment = state.Equipment.SetItem(part, equipment with
            { ScannerEnabled = enabled, Scan = enabled ? equipment.Scan : ScanStatus.Off }) }, null);
    }
}

/// <summary>
/// One vessel's ground track being swept into <see cref="Knowledge"/>. Samples fall on a fixed grid of universe time
/// (multiples of the step), so how the time is cut into calls (frames, warp, budgets) never changes what is learnt.
/// After <c>idleAfter</c> revolutions that taught nothing it goes idle: its orbit has shown all it can.
/// Replace it when the orbit, body or sensors change.
/// </summary>
public sealed class ScanTrack(double from, double step, double period, int idleAfter)
{
    private long next = (long)Math.Ceiling(from / step);
    private long revolution = long.MinValue;
    private int learnt, empty;

    public double Step => step;
    /// <summary>Universe time swept up to.</summary>
    public double Cursor => next * step;
    public bool Idle => idleAfter > 0 && empty >= idleAfter;

    /// <summary>Sweeps samples up to (not including) <paramref name="to"/>, at most <paramref name="budget"/> of them.</summary>
    /// <returns>Samples taken.</returns>
    public int Advance(Knowledge knowledge, string body, IReadOnlyList<ScannerDefinition> sensors, ScanBody facts, double to,
        Func<double, Subpoint> at, int budget)
    {
        int used = 0;
        for (; next * step < to; next++)
        {
            if (Idle) { next = (long)Math.Ceiling(to / step); break; }
            if (used >= budget) break;
            double t = next * step;
            var p = at(t);
            int added = 0;
            foreach (var s in sensors)
                if (ScanRules.Radius(s, p.Altitude, facts) is { } radius)
                    added += knowledge.Cover(body, s.Kinds, new(p.LatDeg, p.LonDeg, radius), s.RequireLight ? new Cap(p.SunLatDeg, p.SunLonDeg, 90) : null);
            used++;
            if (period > 0)
            {
                long r = (long)Math.Floor(t / period);
                if (r != revolution)
                {
                    if (revolution != long.MinValue) empty = learnt == 0 ? empty + 1 : 0;
                    revolution = r;
                    learnt = 0;
                }
                learnt += added;
            }
        }
        return used;
    }
}
