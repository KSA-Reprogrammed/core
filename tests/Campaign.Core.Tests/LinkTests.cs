using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class LinkTests
{
    private static readonly Sphere Home = new(new(0, 0, 0), 6_371_000);
    private static readonly Sphere Moon = new(new(384_400_000, 0, 0), 1_737_000);

    // ---- Line of sight -------------------------------------------------------------------------------------

    [Fact]
    public void LowOrbitSeesHomeAtItsAltitude()
    {
        var link = LinkRules.Evaluate(new(0, 6_671_000, 0), Home, Past(Home, Moon));
        Assert.True(link.LineOfSight);
        Assert.Equal(300_000, link.DistanceMeters, 3);
    }

    [Fact]
    public void HomeNeverHidesItself()
    {
        foreach (var position in new Vector3d[] { new(7e6, 0, 0), new(-7e6, 1e6, 3e6), new(0, 0, -4e8) })
            Assert.True(LinkRules.Evaluate(position, Home, Past(Home)).LineOfSight);
    }

    [Fact]
    public void OnOrInsideTheHomeSphereIsLinkedAtZeroDistance()
    {
        Assert.Equal(new LinkState(true, 0), LinkRules.Evaluate(new(6_371_000, 0, 0), Home, Past(Home, Moon)));
        Assert.Equal(new LinkState(true, 0), LinkRules.Evaluate(new(1000, 0, 0), Home, Past(Home, Moon)));
    }

    [Fact]
    public void BodyBetweenVesselAndHomeBlocksTheLink()
    {
        var behindMoon = new Vector3d(Moon.Center.X + 2_000_000, 0, 0);
        var link = LinkRules.Evaluate(behindMoon, Home, Past(Home, Moon));
        Assert.False(link.LineOfSight);
        Assert.Equal(behindMoon.X - Home.Radius, link.DistanceMeters, 3);
    }

    [Fact]
    public void BodyBesideOrBeyondThePathDoesNotBlock()
    {
        Assert.True(LinkRules.Evaluate(new(Moon.Center.X - 2_000_000, 0, 0), Home, Past(Home, Moon)).LineOfSight);
        Assert.True(LinkRules.Evaluate(new(Moon.Center.X + 2_000_000, 5_000_000, 0), Home, Past(Home, Moon)).LineOfSight);
        Assert.True(LinkRules.Evaluate(new(-3e8, 0, 0), Home, Past(Home, Moon)).LineOfSight);
    }

    [Fact]
    public void VesselOnAnotherBodyIsBlockedWhenHomeIsBelowItsHorizon()
    {
        var farSide = new Vector3d(Moon.Center.X + Moon.Radius, 0, 0);
        var nearSide = new Vector3d(Moon.Center.X - Moon.Radius - 1, 0, 0);
        Assert.False(LinkRules.Evaluate(farSide, Home, Past(Home, Moon)).LineOfSight);
        Assert.True(LinkRules.Evaluate(nearSide, Home, Past(Home, Moon)).LineOfSight);
    }

    [Fact]
    public void LinkStatePresets()
    {
        Assert.Equal(new LinkState(true, 0), LinkState.Clear);
        Assert.False(LinkState.Blocked.LineOfSight);
        Assert.Equal(double.PositiveInfinity, LinkState.Blocked.DistanceMeters);
    }

    // ---- Range ---------------------------------------------------------------------------------------------

    [Fact]
    public void RangeIsGeometricMeanOfPowersTimesScale()
    {
        Assert.Equal(1e6, LinkRules.MaxRangeMeters(SimpleLink, [AntennaTx]), 6);
        Assert.Equal(2e6, LinkRules.MaxRangeMeters(SimpleLink, [DishTx]), 6);
        Assert.Equal(5e11, LinkRules.MaxRangeMeters(RealisticLink, [AntennaTx]), 1.0);
        Assert.Equal(3e6, LinkRules.MaxRangeMeters(SimpleLink with { RangeScale = 3 }, [AntennaTx]), 6);
        Assert.Equal(0, LinkRules.MaxRangeMeters(SimpleLink, []));
    }

    [Fact]
    public void AntennasReachAsFarAsTheStrongestAlone()
    {
        Assert.Equal(2e6, LinkRules.MaxRangeMeters(SimpleLink, [AntennaTx, DishTx, AntennaTx]), 6);
        Assert.Equal(1e12, LinkRules.MaxRangeMeters(RealisticLink, [AntennaTx, DishTx]), 1.0);
        Assert.Equal(5e11, LinkRules.MaxRangeMeters(RealisticLink, [AntennaTx, AntennaTx]), 1.0);
    }

    // ---- Strength ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 1)]
    [InlineData(250, 0.84375)]
    [InlineData(500, 0.5)]
    [InlineData(750, 0.15625)]
    [InlineData(1000, 0)]
    [InlineData(2000, 0)]
    public void StrengthIsSmoothstepOfRemainingRange(double distance, double strength) =>
        Assert.Equal(strength, LinkRules.Strength(distance, 1000), 12);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void StrengthIsZeroWithoutRange(double range) => Assert.Equal(0, LinkRules.Strength(0, range));

    [Fact]
    public void StrengthFallsMonotonically()
    {
        double previous = 1;
        for (double d = 0; d <= 1000; d += 10)
        {
            double s = LinkRules.Strength(d, 1000);
            Assert.True(s <= previous);
            previous = s;
        }
    }

    // ---- Quality -------------------------------------------------------------------------------------------

    [Fact]
    public void NoAntennaIsDisabled() =>
        Assert.Equal(new LinkQuality(TransmissionStatus.Disabled, 0, 0, 0), LinkRules.Quality(SimpleLink, [], LinkState.Clear));

    [Fact]
    public void NoLineOfSightIsNoLinkWithRange()
    {
        var quality = LinkRules.Quality(SimpleLink, [AntennaTx], new LinkState(false, 10));
        Assert.Equal(TransmissionStatus.NoLink, quality.Status);
        Assert.Equal(1e6, quality.MaxRangeMeters, 6);
        Assert.Equal(0, quality.MbPerSecond);
        Assert.False(quality.Connected);
    }

    [Theory]
    [InlineData(1e6)]
    [InlineData(1.5e6)]
    [InlineData(double.PositiveInfinity)]
    public void BeyondRangeIsOutOfRange(double distance)
    {
        var quality = LinkRules.Quality(SimpleLink, [AntennaTx], new LinkState(true, distance));
        Assert.Equal(TransmissionStatus.OutOfRange, quality.Status);
        Assert.Equal(0, quality.MbPerSecond);
    }

    [Fact]
    public void FullStrengthAtZeroDistance()
    {
        var quality = LinkRules.Quality(SimpleLink, [DishTx], LinkState.Clear);
        Assert.True(quality.Connected);
        Assert.Equal(1, quality.Strength);
        Assert.Equal(4, quality.MbPerSecond, 12);
    }

    [Fact]
    public void RateIsGeometricMeanOfAntennaRates()
    {
        Assert.Equal(2, LinkRules.Quality(SimpleLink, [AntennaTx, DishTx], LinkState.Clear).MbPerSecond, 12);
        Assert.Equal(Math.Pow(4, 2.0 / 3), LinkRules.Quality(SimpleLink, [AntennaTx, DishTx, DishTx], LinkState.Clear).MbPerSecond, 12);
        Assert.Equal(1, LinkRules.Quality(SimpleLink, [AntennaTx, AntennaTx], LinkState.Clear).MbPerSecond, 12);
    }

    [Theory]
    [InlineData(1, 0.5)]
    [InlineData(2, 0.25)]
    [InlineData(3, 0.125)]
    public void RateFallsWithStrengthToTheExponent(double exponent, double rate)
    {
        var quality = LinkRules.Quality(SimpleLink with { SignalExponent = exponent }, [AntennaTx], new LinkState(true, 5e5));
        Assert.Equal(0.5, quality.Strength, 12);
        Assert.Equal(rate, quality.MbPerSecond, 12);
    }

    [Fact]
    public void RealisticMidRange()
    {
        var quality = LinkRules.Quality(RealisticLink, [AntennaTx], new LinkState(true, 2.5e11));
        Assert.Equal(TransmissionStatus.Sending, quality.Status);
        Assert.Equal(0.5, quality.Strength, 12);
        Assert.Equal(0.25, quality.MbPerSecond, 12);
    }

    [Fact]
    public void AntennasTogetherReachAsTheStrongestAndSendAtMeanRate()
    {
        var link = new LinkState(true, 0.8e12);
        Assert.Equal(TransmissionStatus.OutOfRange, LinkRules.Quality(RealisticLink, [AntennaTx], link).Status);
        Assert.Equal(TransmissionStatus.OutOfRange, LinkRules.Quality(RealisticLink, [AntennaTx, DishTx], new(true, 1.05e12)).Status);
        var both = LinkRules.Quality(RealisticLink, [AntennaTx, DishTx], link);
        Assert.True(both.Connected);
        double range = LinkRules.MaxRangeMeters(RealisticLink, [DishTx]);
        double strength = LinkRules.Strength(0.8e12, range);
        Assert.Equal(strength, both.Strength, 12);
        Assert.Equal(2 * strength * strength, both.MbPerSecond, 12);
    }

    // ---- Content -------------------------------------------------------------------------------------------

    [Fact]
    public void AntennaPowerMustBePositive()
    {
        var data = Data();
        Assert.Throws<ContentException>(() => new CampaignContent(data with
        {
            Equipment = [.. data.Equipment.Select(e => e.Transmitter is { } t ? e with { Transmitter = t with { AntennaPower = 0 } } : e)]
        }));
    }
}
