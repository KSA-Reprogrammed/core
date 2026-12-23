using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Sample experiments: stored in sample slots only, never transmitted, limited material per instrument.</summary>
public class SampleTests
{
    /// <summary>Canister (KeyA, goo on, private drive with one 1024 MB sample slot) and the antenna (KeyB).</summary>
    private static CampaignState Canister() => NewState().With(KeyA, Part("canister", "goo")).With(KeyB, Part("antenna"));

    [Fact]
    public void SampleIsStoredOnItsPrivateDriveAndNotSent()
    {
        var result = Step(Canister(), Orbit, 1000, Unlimited());
        Assert.Equal(512, result.Get(KeyA).Stored(GooKerbin), 9);
        Assert.Empty(result.Deliveries);
        Assert.Equal(CollectionStatus.SubjectComplete, result.Get(KeyA).StatusOf("goo"));
        Assert.Equal(512, result.Get(KeyA).Instruments["goo"].SampleUsedMb, 9);
        Assert.Equal(512, result.Get(KeyA).EnergyConsumedJoules, 9);
    }

    [Fact]
    public void StoredSamplesAreNeverTransmitted()
    {
        var state = NewState().With(KeyA, Part("antenna")).With(KeyB, Part("capsule").WithData(GooKerbin, 512));
        var battery = Unlimited();
        var result = Step(state, Orbit, 1000, battery);
        Assert.Empty(result.Deliveries);
        Assert.Equal(512, result.Get(KeyB).Stored(GooKerbin));
        Assert.Equal(TransmissionStatus.NoData, result.Get(KeyA).Transmission);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void FilesNextToSamplesAreStillSent()
    {
        var state = NewState().With(KeyA, Part("antenna"))
            .With(KeyB, Part("capsule").WithData(GooKerbin, 512).WithData(TempLow, 3));
        var result = Step(state, Orbit, 1000, Unlimited());
        Assert.Equal(3, result.Delivered(TempLow), 12);
        Assert.Equal(512, result.Get(KeyB).Stored(GooKerbin));
    }

    [Fact]
    public void SampleWithoutSampleSpaceIsDriveFullEvenWhenLinked()
    {
        // The probe's drive has no sample slot; the link cannot take samples.
        var state = NewState().With(KeyA, Part("goopod", "goo")).With(KeyB, Part("probe")).With(KeyC, Part("antenna"));
        var battery = Unlimited();
        var result = Step(state, Orbit, 100, battery);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("goo"));
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void SampleWithoutPrivateDriveUsesSharedSampleSlots()
    {
        var state = NewState().With(KeyA, Part("goopod", "goo")).With(KeyB, Part("probe")).With(KeyC, Part("capsule"));
        var result = Step(state, OrbitBlocked, 1000, Unlimited());
        Assert.Equal(512, result.Get(KeyC).Stored(GooKerbin), 9);
        Assert.Empty(result.Get(KeyB).Drive);
    }

    [Fact]
    public void SampleSlotsAndFileSpaceAreSeparate()
    {
        // The capsule's 50 MB of file space is full; its 2048 MB of sample slots are not.
        var state = NewState().With(KeyA, Part("goopod", "goo")).With(KeyB, Part("capsule").WithData(TempMunLow, 50));
        var result = Step(state, OrbitBlocked, 1000, Unlimited());
        Assert.Equal(512, result.Get(KeyB).Stored(GooKerbin), 9);

        var samplesFull = NewState().With(KeyA, Part("sensor", "temp"))
            .With(KeyB, Part("capsule").WithData(GooMun, 1024).WithData(GooSun, 1024));
        Assert.Equal(10, Step(samplesFull, OrbitBlocked, 1000, Unlimited()).Get(KeyB).Stored(TempLow), 9);
    }

    [Fact]
    public void FullPrivateSampleDriveDoesNotSpill()
    {
        var state = NewState().With(KeyA, Part("canister", "goo").WithData(GooMun, 512).WithData(GooSun, 512))
            .With(KeyB, Part("capsule"));
        var battery = Unlimited();
        var result = Step(state, OrbitBlocked, 1000, battery);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("goo"));
        Assert.Empty(result.Get(KeyB).Drive);
        Assert.Empty(battery.Draws);
    }

