using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>VesselSimulation.Step: instruments collecting data into drives (no link unless stated).</summary>
public class CollectionTests
{
    /// <summary>Thermometer (KeyA) writing into the capsule's 50 MB drive (KeyB).</summary>
    private static CampaignState SensorAndCapsule(bool enabled = true) =>
        NewState().With(KeyA, enabled ? Part("sensor", "temp") : Part("sensor")).With(KeyB, Part("capsule"));

    /// <summary>Thermometer (KeyA) writing into the probe's 5 MB drive (KeyB).</summary>
    private static CampaignState SensorAndProbe() => NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe"));

    [Fact]
    public void TenPoweredSecondsDrawExactly20JoulesAndYieldTenMb()
    {
        var battery = Unlimited();
        var result = Step(SensorAndCapsule(), OrbitBlocked, 10, battery);
        var sensor = result.Get(KeyA);

        Assert.Equal(20.0, battery.TotalSupplied);
        Assert.Equal(10.0, result.Get(KeyB).Stored(TempLow));
        Assert.Equal(10.0, sensor.CollectedMb);
        Assert.Equal(20.0, sensor.EnergyConsumedJoules);
        Assert.Equal(0, result.Get(KeyB).EnergyConsumedJoules);
        Assert.Equal(CollectionStatus.SubjectComplete, sensor.StatusOf("temp"));
        Assert.Empty(result.Deliveries);
    }

