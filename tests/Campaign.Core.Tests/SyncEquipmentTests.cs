using System.Collections.Immutable;
using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class SyncEquipmentTests
{
    private static CampaignState Sync(CampaignState state, params (PartKey Key, string PartId)[] live) =>
        CampaignRules.SyncEquipment(state, Content, live.ToDictionary(p => p.Key, p => p.PartId));

    private static EquipmentState Fresh(CampaignState state, string partId) =>
        CampaignRules.NewEquipment(state, Content, Definition(partId));

    [Fact]
    public void AddsEquipmentForLivePartsWithDefinition()
    {
        var state = NewState();
        var next = Sync(state, (KeyA, "sensor"), (KeyB, "antenna"));
        Assert.Equal([KeyA, KeyB], next.Equipment.Keys);
        AssertSameEquipment(Fresh(state, "sensor"), next.Equipment[KeyA]);
        Assert.Equal("antenna", next.Equipment[KeyB].PartId);
    }

    [Fact]
    public void IgnoresPartsWithoutDefinition()
    {
        var state = NewState();
        var next = Sync(state, (KeyA, "tank"), (KeyB, "mystery"));
        Assert.Same(state, next);
        Assert.Empty(next.Equipment);
    }

    [Fact]
    public void RemovesMissingPartsWithTheirDataButKeepsCredit()
    {
        var state = NewState()
            .With(KeyA, Part("capsule").WithData(TempLow, 4))
            .With(KeyB, Part("probe").WithData(TempMunLow, 2))
            .WithCredit(TempLow, 3);
        var next = Sync(state, (KeyB, "probe"));
        Assert.Equal([KeyB], next.Equipment.Keys);
        Assert.Equal(2, next.Equipment[KeyB].Stored(TempMunLow));
        Assert.Equal(3, next.Credited(TempLow));
        Assert.Same(state.CreditedScience, next.CreditedScience);
    }

    [Fact]
    public void ReturnsSameInstanceWhenNothingChanged()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("capsule").WithData(TempLow, 1));
        Assert.Same(state, Sync(state, (KeyA, "sensor"), (KeyB, "capsule"), (KeyC, "tank")));
    }

    [Fact]
    public void NewPartKeyStartsWithEmptyDrive()
    {
        var state = NewState().With(KeyA, Part("capsule", "baro").WithData(TempLow, 4));
        var copy = PartKey.New();
        var next = Sync(state, (KeyA, "capsule"), (copy, "capsule"));
        Assert.Empty(next.Equipment[copy].Drive);
        Assert.False(next.Equipment[copy].Instruments["baro"].Enabled);
        Assert.Equal(4, next.Equipment[KeyA].Stored(TempLow));
        Assert.True(next.Equipment[KeyA].Instruments["baro"].Enabled);
    }

    [Fact]
    public void ChangedPartIdUnderSameKeyIsReplaced()
    {
        var state = NewState().With(KeyA, Part("capsule").WithData(TempLow, 4));
        var next = Sync(state, (KeyA, "probe"));
        AssertSameEquipment(Fresh(state, "probe"), next.Equipment[KeyA]);

        var gone = Sync(state, (KeyA, "tank"));
        Assert.Empty(gone.Equipment);
    }

    [Fact]
    public void PartKeysAreUnique()
    {
        Assert.NotEqual(PartKey.New(), PartKey.New());
        Assert.Equal(32, KeyA.ToString().Length);
    }

    // ---- NewEquipment --------------------------------------------------------------------------------------

    [Fact]
    public void NewInstrumentPartHasEverythingOff()
    {
        var magboom = Fresh(NewState(), "magboom");
        Assert.Equal(["mag", "polar"], magboom.Instruments.Keys);
        Assert.All(magboom.Instruments.Values, i => Assert.Equal(new InstrumentState(), i));
        Assert.False(magboom.TransmitterEnabled);
        Assert.Equal(TransmissionStatus.Disabled, magboom.Transmission);
        Assert.Empty(magboom.Setups);
        Assert.Empty(magboom.Drive);
        Assert.Equal(0, magboom.DriveResets);
    }

    [Fact]
    public void NewAntennaIsSwitchedOn()
    {
        var antenna = Fresh(NewState(), "antenna");
        Assert.True(antenna.TransmitterEnabled);
        Assert.Empty(antenna.Instruments);
        Assert.Equal(TransmissionStatus.Disabled, antenna.Transmission);
    }

    [Fact]
    public void NewProbeInCampaignHasFirstSetupInItsOnlySlot()
    {
        var probe = Fresh(NewState(), "probe");
        Assert.Equal(["rad"], probe.Setups.ToArray());
        Assert.Equal(["rad"], probe.Instruments.Keys);
        Assert.False(probe.Instruments["rad"].Enabled);
    }

    [Fact]
    public void NewProbeAfterSlotResearchHasAnEmptySecondSlot()
    {
        var probe = Fresh(NewState().WithNodes("science"), "probe");
        Assert.Equal(["rad", ""], probe.Setups.ToArray());
        Assert.Equal(["rad"], probe.Instruments.Keys);
    }

    [Fact]
    public void NewProbeInSandboxHasEverySlot()
    {
        var probe = Fresh(NewState(CampaignMode.Sandbox), "probe");
        Assert.Equal(["rad", ""], probe.Setups.ToArray());
        Assert.Equal(["rad"], probe.Instruments.Keys);
    }

    [Fact]
    public void NewProbeWithNothingUnlockedHasAnEmptySlot()
    {
        var bare = NewState() with { UnlockedNodes = ImmutableSortedSet.Create<string>(StringComparer.Ordinal) };
        var probe = Fresh(bare, "probe");
        Assert.Equal([""], probe.Setups.ToArray());
        Assert.Empty(probe.Instruments);
    }

    [Fact]
    public void NewProbeTakesFirstSetupThatResearchAllows()
    {
        var onlyScience = NewState() with { UnlockedNodes = ImmutableSortedSet.Create(StringComparer.Ordinal, "science") };
        var probe = Fresh(onlyScience, "probe");
        Assert.Equal(["spectro", ""], probe.Setups.ToArray());
        Assert.Equal(["spectro"], probe.Instruments.Keys);
    }

    [Fact]
    public void SetupAvailabilityFollowsResearchOrSandbox()
    {
        var imaging = Content.Group("probe").Setups.Single(s => s.ExperimentId == "imaging");
        Assert.False(CampaignRules.SetupAvailable(NewState(), imaging));
        Assert.True(CampaignRules.SetupAvailable(NewState().WithNodes("advanced"), imaging));
        Assert.True(CampaignRules.SetupAvailable(NewState(CampaignMode.Sandbox), imaging));
    }
}
