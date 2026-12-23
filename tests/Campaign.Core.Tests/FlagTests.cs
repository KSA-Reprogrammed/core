using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>The flag pole: the agency's flag changed for free, in a career or a sandbox; planted flags keep theirs.</summary>
public class FlagTests
{
    private static readonly PlantedFlag Planted = new("First", "Mun", 1, 2, 200_000, 0, 10, "Agency/old", "Ada Starling");

    [Fact]
    public void ChangingTheFlagCostsNothing()
    {
        var state = NewState() with { Options = new CareerOptions("Agency", "Agency/old") };
        var changed = CampaignRules.SetFlag(state, "  Agency/new ");
        Assert.True(changed.Ok);
        Assert.Equal("Agency/new", changed.State.Options.Flag);
        Assert.Equal(state.Funds, changed.State.Funds);
        Assert.Equal(state.ScienceBalance, changed.State.ScienceBalance);
        Assert.Equal(state.Reputation, changed.State.Reputation);
        Assert.Equal("Agency", changed.State.Options.Agency);
    }

    [Fact]
    public void ASandboxCanChangeItToo() =>
        Assert.Equal("Agency/new", CampaignRules.SetFlag(NewState(CampaignMode.Sandbox), "Agency/new").State.Options.Flag);

    [Fact]
    public void PlantedFlagsKeepTheirPicture()
    {
        var state = CampaignRules.PlantFlag(NewState() with { Options = new CareerOptions(Flag: "Agency/old") }, Planted).State;
        var changed = CampaignRules.SetFlag(state, "Agency/new").State;
        Assert.Equal("Agency/old", Assert.Single(changed.Flags).Picture);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NoFlagIsRefused(string flag)
    {
        var state = NewState() with { Options = new CareerOptions(Flag: "Agency/old") };
        var refused = CampaignRules.SetFlag(state, flag);
        Assert.False(refused.Ok);
        Assert.Same(state, refused.State);
    }

    [Fact]
    public void ANameTooLongIsRefused() =>
        Assert.False(CampaignRules.SetFlag(NewState(), new string('x', CareerOptions.LongestName + 1)).Ok);
}
