using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>CampaignRules.Recover: a vessel back on the home body hands in its files and samples.</summary>
public class RecoveryTests
{
    private static readonly VesselConditions Home = Landed();

    /// <summary>Capsule (KeyA) with files and a sample, canister (KeyB) with a sample, sensor (KeyC) without a drive.</summary>
    private static CampaignState Returned() => NewState()
        .With(KeyA, Part("capsule").WithData(TempMunLow, 5).WithData(GooMun, 256))
        .With(KeyB, Part("canister").WithData(GooKerbin, 512))
        .With(KeyC, Part("sensor"));

    [Fact]
    public void RecoveryCreditsFilesAndSamplesAndEmptiesDrives()
    {
        var state = Returned();
        var outcome = CampaignRules.Recover(state, Content, [KeyA, KeyB, KeyC], Home);
        Assert.True(outcome.Ok);
        var next = outcome.State;
        Assert.Equal(15, next.Credited(TempMunLow), 12);   // 30 × 5/10
        Assert.Equal(22.5, next.Credited(GooMun), 12);     // 45 × 256/512
        Assert.Equal(15, next.Credited(GooKerbin), 12);    // 15 × 512/512
        Assert.Empty(next.Equipment[KeyA].Drive);
        Assert.Empty(next.Equipment[KeyB].Drive);
        Assert.Equal(1, next.Equipment[KeyA].DriveResets);
        Assert.Equal(1, next.Equipment[KeyB].DriveResets);
        Assert.Equal(0, next.Equipment[KeyC].DriveResets);  // nothing to empty
        Assert.Equal(3, next.Equipment.Count);              // parts stay; only drives are emptied
    }

    [Fact]
    public void SplashedAtHomeIsRecoverable() =>
        Assert.True(CampaignRules.Recover(Returned(), Content, [KeyA], Splashed()).Ok);

    [Fact]
    public void RecoveryIsCappedPerSubject()
    {
        var state = Returned().WithCredit(TempMunLow, 25);
        var next = CampaignRules.Recover(state, Content, [KeyA], Home).State;
        Assert.Equal(30, next.Credited(TempMunLow));
    }

    [Fact]
    public void SameSubjectOnTwoPartsAddsUp()
    {
        var state = NewState().With(KeyA, Part("capsule").WithData(TempLow, 4)).With(KeyB, Part("probe").WithData(TempLow, 3));
        var next = CampaignRules.Recover(state, Content, [KeyA, KeyB], Home).State;
        Assert.Equal(7, next.Credited(TempLow), 12);
    }

    [Fact]
    public void OnlyListedPartsAreRecovered()
    {
        var state = Returned();
        var next = CampaignRules.Recover(state, Content, [KeyA, KeyD], Home).State;
        Assert.Same(state.Equipment[KeyB], next.Equipment[KeyB]);
        Assert.Equal(0, next.Credited(GooKerbin));
        Assert.Equal(15, next.Credited(TempMunLow), 12);
    }

    [Theory]
    [InlineData("orbit")]
    [InlineData("flying")]
    [InlineData("mun")]
    public void AwayFromHomeRefused(string where)
    {
        var conditions = where switch { "orbit" => Orbit, "flying" => Flying(1_000), _ => Landed(MunFacts) };
        var state = Returned();
        var outcome = CampaignRules.Recover(state, Content, [KeyA, KeyB], conditions);
        Assert.False(outcome.Ok);
        Assert.Contains("only be recovered on the ground or water at Kerbin", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void EmptyDrivesRefused()
    {
        var state = NewState().With(KeyA, Part("capsule")).With(KeyB, Part("sensor"));
        var outcome = CampaignRules.Recover(state, Content, [KeyA, KeyB], Home);
        Assert.False(outcome.Ok);
        Assert.Contains("Nothing to recover", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void UnknownPartsAreSkipped()
    {
        var outcome = CampaignRules.Recover(NewState(), Content, [KeyA, PartKey.New()], Home);
        Assert.False(outcome.Ok);
        Assert.Contains("Nothing to recover", outcome.Error);
    }

    [Fact]
    public void RecoveringTwiceCountsResetsTwice()
    {
        var state = CampaignRules.Recover(Returned(), Content, [KeyA], Home).State;
        state = state.With(KeyA, state.Equipment[KeyA].WithData(TempLow, 1));
        state = CampaignRules.Recover(state, Content, [KeyA], Home).State;
        Assert.Equal(2, state.Equipment[KeyA].DriveResets);
        Assert.Equal(1, state.Credited(TempLow), 12);
    }

    [Fact]
    public void RecoveryLeavesOtherEquipmentStateAlone()
    {
        var state = NewState().With(KeyA, Part("capsule", "baro").WithData(TempLow, 4) with { CollectedMb = 9, EnergyConsumedJoules = 3 });
        var capsule = CampaignRules.Recover(state, Content, [KeyA], Home).State.Equipment[KeyA];
        Assert.True(capsule.Instruments["baro"].Enabled);
        Assert.Equal(9, capsule.CollectedMb);
        Assert.Equal(3, capsule.EnergyConsumedJoules);
    }
}
