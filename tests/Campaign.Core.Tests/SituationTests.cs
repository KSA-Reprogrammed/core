using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Situation classification, biomes, merged situations, subjects and their value.</summary>
public class SituationTests
{
    private static ScienceSituation Classify(VesselConditions conditions) =>
        Situations.Classify(Content.Body(conditions.Body.Id), conditions);

    private static SubjectId? SubjectFor(string experiment, VesselConditions conditions) =>
        Content.SubjectFor(Content.Experiment(experiment), conditions, out _);

    private static CollectionStatus Obstacle(string experiment, VesselConditions conditions)
    {
        Assert.Null(Content.SubjectFor(Content.Experiment(experiment), conditions, out var obstacle));
        return obstacle;
    }

    // ---- Classification ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, ScienceSituation.FlyingLow)]
    [InlineData(17_999.999, ScienceSituation.FlyingLow)]
    [InlineData(18_000, ScienceSituation.FlyingHigh)]
    [InlineData(69_999.999, ScienceSituation.FlyingHigh)]
    [InlineData(70_000, ScienceSituation.InSpaceLow)]
    [InlineData(245_000, ScienceSituation.InSpaceLow)] // above the 240 km default: the explicit threshold applies
    [InlineData(250_000, ScienceSituation.InSpaceLow)]
    [InlineData(250_000.001, ScienceSituation.InSpaceHigh)]
    [InlineData(1e9, ScienceSituation.InSpaceHigh)]
    public void ExplicitThresholdsOnHomeBody(double altitude, ScienceSituation expected) =>
        Assert.Equal(expected, Classify(Flying(altitude)));

    [Theory]
    [InlineData(17_499.999, ScienceSituation.FlyingLow)]
    [InlineData(17_500, ScienceSituation.FlyingHigh)]
    public void DefaultFlyingThresholdIsQuarterOfAtmosphere(double altitude, ScienceSituation expected)
    {
        var bare = new BodyDefinition(Kerbin, 1, 1, 1, 1, 1, 1);
        Assert.Equal(expected, Situations.Classify(bare, Flying(altitude)));
    }

    [Theory]
    [InlineData(0, ScienceSituation.FlyingLow)]
    [InlineData(12_499.9, ScienceSituation.FlyingLow)]
    [InlineData(12_500, ScienceSituation.FlyingHigh)]
    [InlineData(49_999.9, ScienceSituation.FlyingHigh)]
    [InlineData(50_000, ScienceSituation.InSpaceLow)]
    [InlineData(128_000, ScienceSituation.InSpaceLow)]
    [InlineData(128_000.1, ScienceSituation.InSpaceHigh)]
    public void DefaultThresholdsOnUnlistedAtmosphericBody(double altitude, ScienceSituation expected) =>
        Assert.Equal(expected, Classify(Flying(altitude, DunaFacts)));

    [Theory]
    [InlineData(0, ScienceSituation.InSpaceLow)]
    [InlineData(1_000, ScienceSituation.InSpaceLow)]
    [InlineData(80_000, ScienceSituation.InSpaceLow)]
    [InlineData(80_000.001, ScienceSituation.InSpaceHigh)]
    public void AirlessBodyIsNeverFlying(double altitude, ScienceSituation expected) =>
        Assert.Equal(expected, Classify(Flying(altitude, MunFacts)));

    [Fact]
    public void DefaultThresholdHelpersFollowBodyFacts()
    {
        var bare = new BodyDefinition("x", 1, 1, 1, 1, 1, 1);
        Assert.Equal(17_500, Situations.FlyingHighAltitude(bare, KerbinFacts));
        Assert.Equal(240_000, Situations.SpaceHighAltitude(bare, KerbinFacts));
        Assert.Equal(18_000, Situations.FlyingHighAltitude(Content.Body(Kerbin), KerbinFacts));
        Assert.Equal(250_000, Situations.SpaceHighAltitude(Content.Body(Kerbin), KerbinFacts));
    }

    [Theory]
    [InlineData(Contact.Landed, 0, ScienceSituation.SrfLanded)]
    [InlineData(Contact.Landed, 1e6, ScienceSituation.SrfLanded)]
    [InlineData(Contact.Splashed, 0, ScienceSituation.SrfSplashed)]
    [InlineData(Contact.Splashed, 30_000, ScienceSituation.SrfSplashed)]
    public void ContactWinsOverAltitude(Contact contact, double altitude, ScienceSituation expected) =>
        Assert.Equal(expected, Classify(Landed(contact: contact) with { AltitudeMeters = altitude }));

    [Fact]
    public void LandedOnAirlessBody() => Assert.Equal(ScienceSituation.SrfLanded, Classify(Landed(MunFacts)));

