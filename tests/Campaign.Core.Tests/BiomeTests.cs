using System.IO.Compression;
using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Biome maps (KSP's layout), the file format, and what a body's map does to subjects.</summary>
public class BiomeTests
{
    /// <summary>
    /// Four columns of 90 degrees, running west from longitude 90 as KSP's maps do, two rows: A-D in the north,
    /// E-H in the south. A covers longitude 0..90, B -90..0, C -180..-90, D 90..180.
    /// </summary>
    private static BiomeMap Quadrants() => new(["A", "B", "C", "D", "E", "F", "G", "H"], 4, 2, [0, 1, 2, 3, 4, 5, 6, 7]);

    private static CampaignContent WithMaps(params (string Body, BiomeMap Map)[] maps) =>
        Content.WithBiomeMaps(maps.ToDictionary(m => m.Body, m => m.Map));

    private static readonly BiomeMap KerbinMap =
        new(["Shores", "Water", "Northern Ice Shelf"], 2, 2, [2, 2, 0, 1]);

    // ---- The map -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(45, 45, "A")]
    [InlineData(45, -45, "B")]
    [InlineData(45, -135, "C")]
    [InlineData(45, 135, "D")]
    [InlineData(-45, 45, "E")]
    [InlineData(-45, -45, "F")]
    [InlineData(-45, -135, "G")]
    [InlineData(-45, 135, "H")]
    public void MapFollowsKspsLayout(double latitude, double longitude, string biome) =>
        Assert.Equal(biome, Quadrants().At(latitude, longitude));

    [Theory]
    [InlineData(45, 180, 45, -180)]
    [InlineData(45, 179.999, 45, -180.001)]
    [InlineData(45, 225, 45, -135)]
    [InlineData(45, -225, 45, 135)]
    [InlineData(-45, 540, -45, 180)]
    public void LongitudeWraps(double latitude, double longitude, double sameLatitude, double sameLongitude) =>
        Assert.Equal(Quadrants().At(sameLatitude, sameLongitude), Quadrants().At(latitude, longitude));

    [Fact]
    public void PolesAreTheEdgeRows()
    {
        var map = Quadrants();
        Assert.Equal("A", map.At(90, 45));
        Assert.Equal("E", map.At(-90, 45));
        Assert.Equal("A", map.At(100, 45));
        Assert.Equal("H", map.At(-100, 135));
    }

    [Fact]
    public void SingleBiomeMapAnswersEverywhere()
    {
        var map = BiomeMap.Single();
        Assert.Equal([""], map.Names);
        Assert.All([(0.0, 0.0), (90.0, 10.0), (-90.0, -170.0), (33.3, 359.0)], p => Assert.Equal("", map.At(p.Item1, p.Item2)));
    }

    [Fact]
    public void RejectsCellsThatDoNotFit()
    {
        Assert.Throws<ArgumentException>(() => new BiomeMap(["A"], 2, 2, [0, 0, 0]));
        Assert.Throws<ArgumentException>(() => new BiomeMap(["A"], 1, 1, [1]));
        Assert.Throws<ArgumentException>(() => new BiomeMap([], 1, 1, [0]));
    }

    // ---- The file ------------------------------------------------------------------------------------------

    [Fact]
    public void FileRoundTrips()
    {
        var original = Quadrants();
        var loaded = BiomeMap.Load(original.Names, original.ToFile());
        Assert.Equal((4, 2), (loaded.Width, loaded.Height));
        foreach (double latitude in new[] { 80.0, -80.0 })
            for (double longitude = -180; longitude < 180; longitude += 30)
                Assert.Equal(original.At(latitude, longitude), loaded.At(latitude, longitude));
    }

    [Fact]
    public void LoadReadsTheDocumentedLayout()
    {
        var file = new MemoryStream();
        file.Write("KBIO"u8);
        file.Write(BitConverter.GetBytes(2));
        file.Write(BitConverter.GetBytes(1));
        using (var zlib = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write([1, 0]);
        var map = BiomeMap.Load(["Shores", "Water"], file.ToArray());
        Assert.Equal("Water", map.At(0, 45));    // column 0 is longitude 90..-90
        Assert.Equal("Shores", map.At(0, 180));
    }

    [Fact]
    public void LoadRefusesWhatIsNotAMap()
    {
        Assert.Throws<InvalidDataException>(() => BiomeMap.Load(["A"], "nope"u8.ToArray()));
        byte[] file = Quadrants().ToFile();
        Assert.Throws<InvalidDataException>(() => BiomeMap.Load(["A", "B"], file));                      // cells name biomes it lacks
        Assert.ThrowsAny<Exception>(() => BiomeMap.Load(Quadrants().Names, file[..^8])); // cut short
    }

    // ---- Subjects ------------------------------------------------------------------------------------------

    [Fact]
    public void BodyWithAMapYieldsItsBiomeAndValidatesOnlyItsNames()
    {
        var content = WithMaps((Kerbin, KerbinMap));
        var temp = content.Experiment("temp");
        var north = content.SubjectFor(temp, Landed(latitude: 45) with { LongitudeDegrees = 0 }, out _);
        var south = content.SubjectFor(temp, Landed(latitude: -45) with { LongitudeDegrees = 0 }, out _);
        Assert.Equal("Northern Ice Shelf", north!.Value.Biome);
        Assert.Equal("Shores", south!.Value.Biome);
        Assert.Equal(["Shores", "Water", "Northern Ice Shelf"], content.BiomesOf(Kerbin));
        Assert.True(content.IsValidSubject(north.Value));
        Assert.True(content.IsValidSubject(Subject("temp", Kerbin, ScienceSituation.SrfLanded, "Water")));
        Assert.False(content.IsValidSubject(Subject("temp", Kerbin, ScienceSituation.SrfLanded, "Tropics")));
        Assert.False(content.IsValidSubject(Subject("temp", Kerbin, ScienceSituation.SrfLanded)));
    }

    [Fact]
    public void BodyWithoutBiomesHasOneEmptyBiomeThatBiomeExperimentsAccept()
    {
        var content = WithMaps(("Jool", BiomeMap.Single()));
        var joolFacts = new BodyFacts("Jool", 6_000_000, 200_000);
        var subject = content.SubjectFor(content.Experiment("temp"), Landed(joolFacts, latitude: 60) with { LongitudeDegrees = 100 }, out _);
        Assert.Equal("", subject!.Value.Biome);
        Assert.Equal([""], content.BiomesOf("Jool"));
        Assert.True(content.IsValidSubject(subject.Value));
        Assert.False(content.IsValidSubject(subject.Value with { Biome = "Tropics" }));
        Assert.Equal(subject, content.SubjectFor(content.Experiment("temp"), Landed(joolFacts, latitude: -60), out _));
    }

    [Fact]
    public void BodyWithoutAMapKeepsTheLatitudeBands()
    {
        var content = WithMaps((Kerbin, KerbinMap));
        var munSubject = content.SubjectFor(content.Experiment("temp"), Landed(MunFacts, latitude: 45), out _);
        Assert.Equal("NorthMid", munSubject!.Value.Biome);
        Assert.Equal(Situations.Biomes, content.BiomesOf(Mun));
        Assert.Equal("SouthPolar", content.BiomeAt(Mun, -80, 10));
        Assert.True(content.IsValidSubject(munSubject.Value));
    }

    [Fact]
    public void MapsSurviveAChangeOfHome()
    {
        var content = WithMaps((Kerbin, KerbinMap)).ForHome(Mun);
        Assert.Equal(Mun, content.HomeBody);
        Assert.Equal("Shores", content.BiomeAt(Kerbin, -45, 0));
    }

    [Fact]
    public void BiomeNameWithSpacesSurvivesTheSaveKey()
    {
        var subject = Subject("temp", Kerbin, ScienceSituation.SrfLanded, "Northern Ice Shelf");
        Assert.Equal(subject, SubjectId.Parse(subject.ToString()));
        Assert.DoesNotContain(' ', subject.ToString());
    }
}
