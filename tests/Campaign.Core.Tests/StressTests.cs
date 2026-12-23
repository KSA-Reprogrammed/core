using System.Collections.Immutable;
using Campaign.Core;
using Campaign.Core.Crew;
using Campaign.Core.Resources;

namespace Campaign.Core.Tests;

public sealed class StressTests
{
    private static string Shipped(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KSA-Reprogrammed.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir?.FullName ?? "", "content", "crew", file));
    }

    private static readonly StressSettings S = StressSettings.Load(Shipped("stress.json"));
    private static readonly Temper Plain = new(0.5, 0.5, 0);

    private static void Near(double expected, double actual, double tolerance) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected}, got {actual}");

    // A two-seat capsule of 4 m3, sealed, in orbit, linked home.
    private static Quarters Capsule(int crew = 2, bool linked = true, bool landed = false, double pressurized = 1, params string[] comforts) =>
        new(crew, 4, pressurized, landed, linked, comforts);

    [Fact]
    public void ShippedSettingsLoad()
    {
        Assert.Equal(4.63e-9, S.PerSecond);
        Assert.Equal((0.33, 0.66, 1.0), (S.Warning, S.Danger, S.Breakdown));
        Assert.Equal(0.15, S.BreakdownsPerYear);
        Assert.Empty(S.Problems());
        var p = ProcessSettings.Load(Shipped("processes.json"));
        Assert.Equal(1.67, p.CrewPerSeat);
        Assert.Equal([CrewProcess.Scrubber, CrewProcess.WaterRecycler], p.Processes.Select(x => x.Effect));
        Assert.Equal(3, p.Served(2, 3));
        Assert.Equal(2 * 1.67, p.Served(2, 4), 9);
    }

    [Fact]
    public void QuartersFollowKerbalism()
    {
        // 2 m3 a head is a tenth of the ideal 20: the floor. Not alone and linked home: 0.1 + 0.3 + 0.2.
        Assert.Equal(0.1, StressRules.LivingSpace(S, Capsule()), 9);
        Assert.Equal(0.6, StressRules.Comfort(S, Capsule()), 9);
        Assert.Equal(1 / (0.1 * 0.6), StressRules.Factor(S, Capsule()), 9);
        // Alone, out of touch: the base comfort only; unpressurized: ten times more.
        Assert.Equal(0.1, StressRules.Comfort(S, Capsule(crew: 1, linked: false)), 9);
        Assert.Equal(10 * StressRules.Factor(S, Capsule()), StressRules.Factor(S, Capsule(pressurized: 0.5)), 9);
        // Every comfort: capped at 1.
        Assert.Equal(1, StressRules.Comfort(S, Capsule(landed: true, comforts: ["exercise", "panorama", "plants"])), 9);
        Assert.Equal(["call-home", "firm-ground", "not-alone"], StressRules.ComfortsOf(Capsule(landed: true)));
    }

    [Fact]
    public void ExperienceAndTemperScaleTheRate()
    {
        double plain = StressRules.Rate(S, Capsule(), Plain);
        Near(plain / 1.5, StressRules.Rate(S, Capsule(), Plain with { Level = 5 }), 1e-20);
        Assert.InRange(StressRules.Individual(new(0.3, 0.1, 0)), -1, 1);
        Assert.NotEqual(StressRules.Individual(new(0.3, 0.1, 0)), StressRules.Individual(new(0.5, 0.8, 0)));
        Assert.Equal(StressRules.Individual(new(0.3, 0.1, 0)), StressRules.Individual(new(0.3, 0.1, 4)));
    }

    [Fact]
    public void FnvHashIsKerbalisms()
    {
        Assert.Equal(2166136261u, StressRules.Hash32(""));
        Assert.Equal(0xe40c292cu, StressRules.Hash32("a"));  // FNV-1a 32 of "a"
    }

    [Fact]
    public void OneLongStepIsManyShortOnes()
    {
        double rate = StressRules.Rate(S, Capsule(crew: 1, linked: false), Plain);  // about a breakdown every 2.6 Kerbin months
        var start = new StressState(0, 0, 0, 0);
        var happenedLong = new List<StressHappening>();
        var once = StressRules.Advance(S, start, rate, 0.5, "Ada Starling", 400 * 86400.0, happenedLong);
        var many = start;
        var happenedShort = new List<StressHappening>();
        for (int i = 1; i <= 4000; i++) many = StressRules.Advance(S, many, rate, 0.5, "Ada Starling", i * 400 * 86400.0 / 4000, happenedShort);
        Near(once.Level, many.Level, 1e-9);
        Near(once.Hazard, many.Hazard, 1e-9);
        Assert.Equal(once.Breakdowns, many.Breakdowns);
        Assert.Equal(happenedLong.Select(h => h.Kind), happenedShort.Select(h => h.Kind));
        for (int i = 0; i < happenedLong.Count; i++) Near(happenedLong[i].At, happenedShort[i].At, 1e-3);
        Assert.Contains(happenedLong, h => h.Kind == StressEvent.Breakdown);
    }

    [Fact]
    public void ThresholdsAndTheBreakdownComeInOrder()
    {
        var calm = S with { BreakdownsPerYear = 0 };  // no chance breakdowns: only the threshold one
        double rate = 1e-6;
        var happened = new List<StressHappening>();
        var after = StressRules.Advance(calm, new(0, 0, 0, 0), rate, 0.5, "Ben Starling", 1.2 / rate, happened);
        Assert.Equal([StressEvent.Warning, StressEvent.Danger, StressEvent.Breakdown, StressEvent.Danger], happened.Select(h => h.Kind));
        Near(0.33 / rate, happened[0].At, 1e-3);
        Near(1.0 / rate, happened[2].At, 1e-3);
        // Set back between warning and danger, then up again from there.
        Assert.Equal(0.495 + 0.2, after.Level, 9);
        Assert.Equal(1, after.Breakdowns);
        // The next stop is the danger level, then the breakdown.
        Near(0.26 / rate, StressRules.NextStop(calm, new(0.4, 0, 0, 0), rate, 0.5, "Ben Starling"), 1e-3);
        Near(0.3 / rate, StressRules.NextStop(calm, new(0.7, 0, 0, 0), rate, 0.5, "Ben Starling"), 1e-3);
    }

    [Fact]
    public void ChanceBreakdownsAreDrawnFromTheName()
    {
        // Held at the warning level, a crew member runs up hazard at the full yearly rate (times their stupidity).
        double scale = S.BreakdownsPerYear / S.YearSeconds * (0.5 * 0.6 + 0.4);
        Assert.Equal(scale, StressRules.Hazard(S, 0.33, 0.5), 15);
        Assert.Equal(scale / 2, StressRules.Hazard(S, 0.165, 0.5), 15);
        double draw = StressRules.Draw("Vera Starling", 0);
        Assert.Equal(draw, StressRules.Draw("Vera Starling", 0));
        Assert.NotEqual(draw, StressRules.Draw("Vera Starling", 1));
        var held = new StressState(0.5, 0, 0, 0);
        Near(draw / scale, StressRules.NextStop(S, held, 0, 0.5, "Vera Starling"), 1e-3);
        var happened = new List<StressHappening>();
        var after = StressRules.Advance(S, held, 0, 0.5, "Vera Starling", draw / scale + 1, happened);
        Assert.Equal([StressEvent.Breakdown], happened.Select(h => h.Kind));
        Assert.Equal(0.5 + 0.33 * 0.05, after.Level, 12);
        Near(scale, after.Hazard, 1e-15);
        // Below the warning level the hazard grows with the level: the closed form matches a fine sum.
        var rare = S with { BreakdownsPerYear = 1e-6 };  // no chance breakdown in the way
        double rate = 1e-8, sum = 0;
        for (int i = 0; i < 100000; i++) sum += StressRules.Hazard(rare, 0.1 + rate * (i + 0.5) * 300, 0.5) * 300;
        Near(1, StressRules.Advance(rare, new(0.1, 0, 0, 0), rate, 0.5, "Nobody", 3e7).Hazard / sum, 1e-5);
    }

    [Fact]
    public void LosingDataEmptiesTheDrivesAndCountsAReset()
    {
        var key = PartKey.New();
        var subject = new SubjectId("crewReport", "Kerbin", ScienceSituation.InSpaceLow, "");
        var state = Fixtures.NewState() with
        {
            Equipment = ImmutableSortedDictionary<PartKey, EquipmentState>.Empty.Add(key, new EquipmentState
            {
                PartId = "pod",
                Drive = ImmutableSortedDictionary<SubjectId, double>.Empty.Add(subject, 3)
            })
        };
        var after = StressRules.LoseData(state, [key]);
        Assert.Empty(after.Equipment[key].Drive);
        Assert.Equal(1, after.Equipment[key].DriveResets);
    }

    [Fact]
    public void StressSurvivesTheSaveAndADamagedOneIsRefused()
    {
        var stress = StressSave.Empty.Add("Ada Starling", new(0.4, 0.01, 1, 1234.5));
        var back = StressSave.Decode(StressSave.Encode(stress));
        Assert.Equal(stress["Ada Starling"], back["Ada Starling"]);
        Assert.Null(StressSave.Encode(StressSave.Empty));
        Assert.Empty(StressSave.Decode(null));
        var damaged = System.Text.Json.JsonDocument.Parse("""{ "Jeb": { "Level": -1, "Hazard": 0, "Breakdowns": 0, "At": 0 } }""").RootElement;
        Assert.Throws<SaveException>(() => StressSave.Decode(damaged));
    }
}
