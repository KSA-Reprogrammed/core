using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class LaunchTests
{
    private static CampaignState WithComms() =>
        CampaignRules.Purchase(NewState().WithCredit(MagSpace, 5), Content, "comms").State;

    [Fact]
    public void LockedPartRefusedBeforePurchaseAndAllowedAfter()
    {
        var state = NewState();
        Assert.False(CampaignRules.IsPartAvailable(state, Content, "dish"));
        var problem = Assert.Single(CampaignRules.CheckLaunch(state, Content, ["probe", "dish", "tank"]));
        Assert.Equal("dish", problem.PartId);
        Assert.Equal("comms", problem.RequiredNode?.Id);

        var after = WithComms();
        Assert.True(CampaignRules.IsPartAvailable(after, Content, "dish"));
        Assert.Empty(CampaignRules.CheckLaunch(after, Content, ["probe", "dish", "tank"]));
    }

    [Fact]
    public void InitialPartsAvailable()
    {
        Assert.True(CampaignRules.IsPartAvailable(NewState(), Content, "tank"));
        Assert.True(CampaignRules.IsPartAvailable(NewState(), Content, "probe"));
        Assert.Empty(CampaignRules.CheckLaunch(NewState(), Content, ["tank", "sensor", "capsule", "antenna"]));
        Assert.Empty(CampaignRules.CheckLaunch(NewState(), Content, []));
    }

    [Fact]
    public void PartBehindAnyPrerequisiteNodeNeedsThatNode()
    {
        var problem = Assert.Single(CampaignRules.CheckLaunch(WithComms(), Content, ["toolbox"]));
        Assert.Equal("either", problem.RequiredNode?.Id);
    }

    [Fact]
    public void UnknownPartRefusedInCampaign()
    {
        Assert.False(CampaignRules.IsPartAvailable(NewState(), Content, "mystery"));
        var problem = Assert.Single(CampaignRules.CheckLaunch(NewState(), Content, ["mystery"]));
        Assert.Equal(new LaunchProblem("mystery", null), problem);
    }

    [Fact]
    public void SandboxAllowsEverything()
    {
        var sandbox = NewState(CampaignMode.Sandbox);
        Assert.True(CampaignRules.IsPartAvailable(sandbox, Content, "mystery"));
        Assert.True(CampaignRules.IsPartAvailable(sandbox, Content, "magboom"));
        Assert.Empty(CampaignRules.CheckLaunch(sandbox, Content, ["mystery", "magboom", "dish"]));
    }

    [Fact]
    public void DuplicatesListedOnce()
    {
        var problem = Assert.Single(CampaignRules.CheckLaunch(NewState(), Content, ["dish", "dish", "probe", "dish"]));
        Assert.Equal("dish", problem.PartId);
    }

    [Fact]
    public void MultipleProblemsAllListedInOrdinalOrder()
    {
        var problems = CampaignRules.CheckLaunch(NewState(), Content, ["magboom", "mystery", "probe", "dish"]);
        Assert.Equal(["dish", "magboom", "mystery"], problems.Select(p => p.PartId));
        Assert.Equal("comms", problems[0].RequiredNode?.Id);
        Assert.Equal("science", problems[1].RequiredNode?.Id);
        Assert.Null(problems[2].RequiredNode);
    }

    [Fact]
    public void DescribeEmptyIsEmpty() => Assert.Equal("", CampaignRules.Describe([]));

    [Fact]
    public void DescribeLockedPart()
    {
        var problems = CampaignRules.CheckLaunch(NewState(), Content, ["dish"]);
        Assert.Equal("Launch refused: dish is locked. Research \"Improved Comms\" first.", CampaignRules.Describe(problems));
    }

    [Fact]
    public void DescribeUnknownPart()
    {
        var problems = CampaignRules.CheckLaunch(NewState(), Content, ["mystery"]);
        Assert.Equal("Launch refused: mystery is not part of this campaign.", CampaignRules.Describe(problems));
    }

    [Fact]
    public void DescribeCountsTheOthers()
    {
        var problems = CampaignRules.CheckLaunch(NewState(), Content, ["magboom", "mystery", "dish"]);
        Assert.Equal("Launch refused: dish is locked. Research \"Improved Comms\" first. (2 more part(s) also blocked.)",
            CampaignRules.Describe(problems));
    }

    [Fact]
    public void DescribeUsesDisplayNames()
    {
        var names = new Dictionary<string, string> { ["dish"] = "Relay Dish", ["mystery"] = "Mystery Box" };
        var locked = CampaignRules.CheckLaunch(NewState(), Content, ["dish", "magboom"]);
        Assert.Equal("Launch refused: Relay Dish is locked. Research \"Improved Comms\" first. (1 more part(s) also blocked.)",
            CampaignRules.Describe(locked, id => names[id]));

        var unknown = CampaignRules.CheckLaunch(NewState(), Content, ["mystery"]);
        Assert.Equal("Launch refused: Mystery Box is not part of this campaign.", CampaignRules.Describe(unknown, id => names[id]));
    }

    [Fact]
    public void DescribeWithNullMapperFallsBackToId()
    {
        var problems = CampaignRules.CheckLaunch(NewState(), Content, ["dish"]);
        Assert.Equal(CampaignRules.Describe(problems), CampaignRules.Describe(problems, null));
    }
}
