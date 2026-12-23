namespace Campaign.Core.Physics;

/// <summary>The arithmetic of resized star systems, stretched skies and subsonic drag.</summary>
public static class ScaleMath
{
    /// <summary>Terrain relief never exceeds this share of a resized body's radius, so tiny moons keep their shape.</summary>
    public const double MaxReliefShare = 0.2;

    /// <summary>The Mach number below which the game's supersonic law holds its pressures (it floors Mach there).</summary>
    public const double SupersonicMach = 1.3;

    /// <summary>The mass that keeps surface gravity when the radius is scaled by <paramref name="radiusScale"/>.</summary>
    public static double ScaledMass(double mass, double radiusScale) => mass * radiusScale * radiusScale;

    /// <summary>Kepler: how an orbital period scales when the orbit scales by <paramref name="orbitScale"/> around a body whose mass follows <see cref="ScaledMass"/>.</summary>
    public static double OrbitalPeriodFactor(double orbitScale, double radiusScale) =>
        Math.Sqrt(orbitScale * orbitScale * orbitScale) / radiusScale;

    /// <summary>The luminosity that keeps the sunlight a resized orbit receives.</summary>
    public static double ScaledLuminosity(double luminosity, double orbitScale) => luminosity * orbitScale * orbitScale;

    /// <summary>Terrain height bounds scaled by <paramref name="heightScale"/>, shrunk further to <see cref="MaxReliefShare"/> of the radius.</summary>
    public static (double Min, double Max) ClampedTerrainBounds(double min, double max, double heightScale, double scaledRadius)
    {
        double peak = Math.Max(Math.Abs(min), Math.Abs(max)) * heightScale;
        double shrink = heightScale * Math.Min(1, Math.Max(scaledRadius * MaxReliefShare, 1) / Math.Max(peak, double.Epsilon));
        return (min * shrink, max * shrink);
    }

    /// <summary>A moon's resized semi-major axis, kept clear of its parent's resized radius and sky.</summary>
    public static double ScaledMoonSemiMajorAxis(double sma, double orbitScale, double radiusScale, double parentRadius, double parentSkyTop) =>
        Math.Max(sma * Math.Max(orbitScale, radiusScale), parentRadius * 1.15 + parentSkyTop);

    /// <summary>
    /// Where a stretched sky ends: <paramref name="explicitTop"/> when given, else the authored top stretched, at most
    /// 18% of the resized radius and at least 1 km.
    /// </summary>
    public static double StretchedTopAltitude(double authoredTop, double atmosphereScale, double scaledRadius, double? explicitTop = null) =>
        explicitTop ?? Math.Max(Math.Min(authoredTop * atmosphereScale, scaledRadius * 0.18), 1_000);

    /// <summary>A smooth fade from 1 to 0 over the top tenth of a sky, so pressure reaches 0 at its top without a step.</summary>
    public static double SmoothTopTaper(double altitude, double top)
    {
        double start = top * 0.9;
        return altitude <= start ? 1 : altitude >= top ? 0 : 1 - SmoothStep((altitude - start) / (top - start));
    }

    /// <summary>
    /// The share of the game's drag that applies at <paramref name="mach"/>: 0.42 up to Mach 0.8, a smooth rise to a
    /// transonic peak of 1.08 at Mach 1.08, then back to the game's own law (1) at <see cref="SupersonicMach"/>.
    /// </summary>
    public static double SubsonicDragShare(double mach) =>
        mach <= 0.8 ? 0.42
        : mach < 1.08 ? Lerp(0.42, 1.08, SmoothStep((mach - 0.8) / 0.28))
        : mach < SupersonicMach ? Lerp(1.08, 1, SmoothStep((mach - 1.08) / (SupersonicMach - 1.08)))
        : 1;

    /// <summary>
    /// The share of the game's force across the wind that applies at <paramref name="mach"/>: that of its drag up to
    /// Mach 0.8, then fading by a quarter at Mach 1 and by three fifths at Mach 5, about as KSP fades a body's lift.
    /// </summary>
    public static double SideForceShare(double mach) =>
        mach <= 0.8 ? 0.42
        : mach < 1 ? Lerp(0.42, 0.315, (mach - 0.8) / 0.2)
        : Lerp(0.315, 0.16, Math.Min((mach - 1) / 4, 1));

    /// <summary>
    /// The share of <see cref="SideForceShare"/> left at a small angle to the wind, by its sine. The game's side force
    /// grows with the angle, KSP's body lift with its square: nothing at first, and as much as the game's at 11 degrees.
    /// </summary>
    public static double SmallAngleShare(double sine) => Math.Min(sine / 0.19, 1);

    /// <summary>A flattening decal's centre moved so it keeps its distance in metres from the pad when the body is resized.</summary>
    public static (double Lat, double Lon) ScaledDecalCenter(double padLat, double padLon, double decalLat, double decalLon, double radiusScale) =>
        (Math.Clamp(padLat + (decalLat - padLat) / radiusScale, -89.9, 89.9), padLon + (decalLon - padLon) / radiusScale);

    private static double SmoothStep(double t) => t * t * (3 - 2 * t);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
