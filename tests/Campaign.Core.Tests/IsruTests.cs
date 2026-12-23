using System.Collections.Immutable;
using Campaign.Core;
using Campaign.Core.Resources;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public sealed class IsruTests
{
    private static readonly Distribution[] OreRules =
    [
        new("Ore", ResourceKind.Planetary, "", "", 100, 1, 15, 50, 3),
        new("Ore", ResourceKind.Planetary, "Sun", "", 0, 0, 0, 0, 0),
        new("Water", ResourceKind.Planetary, "", "", 0, 0, 0, 0, 0),
        new("Water", ResourceKind.Planetary, Mun, "Poles", 100, 1, 2, 240, 120),
    ];

    private static ResourceMap Map(int seed = 12345) => new(OreRules, (_, lat, _) => lat > 60 ? "Poles" : "Midlands", seed);

    [Fact]
    public void AbundanceIsDeterministicAndInKspsRange()
    {
        var a = Map();
        var b = Map();
        for (double lat = -80; lat <= 80; lat += 7.3)
            for (double lon = -180; lon < 180; lon += 11.1)
            {
                double ore = a.Abundance(Kerbin, "Ore", lat, lon);
                Assert.Equal(ore, b.Abundance(Kerbin, "Ore", lat, lon));
                Assert.InRange(ore, 0, 0.15 + 0.5 / 100 * 1.1);
            }
    }

    [Fact]
    public void EachSaveHasItsOwnMap()
    {
        var a = Map(12345);
        var b = Map(54321);
        int differ = 0;
        for (double lat = -80; lat <= 80; lat += 20)
            for (double lon = -180; lon < 180; lon += 40)
                if (a.Abundance(Kerbin, "Ore", lat, lon) != b.Abundance(Kerbin, "Ore", lat, lon)) differ++;
        Assert.True(differ > 20);
    }

    [Fact]
    public void LocalVariationOnlyWhenAnalysed()
    {
        var map = Map();
        double estimate = map.Abundance(Kerbin, "Ore", 10, 20, estimate: true);
        Assert.Equal(estimate, map.Abundance(Kerbin, "Ore", 15, 40, estimate: true));  // Same biome: one value.
        Assert.NotEqual(map.Abundance(Kerbin, "Ore", 10, 20), map.Abundance(Kerbin, "Ore", 15, 40));
        Assert.InRange(estimate, 0.01 / 1.5 - 1e-9, 0.15 / 1.5);
    }

    [Fact]
    public void BodyAndBiomeRulesOverrideTheGlobalOne()
    {
        var map = Map();
        Assert.Equal(0, map.Abundance(Sun, "Ore", 0, 0));
        Assert.Equal(["Ore"], map.ResourcesOf(Kerbin));
        Assert.Empty(map.ResourcesOf(Sun));
        Assert.Equal(["Ore", "Water"], map.ResourcesOf(Mun));
        Assert.Equal(0, map.Abundance(Mun, "Water", 0, 0));
    }

    // A drill making 1 kg/s into a 5 kg tank, a converter taking 2 kg/s of it and making 1.5 kg/s of fuel into 100 kg of room.
    private static readonly IsruStep.Unit Drill = new(new Dictionary<string, double>(), new Dictionary<string, double> { ["Ore"] = 1 }, 1);
    private static readonly IsruStep.Unit Converter = new(new Dictionary<string, double> { ["Ore"] = 2 }, new Dictionary<string, double> { ["Fuel"] = 1.5 }, 1);

    private static (double Ore, double Fuel) Advance(double ore, double fuel, double seconds, int steps, double oreRoom = 5, double fuelRoom = 100)
    {
        double dt = seconds / steps;
        for (int i = 0; i < steps; i++)
        {
            var stores = new Dictionary<string, IsruStep.Store> { ["Ore"] = new(ore, oreRoom - ore), ["Fuel"] = new(fuel, fuelRoom - fuel) };
            var share = IsruStep.Run([Drill, Converter], stores, dt);
            ore += (share[0] * 1 - share[1] * 2) * dt;
            fuel += share[1] * 1.5 * dt;
        }
        return (ore, fuel);
    }

    [Fact]
    public void OneLongStepEqualsManyShortOnes()
    {
        // The converter outruns the drill: it runs at the drill's pace, the tank stays empty.
        var once = Advance(0, 0, 50, 1);
        var many = Advance(0, 0, 50, 5000);
        Assert.Equal(many.Ore, once.Ore, 6);
        Assert.Equal(many.Fuel, once.Fuel, 6);
        Assert.Equal(37.5, once.Fuel, 6);  // 50 kg of ore made and taken.
        // Starting with ore in the tank: drained first, then the drill's pace.
        Assert.Equal(Advance(4, 0, 20, 4000).Fuel, Advance(4, 0, 20, 1).Fuel, 6);
    }

    [Fact]
    public void FullStorageStopsWhatFeedsIt()
    {
        // Fuel room for 15 kg: the converter stops after 10 kg of ore; the drill then fills its tank and stops.
        var once = Advance(0, 0, 1000, 1, fuelRoom: 15);
        var many = Advance(0, 0, 1000, 10000, fuelRoom: 15);
        Assert.Equal(15, once.Fuel, 6);
        Assert.Equal(5, once.Ore, 6);
        Assert.Equal(many.Fuel, once.Fuel, 4);
        Assert.Equal(many.Ore, once.Ore, 4);
    }

    [Fact]
    public void NoStorageNoFlow()
    {
        var share = IsruStep.Run([Drill], new Dictionary<string, IsruStep.Store>(), 10);
        Assert.Equal(0, share[0]);
    }

    [Fact]
    public void SpecialistBonusIsKsps()
    {
        var engineer = new Specialist("Engineer", 0.05, 0.2);
        Assert.Equal(0.05, engineer.Bonus(-1), 9);
        Assert.Equal(0.25, engineer.Bonus(0), 9);
        Assert.Equal(1.25, engineer.Bonus(5), 9);
    }

    [Fact]
    public void RunningPartsAndAnalysedBiomesRoundTrip()
    {
        var state = NewState() with
        {
            Isru = (IsruState.Empty with { Seed = 777 }).SetRunning(KeyA, "Ksp_ISRU", 0, true).SetRunning(KeyA, "Ksp_ISRU", 3, true).Analyse(Mun, "East Crater")
        };
        var locations = Locations(state).Add(KeyA, new PartLocation("lander", 7));
        var decoded = SaveCodec.Decode(SaveCodec.Encode(new CampaignSave(Guid.NewGuid(), state, locations)), Content);
        Assert.True(decoded.State.Isru.IsRunning(KeyA, 0));
        Assert.False(decoded.State.Isru.IsRunning(KeyA, 1));
        Assert.True(decoded.State.Isru.IsRunning(KeyA, 3));
        Assert.True(decoded.State.Isru.IsAnalysed(Mun, "East Crater"));
        Assert.Equal(777, decoded.State.Isru.Seed);
        Assert.Equal(new PartLocation("lander", 7), decoded.Locations[KeyA]);
        // Stopping the last unit forgets the part.
        Assert.Empty(state.Isru.SetRunning(KeyA, "Ksp_ISRU", 0, false).SetRunning(KeyA, "Ksp_ISRU", 3, false).Parts);
    }
}