    [Fact]
    public void BodyFactsAtmosphere()
    {
        Assert.True(KerbinFacts.HasAtmosphere);
        Assert.False(MunFacts.HasAtmosphere);
        Assert.False(new BodyFacts("x", 1, -1).HasAtmosphere);
    }

    // ---- Biomes --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(90, "NorthPolar")]
    [InlineData(66.50001, "NorthPolar")]
    [InlineData(66.5, "NorthMid")]
    [InlineData(23.50001, "NorthMid")]
    [InlineData(23.5, "Tropics")]
    [InlineData(0, "Tropics")]
    [InlineData(-23.5, "Tropics")]
    [InlineData(-23.50001, "SouthMid")]
    [InlineData(-66.5, "SouthMid")]
    [InlineData(-66.50001, "SouthPolar")]
    [InlineData(-90, "SouthPolar")]
    public void BiomeBands(double latitude, string biome) => Assert.Equal(biome, Situations.Biome(latitude));

    [Fact]
    public void EveryBiomeHasATitle()
    {
        Assert.Equal(5, Situations.Biomes.Count);
        foreach (string biome in Situations.Biomes) Assert.NotEqual(biome, Situations.BiomeTitle(biome));
        Assert.Equal("Elsewhere", Situations.BiomeTitle("Elsewhere"));
    }

    // ---- Merged situations and rules -----------------------------------------------------------------------

    [Theory]
    [InlineData(ScienceSituation.Surface, ScienceSituation.SrfLanded, true)]
    [InlineData(ScienceSituation.Surface, ScienceSituation.SrfSplashed, true)]
    [InlineData(ScienceSituation.Surface, ScienceSituation.FlyingLow, false)]
    [InlineData(ScienceSituation.Flying, ScienceSituation.FlyingLow, true)]
    [InlineData(ScienceSituation.Flying, ScienceSituation.FlyingHigh, true)]
    [InlineData(ScienceSituation.Flying, ScienceSituation.InSpaceLow, false)]
    [InlineData(ScienceSituation.Space, ScienceSituation.InSpaceLow, true)]
    [InlineData(ScienceSituation.Space, ScienceSituation.InSpaceHigh, true)]
    [InlineData(ScienceSituation.Space, ScienceSituation.SrfLanded, false)]
    [InlineData(ScienceSituation.BodyGlobal, ScienceSituation.SrfSplashed, true)]
    [InlineData(ScienceSituation.BodyGlobal, ScienceSituation.InSpaceHigh, true)]
    [InlineData(ScienceSituation.InSpaceLow, ScienceSituation.InSpaceLow, true)]
    [InlineData(ScienceSituation.InSpaceLow, ScienceSituation.InSpaceHigh, false)]
    public void MergedSituationsCoverTheirMembers(ScienceSituation rule, ScienceSituation actual, bool covers) =>
        Assert.Equal(covers, rule.Covers(actual));

    [Theory]
    [InlineData(ScienceSituation.Surface, ScienceSituation.SrfLanded, true)]
    [InlineData(ScienceSituation.Surface, ScienceSituation.Flying, false)]
    [InlineData(ScienceSituation.Space, ScienceSituation.InSpaceHigh, true)]
    [InlineData(ScienceSituation.BodyGlobal, ScienceSituation.FlyingLow, true)]
    [InlineData(ScienceSituation.FlyingLow, ScienceSituation.FlyingHigh, false)]
    [InlineData(ScienceSituation.Flying, ScienceSituation.Space, false)]
    public void OverlapsIsSymmetric(ScienceSituation a, ScienceSituation b, bool overlaps)
    {
        Assert.Equal(overlaps, a.Overlaps(b));
        Assert.Equal(overlaps, b.Overlaps(a));
    }

