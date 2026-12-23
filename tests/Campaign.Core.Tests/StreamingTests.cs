using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>
/// New data goes straight out through leftover antenna time; only the rest is stored. Results must not depend
/// on how the interval is cut into steps, and data must never appear or vanish.
/// </summary>
public class StreamingTests
{
    /// <summary>Thermometer (1 MB/s, 10 MB) with the probe's 5 MB drive and the dish (4 MB/s).</summary>
    private static CampaignState FastLink() =>
        NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe")).With(KeyC, Part("dish"));

    /// <summary>Magnetometer (2 MB/s, 20 MB) with the probe's 5 MB drive and the antenna (1 MB/s).</summary>
    private static CampaignState SlowLink() =>
        NewState().With(KeyA, Part("magboom", "mag")).With(KeyB, Part("probe")).With(KeyC, Part("antenna"));

    [Fact]
    public void SmallDriveDoesNotThrottleWhileLinked()
    {
        var result = Step(FastLink(), Orbit, 10, Unlimited());
        Assert.Equal(10, result.DeliveredTotal(), 12);
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyA).StatusOf("temp"));
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(3, 30)]
    [InlineData(7, 1)]
    [InlineData(7, 7)]
    [InlineData(7, 700)]
    [InlineData(25, 1)]
    [InlineData(25, 3)]
    [InlineData(25, 250)]
    public void FastLinkDeliversAtCollectionRate(double seconds, int steps)
    {
        var (state, delivered) = Advance(FastLink(), Orbit, seconds, steps, Unlimited());
        double expected = Math.Min(seconds * Math.Min(1, 4), 10);
        Assert.Equal(expected, delivered, 1e-6);
        Assert.Equal(expected, state.Equipment[KeyA].CollectedMb, 1e-6);
        Assert.Empty(state.Equipment[KeyB].Drive);
        Assert.Equal(expected, state.Credited(TempLow), 1e-6);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(3, 30)]
    [InlineData(5, 1)]
    [InlineData(5, 50)]
    [InlineData(12, 1)]
    [InlineData(12, 2)]
    [InlineData(12, 120)]
    [InlineData(20, 2)]
    [InlineData(30, 1)]
    [InlineData(30, 10)]
    [InlineData(30, 300)]
    public void SlowLinkFillsTheDriveThenThrottles(double seconds, int steps)
    {
        var (state, delivered) = Advance(SlowLink(), Orbit, seconds, steps, Unlimited());
        // Fluid model: sending at 1 MB/s from the start; collecting at 2 MB/s until the 5 MB drive is full,
        // then at the sending rate; never more than the 20 MB subject.
        double expectedDelivered = Math.Min(seconds, 20);
        double expectedCollected = Math.Min(Math.Min(2 * seconds, seconds + 5), 20);
        Assert.Equal(expectedDelivered, delivered, 1e-6);
        Assert.Equal(expectedCollected, state.Equipment[KeyA].CollectedMb, 1e-6);
        Assert.Equal(expectedCollected - expectedDelivered, state.Equipment[KeyB].Stored(MagSpace), 1e-6);
    }

    [Fact]
    public void OneLongStepEqualsManyShortSteps()
    {
        var (longState, longDelivered) = Advance(SlowLink(), Orbit, 9, 1, Unlimited());
        var (shortState, shortDelivered) = Advance(SlowLink(), Orbit, 9, 900, Unlimited());
        Assert.Equal(longDelivered, shortDelivered, 1e-6);
        Assert.Equal(longState.Equipment[KeyB].StoredMb, shortState.Equipment[KeyB].StoredMb, 1e-6);
        Assert.Equal(longState.Equipment[KeyA].EnergyConsumedJoules, shortState.Equipment[KeyA].EnergyConsumedJoules, 1e-6);
        Assert.Equal(longState.Equipment[KeyC].EnergyConsumedJoules, shortState.Equipment[KeyC].EnergyConsumedJoules, 1e-6);
    }

    [Fact]
    public void DriveFullStatusWhileThrottled()
    {
        var state = SlowLink();
        var statuses = new List<CollectionStatus>();
        for (int i = 0; i < 8; i++)
        {
            var result = Step(state, Orbit, 1, Unlimited());
            statuses.Add(result.Get(KeyA).StatusOf("mag"));
            state = CampaignRules.Commit(state, Content, result, i + 1);
        }
        // The step that fills the drive exactly was not held back; the following ones are.
        Assert.Equal([CollectionStatus.Running, CollectionStatus.Running, CollectionStatus.Running, CollectionStatus.Running,
            CollectionStatus.Running, CollectionStatus.DriveFull, CollectionStatus.DriveFull, CollectionStatus.DriveFull], statuses);
        Assert.Equal(5, state.Equipment[KeyB].StoredMb, 12);
    }

    [Fact]
    public void WithoutAnyDriveCollectionFollowsTheLink()
    {
        var state = NewState().With(KeyA, Part("magboom", "mag")).With(KeyB, Part("antenna"));
        var (next, delivered) = Advance(state, Orbit, 6, 6, Unlimited());
        Assert.Equal(6, delivered, 12);
        Assert.Equal(6, next.Equipment[KeyA].CollectedMb, 12);
    }

    [Fact]
    public void LinkLostMidwayKeepsWhatWasStored()
    {
        var (state, delivered) = Advance(SlowLink(), Orbit, 4, 4, Unlimited());
        (state, double more) = Advance(state, OrbitBlocked, 10, 10, Unlimited());
        Assert.Equal(4, delivered, 12);
        Assert.Equal(0, more);
        Assert.Equal(5, state.Equipment[KeyB].Stored(MagSpace), 12);
        Assert.Equal(9, state.Equipment[KeyA].CollectedMb, 12);
    }

    [Fact]
    public void DataIsConservedAcrossRandomSteps()
    {
        var random = new Random(20261115);
        var state = NewState()
            .With(KeyA, Part("sensor", "temp"))
            .With(KeyB, Part("magboom", "mag"))
            .With(KeyC, Part("probe", "rad"))
            .With(KeyD, Part("antenna"));
        var content = WithLink(SimpleLink with { IdleEcFactor = 0.25 });
        double delivered = 0, t = 0, supplied = 0;
        SubjectId[] subjects = [TempLow, MagSpace, RadSpace];

        for (int i = 0; i < 400; i++)
        {
            double dt = random.NextDouble() < 0.1 ? random.NextDouble() * 100 : random.NextDouble() * 2;
            var conditions = random.Next(3) switch
            {
                0 => Orbit,
                1 => OrbitBlocked,
                _ => InOrbit(linkDistance: random.NextDouble() * 1.2e6)
            };
            Battery power = random.Next(4) switch
            {
                0 => new Metered(random.NextDouble()),
                1 => new Battery(random.NextDouble() * 10),
                _ => Unlimited()
            };
            var result = VesselSimulation.Step(content, state, state.Equipment, conditions, dt, power);
            delivered += result.DeliveredTotal();
            supplied += power.TotalSupplied;
            t += dt;
            state = CampaignRules.Commit(state, content, result, t);

            double collected = state.Equipment.Values.Sum(e => e.CollectedMb);
            double stored = state.Equipment.Values.Sum(e => e.StoredMb);
            Assert.Equal(collected, stored + delivered, 1e-6);
            Assert.Equal(delivered, state.Equipment.Values.Sum(e => e.TransmittedMb), 1e-6);
            Assert.Equal(supplied, state.Equipment.Values.Sum(e => e.EnergyConsumedJoules), 1e-6);
            Assert.True(state.Equipment[KeyB].StoredMb <= 5 + 1e-9);
            foreach (var subject in subjects)
            {
                double value = content.SubjectValue(subject), size = content.Experiment(subject.ExperimentId).DataMb;
                Assert.True(state.Credited(subject) <= value);
                double held = state.Credited(subject) / value * size + state.Equipment.Values.Sum(e => e.Stored(subject));
                Assert.True(held <= size + 1e-6, $"step {i}: {subject} holds {held} of {size}");
            }
        }
        Assert.True(delivered > 0);
    }
}
