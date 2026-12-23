namespace Campaign.Core;

/// <summary>
/// Where science is done, as in Kerbalism. A vessel is always in one of the first six; the last four merge
/// them for experiments that do not tell them apart.
/// </summary>
public enum ScienceSituation
{
    SrfLanded, SrfSplashed, FlyingLow, FlyingHigh, InSpaceLow, InSpaceHigh,
    Surface, Flying, Space, BodyGlobal
}

/// <summary>One entry of an experiment's situation list: <c>"FlyingLow"</c> or <c>"FlyingLow@Biomes"</c>.</summary>
public readonly record struct SituationRule(ScienceSituation Situation, bool ByBiome)
{
    private const string BiomeSuffix = "@Biomes";

    public static bool TryParse(string? text, out SituationRule rule)
    {
        rule = default;
        if (text is null) return false;
        bool byBiome = text.EndsWith(BiomeSuffix, StringComparison.Ordinal);
        string name = byBiome ? text[..^BiomeSuffix.Length] : text;
        if (!Enum.TryParse(name, out ScienceSituation situation) || !Enum.IsDefined(situation) || situation.ToString() != name)
            return false;
        rule = new(situation, byBiome);
        return true;
    }

    public static SituationRule Parse(string text) =>
        TryParse(text, out var rule) ? rule : throw new FormatException($"Invalid situation '{text}'.");
}

/// <summary>Whether a vessel rests on something.</summary>
public enum Contact { None, Landed, Splashed }

/// <summary>What the rules need to know about the body a vessel is at. Zero atmosphere height means none.</summary>
public readonly record struct BodyFacts(string Id, double RadiusMeters, double AtmosphereHeightMeters)
{
    public bool HasAtmosphere => AtmosphereHeightMeters > 0;
}

/// <summary>One of the crew aboard a vessel: who, the equipped part they sit in (none: default), their trait and level.</summary>
public readonly record struct Crewman(string Name, PartKey Part, string Trait, int Level);

/// <summary>
/// Where a vessel is during one simulation step, as measured by the game, and who is aboard (a character on EVA is
/// its own crew). Longitude is east positive, -180..180.
/// </summary>
public sealed record VesselConditions(BodyFacts Body, Contact Contact, double AltitudeMeters,
    double LatitudeDegrees, double LongitudeDegrees, double InclinationDegrees, LinkState Link, IReadOnlyList<Crewman>? Crew = null)
{
    public IReadOnlyList<Crewman> Aboard => Crew ?? [];
}

public static class Situations
{
    /// <summary>Share of the atmosphere's height below which flight counts as low, for bodies without their own threshold.</summary>
    public const double DefaultFlyingHighFraction = 0.25;
    /// <summary>Altitude above which space counts as high, as a share of the body's radius, for bodies without their own threshold.</summary>
    public const double DefaultSpaceHighRadiusFraction = 0.4;

    private const double TropicDegrees = 23.5, PolarDegrees = 66.5;

    /// <summary>The regions that stand in for biomes on a body without a map of its own: bands of latitude.</summary>
    public static readonly IReadOnlyList<string> Biomes = ["NorthPolar", "NorthMid", "Tropics", "SouthMid", "SouthPolar"];

    public static string Biome(double latitudeDegrees) =>
        latitudeDegrees > PolarDegrees ? "NorthPolar"
        : latitudeDegrees > TropicDegrees ? "NorthMid"
        : latitudeDegrees >= -TropicDegrees ? "Tropics"
        : latitudeDegrees >= -PolarDegrees ? "SouthMid"
        : "SouthPolar";

    public static string BiomeTitle(string biome) => biome switch
    {
        "NorthPolar" => "north polar region",
        "NorthMid" => "northern mid-latitudes",
        "Tropics" => "tropics",
        "SouthMid" => "southern mid-latitudes",
        "SouthPolar" => "south polar region",
        _ => biome
    };

    public static string Title(this ScienceSituation situation) => situation switch
    {
        ScienceSituation.SrfLanded => "landed",
        ScienceSituation.SrfSplashed => "splashed down",
        ScienceSituation.FlyingLow => "flying low",
        ScienceSituation.FlyingHigh => "flying high",
        ScienceSituation.InSpaceLow => "low in space",
        ScienceSituation.InSpaceHigh => "high in space",
        ScienceSituation.Surface => "on the surface",
        ScienceSituation.Flying => "flying",
        ScienceSituation.Space => "in space",
        _ => "anywhere"
    };

    public static double FlyingHighAltitude(BodyDefinition definition, BodyFacts body) =>
        definition.FlyingHighAltitude ?? body.AtmosphereHeightMeters * DefaultFlyingHighFraction;

    public static double SpaceHighAltitude(BodyDefinition definition, BodyFacts body) =>
        definition.SpaceHighAltitude ?? body.RadiusMeters * DefaultSpaceHighRadiusFraction;

    /// <summary>The one basic situation a vessel is in. <paramref name="definition"/> is the content entry for its body.</summary>
    public static ScienceSituation Classify(BodyDefinition definition, VesselConditions conditions)
    {
        if (conditions.Contact == Contact.Landed) return ScienceSituation.SrfLanded;
        if (conditions.Contact == Contact.Splashed) return ScienceSituation.SrfSplashed;
        var body = conditions.Body;
        if (body.HasAtmosphere && conditions.AltitudeMeters < body.AtmosphereHeightMeters)
            return conditions.AltitudeMeters < FlyingHighAltitude(definition, body)
                ? ScienceSituation.FlyingLow : ScienceSituation.FlyingHigh;
        return conditions.AltitudeMeters > SpaceHighAltitude(definition, body)
            ? ScienceSituation.InSpaceHigh : ScienceSituation.InSpaceLow;
    }

    /// <summary>True when a vessel in basic situation <paramref name="actual"/> satisfies this (possibly merged) situation.</summary>
    public static bool Covers(this ScienceSituation rule, ScienceSituation actual) => rule switch
    {
        ScienceSituation.Surface => actual is ScienceSituation.SrfLanded or ScienceSituation.SrfSplashed,
        ScienceSituation.Flying => actual is ScienceSituation.FlyingLow or ScienceSituation.FlyingHigh,
        ScienceSituation.Space => actual is ScienceSituation.InSpaceLow or ScienceSituation.InSpaceHigh,
        ScienceSituation.BodyGlobal => true,
        _ => rule == actual
    };

    /// <summary>True when some vessel situation satisfies both.</summary>
    public static bool Overlaps(this ScienceSituation a, ScienceSituation b)
    {
        for (var basic = ScienceSituation.SrfLanded; basic <= ScienceSituation.InSpaceHigh; basic++)
            if (a.Covers(basic) && b.Covers(basic)) return true;
        return false;
    }
}