    [Theory]
    [InlineData("FlyingLow", ScienceSituation.FlyingLow, false)]
    [InlineData("FlyingLow@Biomes", ScienceSituation.FlyingLow, true)]
    [InlineData("Surface@Biomes", ScienceSituation.Surface, true)]
    [InlineData("BodyGlobal", ScienceSituation.BodyGlobal, false)]
    public void SituationRuleParses(string text, ScienceSituation situation, bool byBiome)
    {
        Assert.True(SituationRule.TryParse(text, out var rule));
        Assert.Equal(new SituationRule(situation, byBiome), rule);
        Assert.Equal(rule, SituationRule.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("@Biomes")]
    [InlineData("flyinglow")]
    [InlineData("FlyingLow@biomes")]
    [InlineData("FlyingLow@Biomes@Biomes")]
    [InlineData("2")]
    [InlineData("SrfLanded,SrfSplashed")]
    [InlineData(" Space")]
    public void SituationRuleRejectsMalformed(string? text)
    {
        Assert.False(SituationRule.TryParse(text, out _));
        if (text is not null) Assert.Throws<FormatException>(() => SituationRule.Parse(text));
    }

    [Fact]
    public void EverySituationHasATitle()
    {
        var titles = Enum.GetValues<ScienceSituation>().Select(s => s.Title()).ToArray();
        Assert.Equal(titles.Length, titles.Distinct().Count());
    }

    // ---- Subjects ------------------------------------------------------------------------------------------

    [Fact]
    public void BiomeRuleAddsLatitudeBand()
    {
        Assert.Equal(Subject("temp", Kerbin, ScienceSituation.SrfLanded, "Tropics"), SubjectFor("temp", Landed()));
        Assert.Equal(Subject("temp", Kerbin, ScienceSituation.SrfLanded, "NorthPolar"), SubjectFor("temp", Landed(latitude: 80)));
        Assert.Equal(Subject("temp", Kerbin, ScienceSituation.FlyingLow, "SouthMid"), SubjectFor("temp", Flying(1_000, latitude: -40)));
    }

    [Fact]
    public void NonBiomeRuleHasEmptyBiome()
    {
        Assert.Equal(TempLow, SubjectFor("temp", InOrbit(latitude: 80)));
        Assert.Equal(TempHigh, SubjectFor("temp", InOrbit(altitude: 300_000)));
    }

    [Fact]
    public void UnlistedSituationIsWrongSituation()
    {
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("temp", Flying(20_000)));
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("temp", Splashed()));
    }

    [Fact]
    public void MergedRuleProducesMergedSubject()
    {
        Assert.Equal(MagSpace, SubjectFor("mag", InOrbit()));
        Assert.Equal(MagSpace, SubjectFor("mag", InOrbit(altitude: 1e7)));
        Assert.Equal(Subject("mag", Kerbin, ScienceSituation.Surface, "Tropics"), SubjectFor("mag", Landed()));
        Assert.Equal(Subject("mag", Kerbin, ScienceSituation.Surface, "Tropics"), SubjectFor("mag", Splashed()));
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("mag", Flying(1_000)));
    }

    [Fact]
    public void BodyGlobalMatchesEverywhere()
    {
        Assert.Equal(GooKerbin, SubjectFor("goo", Landed()));
        Assert.Equal(GooKerbin, SubjectFor("goo", Flying(30_000)));
        Assert.Equal(GooKerbin, SubjectFor("goo", InOrbit(altitude: 1e8)));
        Assert.Equal(GooSun, SubjectFor("goo", InOrbit(body: SunFacts)));
    }

    [Fact]
    public void AtmosphericFilterRefusesAirlessBodies()
    {
        Assert.Equal(BaroLanded, SubjectFor("baro", Landed()));
        Assert.Equal(Subject("baro", Duna, ScienceSituation.Flying, "Tropics"), SubjectFor("baro", Flying(1_000, DunaFacts)));
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("baro", Landed(MunFacts)));
    }

    [Fact]
    public void NotStarFilterRefusesStars()
    {
        Assert.Equal(Subject("mag", Mun, ScienceSituation.Space), SubjectFor("mag", InOrbit(body: MunFacts)));
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("mag", InOrbit(body: SunFacts)));
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("imaging", InOrbit(body: SunFacts)));
    }

    [Fact]
    public void AnyFilterWorksAtStars() =>
        Assert.Equal(Subject("temp", Sun, ScienceSituation.InSpaceLow), SubjectFor("temp", InOrbit(body: SunFacts)));

    [Theory]
    [InlineData(80, true)]
    [InlineData(90, true)]
    [InlineData(100, true)]
    [InlineData(79.999, false)]
    [InlineData(100.001, false)]
    [InlineData(0, false)]
    [InlineData(180, false)]
    public void InclinationRangeIsInclusive(double inclination, bool allowed)
    {
        var conditions = InOrbit(inclination: inclination);
        if (allowed) Assert.Equal(Subject("polar", Kerbin, ScienceSituation.InSpaceLow), SubjectFor("polar", conditions));
        else Assert.Equal(CollectionStatus.Requirement, Obstacle("polar", conditions));
    }

    [Theory]
    [InlineData(Contact.Landed, 0)]
    [InlineData(Contact.Landed, 45)]
    public void InclinationIgnoredWhenLanded(Contact contact, double inclination) =>
        Assert.Equal(Subject("polar", Kerbin, ScienceSituation.SrfLanded),
            SubjectFor("polar", Landed(contact: contact) with { InclinationDegrees = inclination }));

    [Fact]
    public void WrongSituationTakesPrecedenceOverRequirement() =>
        Assert.Equal(CollectionStatus.WrongSituation, Obstacle("polar", InOrbit(altitude: 300_000, inclination: 0)));

    [Fact]
    public void OneSidedInclinationLimit()
    {
        var content = new CampaignContent(Data() with
        {
            Experiments = [.. Data().Experiments.Select(e => e.Id == "polar" ? e with { MaxInclination = null } : e)]
        });
        var polar = content.Experiment("polar");
        Assert.NotNull(content.SubjectFor(polar, InOrbit(inclination: 170), out _));
        Assert.Null(content.SubjectFor(polar, InOrbit(inclination: 10), out var obstacle));
        Assert.Equal(CollectionStatus.Requirement, obstacle);
    }

    // ---- Value ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("temp", Kerbin, ScienceSituation.InSpaceLow, 10)]
    [InlineData("temp", Kerbin, ScienceSituation.InSpaceHigh, 15)]
    [InlineData("temp", Mun, ScienceSituation.InSpaceLow, 30)]
    [InlineData("temp", Mun, ScienceSituation.InSpaceHigh, 20)]
    [InlineData("temp", Mun, ScienceSituation.SrfLanded, 40)]
    [InlineData("temp", Duna, ScienceSituation.SrfLanded, 20)]
    [InlineData("temp", Duna, ScienceSituation.FlyingLow, 40)]
    [InlineData("temp", Duna, ScienceSituation.InSpaceHigh, 70)]
    [InlineData("baro", Duna, ScienceSituation.SrfSplashed, 15)]
    [InlineData("baro", Duna, ScienceSituation.FlyingHigh, 25)]
    [InlineData("mag", Mun, ScienceSituation.Surface, 80)]
    [InlineData("mag", Mun, ScienceSituation.Space, 60)]
    [InlineData("mag", Duna, ScienceSituation.Flying, 100)]
    [InlineData("rad", Sun, ScienceSituation.Space, 30)]
    [InlineData("rad", Sun, ScienceSituation.InSpaceLow, 60)]
    [InlineData("goo", Sun, ScienceSituation.BodyGlobal, 75)]
    [InlineData("goo", Mun, ScienceSituation.BodyGlobal, 45)]
    public void SubjectValueIsExperimentValueTimesBodyMultiplier(string experiment, string body, ScienceSituation situation, double value) =>
        Assert.Equal(value, Content.SubjectValue(Subject(experiment, body, situation)), 12);

    [Fact]
    public void StarSpaceUsesHighColumnOthersUseLow()
    {
        Assert.Equal(5, Content.Multiplier(Sun, ScienceSituation.Space));
        Assert.Equal(5, Content.Multiplier(Sun, ScienceSituation.BodyGlobal));
        Assert.Equal(3, Content.Multiplier(Mun, ScienceSituation.Space));
        Assert.Equal(6, Content.Multiplier(Duna, ScienceSituation.BodyGlobal));
    }

    [Fact]
    public void BiomeDoesNotChangeValue() =>
        Assert.Equal(Content.SubjectValue(Subject("temp", Kerbin, ScienceSituation.SrfLanded, "NorthPolar")),
            Content.SubjectValue(TempLanded));

    // ---- Validity ------------------------------------------------------------------------------------------

    [Fact]
    public void ValidSubjectsMatchARule()
    {
        Assert.True(Content.IsValidSubject(TempLow));
        Assert.True(Content.IsValidSubject(TempLanded));
        Assert.True(Content.IsValidSubject(Subject("temp", "AnyBody", ScienceSituation.InSpaceHigh)));
        Assert.True(Content.IsValidSubject(MagSpace));
    }

    [Theory]
    [InlineData("ghost", Kerbin, ScienceSituation.InSpaceLow, "")]
    [InlineData("temp", "", ScienceSituation.InSpaceLow, "")]
    [InlineData("temp", Kerbin, ScienceSituation.FlyingHigh, "")]
    [InlineData("temp", Kerbin, ScienceSituation.Space, "")]
    [InlineData("temp", Kerbin, ScienceSituation.SrfLanded, "")]
    [InlineData("temp", Kerbin, ScienceSituation.SrfLanded, "Highlands")]
    [InlineData("temp", Kerbin, ScienceSituation.InSpaceLow, "Tropics")]
    [InlineData("mag", Kerbin, ScienceSituation.InSpaceLow, "")]
    public void InvalidSubjectsRejected(string experiment, string body, ScienceSituation situation, string biome) =>
        Assert.False(Content.IsValidSubject(Subject(experiment, body, situation, biome)));
}
