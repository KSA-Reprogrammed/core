using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Nodes of the tree that unlock nothing: kept in place, free, and never in the way.</summary>
public class EmptyNodeTests
{
    // comms -> relay (empty) -> deep (a part); science and relay -> both (empty, all) -> far (a part).
    private static readonly CampaignContent Tree = new(Data() with
    {
        TechNodes =
        [
            .. Data().TechNodes,
            new TechNode("relay", "Relay Theory", 50, ["comms"], []),
            new TechNode("deep", "Deep Space", 8, ["relay"], ["bigdish"]),
            new TechNode("both", "Joint Studies", 70, ["science", "relay"], []),
            new TechNode("far", "Far Reach", 4, ["both"], ["farprobe"])
        ]
    });

    private static CampaignState With(params string[] nodes) =>
        CampaignState.New(Tree, CampaignMode.Campaign, 0).WithCredit(MagSpace, 20) is var s
            ? s with { UnlockedNodes = s.UnlockedNodes.Union(nodes) } : null!;

    [Fact]
    public void OnlyNodesThatUnlockNothingAreEmpty()
    {
        Assert.True(Tree.IsEmpty(Tree.Node("relay")));
        Assert.True(Tree.IsEmpty(Tree.Node("both")));
        Assert.False(Tree.IsEmpty(Tree.Node("advanced")));  // a slot setup needs it
        Assert.False(Tree.IsEmpty(Tree.Node("start")));
    }

    [Fact]
    public void AnEmptyNodeOpensWithItsPrerequisitesAndPassesTheTreeOn()
    {
        Assert.Equal(NodeStatus.MissingPrerequisite, CampaignRules.Status(With(), Tree, Tree.Node("relay")));
        var state = With("comms");
        Assert.Equal(NodeStatus.Open, CampaignRules.Status(state, Tree, Tree.Node("relay")));
        Assert.Equal(NodeStatus.Available, CampaignRules.Status(state, Tree, Tree.Node("deep")));
        Assert.True(CampaignRules.IsResearched(state, Tree, "relay"));
        // An empty node needing all of its prerequisites waits for the last of them.
        Assert.Equal(NodeStatus.MissingPrerequisite, CampaignRules.Status(state, Tree, Tree.Node("far")));
        Assert.Equal(NodeStatus.Available, CampaignRules.Status(With("comms", "science"), Tree, Tree.Node("far")));
    }

    [Fact]
    public void AnEmptyNodeCannotBeBoughtAndCostsNothing()
    {
        var state = With("comms");
        var outcome = CampaignRules.Purchase(state, Tree, "relay");
        Assert.False(outcome.Ok);
        Assert.Equal(0, outcome.State.ScienceSpent);
        Assert.True(CampaignRules.Purchase(state, Tree, "deep").Ok);
    }

    [Fact]
    public void ChartLinesRunThroughEmptyNodes()
    {
        Assert.Equal(["comms"], Tree.Through(Tree.Node("deep")));
        Assert.Equal(["science", "comms"], Tree.Through(Tree.Node("far")));
    }

    [Fact]
    public void ASaveOwningANodeBehindAnEmptyOneLoads()
    {
        var state = With("comms", "deep");
        var loaded = SaveCodec.Decode(SaveCodec.Encode(new CampaignSave(Guid.NewGuid(), state, System.Collections.Immutable.ImmutableSortedDictionary<PartKey, PartLocation>.Empty)), Tree).State;
        Assert.Contains("deep", loaded.UnlockedNodes);
        Assert.DoesNotContain("relay", loaded.UnlockedNodes);
    }
}
