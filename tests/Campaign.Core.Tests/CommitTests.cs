using System.Collections.Immutable;
using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class CommitTests
{
    private static VesselStepResult Deliver(params Delivery[] deliveries) => new([], [.. deliveries]);

    /// <summary>Antenna (KeyA) and a capsule (KeyB) holding 3 MB of TempLow.</summary>
    private static CampaignState Loaded() => NewState().With(KeyA, Part("antenna")).With(KeyB, Part("capsule").WithData(TempLow, 3));

    [Fact]
    public void EquipmentAndLedgerChangeTogether()
    {
        var state = Loaded();
        var result = Step(state, Orbit, 2, Unlimited());
        var next = CampaignRules.Commit(state, Content, result, 2);

        Assert.Equal(1, next.Equipment[KeyB].Stored(TempLow), 12);
        Assert.Equal(2, next.Credited(TempLow), 12);
        Assert.Equal(2, next.UniverseSeconds);
        Assert.Equal(3, state.Equipment[KeyB].Stored(TempLow));
        Assert.Empty(state.CreditedScience);
    }

    [Theory]
    [InlineData(3, 3)]       // TempLow: 10 MB worth 10
    [InlineData(10, 10)]
    public void CreditIsProportionalToData(double mb, double credit)
    {
        var next = CampaignRules.Commit(NewState(), Content, Deliver(new Delivery(TempLow, mb)), 0);
        Assert.Equal(credit, next.Credited(TempLow), 12);
        Assert.Equal(credit, next.ScienceEarned, 12);
        Assert.Equal(credit, next.ScienceBalance, 12);
    }

    [Fact]
    public void CreditIncludesBodyAndSituationMultipliers()
    {
        var next = CampaignRules.Commit(NewState(), Content, Deliver(
            new Delivery(TempMunLow, 5),                                          // 30 × 5/10
            new Delivery(TempHigh, 2),                                            // 15 × 2/10
            new Delivery(Subject("rad", Sun, ScienceSituation.Space), 3),         // 30 × 3/6
            new Delivery(Subject("temp", Duna, ScienceSituation.FlyingLow, "Tropics"), 1)), 0); // 40 × 1/10
        Assert.Equal(15, next.Credited(TempMunLow), 12);
        Assert.Equal(3, next.Credited(TempHigh), 12);
        Assert.Equal(15, next.Credited(Subject("rad", Sun, ScienceSituation.Space)), 12);
        Assert.Equal(4, next.Credited(Subject("temp", Duna, ScienceSituation.FlyingLow, "Tropics")), 12);
        Assert.Equal(37, next.ScienceEarned, 12);
    }

    [Fact]
    public void FullSubjectSnapsExactlyToCap()
    {
        var state = NewState();
        for (int i = 0; i < 10; i++) state = CampaignRules.Commit(state, Content, Deliver(new Delivery(TempMunLow, 1)), 0);
        Assert.Equal(30.0, state.Credited(TempMunLow));
    }

    [Fact]
    public void ZeroDeliveryLeavesLedgerUntouched()
    {
        var next = CampaignRules.Commit(NewState(), Content, Deliver(new Delivery(TempLow, 0)), 0);
        Assert.Empty(next.CreditedScience);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidDeliveryThrows(double mb) =>
        Assert.Throws<InvalidOperationException>(() => CampaignRules.Commit(NewState(), Content, Deliver(new Delivery(TempLow, mb)), 0));

    [Fact]
    public void CapNeverExceededAcrossRepeatedDeliveriesFromTwoVessels()
    {
        var random = new Random(1234);
        var state = NewState();
        double previous = 0;
        for (int i = 0; i < 1000; i++)
        {
            var vessel = i % 2 == 0
                ? Deliver(new Delivery(TempMunLow, random.NextDouble() * 0.05))
                : Deliver(new Delivery(TempMunLow, random.NextDouble() * 0.05), new Delivery(MagSpace, random.NextDouble()));
            state = CampaignRules.Commit(state, Content, vessel, i);
            double credited = state.Credited(TempMunLow);
            Assert.True(credited <= 30, $"credited {credited} at {i}");
            Assert.True(state.Credited(MagSpace) <= 20);
            Assert.True(credited >= previous);
            previous = credited;
        }
        Assert.Equal(30, state.Credited(TempMunLow));
        Assert.Equal(20, state.Credited(MagSpace));
        Assert.Equal(50, state.ScienceEarned);
    }

    [Fact]
    public void OverDeliveryInOneCommitIsCapped()
    {
        var next = CampaignRules.Commit(NewState().WithCredit(TempMunLow, 25), Content, Deliver(new Delivery(TempMunLow, 600)), 0);
        Assert.Equal(30, next.Credited(TempMunLow));
    }

    [Fact]
    public void ResultForRemovedPartDoesNotResurrectItButStillCredits()
    {
        var state = Loaded();
        var result = Step(state, Orbit, 2, Unlimited());
        var destroyed = CampaignRules.SyncEquipment(state, Content, new Dictionary<PartKey, string>());
        Assert.Empty(destroyed.Equipment);

        var next = CampaignRules.Commit(destroyed, Content, result, 2);
        Assert.Empty(next.Equipment);
        Assert.Equal(2, next.Credited(TempLow), 12);
    }

    [Fact]
    public void ResultForReplacedPartDoesNotOverwriteIt()
    {
        var state = Loaded();
        var result = Step(state, Orbit, 2, Unlimited());
        var replaced = CampaignRules.SyncEquipment(state, Content, new Dictionary<PartKey, string> { [KeyA] = "antenna", [KeyB] = "probe" });
        Assert.Equal("probe", replaced.Equipment[KeyB].PartId);

        var next = CampaignRules.Commit(replaced, Content, result, 2);
        Assert.Equal("probe", next.Equipment[KeyB].PartId);
    }

    [Fact]
    public void UniverseTimeNeverMovesBackwards()
    {
        var state = NewState() with { UniverseSeconds = 100 };
        Assert.Equal(100, CampaignRules.Commit(state, Content, Deliver(), 50).UniverseSeconds);
        Assert.Equal(150, CampaignRules.Commit(state, Content, Deliver(), 150).UniverseSeconds);
    }

    [Fact]
    public void CurrentSwitchesWinOverStepResult()
    {
        var state = Loaded().With(KeyC, Part("sensor", "temp"));
        var conditions = InOrbit(body: MunFacts);
        var result = Step(state, conditions, 2, Unlimited());
        Assert.Equal(CollectionStatus.Running, result.Get(KeyC).StatusOf("temp"));
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyA).Transmission);

        // The player switched both off while the step was being computed.
        var meanwhile = CampaignRules.SetInstrumentEnabled(state, KeyC, "temp", false).State;
        meanwhile = CampaignRules.SetTransmitterEnabled(meanwhile, Content, KeyA, false).State;
        var next = CampaignRules.Commit(meanwhile, Content, result, 2);

        Assert.False(next.Equipment[KeyC].Instruments["temp"].Enabled);
        Assert.Equal(CollectionStatus.Stopped, next.Equipment[KeyC].StatusOf("temp"));
        Assert.False(next.Equipment[KeyA].TransmitterEnabled);
        Assert.Equal(TransmissionStatus.Disabled, next.Equipment[KeyA].Transmission);
        // Everything else comes from the simulation.
        Assert.Equal(result.Get(KeyB).Drive, next.Equipment[KeyB].Drive);
        Assert.Equal(result.Get(KeyC).CollectedMb, next.Equipment[KeyC].CollectedMb);
        Assert.Equal(result.Get(KeyA).TransmittedMb, next.Equipment[KeyA].TransmittedMb);
        Assert.Equal(result.Get(KeyC).EnergyConsumedJoules, next.Equipment[KeyC].EnergyConsumedJoules);
        Assert.Equal(2, next.Credited(TempLow), 12);
    }

    [Fact]
    public void SwitchTurnedOnMeanwhileKeepsStepStatus()
    {
        var state = Loaded().With(KeyA, Part("antenna").AntennaOff()).With(KeyC, Part("sensor"));
        var result = Step(state, Orbit, 2, Unlimited());
        Assert.Equal(CollectionStatus.Stopped, result.Get(KeyC).StatusOf("temp"));
        Assert.Equal(TransmissionStatus.Disabled, result.Get(KeyA).Transmission);

        var meanwhile = CampaignRules.SetInstrumentEnabled(state, KeyC, "temp", true).State;
        meanwhile = CampaignRules.SetTransmitterEnabled(meanwhile, Content, KeyA, true).State;
        var next = CampaignRules.Commit(meanwhile, Content, result, 2);

        Assert.True(next.Equipment[KeyC].Instruments["temp"].Enabled);
        Assert.True(next.Equipment[KeyA].TransmitterEnabled);
        Assert.Equal(CollectionStatus.Stopped, next.Equipment[KeyC].StatusOf("temp"));
        Assert.Equal(TransmissionStatus.Disabled, next.Equipment[KeyA].Transmission);
        Assert.Equal(3, next.Equipment[KeyB].Stored(TempLow));
    }

    [Fact]
    public void UnchangedSwitchesKeepStepResultExactly()
    {
        var state = Loaded().With(KeyC, Part("sensor", "temp"));
        var result = Step(state, InOrbit(body: MunFacts), 2, Unlimited());
        var next = CampaignRules.Commit(state, Content, result, 2);
        foreach (var key in new[] { KeyA, KeyB, KeyC }) AssertSameEquipment(result.Get(key), next.Equipment[key]);
    }

    [Fact]
    public void OnlyOneSwitchChangedAffectsOnlyItsStatus()
    {
        var state = Loaded().With(KeyC, Part("sensor", "temp"));
        var result = Step(state, InOrbit(body: MunFacts), 2, Unlimited());
        var meanwhile = CampaignRules.SetTransmitterEnabled(state, Content, KeyA, false).State;
        var next = CampaignRules.Commit(meanwhile, Content, result, 2);
        Assert.True(next.Equipment[KeyC].Instruments["temp"].Enabled);
        Assert.Equal(CollectionStatus.Running, next.Equipment[KeyC].StatusOf("temp"));
        Assert.False(next.Equipment[KeyA].TransmitterEnabled);
        Assert.Equal(TransmissionStatus.Disabled, next.Equipment[KeyA].Transmission);
    }

    [Fact]
    public void SetupChangedMeanwhileWins()
    {
        var state = NewState(CampaignMode.Sandbox).With(KeyA, Part("probe", "rad"));
        var result = Step(state, OrbitBlocked, 2, Unlimited());
        Assert.Equal(2, result.Get(KeyA).Stored(RadSpace), 12);

        var meanwhile = CampaignRules.SetSetup(state, Content, KeyA, 0, "spectro", Orbit).State;
        var probe = CampaignRules.Commit(meanwhile, Content, result, 2).Equipment[KeyA];
        Assert.Equal(["spectro", ""], probe.Setups.ToArray()); // padded to the sandbox slot count
        Assert.Equal(["spectro"], probe.Instruments.Keys);
        Assert.False(probe.Instruments["spectro"].Enabled);
        Assert.Equal(2, probe.Stored(RadSpace), 12); // the data already collected stays
    }

    [Fact]
    public void RecoveryMeanwhileKeepsTheDriveEmpty()
    {
        var state = Loaded().With(KeyC, Part("sensor", "temp"));
        var home = Landed().NoLink();
        var result = Step(state, home, 2, Unlimited());
        Assert.Equal(5, result.Get(KeyB).StoredMb, 12);

        var recovered = CampaignRules.Recover(state, Content, [KeyA, KeyB, KeyC], home).State;
        Assert.Equal(1, recovered.Equipment[KeyB].DriveResets);
        var next = CampaignRules.Commit(recovered, Content, result, 2);
        Assert.Empty(next.Equipment[KeyB].Drive);
        Assert.Equal(1, next.Equipment[KeyB].DriveResets);
        Assert.Equal(0, next.Equipment[KeyC].CollectedMb, 12); // the whole stale step is void
        Assert.Equal(3, next.Credited(TempLow), 12);
    }

    [Fact]
    public void StaleStepAfterRecoveryDoesNotCreditTwice()
    {
        var state = Loaded();
        var home = Landed();
        var result = Step(state, home, 2, Unlimited()); // sends 2 of the 3 MB
        var recovered = CampaignRules.Recover(state, Content, [KeyA, KeyB], home).State; // credits all 3 MB
        var next = CampaignRules.Commit(recovered, Content, result, 2);
        Assert.Equal(3, next.Credited(TempLow), 12);
    }

    [Fact]
    public void CommitLeavesOtherVesselsAlone()
    {
        var state = NewState()
            .With(KeyA, Part("sensor", "temp")).With(KeyB, Part("capsule"))
            .With(KeyC, Part("probe").WithData(TempMunLow, 1));
        var vessel = state.Equipment.Where(e => e.Key != KeyC);
        var result = VesselSimulation.Step(Content, state, vessel, OrbitBlocked, 60, Unlimited());
        var next = CampaignRules.Commit(state, Content, result, 60);
        Assert.Same(state.Equipment[KeyC], next.Equipment[KeyC]);
        Assert.Equal(10, next.Equipment[KeyB].Stored(TempLow), 12);
    }

    [Fact]
    public void DeliveryForUnknownExperimentThrows() =>
        Assert.Throws<InvalidOperationException>(() =>
            CampaignRules.Commit(NewState(), Content, Deliver(new Delivery(Subject("ghost", Kerbin, ScienceSituation.Space), 1)), 0));

    [Fact]
    public void CommitDoesNotMutateInput()
    {
        var state = NewState();
        _ = CampaignRules.Commit(state, Content, Deliver(new Delivery(TempLow, 3)), 10);
        Assert.Empty(state.CreditedScience);
        Assert.Equal(0, state.UniverseSeconds);
        Assert.Equal(ImmutableSortedDictionary<PartKey, EquipmentState>.Empty, state.Equipment);
    }
}
