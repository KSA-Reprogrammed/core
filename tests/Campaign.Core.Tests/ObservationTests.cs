using Campaign.Core.Observation;

namespace Campaign.Core.Tests;

public class ObservationTests
{
    private const string Body = "Kerbin";
    private static readonly ScanBody Kerbin = new(600_000, 600_000, 84_159_286 - 600_000);
    // SCANsat's RADAR (scansat-radar-seasat-1) and its multispectral camera (msi), as their configs have them.
    private static readonly ScannerDefinition Radar = new(1, 3.5, 50_000, 500_000, 100_000, false, 1);
    private static readonly ScannerDefinition Camera = new(140, 4, 100_000, 750_000, 500_000, true, 1.5);

    [Fact]
    public void ACapTeachesTheCellsUnderItAndNothingElse()
    {
        var k = new Knowledge();
        Assert.True(k.Cover(Body, DataKind.Biome, new(10, 20, 3)) > 0);
        Assert.True(k.Known(Body, DataKind.Biome, 10, 20));
        Assert.True(k.Known(Body, DataKind.Biome, 12, 21));
        Assert.False(k.Known(Body, DataKind.AltimetryLo, 10, 20));
        Assert.False(k.Known(Body, DataKind.Biome, 10, 30));
        Assert.False(k.Known(Body, DataKind.Biome, -10, 20));
        // A cap of 3.5 degrees (3 + the half-cell margin) holds about pi r^2 of the sphere's 41253 square degrees.
        Assert.InRange(k.Coverage(Body, DataKind.Biome), 30.0 / 41253, 50.0 / 41253);
        Assert.Equal(0, k.Cover(Body, DataKind.Biome, new(10, 20, 3)));
    }

    [Fact]
    public void CapsWrapAroundTheDateLineAndOverThePoles()
    {
        var k = new Knowledge();
        k.Cover(Body, DataKind.AltimetryLo, new(0, 179, 2));
        Assert.True(k.Known(Body, DataKind.AltimetryLo, 0, -179.5));
        k.Cover(Body, DataKind.AltimetryLo, new(88, 0, 4));
        Assert.True(k.Known(Body, DataKind.AltimetryLo, 89.5, 180));
        Assert.True(k.Known(Body, DataKind.AltimetryLo, 87, 120));
    }

    [Fact]
    public void LightLimitsCoverToTheDaySide()
    {
        var k = new Knowledge();
        // The sun stands over longitude 90: a cap at 0 is half lit, one at -90 is all in the dark.
        k.Cover(Body, DataKind.VisualLo, new(0, 0, 10), new Cap(0, 90, 90));
        Assert.True(k.Known(Body, DataKind.VisualLo, 0, 5));
        Assert.False(k.Known(Body, DataKind.VisualLo, 0, -5));
        Assert.Equal(0, k.Cover(Body, DataKind.VisualLo, new(0, -90, 10), new Cap(0, 90, 90)));
    }

    [Fact]
    public void FillKnowsEverythingAndSavesRoundTrip()
    {
        var k = new Knowledge();
        k.Fill(Body, DataKind.ResourceHi);
        k.Cover("Mun", DataKind.Anomaly | DataKind.AltimetryHi, new(-30, 100, 6));
        Assert.Equal(1, k.Coverage(Body, DataKind.ResourceHi), 9);

        var back = Knowledge.Decode(k.Encode());
        Assert.Equal(1, back.Coverage(Body, DataKind.ResourceHi), 9);
        Assert.Equal(k.Coverage("Mun", DataKind.Anomaly), back.Coverage("Mun", DataKind.Anomaly), 12);
        Assert.True(back.Known("Mun", DataKind.AltimetryHi, -30, 100));
        Assert.Null(new Knowledge().Encode());
        Assert.Throws<SaveException>(() => Knowledge.Decode(new Dictionary<string, string> { ["x"] = "bm90IGEgZ3JpZA==" }));
    }

