using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Funds, reputation, and the levels of the space center's buildings with what they cost and limit.</summary>
public class EconomyTests
{
    private static readonly EconomySettings Economy = new(StartingFunds: 1000, Facilities:
        [
            new("vab", "Assembly", [500, 2000], FacilityLimit.PartCount, [2, 4]),
            new("launchpad", "Pad", [300], FacilityLimit.LaunchMassTonnes, [18]),
            new("rnd", "Research", [400, 900], FacilityLimit.NodeScienceCost, [5, 10]),
            new("tracking", "Tracking", [700])
        ]);

    private static readonly CampaignContent Rich = new(Data() with { Economy = Economy });

    private static CampaignState Fresh(CampaignMode mode = CampaignMode.Campaign) => CampaignState.New(Rich, mode, 0);

    [Fact]
    public void CampaignStartsWithFundsAndFirstLevels()
    {
        var state = Fresh();
        Assert.Equal(1000, state.Funds);
        Assert.Equal(0, state.Reputation);
        Assert.Equal(1, state.FacilityLevel("vab"));
    }

    [Fact]
    public void SandboxStartsWithEveryBuildingWhole()
    {
        var state = Fresh(CampaignMode.Sandbox);
        Assert.Equal(3, state.FacilityLevel("vab"));
        Assert.Equal(2, state.FacilityLevel("launchpad"));
    }

    [Fact]
    public void UpgradeCostsFundsAndRaisesLevel()
    {
        var outcome = CampaignRules.UpgradeFacility(Fresh(), Rich, "vab");
        Assert.True(outcome.Ok);
        Assert.Equal(500, outcome.State.Funds);
        Assert.Equal(2, outcome.State.FacilityLevel("vab"));
    }

    [Fact]
    public void UpgradeBeyondFundsRefused()
    {
        var second = CampaignRules.UpgradeFacility(CampaignRules.UpgradeFacility(Fresh(), Rich, "vab").State, Rich, "vab");
        Assert.False(second.Ok);
        Assert.Equal(500, second.State.Funds);
        Assert.Equal(2, second.State.FacilityLevel("vab"));
    }

    [Fact]
    public void UpgradeAtTopLevelRefused()
    {
        var top = CampaignRules.UpgradeFacility(Fresh(), Rich, "launchpad").State;
        Assert.Contains("highest", CampaignRules.UpgradeFacility(top, Rich, "launchpad").Error);
        Assert.Contains("Unknown", CampaignRules.UpgradeFacility(top, Rich, "casino").Error);
    }

    [Fact]
    public void SandboxUpgradesFreeAndSetsAnyLevel()
    {
        var sandbox = Fresh(CampaignMode.Sandbox);
        var down = CampaignRules.SetFacilityLevel(sandbox, Rich, "vab", 1);
        Assert.True(down.Ok);
        Assert.Equal(1, down.State.FacilityLevel("vab"));
        var up = CampaignRules.UpgradeFacility(down.State, Rich, "vab");
        Assert.Equal(1000, up.State.Funds);
        Assert.Equal(2, up.State.FacilityLevel("vab"));
        Assert.False(CampaignRules.SetFacilityLevel(sandbox, Rich, "vab", 4).Ok);
        Assert.False(CampaignRules.SetFacilityLevel(Fresh(), Rich, "vab", 2).Ok);  // a campaign buys its levels
    }

    [Fact]
    public void ResearchWaitsForItsBuilding()
    {
        var state = Fresh().WithCredit(GooKerbin, 15);
        Assert.True(CampaignRules.Purchase(state, Rich, "comms").Ok);                       // 5: within level 1
        Assert.Contains("Research at level 2", CampaignRules.Purchase(state, Rich, "science").Error);  // 10
        var upgraded = CampaignRules.UpgradeFacility(state, Rich, "rnd").State;
        Assert.True(CampaignRules.Purchase(upgraded, Rich, "science").Ok);
        Assert.Null(CampaignRules.FacilityNeeded(upgraded, Rich, Rich.Node("science")));
        Assert.Equal(3, CampaignRules.FacilityNeeded(upgraded, Rich, Rich.Node("advanced"))!.Value.Level);  // 20
    }

    [Fact]
    public void LaunchHeldToHallAndPad()
    {
        var parts = CampaignRules.CheckLaunch(Fresh(), Rich, ["probe", "sensor", "tank"]);  // 3 parts, the hall takes 2
        Assert.Equal("", Assert.Single(parts).PartId);
        Assert.StartsWith("Launch refused: 3 parts", CampaignRules.Describe(parts));
        Assert.NotNull(Assert.Single(CampaignRules.CheckLaunch(Fresh(), Rich, ["probe"], massTonnes: 20)).Limit);
        Assert.Empty(CampaignRules.CheckLaunch(Fresh(), Rich, ["probe", "sensor"], massTonnes: 18));
        var bigger = CampaignRules.UpgradeFacility(Fresh(), Rich, "launchpad").State;
        Assert.Empty(CampaignRules.CheckLaunch(bigger, Rich, ["probe"], massTonnes: 500));   // the top level has no limit
        Assert.Empty(CampaignRules.CheckLaunch(Fresh(CampaignMode.Sandbox), Rich, ["probe", "sensor", "tank"], massTonnes: 500));
    }

    [Fact]
    public void SciencePaysNoFunds()
    {
        var first = CampaignRules.Recover(Fresh().With(KeyA, Part("capsule").WithData(TempMunLow, 5)), Rich, [KeyA], Landed()).State;
        Assert.Equal((1000, 0), (first.Funds, first.Reputation));
        Assert.Equal(15, first.ScienceEarned, 9);
    }