    [Fact]
    public void MaterialRunsOutPartWay()
    {
        var state = NewState().With(KeyA, Part("canister", "goo").WithSampleUsed("goo", 800)).With(KeyB, Part("antenna"));
        var result = Step(state, OrbitBlocked, 1000, Unlimited());
        Assert.Equal(224, result.Get(KeyA).Stored(GooKerbin), 9);
        Assert.Equal(1024, result.Get(KeyA).Instruments["goo"].SampleUsedMb, 9);
        Assert.Equal(CollectionStatus.Depleted, result.Get(KeyA).StatusOf("goo"));
    }

    [Fact]
    public void DepletedInstrumentDrawsNothing()
    {
        var state = NewState().With(KeyA, Part("canister", "goo").WithSampleUsed("goo", 1024));
        var battery = Unlimited();
        var result = Step(state, OrbitBlocked, 1000, battery);
        Assert.Equal(CollectionStatus.Depleted, result.Get(KeyA).StatusOf("goo"));
        Assert.Empty(battery.Draws);
        Assert.Empty(result.Get(KeyA).Drive);
    }

    [Fact]
    public void TwoRunsThenDepleted()
    {
        // Two full subjects use up both runs; the third body finds the canister empty.
        var content = new CampaignContent(Data() with
        {
            Equipment = [.. Data().Equipment.Select(q => q.PartId == "canister" ? q with { Drive = new DriveDefinition(0, 3, Private: true) } : q)]
        });
        var state = NewState().With(KeyA, Part("canister", "goo"));
        var (afterKerbin, _) = Advance(state, OrbitBlocked, 600, 1, Unlimited(), content);
        var (afterMun, _) = Advance(afterKerbin, InOrbit(body: MunFacts).NoLink(), 600, 1, Unlimited(), content);
        Assert.Equal(CollectionStatus.SubjectComplete, afterMun.Equipment[KeyA].StatusOf("goo"));
        Assert.Equal(1024, afterMun.Equipment[KeyA].Instruments["goo"].SampleUsedMb, 9);

        var sun = Step(afterMun, InOrbit(body: SunFacts).NoLink(), 600, Unlimited(), content);
        Assert.Equal(CollectionStatus.Depleted, sun.Get(KeyA).StatusOf("goo"));
        Assert.Equal(0, sun.Get(KeyA).Stored(GooSun));
    }

    [Fact]
    public void EachInstrumentHasItsOwnMaterial()
    {
        var state = NewState().With(KeyA, Part("canister", "goo").WithSampleUsed("goo", 1024))
            .With(KeyB, Part("goopod", "goo")).With(KeyC, Part("capsule"));
        var result = Step(state, OrbitBlocked, 1000, Unlimited());
        Assert.Equal(CollectionStatus.Depleted, result.Get(KeyA).StatusOf("goo"));
        Assert.Equal(512, result.Get(KeyC).Stored(GooKerbin), 9);
        Assert.Equal(512, result.Get(KeyB).Instruments["goo"].SampleUsedMb, 9);
    }

    [Fact]
    public void PartialPowerUsesOnlyTheMaterialCollected()
    {
        var result = Step(Canister(), OrbitBlocked, 100, new Metered(0.5));
        Assert.Equal(50, result.Get(KeyA).Stored(GooKerbin), 9);
        Assert.Equal(50, result.Get(KeyA).Instruments["goo"].SampleUsedMb, 9);
        Assert.Equal(CollectionStatus.Running, result.Get(KeyA).StatusOf("goo"));
    }
}
