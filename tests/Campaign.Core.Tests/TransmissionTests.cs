using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>VesselSimulation.Step: antennas sending stored data, link effects and antenna energy.</summary>
public class TransmissionTests
{
    /// <summary>Antenna (KeyA, 1 MB/s, 2 J/s) and a capsule (KeyB) holding <paramref name="mb"/> of TempLow.</summary>
    private static CampaignState AntennaWithData(double mb, bool antennaOn = true) =>
        NewState().With(KeyA, antennaOn ? Part("antenna") : Part("antenna").AntennaOff())
            .With(KeyB, Part("capsule").WithData(TempLow, mb));

    [Fact]
    public void DisabledTransmitterReportsDisabled()
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(3, antennaOn: false), Orbit, 10, battery);
        Assert.Equal(TransmissionStatus.Disabled, result.Get(KeyA).Transmission);
        Assert.Empty(result.Deliveries);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void NoLineOfSightDeliversAndDrawsNothing()
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(3), OrbitBlocked, 10, battery);
        Assert.Equal(TransmissionStatus.NoLink, result.Get(KeyA).Transmission);
        Assert.Empty(result.Deliveries);
        Assert.Empty(battery.Draws);
        Assert.Equal(3, result.Get(KeyB).Stored(TempLow));
    }

    [Fact]
    public void NoLineOfSightEvenAtShortDistance()
    {
        var result = Step(AntennaWithData(3), Orbit with { Link = new LinkState(false, 1000) }, 10, Unlimited());
        Assert.Equal(TransmissionStatus.NoLink, result.Get(KeyA).Transmission);
        Assert.Empty(result.Deliveries);
    }

    [Fact]
    public void NoDataReportsNoData()
    {
        var battery = Unlimited();
        var result = Step(NewState().With(KeyA, Part("antenna")), Orbit, 10, battery);
        Assert.Equal(TransmissionStatus.NoData, result.Get(KeyA).Transmission);
        Assert.Empty(result.Deliveries);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void LinkedSendsAtMostRateTimesSeconds()
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(3), Orbit, 2, battery);
        var antenna = result.Get(KeyA);
        Assert.Equal(TransmissionStatus.Sending, antenna.Transmission);
        Assert.Equal(2, result.DeliveredTotal(), 12);
        Assert.Equal(1, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(2, antenna.TransmittedMb, 12);
        Assert.Equal(4, battery.TotalSupplied, 9);
        Assert.Equal(4, antenna.EnergyConsumedJoules, 9);
        Assert.Equal(0, result.Get(KeyB).EnergyConsumedJoules);
        Assert.Equal(TempLow, Assert.Single(result.Deliveries).Subject);
    }

    [Fact]
    public void SendingLessThanCapacityDrawsOnlyForWhatIsSent()
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(1), Orbit, 100, battery);
        Assert.Equal(1, result.DeliveredTotal(), 12);
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Equal(2, battery.TotalRequested, 9);
    }

    [Fact]
    public void DeliveriesSumExactlyToWhatLeftTheDrives()
    {
        var state = NewState()
            .With(KeyA, Part("dish"))
            .With(KeyB, Part("capsule").WithData(TempLow, 1.25).WithData(TempMunLow, 0.5))
            .With(KeyC, Part("probe").WithData(TempMunLow, 2.0));
        double before = state.Equipment.Values.Sum(e => e.StoredMb);
        var result = Step(state, Orbit, 10, Unlimited());
        double after = result.Equipment.Sum(e => e.Value.StoredMb);
        Assert.Equal(3.75, result.DeliveredTotal(), 12);
        Assert.Equal(before - after, result.DeliveredTotal(), 12);
        Assert.Equal(result.Get(KeyA).TransmittedMb, result.DeliveredTotal(), 12);
        Assert.Equal(1.25, result.Delivered(TempLow), 12);
        Assert.Equal(2.5, result.Delivered(TempMunLow), 12);
        Assert.Equal(2, result.Deliveries.Length);
    }

    [Fact]
    public void PartialPowerSendsProportionally()
    {
        var battery = new Battery(2);
        var result = Step(AntennaWithData(3), Orbit, 2, battery);
        Assert.Equal(1, result.DeliveredTotal(), 12);
        Assert.Equal(2, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyA).Transmission);
        Assert.Equal(4, battery.Draws.Single().Requested, 9);
    }

    [Fact]
    public void NoPowerWhenNothingSupplied()
    {
        var result = Step(AntennaWithData(3), Orbit, 10, Empty());
        Assert.Equal(TransmissionStatus.NoPower, result.Get(KeyA).Transmission);
        Assert.Empty(result.Deliveries);
        Assert.Equal(3, result.Get(KeyB).Stored(TempLow));
    }

    [Fact]
    public void AntennaOrderedAfterDriveStillSends()
    {
        var state = NewState().With(KeyA, Part("capsule").WithData(TempLow, 3)).With(KeyC, Part("antenna"));
        var result = Step(state, Orbit, 100, Unlimited());
        Assert.Equal(3, result.DeliveredTotal(), 12);
        Assert.Empty(result.Get(KeyA).Drive);
        Assert.Equal(3, result.Get(KeyC).TransmittedMb, 12);
    }

    [Fact]
    public void TwoAntennasSendAtGeometricMeanRateAndShareCredit()
    {
        var state = NewState().With(KeyA, Part("antenna")).With(KeyB, Part("dish"))
            .With(KeyC, Part("capsule").WithData(TempLow, 10));
        var battery = Unlimited();
        var result = Step(state, Orbit, 2, battery);
        Assert.Equal(4, result.DeliveredTotal(), 12);                // sqrt(1 × 4) = 2 MB/s
        Assert.Equal(0.8, result.Get(KeyA).TransmittedMb, 12);       // shares by own rate: 1/5 and 4/5
        Assert.Equal(3.2, result.Get(KeyB).TransmittedMb, 12);
        Assert.Equal(4, result.Get(KeyA).EnergyConsumedJoules, 12);  // 2 s × 2 J/s
        Assert.Equal(8, result.Get(KeyB).EnergyConsumedJoules, 12);  // 2 s × 4 J/s
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyA).Transmission);
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyB).Transmission);
    }

    [Fact]
    public void SwitchedOffAntennaDoesNotJoinTheLink()
    {
        var state = NewState().With(KeyA, Part("antenna").AntennaOff()).With(KeyB, Part("dish"))
            .With(KeyC, Part("capsule").WithData(TempLow, 10));
        var result = Step(state, Orbit, 2, Unlimited());
        Assert.Equal(8, result.DeliveredTotal(), 12);
        Assert.Equal(TransmissionStatus.Disabled, result.Get(KeyA).Transmission);
        Assert.Equal(0, result.Get(KeyA).TransmittedMb);
    }

    [Fact]
    public void TransmittersDrawBeforeInstruments()
    {
        var state = AntennaWithData(3).With(KeyC, Part("sensor", "temp"));
        var battery = new Battery(4);
        var result = Step(state, InOrbit(body: MunFacts), 2, battery);
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyA).Transmission);
        Assert.Equal(2, result.DeliveredTotal(), 12);
        Assert.Equal(CollectionStatus.NoPower, result.Get(KeyC).StatusOf("temp"));
        Assert.Equal(KeyA, battery.Draws[0].Consumer);
        Assert.Equal(4, battery.Draws[0].Requested, 9);
        Assert.Equal(0, battery.Draws[^1].Supplied);
    }

    [Fact]
    public void HighestSciencePerMbIsSentFirst()
    {
        // spectro: 4 science/MB; temp at the Mun: 3/MB; temp at Kerbin: 1/MB.
        var state = NewState().With(KeyA, Part("antenna"))
            .With(KeyB, Part("capsule").WithData(TempLow, 2).WithData(TempMunLow, 2))
            .With(KeyC, Part("probe").WithData(SpectroTropics, 2));
        var result = Step(state, Orbit, 3, Unlimited());
        Assert.Equal(2, result.Delivered(SpectroTropics), 12);
        Assert.Equal(1, result.Delivered(TempMunLow), 12);
        Assert.Equal(0, result.Delivered(TempLow));
        Assert.Equal(2, result.Get(KeyB).Stored(TempLow));
        Assert.Equal(1, result.Get(KeyB).Stored(TempMunLow), 12);
    }

    [Fact]
    public void FullyCreditedSubjectIsSentLast()
    {
        // The spectro file would go first on value, but its subject has nothing left to earn.
        var state = NewState().With(KeyA, Part("antenna"))
            .With(KeyB, Part("capsule").WithData(TempLow, 2))
            .With(KeyC, Part("probe").WithData(SpectroTropics, 2));
        state = state with { CreditedScience = state.CreditedScience.SetItem(SpectroTropics, Content.SubjectValue(SpectroTropics)) };
        var result = Step(state, Orbit, 3, Unlimited());
        Assert.Equal(2, result.Delivered(TempLow), 12);
        Assert.Equal(1, result.Delivered(SpectroTropics), 12);
    }

    [Fact]
    public void EqualValueFilesGoInPartThenSubjectOrder()
    {
        // TempLow and RadSpace are both worth 1 science per MB.
        var state = NewState().With(KeyA, Part("antenna"))
            .With(KeyB, Part("capsule").WithData(TempLow, 2).WithData(RadSpace, 2))
            .With(KeyC, Part("probe").WithData(RadSpace, 1));
        var result = Step(state, Orbit, 3, Unlimited());
        Assert.Equal(2, result.Delivered(RadSpace), 12);
        Assert.Equal(1, result.Delivered(TempLow), 12);
        Assert.Equal(1, result.Get(KeyC).StoredMb);
    }

    [Fact]
    public void NearlyCompleteFileIsSentWhole()
    {
        var result = Step(AntennaWithData(2 + 1e-10), Orbit, 2, Unlimited());
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Equal(2 + 1e-10, result.DeliveredTotal());
    }

    [Fact]
    public void DataDeliveredThisStepDoesNotReopenCollection()
    {
        var state = NewState().With(KeyA, Part("dish")).With(KeyB, Part("capsule").WithData(TempLow, 10))
            .With(KeyC, Part("sensor", "temp"));
        var battery = Unlimited();
        var result = Step(state, Orbit, 100, battery);
        Assert.Equal(10, result.DeliveredTotal(), 12);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyC).StatusOf("temp"));
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Equal([KeyA], battery.Draws.Select(d => d.Consumer));
    }

    [Fact]
    public void CollectAndTransmitToCompletionNeverOverCollects()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe")).With(KeyC, Part("antenna"));
        var battery = Unlimited();
        double t = 0;
        for (int i = 0; i < 1000 && state.Credited(TempLow) < 10; i++)
        {
            t += 7;
            state = CampaignRules.Commit(state, Content, Step(state, Orbit, 7, battery), t);
        }
        Assert.Equal(10, state.Credited(TempLow));
        Assert.True(state.Equipment[KeyA].CollectedMb <= 10 + 1e-6, $"collected {state.Equipment[KeyA].CollectedMb}");
        Assert.Equal(10, state.Equipment[KeyC].TransmittedMb, 6);
        Assert.Empty(state.Equipment[KeyB].Drive);
        Assert.Equal(battery.TotalSupplied, state.Equipment.Values.Sum(e => e.EnergyConsumedJoules), 6);

        var idle = Step(state, Orbit, 7, battery);
        Assert.Equal(CollectionStatus.SubjectComplete, idle.Get(KeyA).StatusOf("temp"));
        Assert.Equal(TransmissionStatus.NoData, idle.Get(KeyC).Transmission);
    }

    // ---- Range and strength (simple link: exponent 1, antenna range 1e6 m, dish 2e6 m) -----------------------

    [Fact]
    public void MidRangeHalvesTheRate()
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(10), InOrbit(linkDistance: 500_000), 4, battery);
        Assert.Equal(2, result.DeliveredTotal(), 12);            // strength 0.5 → 0.5 MB/s
        Assert.Equal(8, result.Get(KeyA).EnergyConsumedJoules, 9); // busy the whole 4 s at 2 J/s
    }

    [Theory]
    [InlineData(1_000_000)]
    [InlineData(1_000_001)]
    [InlineData(1e12)]
    public void AtOrBeyondMaximumRangeIsOutOfRange(double distance)
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(3), InOrbit(linkDistance: distance), 10, battery);
        Assert.Equal(TransmissionStatus.OutOfRange, result.Get(KeyA).Transmission);
        Assert.Empty(result.Deliveries);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void StrongerAntennaExtendsRangeOfTheVessel()
    {
        var state = AntennaWithData(10).With(KeyC, Part("dish"));
        var result = Step(state, InOrbit(linkDistance: 1_500_000), 8, Unlimited());
        // Range 2e6 (the dish; no combination bonus): strength smoothstep(0.25) = 0.15625; rate 2 × 0.15625.
        Assert.Equal(2.5, result.DeliveredTotal(), 12);
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyA).Transmission);
    }

    // ---- Energy --------------------------------------------------------------------------------------------

    private static readonly CampaignContent IdleHalf = WithLink(SimpleLink with { IdleEcFactor = 0.5 });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IdleAntennaDrawsIdlePower(bool linked)
    {
        var state = NewState().With(KeyA, Part("antenna"));
        var battery = Unlimited();
        var result = Step(state, linked ? Orbit : OrbitBlocked, 10, battery, IdleHalf);
        Assert.Equal(10, result.Get(KeyA).EnergyConsumedJoules, 12); // 10 s × 2 J/s × 0.5
        Assert.Equal(linked ? TransmissionStatus.NoData : TransmissionStatus.NoLink, result.Get(KeyA).Transmission);
    }

    [Fact]
    public void SwitchedOffAntennaDrawsNoIdlePower()
    {
        var battery = Unlimited();
        var result = Step(NewState().With(KeyA, Part("antenna").AntennaOff()), Orbit, 10, battery, IdleHalf);
        Assert.Equal(0, result.Get(KeyA).EnergyConsumedJoules);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void ActiveAndIdleTimeAddUp()
    {
        var battery = Unlimited();
        var result = Step(AntennaWithData(3), Orbit, 10, battery, IdleHalf);
        // 3 s sending at 2 J/s, then 7 s idle at 1 J/s.
        Assert.Equal(13, result.Get(KeyA).EnergyConsumedJoules, 12);
        Assert.Equal(13, battery.TotalSupplied, 12);
        Assert.Equal([6.0, 7.0], battery.Draws.Select(d => Math.Round(d.Requested, 9)));
    }

    [Fact]
    public void StreamingCountsAsActiveTime()
    {
        var state = NewState().With(KeyA, Part("antenna")).With(KeyB, Part("sensor", "temp"));
        var result = Step(state, Orbit, 10, Unlimited(), IdleHalf);
        Assert.Equal(10, result.DeliveredTotal(), 12);
        Assert.Equal(20, result.Get(KeyA).EnergyConsumedJoules, 12);
        Assert.Equal(20, result.Get(KeyB).EnergyConsumedJoules, 12);
    }

    [Fact]
    public void MeteredPowerReducesBothAntennaAndInstrument()
    {
        // Half the antenna request: 2 MB of 4 can go out; half the instrument request: 1 MB of those 2 is made.
        var state = NewState().With(KeyA, Part("antenna")).With(KeyB, Part("sensor", "temp"));
        var result = Step(state, Orbit, 4, new Metered(0.5));
        Assert.Equal(1, result.DeliveredTotal(), 12);
        Assert.Equal(1, result.Get(KeyB).CollectedMb, 12);
        Assert.Equal(TransmissionStatus.Sending, result.Get(KeyA).Transmission);
    }

    [Fact]
    public void UnpoweredAntennaLeavesCollectionToTheDrives()
    {
        // Antenna requests fail, instrument requests succeed: data is only made for the drive space.
        var power = new ByConsumer(KeyA);
        var state = NewState().With(KeyA, Part("antenna")).With(KeyB, Part("sensor", "temp")).With(KeyC, Part("probe"));
        var result = Step(state, Orbit, 100, power);
        Assert.Empty(result.Deliveries);
        Assert.Equal(5, result.Get(KeyC).Stored(TempLow), 12);
        Assert.Equal(TransmissionStatus.NoPower, result.Get(KeyA).Transmission);

        state = CampaignRules.Commit(state, Content, result, 100);
        var next = Step(state, Orbit, 100, power);
        Assert.Empty(next.Deliveries);
        Assert.Equal(CollectionStatus.DriveFull, next.Get(KeyB).StatusOf("temp"));
    }

    /// <summary>Starves one part, feeds every other.</summary>
    private sealed class ByConsumer(PartKey starved) : Battery(double.PositiveInfinity)
    {
        public override double Draw(PartKey consumer, double joules)
        {
            double supplied = consumer == starved ? 0 : joules;
            Draws.Add(new(consumer, joules, supplied));
            return supplied;
        }
    }

    // ---- Realistic link ------------------------------------------------------------------------------------

    [Fact]
    public void RealisticLinkRateFallsWithStrengthSquared()
    {
        // Antenna range sqrt(1e12 × 2.5e11) = 5e11 m; half way the strength is 0.5 and the rate 1 × 0.5² MB/s.
        var battery = Unlimited();
        var result = Step(AntennaWithData(10), InOrbit(linkDistance: 2.5e11), 4, battery, Realistic);
        Assert.Equal(1, result.DeliveredTotal(), 12);
        Assert.Equal(12, result.Get(KeyA).EnergyConsumedJoules, 9); // 4 s × 2 J/s × 1.5
    }

    [Fact]
    public void RealisticLinkIdleShare()
    {
        var result = Step(AntennaWithData(1), InOrbit(linkDistance: 2.5e11), 10, Unlimited(), Realistic);
        Assert.Equal(1, result.DeliveredTotal(), 12);
        // 4 s sending at 3 J/s, 6 s idle at 0.2 J/s.
        Assert.Equal(13.2, result.Get(KeyA).EnergyConsumedJoules, 9);
    }

    [Fact]
    public void AWeakerAntennaSendsAsFarAsTheStrongestAboardAndAddsNoRange()
    {
        // The antenna reaches 5e11 m, the dish 1e12 m; together 1e12 m, not a metre more.
        var state = AntennaWithData(10).With(KeyC, Part("dish"));
        var antennaOnly = state.With(KeyC, Part("dish").AntennaOff());
        Assert.Equal(TransmissionStatus.OutOfRange, Step(antennaOnly, InOrbit(linkDistance: 0.8e12), 1, Unlimited(), Realistic).Get(KeyA).Transmission);
        Assert.Equal(TransmissionStatus.Sending, Step(state, InOrbit(linkDistance: 0.8e12), 1, Unlimited(), Realistic).Get(KeyA).Transmission);
        Assert.Equal(TransmissionStatus.OutOfRange, Step(state, InOrbit(linkDistance: 1.05e12), 1, Unlimited(), Realistic).Get(KeyC).Transmission);
    }
}