    [Fact]
    public void ReachFollowsScansatsRules()
    {
        Assert.Null(ScanRules.Radius(Radar, 40_000, Kerbin));
        Assert.Null(ScanRules.Radius(Radar, 600_000, Kerbin));
        Assert.Equal(3.5, ScanRules.Radius(Radar, 200_000, Kerbin)!.Value, 9);
        Assert.Equal(3.5 * 0.6, ScanRules.Radius(Radar, 60_000, Kerbin)!.Value, 9);
        // The Mun is a third of Kerbin's radius: swaths there are sqrt(3) wider.
        var mun = new ScanBody(200_000, 600_000, 2_429_559 - 200_000);
        Assert.Equal(3.5 * Math.Sqrt(3), ScanRules.Radius(Radar, 200_000, mun)!.Value, 9);
        Assert.Equal(ScanRules.MostFov, ScanRules.Radius(Radar with { FovDeg = 30 }, 200_000, Kerbin)!.Value);
    }

    /// <summary>A circular polar orbit of 300 km over a body turning once in 6 hours: lat/lon of the point below.</summary>
    private static Subpoint Polar(double t)
    {
        const double period = 2700, day = 21_600;
        double u = 2 * Math.PI * t / period;
        double lat = Math.Asin(Math.Sin(u)) * 180 / Math.PI;
        double lon = (Math.Cos(u) >= 0 ? 0 : 180) - 360 * t / day;
        return new(lat, Knowledge.Wrap(lon), 300_000, 0, Knowledge.Wrap(-360 * t / day + 30));
    }

    [Fact]
    public void HowTimeIsCutNeverChangesWhatIsLearnt()
    {
        ScannerDefinition[] sensors = [Radar, Camera];
        double step = ScanRules.Step(3.5, 2 * Math.PI / 2700, 0, 2 * Math.PI / 21_600);
        const double end = 50_000;

        var whole = new Knowledge();
        new ScanTrack(0, step, 2700, 0).Advance(whole, Body, sensors, Kerbin, end, Polar, int.MaxValue);

        var cut = new Knowledge();
        var track = new ScanTrack(0, step, 2700, 0);
        var random = new Random(7);
        for (double t = 0; track.Cursor < end;)
        {
            t = Math.Min(end, t + random.NextDouble() * 900);
            track.Advance(cut, Body, sensors, Kerbin, t, Polar, random.Next(1, 40));
        }

        foreach (var kind in new[] { DataKind.AltimetryLo, DataKind.VisualLo, DataKind.Biome })
            Assert.Equal(whole.Coverage(Body, kind), cut.Coverage(Body, kind), 12);
        Assert.True(whole.Coverage(Body, DataKind.AltimetryLo) > 0.25);
        // Light-bound kinds learn less than radar over the same track.
        Assert.True(whole.Coverage(Body, DataKind.VisualLo) < whole.Coverage(Body, DataKind.AltimetryLo));
    }

    [Fact]
    public void AnOrbitThatTeachesNothingMoreGoesIdle()
    {
        var k = new Knowledge();
        k.Fill(Body, DataKind.AltimetryLo);
        double step = ScanRules.Step(3.5, 2 * Math.PI / 2700, 0, 2 * Math.PI / 21_600);
        var track = new ScanTrack(0, step, 2700, 3);
        int used = track.Advance(k, Body, [Radar], Kerbin, 1e7, Polar, int.MaxValue);
        Assert.True(track.Idle);
        Assert.True(used < 5 * 2700 / step);
        Assert.True(track.Cursor >= 1e7);
    }

    [Fact]
    public void PendingDataIsCoverageLessWhatWasEverKept()
    {
        var content = new CampaignContent(Fixtures.Data() with
        {
            Experiments = [.. Fixtures.Data().Experiments, new ExperimentDefinition("scanLo", "Altimetry", 10, 150, 1, 1, ["InSpaceHigh"])]
        });
        var state = CampaignState.New(content, CampaignMode.Campaign, 0);
        var subject = new SubjectId("scanLo", Fixtures.Kerbin, ScienceSituation.InSpaceHigh, "");
        Assert.Equal(75, ScanRules.Pending(content, state, subject, 0.5, 0), 9);
        Assert.Equal(25, ScanRules.Pending(content, state, subject, 0.5, 50), 9);
        Assert.Equal(0, ScanRules.Pending(content, state, subject, 0.2, 50), 9);
    }
}
