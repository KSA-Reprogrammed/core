using System.Collections.Immutable;

namespace Campaign.Core.Observation.Telescope;

/// <summary>
/// Tarsier's space telescope on a part. <c>Axis</c> is where it looks, in the part's own frame. A picture of a body
/// carries <c>BodyShare</c> of the experiment's data, of a galaxy <c>GalaxyShare</c> (Tarsier: 0.8 and 0.5 on its
/// small telescope, 1 on every other).
/// </summary>
public sealed record TelescopeDefinition(int MaxZoom, IReadOnlyList<double> Axis, double BodyShare = 1, double GalaxyShare = 1,
    string Experiment = Optics.Experiment);

/// <summary>A target beyond the system (Tarsier's galaxies): a direction in the ecliptic frame, its angular radius, its picture's file.</summary>
public sealed record SkyTarget(string Id, string Title, IReadOnlyList<double> Direction, double RadiusDeg, string Picture);

/// <summary>A target in a picture: what it is, and whether it is a sky target (galaxy) or a body.</summary>
public readonly record struct Seen(string Target, bool Sky);

/// <summary>Tarsier's optics, as the mod's telescopes behave.</summary>
public static class Optics
{
    public const string Experiment = "TarsierSpaceTech.SpaceTelescope";
    public const string SubjectPrefix = "LookingAt";
    /// <summary>The widest zoom step (86.7 degrees).</summary>
    public const int MinZoom = -1;
    /// <summary>Across Tarsier's large picture.</summary>
    public const int Pixels = 600;
    /// <summary>How far the servo turns the view off the part's axis, each way.</summary>
    public const double ServoDeg = 1.5;
    /// <summary>A target must be wider than this share of the field.</summary>
    public const double LeastShare = 0.05;

    /// <summary>The field of view at a zoom step: atan(10^-zoom * tan 60 deg).</summary>
    public static double FovDeg(int zoom) => Math.Atan(Math.Pow(10, -zoom) * Math.Tan(Math.PI / 3)) * 180 / Math.PI;

    /// <summary>Tarsier's angular width of a target of this radius at this distance (its small-angle form).</summary>
    public static double WidthDeg(double radius, double distance) => 2 * radius / distance * 180 / Math.PI;

    /// <summary>In the picture: centre inside half the field and wider than 5 % of it.</summary>
    public static bool InPicture(double offAxisDeg, double widthDeg, double fovDeg) =>
        offAxisDeg < fovDeg / 2 && widthDeg > LeastShare * fovDeg;

    /// <summary>Ground size of one pixel at this distance.</summary>
    public static double PixelMetres(double distance, double fovDeg) => distance * fovDeg * Math.PI / 180 / Pixels;

    /// <summary>Tarsier's subject: the body orbited, the situation, and "LookingAt" the target in place of a biome.</summary>
    public static SubjectId Subject(string experiment, string soiBody, ScienceSituation situation, string target) =>
        new(experiment, soiBody, situation, SubjectPrefix + target);

    /// <summary>The target of a telescope subject, or null for any other subject.</summary>
    public static string? TargetOf(SubjectId subject) =>
        subject.Biome.StartsWith(SubjectPrefix, StringComparison.Ordinal) ? subject.Biome[SubjectPrefix.Length..] : null;
}

/// <summary>What taking a picture does to the campaign. Pure.</summary>
public static class TelescopeRules
{
    /// <summary>
    /// The files a picture adds: one per target in it, the telescope's share of the experiment's data, no more than
    /// the subject still lacks, onto the vessel's drives (the telescope's own drive first, then the others in order;
    /// a private drive takes only its own part's data). What does not fit is lost; <see cref="Outcome.Error"/> says
    /// so when nothing fit. Space only, as Tarsier.
    /// </summary>
    public static Outcome Capture(CampaignState state, CampaignContent content, IReadOnlyList<PartKey> vessel, PartKey scope,
        string soiBody, ScienceSituation situation, IReadOnlyList<Seen> seen)
    {
        if (!state.Equipment.TryGetValue(scope, out var own) || !content.TryEquipment(own.PartId, out var definition)
            || definition.Telescope is not { } telescope || !content.TryExperiment(telescope.Experiment, out var experiment))
            return new(state, "Not a telescope.");
        if (situation is not (ScienceSituation.InSpaceLow or ScienceSituation.InSpaceHigh))
            return new(state, "A telescope works in space only.");
        if (seen.Count == 0) return new(state, "Nothing in the picture.");

        var equipment = state.Equipment.ToBuilder();
        var order = vessel.Where(equipment.ContainsKey).OrderBy(k => k == scope ? 0 : 1).ThenBy(k => k).ToList();
        double wanted = 0, stored = 0;
        foreach (var target in seen)
        {
            var subject = Optics.Subject(telescope.Experiment, soiBody, situation, target.Target);
            double mb = Math.Min(experiment.DataMb * (target.Sky ? telescope.GalaxyShare : telescope.BodyShare),
                VesselSimulation.RemainingToCollect(content, state, subject));
            wanted += mb;
            foreach (var key in order)
            {
                if (mb <= VesselSimulation.DataEpsilon) break;
                var part = equipment[key];
                if (!content.TryEquipment(part.PartId, out var holder) || holder.Drive is not { } drive || (drive.Private && key != scope)) continue;
                double put = Math.Min(mb, drive.DataMb - VesselSimulation.Stored(content, part, samples: false));
                if (put <= VesselSimulation.DataEpsilon) continue;
                equipment[key] = part with { Drive = part.Drive.SetItem(subject, part.Drive.GetValueOrDefault(subject) + put), CollectedMb = part.CollectedMb + put };
                mb -= put;
                stored += put;
            }
        }
        if (wanted <= VesselSimulation.DataEpsilon) return new(state, "Nothing new: the targets are fully studied from here.");
        if (stored <= VesselSimulation.DataEpsilon) return new(state, $"Drives full: {wanted:0.#} MB needed.");
        return new(state with { Equipment = equipment.ToImmutable() }, null);
    }
}