    [Fact]
    public void ShortStepIsRunning()
    {
        var result = Step(SensorAndCapsule(), OrbitBlocked, 4, Unlimited());
        Assert.Equal(4, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(CollectionStatus.Running, result.Get(KeyA).StatusOf("temp"));
    }

    [Fact]
    public void PartialSupplyYieldsProportionalDataThenNoPower()
    {
        var battery = new Battery(5);
        var state = SensorAndCapsule();
        var first = Step(state, OrbitBlocked, 10, battery);
        Assert.Equal(2.5, first.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(5, first.Get(KeyA).EnergyConsumedJoules, 12);
        Assert.Equal(CollectionStatus.Running, first.Get(KeyA).StatusOf("temp"));
        Assert.Equal(20, battery.Draws.Single().Requested, 9);

        state = CampaignRules.Commit(state, Content, first, 10);
        var second = Step(state, OrbitBlocked, 10, battery);
        Assert.Equal(CollectionStatus.NoPower, second.Get(KeyA).StatusOf("temp"));
        Assert.Equal(2.5, second.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(2.5, second.Get(KeyA).CollectedMb, 12);
    }

    [Fact]
    public void MeteredSupplyGivesProportionalData()
    {
        var power = new Metered(0.25);
        var result = Step(SensorAndCapsule(), OrbitBlocked, 8, power);
        Assert.Equal(2, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(4, result.Get(KeyA).EnergyConsumedJoules, 12);
        Assert.Equal(16, power.TotalRequested, 12);
    }

    [Fact]
    public void RestoredPowerResumesWithoutLosingProgress()
    {
        var battery = new Battery(5);
        var state = SensorAndCapsule();
        state = CampaignRules.Commit(state, Content, Step(state, OrbitBlocked, 10, battery), 10);
        state = CampaignRules.Commit(state, Content, Step(state, OrbitBlocked, 10, battery), 20);
        Assert.Equal(CollectionStatus.NoPower, state.Equipment[KeyA].StatusOf("temp"));

        battery.Recharge(1e6);
        var resumed = Step(state, OrbitBlocked, 100, battery);
        Assert.Equal(10, resumed.Get(KeyB).Stored(TempLow), 9);
        Assert.Equal(10, resumed.Get(KeyA).CollectedMb, 9);
        Assert.Equal(20, resumed.Get(KeyA).EnergyConsumedJoules, 9);
        Assert.Equal(CollectionStatus.SubjectComplete, resumed.Get(KeyA).StatusOf("temp"));
        Assert.Equal(15, battery.Draws[^1].Requested, 9);
    }

    [Fact]
    public void ZeroSupplyCreatesNoData()
    {
        var battery = Empty();
        var result = Step(SensorAndCapsule(), OrbitBlocked, 10, battery);
        Assert.Equal(CollectionStatus.NoPower, result.Get(KeyA).StatusOf("temp"));
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Equal(0, result.Get(KeyA).CollectedMb);
        Assert.Equal(0, result.Get(KeyA).EnergyConsumedJoules);
        Assert.Single(battery.Draws);
    }

    [Fact]
    public void HugeIntervalBoundedByDriveCapacity()
    {
        var battery = Unlimited();
        var result = Step(SensorAndProbe(), OrbitBlocked, 1e8, battery);
        Assert.Equal(5, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("temp"));
        Assert.Equal(10, battery.TotalRequested, 9);
    }

    [Fact]
    public void HugeIntervalBoundedBySubjectSize()
    {
        var battery = Unlimited();
        var result = Step(SensorAndCapsule(), OrbitBlocked, 1e8, battery);
        Assert.Equal(10, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyA).StatusOf("temp"));
        Assert.Equal(20, battery.TotalRequested, 9);
    }

    [Fact]
    public void FullDriveRequestsNothing()
    {
        var state = SensorAndProbe().With(KeyB, Part("probe").WithData(TempMunLow, 5));
        var battery = Unlimited();
        var result = Step(state, OrbitBlocked, 60, battery);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("temp"));
        Assert.Empty(battery.Draws);
        Assert.Equal(0, result.Get(KeyB).Stored(TempLow));
    }

    [Fact]
    public void NoDriveAndNoLinkIsDriveFull()
    {
        var battery = Unlimited();
        var result = Step(NewState().With(KeyA, Part("sensor", "temp")), OrbitBlocked, 10, battery);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("temp"));
        Assert.Empty(battery.Draws);
    }

    [Theory]
    [InlineData("flying high")]
    [InlineData("splashed")]
    [InlineData("star")]
    public void WrongSituationDrawsNothing(string where)
    {
        var conditions = where switch
        {
            "flying high" => Flying(20_000),
            "splashed" => Splashed(),
            _ => InOrbit(body: SunFacts)
        };
        var state = NewState().With(KeyA, Part("magboom", "mag")).With(KeyB, Part("capsule"));
        if (where != "star") state = SensorAndCapsule();
        var battery = Unlimited();
        var result = Step(state, conditions.NoLink(), 60, battery);
        Assert.Equal(CollectionStatus.WrongSituation, result.Get(KeyA).Instruments.Values.Single(i => i.Enabled).Status);
        Assert.Empty(battery.Draws);
        Assert.Empty(result.Get(KeyB).Drive);
    }

    [Fact]
    public void UnmetRequirementDrawsNothing()
    {
        var state = NewState().With(KeyA, Part("magboom", "polar")).With(KeyB, Part("capsule"));
        var battery = Unlimited();
        var result = Step(state, InOrbit(inclination: 30).NoLink(), 60, battery);
        Assert.Equal(CollectionStatus.Requirement, result.Get(KeyA).StatusOf("polar"));
        Assert.Empty(battery.Draws);

        var polar = Step(state, InOrbit(inclination: 90).NoLink(), 60, battery);
        Assert.Equal(4, polar.Get(KeyB).Stored(Subject("polar", Kerbin, ScienceSituation.InSpaceLow)), 12);
    }

    [Fact]
    public void MunIsASeparateSubject()
    {
        var state = SensorAndCapsule().With(KeyB, Part("capsule").WithData(TempLow, 10));
        var munOrbit = InOrbit(altitude: 50_000, body: MunFacts).NoLink();
        var result = Step(state, munOrbit, 1e6, Unlimited());
        Assert.Equal(10, result.Get(KeyB).Stored(TempMunLow), 12);

        state = SensorAndCapsule().WithCredit(TempLow, 10);
        Assert.Equal(10, Step(state, munOrbit, 1e6, Unlimited()).Get(KeyB).Stored(TempMunLow), 12);
    }

    [Fact]
    public void EachBiomeIsASeparateSubject()
    {
        var state = SensorAndCapsule().With(KeyB, Part("capsule").WithData(TempLanded, 10));
        var result = Step(state, Landed(latitude: 45).NoLink(), 1e6, Unlimited());
        Assert.Equal(10, result.Get(KeyB).Stored(Subject("temp", Kerbin, ScienceSituation.SrfLanded, "NorthMid")), 12);
        Assert.Equal(10, result.Get(KeyB).Stored(TempLanded), 12);
    }

    [Fact]
    public void DisabledInstrumentIsStoppedAndDrawsNothing()
    {
        var battery = Unlimited();
        var result = Step(SensorAndCapsule(enabled: false), OrbitBlocked, 60, battery);
        Assert.Equal(CollectionStatus.Stopped, result.Get(KeyA).StatusOf("temp"));
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void ZeroSecondsReturnsInputUnchanged()
    {
        var state = SensorAndCapsule().With(KeyB, Part("capsule").WithData(TempMunLow, 2)).With(KeyC, Part("antenna"));
        var battery = Unlimited();
        var result = VesselSimulation.Step(Content, state, state.Equipment, Orbit, 0, battery);
        Assert.Equal(state.Equipment.ToArray(), result.Equipment.ToArray());
        Assert.Empty(result.Deliveries);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void EmptyVesselIsNoOp()
    {
        var result = VesselSimulation.Step(Content, NewState(), [], Orbit, 60, Unlimited());
        Assert.Empty(result.Equipment);
        Assert.Empty(result.Deliveries);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidSecondsThrow(double seconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Step(SensorAndCapsule(), OrbitBlocked, seconds, Unlimited()));

    [Fact]
    public void OverSupplyFinishesExactlyAtCapAndAccountsAllEnergy()
    {
        var power = new OverSupply(1e-4);
        var result = Step(SensorAndCapsule(), OrbitBlocked, 10, power);
        Assert.Equal(10.0, result.Get(KeyB).Stored(TempLow));
        Assert.Equal(10.0, result.Get(KeyA).CollectedMb);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyA).StatusOf("temp"));
        Assert.Equal(power.TotalSupplied, result.Get(KeyA).EnergyConsumedJoules);
        Assert.Equal(20 + 1e-4, result.Get(KeyA).EnergyConsumedJoules, 9);
    }

    [Fact]
    public void OverSupplyAcrossManySteps()
    {
        var power = new OverSupply(1e-7);
        var (state, _) = Advance(SensorAndCapsule(), OrbitBlocked, 20, 200, power);
        Assert.True(state.Equipment[KeyB].Stored(TempLow) <= 10 + 1e-9);
        Assert.Equal(10, state.Equipment[KeyB].Stored(TempLow), 9);
        Assert.Equal(power.TotalSupplied, state.Equipment[KeyA].EnergyConsumedJoules, 9);
    }

    [Fact]
    public void ManySmallStepsMatchOneLargeStep()
    {
        var one = Step(SensorAndCapsule(), OrbitBlocked, 8, Unlimited());
        var battery = Unlimited();
        var (state, _) = Advance(SensorAndCapsule(), OrbitBlocked, 8, 480, battery);

        Assert.Equal(one.Get(KeyB).Stored(TempLow), state.Equipment[KeyB].Stored(TempLow), 1e-6);
        Assert.Equal(one.Get(KeyA).CollectedMb, state.Equipment[KeyA].CollectedMb, 1e-6);
        Assert.Equal(one.Get(KeyA).EnergyConsumedJoules, state.Equipment[KeyA].EnergyConsumedJoules, 1e-6);
        Assert.Equal(16, battery.TotalSupplied, 1e-6);
    }

    [Fact]
    public void FullyCreditedSubjectIsComplete()
    {
        var battery = Unlimited();
        var result = Step(SensorAndCapsule().WithCredit(TempLow, 10), OrbitBlocked, 60, battery);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyA).StatusOf("temp"));
        Assert.Empty(battery.Draws);
        Assert.Empty(result.Get(KeyB).Drive);
    }

