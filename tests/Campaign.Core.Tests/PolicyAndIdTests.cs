using Campaign.Core;

namespace Campaign.Core.Tests;

public class PowerStepPolicyTests
{
    [Fact]
    public void ProportionalToCapacityOverDemand()
    {
        Assert.Equal(1000 * PowerStepPolicy.CapacityFractionPerStep / 10, PowerStepPolicy.MaxStepSeconds(1000, 10), 12);
        Assert.Equal(2 * PowerStepPolicy.MaxStepSeconds(1000, 10), PowerStepPolicy.MaxStepSeconds(2000, 10), 12);
        Assert.Equal(PowerStepPolicy.MaxStepSeconds(1000, 10) / 2, PowerStepPolicy.MaxStepSeconds(1000, 20), 12);
    }

    [Fact]
    public void FloorsAtMinimumStep()
    {
        Assert.Equal(PowerStepPolicy.MinimumStepSeconds, PowerStepPolicy.MaxStepSeconds(1, 1e6));
        Assert.Equal(PowerStepPolicy.MinimumStepSeconds, PowerStepPolicy.MaxStepSeconds(double.Epsilon, 10));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-5, 10)]
    [InlineData(1000, 0)]
    [InlineData(1000, -1)]
    [InlineData(double.NaN, 10)]
    [InlineData(1000, double.NaN)]
    public void InfiniteWithoutCapacityOrDemand(double capacity, double demand) =>
        Assert.Equal(double.PositiveInfinity, PowerStepPolicy.MaxStepSeconds(capacity, demand));
}

public class SubjectIdTests
{
    [Theory]
    [InlineData("temp", "Kerbin", ScienceSituation.InSpaceLow, "")]
    [InlineData("temp", "Kerbin", ScienceSituation.SrfLanded, "Tropics")]
    [InlineData("e@mail", "Body With Spaces", ScienceSituation.BodyGlobal, "North@Pole")]
    [InlineData("100%", "a/b?c#d", ScienceSituation.Flying, "é ü 中")]
    [InlineData("%40", "%", ScienceSituation.Space, "@@")]
    public void ToStringParseRoundTrips(string experiment, string body, ScienceSituation situation, string biome)
    {
        var subject = new SubjectId(experiment, body, situation, biome);
        string text = subject.ToString();
        Assert.Equal(3, text.Count(c => c == '@'));
        Assert.Equal(subject, SubjectId.Parse(text));
    }

    [Fact]
    public void PlainIdsReadNaturally()
    {
        Assert.Equal("temp@Kerbin@InSpaceLow@", new SubjectId("temp", "Kerbin", ScienceSituation.InSpaceLow, "").ToString());
        Assert.Equal("temp@Kerbin@SrfLanded@Tropics", new SubjectId("temp", "Kerbin", ScienceSituation.SrfLanded, "Tropics").ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("a@b@Space")]
    [InlineData("a@b@Space@c@d")]
    [InlineData("a@@Space@")]
    [InlineData("@b@Space@")]
    [InlineData("a@b@Orbit@")]
    [InlineData("a@b@space@")]
    [InlineData("a@b@4@")]
    [InlineData("a@b@@")]
    [InlineData("no-separators")]
    public void ParseRejectsMalformed(string text) => Assert.Throws<FormatException>(() => SubjectId.Parse(text));

    [Fact]
    public void OrderingIsOrdinalByExperimentBodySituationBiome()
    {
        SubjectId[] sorted =
        [
            new("B", "a", ScienceSituation.Space, ""),
            new("a", "Z", ScienceSituation.Space, ""),
            new("a", "a", ScienceSituation.SrfLanded, "z"),
            new("a", "a", ScienceSituation.FlyingLow, ""),
            new("a", "a", ScienceSituation.FlyingLow, "A"),
            new("a", "a", ScienceSituation.FlyingLow, "b")
        ];
        Assert.Equal(sorted, sorted.Reverse().Order());
        Assert.Equal(0, new SubjectId("a", "b", ScienceSituation.Space, "c").CompareTo(new SubjectId("a", "b", ScienceSituation.Space, "c")));
        Assert.True(new SubjectId("a", "c", ScienceSituation.SrfLanded, "").CompareTo(new SubjectId("a", "b", ScienceSituation.Space, "")) > 0);
    }

    [Fact]
    public void PartKeyOrderFollowsGuid()
    {
        Assert.True(Fixtures.KeyA.CompareTo(Fixtures.KeyB) < 0);
        Assert.Equal(new[] { Fixtures.KeyA, Fixtures.KeyB, Fixtures.KeyC, Fixtures.KeyD },
            new[] { Fixtures.KeyC, Fixtures.KeyD, Fixtures.KeyA, Fixtures.KeyB }.Order());
    }
}