    [Fact]
    public void LaunchesAreBoughtAndRecoveryPaysBack()
    {
        Assert.Equal(500 + 2 * CampaignRules.FundsPerPropellantTonne, CampaignRules.VesselValue(500, 2));
        var paid = CampaignRules.PayForLaunch(Fresh(), Rich, 400);
        Assert.Equal(600, paid.State.Funds, 9);
        Assert.False(CampaignRules.PayForLaunch(Fresh(), Rich, 1001).Ok);
        Assert.Equal(1000, CampaignRules.PayForLaunch(Fresh(CampaignMode.Sandbox), Rich, 5000).State.Funds, 9);

        // Never launched, or down by the pad: all of it. Then less with distance, to a floor a quarter round and beyond.
        const double radius = 600_000, quarter = Math.PI * radius / 2;
        Assert.Equal(1, CampaignRules.RecoveryShare(quarter, radius, launched: false));
        Assert.Equal(1, CampaignRules.RecoveryShare(5_000, radius, launched: true));
        Assert.InRange(CampaignRules.RecoveryShare(100_000, radius, true), CampaignRules.FarRecoveryShare, CampaignRules.NearRecoveryShare);
        Assert.Equal(CampaignRules.FarRecoveryShare, CampaignRules.RecoveryShare(quarter, radius, true), 9);
        Assert.Equal(CampaignRules.FarRecoveryShare, CampaignRules.RecoveryShare(2 * quarter, radius, true), 9);

        // A vessel with empty drives still pays back; not away from home, and not in sandbox.
        Assert.Equal(900, CampaignRules.Recover(paid.State.With(KeyA, Part("capsule")), Rich, [KeyA], Landed(), refund: 300).State.Funds, 9);
        Assert.False(CampaignRules.Recover(paid.State, Rich, [], Landed() with { Contact = Contact.None }, refund: 300).Ok);
        Assert.Equal(1000, CampaignRules.Recover(Fresh(CampaignMode.Sandbox), Rich, [], Landed(), refund: 300).State.Funds, 9);
    }

    [Fact]
    public void ContentWithoutEconomyPaysNothingAndLimitsNothing()
    {
        var state = CampaignRules.Recover(NewState().With(KeyA, Part("capsule").WithData(TempMunLow, 5)), Content, [KeyA], Landed()).State;
        Assert.Equal(0, state.Funds);
        Assert.Equal(15, state.ScienceEarned, 9);
        Assert.Empty(CampaignRules.CheckLaunch(NewState(), Content, ["probe", "sensor", "tank"], massTonnes: 5000));
    }

    [Fact]
    public void SaveKeepsMoneyAndLevelsAndReadsTheSchemaBefore()
    {
        var state = CampaignRules.UpgradeFacility(Fresh(), Rich, "vab").State with { Reputation = 7 };
        byte[] bytes = SaveCodec.Encode(new(Guid.NewGuid(), state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));
        var back = SaveCodec.Decode(bytes, Rich).State;
        Assert.Equal((500, 7, 2), (back.Funds, back.Reputation, back.FacilityLevel("vab")));

        var old = JsonNode.Parse(bytes)!.AsObject();
        old["SchemaVersion"] = 2;
        foreach (string added in new[] { "Funds", "Reputation", "Facilities" }) old.Remove(added);
        var read = SaveCodec.Decode(System.Text.Encoding.UTF8.GetBytes(old.ToJsonString()), Rich).State;
        Assert.Equal((1000, 0, 1), (read.Funds, read.Reputation, read.FacilityLevel("vab")));

        // Levels or buildings the installed content does not have (another release's) are fitted to it; level 0 is damage.
        var other = JsonNode.Parse(bytes)!.AsObject();
        other["Facilities"] = new JsonObject { ["vab"] = 9, ["ghost"] = 2 };
        var fitted = SaveCodec.Decode(System.Text.Encoding.UTF8.GetBytes(other.ToJsonString()), Rich);
        Assert.Equal(3, fitted.State.FacilityLevel("vab"));
        Assert.Equal(2, fitted.Repairs.Count);
        other["Facilities"] = new JsonObject { ["vab"] = 0 };
        Assert.Throws<SaveException>(() => SaveCodec.Decode(System.Text.Encoding.UTF8.GetBytes(other.ToJsonString()), Rich));
    }

    [Fact]
    public void CareerOptionsScalePricesAndLiftLimits()
    {
        var options = new CareerOptions("Kitten Program", "orbit", FundsRewards: 2, FacilityPrices: 0.5, FacilityLimits: false);
        var state = CampaignState.New(Rich, CampaignMode.Campaign, 0, options, startingFunds: 400);
        Assert.Equal(400, state.Funds);
        Assert.Equal(250, CampaignRules.UpgradeCost(state, Rich, "vab"));
        Assert.Equal(150, CampaignRules.UpgradeFacility(state, Rich, "vab").State.Funds);
        Assert.Empty(CampaignRules.CheckLaunch(state, Rich, ["probe", "sensor", "tank"], massTonnes: 500));
        Assert.Null(CampaignRules.FacilityNeeded(state, Rich, Rich.Node("advanced")));

        var back = SaveCodec.Decode(SaveCodec.Encode(new(Guid.NewGuid(), state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty)), Rich).State;
        Assert.Equal(options, back.Options);
        Assert.Equal(1, CareerOptions.Default.FundsRewards);
        Assert.Equal(CareerOptions.MostFactor, (options with { FundsRewards = 99 }).Checked().FundsRewards);
    }

    [Fact]
    public void ContentRefusesLimitsThatShrink() =>
        Assert.Throws<ContentException>(() => new CampaignContent(Data() with
        {
            Economy = Economy with { Facilities = [new("vab", "Assembly", [500, 2000], FacilityLimit.PartCount, [4, 2])] }
        }));
}
