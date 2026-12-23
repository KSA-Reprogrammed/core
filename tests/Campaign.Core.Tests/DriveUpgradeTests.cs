using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Research that enlarges drives, as Kerbalism's PARTUPGRADEs: on every vessel, from the node on.</summary>
public class DriveUpgradeTests
{
    // The probe's 5 MB drive holds 8 MB once Improved Comms is researched.
    private static readonly CampaignContent Upgraded = new(Data() with
    {
        Equipment = [.. Data().Equipment.Select(e => e.PartId == "probe" ? e with { Drive = e.Drive! with { Upgrades = [new DriveUpgrade("comms", 8)] } } : e)]
    });

    private static CampaignState SensorAndProbe() => NewState().With(KeyA, Part("sensor", "temp")).With(KeyB, Part("probe"));

    [Fact]
    public void ADriveHoldsMoreOnceItsNodeIsResearched()
    {
        Assert.Equal(5, Step(SensorAndProbe(), OrbitBlocked, 1e8, Unlimited(), Upgraded).Get(KeyB).Stored(TempLow), 12);
        var result = Step(SensorAndProbe().WithNodes("comms"), OrbitBlocked, 1e8, Unlimited(), Upgraded);
        Assert.Equal(8, result.Get(KeyB).Stored(TempLow), 12);
        Assert.Equal(CollectionStatus.DriveFull, result.Get(KeyA).StatusOf("temp"));
        Assert.True(Upgraded.TryEquipment("probe", out var probe) && probe.Drive!.Capacity() == (8, 0));
    }

    [Fact]
    public void AnUpgradeMustBeOnATreeNodeAndHoldMore()
    {
        Assert.Throws<ContentException>(() => new CampaignContent(Data() with
        {
            Equipment = [.. Data().Equipment.Select(e => e.PartId == "probe" ? e with { Drive = e.Drive! with { Upgrades = [new DriveUpgrade("comms", 4)] } } : e)]
        }));
    }
}