    [Fact]
    public void PartiallyCreditedSubjectLimitsCollection()
    {
        var state = SensorAndCapsule().WithCredit(TempLow, 4);
        Assert.Equal(6, VesselSimulation.RemainingToCollect(Content, state, TempLow), 12);

        var battery = Unlimited();
        var result = Step(state, OrbitBlocked, 1e6, battery);
        Assert.Equal(6, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyA).StatusOf("temp"));
        Assert.Equal(12, battery.TotalRequested, 9);
    }

    [Fact]
    public void CreditUsesSubjectValueIncludingMultiplier()
    {
        // TempMunLow is worth 30: 15 credited is half, so 5 MB remain.
        var state = NewState().WithCredit(TempMunLow, 15);
        Assert.Equal(5, VesselSimulation.Uncredited(Content, state, TempMunLow), 12);
        Assert.Equal(5, VesselSimulation.RemainingToCollect(Content, state, TempMunLow), 12);
    }

    [Fact]
    public void RemainingToCollectCountsDataStoredAnywhere()
    {
        var state = NewState();
        Assert.Equal(10, VesselSimulation.RemainingToCollect(Content, state, TempLow));
        var stored = state.With(KeyA, Part("capsule").WithData(TempLow, 2)).With(KeyB, Part("probe").WithData(TempLow, 3));
        Assert.Equal(5, VesselSimulation.RemainingToCollect(Content, stored, TempLow), 12);
        Assert.Equal(10, VesselSimulation.RemainingToCollect(Content, stored, TempMunLow));
        Assert.Equal(0, VesselSimulation.RemainingToCollect(Content, state.WithCredit(TempLow, 50), TempLow));
        Assert.Equal(0, VesselSimulation.RemainingToCollect(Content, stored.WithCredit(TempLow, 6), TempLow));
        Assert.Equal(1, VesselSimulation.RemainingToCollect(Content, stored.WithCredit(TempLow, 4), TempLow), 12);
    }

    [Fact]
    public void StoredSeparatesFilesFromSamples()
    {
        var capsule = Part("capsule").WithData(TempLow, 3).WithData(GooKerbin, 100).WithData(MagSpace, 2);
        Assert.Equal(5, VesselSimulation.Stored(Content, capsule, samples: false));
        Assert.Equal(100, VesselSimulation.Stored(Content, capsule, samples: true));
        Assert.Equal(105, capsule.StoredMb);
    }

    [Fact]
    public void PartsWithoutDefinitionsPassThrough()
    {
        var state = SensorAndCapsule().With(KeyC, new EquipmentState { PartId = "tank" });
        var result = Step(state, OrbitBlocked, 60, Unlimited());
        Assert.Same(state.Equipment[KeyC], result.Get(KeyC));
        Assert.Equal(10, result.Get(KeyB).Stored(TempLow), 12);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void InvalidPowerSourceAnswerThrows(double supplied) =>
        Assert.Throws<InvalidOperationException>(() => Step(SensorAndCapsule(), OrbitBlocked, 60, new Metered(supplied)));

    [Fact]
    public void InstrumentsDrawInPartOrderFromSharedBattery()
    {
        var state = NewState().With(KeyB, Part("magboom", "mag")).With(KeyA, Part("sensor", "temp")).With(KeyC, Part("capsule"));
        var battery = new Battery(25);
        var result = Step(state, OrbitBlocked, 1e6, battery);
        Assert.Equal([KeyA, KeyB], battery.Draws.Select(d => d.Consumer));
        Assert.Equal(10, result.Get(KeyC).Stored(TempLow), 12);
        Assert.Equal(10, result.Get(KeyC).Stored(MagSpace), 9);
        Assert.Equal(CollectionStatus.Running, result.Get(KeyB).StatusOf("mag"));
    }

    [Fact]
    public void InstrumentsOnOnePartRunInExperimentIdOrder()
    {
        var state = NewState().With(KeyA, Part("magboom", "polar", "mag")).With(KeyB, Part("capsule"));
        var battery = Unlimited();
        var result = Step(state, InOrbit(inclination: 90).NoLink(), 1e6, battery);
        Assert.Equal([10.0, 4.0], battery.Draws.Select(d => d.Requested));
        Assert.Equal(24, result.Get(KeyA).CollectedMb, 12);
        Assert.Equal(14, result.Get(KeyA).EnergyConsumedJoules, 12);
    }

    [Fact]
    public void TwoInstrumentsOnOneVesselDoNotExceedTheSubject()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("sensor", "temp")).With(KeyC, Part("capsule"));
        var battery = Unlimited();
        var result = Step(state, OrbitBlocked, 1e6, battery);
        Assert.Equal(10, result.Get(KeyC).Stored(TempLow), 12);
        Assert.Equal(10, result.Get(KeyA).CollectedMb, 12);
        Assert.Equal(0, result.Get(KeyB).CollectedMb);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyB).StatusOf("temp"));
        Assert.Single(battery.Draws);
    }

    [Fact]
    public void TwoVesselsDoNotExceedTheSubject()
    {
        var state = NewState()
            .With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe"))      // vessel 1: 5 MB drive
            .With(KeyC, Part("sensor", "temp")).With(KeyD, Part("capsule"));   // vessel 2: 50 MB drive
        PartKey[] vessel1 = [KeyA, KeyB], vessel2 = [KeyC, KeyD];
        VesselStepResult StepVessel(PartKey[] keys) => VesselSimulation.Step(Content, state,
            state.Equipment.Where(e => keys.Contains(e.Key)), OrbitBlocked, 1e6, Unlimited());

        state = CampaignRules.Commit(state, Content, StepVessel(vessel1), 1);
        Assert.Equal(5, state.Equipment[KeyB].Stored(TempLow), 12);
        state = CampaignRules.Commit(state, Content, StepVessel(vessel2), 2);
        Assert.Equal(5, state.Equipment[KeyD].Stored(TempLow), 12);
        Assert.Equal(0, VesselSimulation.RemainingToCollect(Content, state, TempLow), 12);

        var again = StepVessel(vessel2);
        Assert.Equal(CollectionStatus.SubjectComplete, again.Get(KeyC).StatusOf("temp"));
        Assert.Equal(5, again.Get(KeyD).Stored(TempLow), 12);
    }

    // ---- Drives --------------------------------------------------------------------------------------------

    [Fact]
    public void SharedDrivesFillInPartOrder()
    {
        var state = NewState().With(KeyA, Part("probe")).With(KeyB, Part("capsule")).With(KeyC, Part("sensor", "temp"));
        var result = Step(state, OrbitBlocked, 1e6, Unlimited());
        Assert.Equal(5, result.Get(KeyA).Stored(TempLow), 12);
        Assert.Equal(5, result.Get(KeyB).Stored(TempLow), 12);

        var reversed = NewState().With(KeyA, Part("capsule")).With(KeyB, Part("probe")).With(KeyC, Part("sensor", "temp"));
        result = Step(reversed, OrbitBlocked, 1e6, Unlimited());
        Assert.Equal(10, result.Get(KeyA).Stored(TempLow), 12);
        Assert.Empty(result.Get(KeyB).Drive);
    }

    [Fact]
    public void InstrumentFillsItsOwnPartsDriveFirst()
    {
        // The probe's instrument fills the probe's 5 MB drive, then the vessel's other shared drives.
        var state = NewState().With(KeyA, Part("capsule")).With(KeyB, Part("probe", "rad"));
        var result = Step(state, OrbitBlocked, 1e6, Unlimited());
        Assert.Equal(5, result.Get(KeyB).Stored(RadSpace), 12);
        Assert.Equal(1, result.Get(KeyA).Stored(RadSpace), 12);
        Assert.Equal(6, result.Get(KeyB).CollectedMb, 12);
    }

    private static readonly CampaignContent PrivateSensor = new(Data() with
    {
        Equipment = [.. Data().Equipment.Select(q => q.PartId == "sensor" ? q with { Drive = new DriveDefinition(3, 0, Private: true) } : q)]
    });

    [Fact]
    public void PrivateDriveServesOnlyItsOwnPart()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe", "rad")).With(KeyC, Part("capsule"));
        var result = Step(state, OrbitBlocked, 1e6, Unlimited(), PrivateSensor);
        Assert.Equal(3, result.Get(KeyA).Stored(TempLow), 12);
        Assert.Equal(0, result.Get(KeyB).Stored(TempLow));
        Assert.Equal(0, result.Get(KeyC).Stored(TempLow));
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("temp"));
        // The probe's experiment never lands on the sensor's private drive.
        Assert.Equal(5, result.Get(KeyB).Stored(RadSpace), 12);
        Assert.Equal(1, result.Get(KeyC).Stored(RadSpace), 12);
        Assert.Equal(0, result.Get(KeyA).Stored(RadSpace));
    }

    [Fact]
    public void FullPrivateDriveDoesNotSpillIntoSharedDrives()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp").WithData(TempMunLow, 3)).With(KeyB, Part("capsule"));
        var battery = Unlimited();
        var result = Step(state, OrbitBlocked, 1e6, battery, PrivateSensor);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("temp"));
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Empty(battery.Draws);
    }
}
