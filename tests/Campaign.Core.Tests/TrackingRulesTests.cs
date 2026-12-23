namespace Campaign.Core.Tests;

/// <summary>What the tracking station's level allows, as KSP: orbits only, then patches ahead and burns, then everything.</summary>
public class TrackingRulesTests
{
    private static readonly CampaignContent Content = new(Fixtures.Data() with
    {
        Economy = new EconomySettings(1000,
            [new FacilityDefinition("tracking", "Tracking Station", [100, 200], FacilityLimit.PatchesAhead, [0, 2])])
    });

    [Fact]
    public void LevelsAllowMore()
    {
        var first = Fixtures.NewState(CampaignMode.Campaign);
        Assert.Equal(0, CampaignRules.PatchesAhead(first, Content));
        Assert.False(CampaignRules.FlightPlanning(first, Content));
        Assert.False(CampaignRules.SpaceObjects(first, Content));

        var second = first with { Facilities = first.Facilities.Add("tracking", 2) };
        Assert.Equal(2, CampaignRules.PatchesAhead(second, Content));
        Assert.True(CampaignRules.FlightPlanning(second, Content));
        Assert.False(CampaignRules.SpaceObjects(second, Content));

        var third = first with { Facilities = first.Facilities.Add("tracking", 3) };
        Assert.True(CampaignRules.FlightPlanning(third, Content));
        Assert.True(CampaignRules.SpaceObjects(third, Content));
    }

    [Fact]
    public void NoLimitInSandboxOrWithoutTheBuilding()
    {
        Assert.True(CampaignRules.SpaceObjects(Fixtures.NewState(CampaignMode.Sandbox), Content));
        Assert.True(CampaignRules.SpaceObjects(Fixtures.NewState(CampaignMode.Campaign), new CampaignContent(Fixtures.Data())));
    }

    [Fact]
    public void TheHomeAntennaGrowsWithTheStation()
    {
        var content = new CampaignContent(Fixtures.Data() with
        {
            Link = Fixtures.SimpleLink with { HomeAntennaPowers = [1, 25, 100] },
            Economy = new EconomySettings(1000,
                [new FacilityDefinition("tracking", "Tracking Station", [100, 200], FacilityLimit.PatchesAhead, [0, 2])])
        });
        var first = Fixtures.NewState(CampaignMode.Campaign);
        Assert.Equal(1, CampaignRules.Link(first, content).HomeAntennaPower);
        Assert.Equal(25, CampaignRules.Link(first with { Facilities = first.Facilities.Add("tracking", 2) }, content).HomeAntennaPower);
        Assert.Equal(100, CampaignRules.Link(first with { Facilities = first.Facilities.Add("tracking", 3) }, content).HomeAntennaPower);
        Assert.Equal(100, CampaignRules.Link(Fixtures.NewState(CampaignMode.Sandbox), content).HomeAntennaPower);
        // Without levels the one power stands, whatever the building.
        Assert.Same(Content.Link, CampaignRules.Link(first, Content));
    }
}
