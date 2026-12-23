using Campaign.Core.Physics;

namespace Campaign.Core.Tests;

public sealed class PhysicsTests
{
    private const double G = 6.6743e-11;

    private static readonly PhysicsCatalog Shipped = PhysicsCatalog.Load(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "content", "physics", "profiles.json")));

    private static WorldScale Ksrss => Shipped.For("Ksrss").World;

    [Fact]
    public void ShippedProfilesGovernTheirSystems()
    {
        Assert.Equal("Kerbol", Shipped.For("KerbolLite").Name);
        Assert.Equal("KSRSS", Shipped.For("KsrssLite").Name);
        Assert.Equal("Sol", Shipped.For("Sol").Name);
        Assert.Equal("Sol", Shipped.For("SolDense").Name);
        Assert.Equal("Sol", Shipped.For("SolSystemInterstellar").Name);
        Assert.Same(PhysicsProfile.Native, Shipped.For("Elsewhere"));
        Assert.True(Shipped.IsCopy("Ksrss"));
        Assert.False(Shipped.IsCopy("Sol"));
        Assert.False(Shipped.IsCopy(null));
        Assert.Contains(("Ksrss", "Sol"), Shipped.Copies.Select(c => (c.Id, c.Of)));
        Assert.True(Shipped.For("Kerbol").World.IsIdentity && Shipped.For("Sol").World.IsIdentity);
        Assert.True(Shipped.For("Kerbol").KspAero && Shipped.For("Ksrss").KspAero && !Shipped.For("Sol").KspAero);
    }

    [Fact]
    public void ACatalogRefusesSharedSystemsUnknownFieldsAndBadScales()
    {
        Assert.Throws<InvalidDataException>(() => PhysicsCatalog.Load("""{ "A": { "Systems": ["Sol"] }, "B": { "Copies": { "Sol": "Kerbol" } } }"""));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => PhysicsCatalog.Load("""{ "A": { "Sytems": ["Sol"] } }"""));
        Assert.Throws<InvalidDataException>(() => PhysicsCatalog.Load("""{ "A": { "World": { "RadiusScale": 0 } } }"""));
        Assert.Throws<InvalidDataException>(() => PhysicsCatalog.Load("""{ "A": null }"""));
        Assert.Throws<InvalidDataException>(() => PhysicsCatalog.Load("""{ "A": { "Systems": [null] } }"""));
        Assert.Throws<InvalidDataException>(() => PhysicsCatalog.Load("""{ "A": { "Copies": { "Ksrss": null } } }"""));
    }

    [Fact]
    public void KsrssEarthHasKerbinsGravityAndOrbitalSpeed()
    {
        const double earthRadius = 6_371_000, earthMass = 5.97219e24;
        double radius = earthRadius * Ksrss.RadiusScale, mu = G * ScaleMath.ScaledMass(earthMass, Ksrss.RadiusScale);

        Assert.Equal(600_000, radius, precision: 3);
        Assert.Equal(G * earthMass / (earthRadius * earthRadius), mu / (radius * radius), precision: 9);
        // Kerbin's circular speed at 80 km is 2278.9 m/s; Earth's slightly stronger gravity gives a little more.
        Assert.InRange(Math.Sqrt(mu / (radius + 80_000)), 2275.0, 2285.0);
    }

    [Fact]
    public void KsrssYearAndSunlightStaySelfConsistent()
    {
        // Uniform scaling: T' = T * sqrt(scale), about 9.7 Ms (Kerbin's year is 9.2 Ms).
        Assert.InRange(365.25636 * 86400 * ScaleMath.OrbitalPeriodFactor(Ksrss.OrbitScale, Ksrss.RadiusScale), 9.0e6, 10.0e6);
        // Same flux at the resized distance.
        Assert.Equal(1.0, ScaleMath.ScaledLuminosity(1, Ksrss.OrbitScale) / (Ksrss.OrbitScale * Ksrss.OrbitScale), precision: 12);
    }

    [Fact]
    public void TinyMoonReliefIsCappedWithoutTurningOver()
    {
        // Phobos (11.3 km) at KSRSS scale is about 1.06 km across: its 2 km relief must shrink to a fifth of that.
        var (min, max) = ScaleMath.ClampedTerrainBounds(-1200, 1800, heightScale: 0.5, scaledRadius: 1061);
        Assert.Equal(1061 * ScaleMath.MaxReliefShare, max, precision: 6);
        Assert.Equal(-1200.0 / 1800 * max, min, precision: 6);
        Assert.Equal((-300.0, 450.0), ScaleMath.ClampedTerrainBounds(-600, 900, heightScale: 0.5, scaledRadius: 600_000));
    }

    [Fact]
    public void SkyTopFadesSmoothlyToNothing()
    {
        Assert.Equal(1.0, ScaleMath.SmoothTopTaper(63_000, 70_000));
        Assert.Equal(0.5, ScaleMath.SmoothTopTaper(66_500, 70_000), precision: 6);
        Assert.Equal(0.0, ScaleMath.SmoothTopTaper(70_000, 70_000));
        Assert.Equal(70_000, ScaleMath.StretchedTopAltitude(173_000, 0.8, 600_000, explicitTop: 70_000));
        Assert.Equal(600_000 * 0.18, ScaleMath.StretchedTopAltitude(800_000, 0.8, 600_000));
    }

    [Fact]
    public void SubsonicDragShareIsContinuousAndJoinsTheGamesLaw()
    {
        Assert.Equal(0.42, ScaleMath.SubsonicDragShare(0.3));
        Assert.Equal(1.08, ScaleMath.SubsonicDragShare(1.08), precision: 9);
        Assert.Equal(1.0, ScaleMath.SubsonicDragShare(ScaleMath.SupersonicMach), precision: 9);
        for (int i = 1; i <= 200; i++)
            Assert.True(Math.Abs(ScaleMath.SubsonicDragShare(i * 0.01) - ScaleMath.SubsonicDragShare((i - 1) * 0.01)) < 0.08);
    }

    [Fact]
    public void SideForceNeverGrowsWithMach()
    {
        Assert.Equal(ScaleMath.SubsonicDragShare(0.5), ScaleMath.SideForceShare(0.5));
        Assert.Equal(0.16, ScaleMath.SideForceShare(8), precision: 9);
        for (int i = 1; i <= 600; i++)
            Assert.InRange(ScaleMath.SideForceShare((i - 1) * 0.01) - ScaleMath.SideForceShare(i * 0.01), 0, 0.01);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 0.46)]
    [InlineData(11, 1)]
    [InlineData(60, 1)]
    public void ABodyHardlyTurnsOverAtASmallAngle(double degrees, double share) =>
        Assert.Equal(share, ScaleMath.SmallAngleShare(Math.Sin(degrees * Math.PI / 180)), tolerance: 0.01);

    [Fact]
    public void LaunchSiteDecalKeepsItsMetresFromTheResizedPad()
    {
        // Cape Canaveral: the flattened ground sits about 600 m west and 100 m north of the pad on the 6371 km Earth.
        const double padLat = 28.6400, padLon = -80.60412690984597;
        var (lat, lon) = ScaleMath.ScaledDecalCenter(padLat, padLon, 28.6409, -80.6102755, Ksrss.RadiusScale);
        double north = (lat - padLat) * Math.PI / 180 * 600_000, east = (lon - padLon) * Math.PI / 180 * 600_000 * Math.Cos(padLat * Math.PI / 180);
        Assert.InRange(north, 95.0, 105.0);
        Assert.InRange(east, -610.0, -590.0);
    }

    [Fact]
    public void HermiteFollowsKspCurveKeys()
    {
        double[][] keys = [[0, 0, 0, 2], [1, 1, 0, 0]];
        Assert.Equal(0.0, Hermite.Evaluate(keys, -1));
        Assert.Equal(1.0, Hermite.Evaluate(keys, 2));
        Assert.Equal(0.75, Hermite.Evaluate(keys, 0.5), precision: 12);  // h10 * 2 + h01 * 1 at t = 0.5: 0.125 * 2 + 0.5
        // Multi-segment binary search, duplicate-x step knots, and empty curves stay finite.
        double[][] multi = [[0, 0, 0, 1], [1, 1, 1, 1], [1, 2, 0, 0], [3, 4, 1, 1]];
        Assert.Equal(0.0, Hermite.Evaluate([], 0.5));
        Assert.Equal(2.0, Hermite.Evaluate(multi, 1.0), precision: 12);
        Assert.Equal(1.0, Hermite.Evaluate([[1, 1, 0, 0], [1, 2, 0, 0]], 1.0), precision: 12);
        Assert.InRange(Hermite.Evaluate(multi, 2.0), 2.0, 4.0);
    }
}
