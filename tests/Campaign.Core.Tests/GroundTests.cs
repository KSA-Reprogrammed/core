using System.Collections.Immutable;
using Campaign.Core;
using Campaign.Core.Colonies;
using Xunit;

namespace Campaign.Core.Tests;

public class GroundTests
{
    private static readonly GradedArea Runway = new("Luna", 12.5, -40.25, 90, 2983.2, 1400, 95, 160);

    [Fact]
    public void LevelledGroundComesBackFromItsSaveElement()
    {
        ImmutableArray<GradedArea> ground = [Runway, Runway with { Body = "Earth", Heading = 41 }];
        var back = GroundSave.Decode(GroundSave.Encode(ground));
        Assert.Equal(ground.AsEnumerable(), back.AsEnumerable());
        Assert.Null(GroundSave.Encode([]));
        Assert.Empty(GroundSave.Decode(null));
    }

    [Fact]
    public void GroundThatCannotBeIsRefused()
    {
        var state = new CampaignState { CampaignId = Guid.NewGuid(), Mode = CampaignMode.Sandbox, UniverseSeconds = 0 };
        Assert.False(CampaignRules.Grade(state, Runway with { HalfWidth = 0 }).Ok);
        Assert.False(CampaignRules.Grade(state, Runway with { Latitude = 91 }).Ok);
        var graded = CampaignRules.Grade(state, Runway);
        Assert.True(graded.Ok);
        Assert.Equal(Runway, Assert.Single(graded.State.Ground));
        Assert.Throws<SaveException>(() => GroundSave.Decode(GroundSave.Encode([Runway with { Margin = -1 }])));
    }
}
