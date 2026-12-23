using Campaign.Core;
using Campaign.Core.Observation.Telescope;
using Xunit;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class TelescopeTests
{
    private static readonly ExperimentDefinition Scope = new(Optics.Experiment, "Survey Telescope", 25, 60, 1, 0, ["InSpaceLow", "InSpaceHigh"]);

    private static CampaignContent Content() => new(Data() with
    {
        Experiments = [.. Data().Experiments, Scope],
        Equipment = [.. Data().Equipment, new EquipmentDefinition("scope", Telescope: new TelescopeDefinition(4, [0, 0, -1], 0.8, 0.5))],
        TechNodes = [.. Data().TechNodes.Select(n => n.Id == "start" ? n with { Parts = [.. n.Parts, "scope"] } : n)]
    });

    private static CampaignState State() => NewState()
        .With(KeyA, new EquipmentState { PartId = "scope" })
        .With(KeyB, new EquipmentState { PartId = "capsule" });

    [Fact]
    public void Zoom_steps_are_tarsiers()
    {
        Assert.Equal(60, Optics.FovDeg(0), 6);
        Assert.Equal(9.826, Optics.FovDeg(1), 3);
        Assert.Equal(0.0099, Optics.FovDeg(4), 4);
        Assert.True(Optics.InPicture(0.01, 0.06, 1));
        Assert.False(Optics.InPicture(0.01, 0.04, 1));
        Assert.False(Optics.InPicture(0.6, 1, 1));
    }

    [Fact]
    public void A_picture_stores_the_telescope_share_on_the_vessel_drives()
    {
        var outcome = TelescopeRules.Capture(State(), Content(), [KeyA, KeyB], KeyA, Mun, ScienceSituation.InSpaceHigh,
            [new Seen(Kerbin, false), new Seen("Galaxy1", true)]);
        Assert.True(outcome.Ok, outcome.Error);
        var drive = outcome.State.Equipment[KeyB].Drive;
        // 50 MB of drive: the body's 48 MB first, then 2 of the galaxy's 30.
        Assert.Equal(48, drive[Optics.Subject(Optics.Experiment, Mun, ScienceSituation.InSpaceHigh, Kerbin)], 6);
        Assert.Equal(2, drive[Optics.Subject(Optics.Experiment, Mun, ScienceSituation.InSpaceHigh, "Galaxy1")], 6);
        Assert.Equal("Galaxy1", Optics.TargetOf(Optics.Subject(Optics.Experiment, Mun, ScienceSituation.InSpaceHigh, "Galaxy1")));
    }

    [Fact]
    public void No_picture_science_outside_space_or_with_full_drives()
    {
        Assert.False(TelescopeRules.Capture(State(), Content(), [KeyA, KeyB], KeyA, Mun, ScienceSituation.SrfLanded, [new Seen(Kerbin, false)]).Ok);
        var full = TelescopeRules.Capture(State(), Content(), [KeyA], KeyA, Mun, ScienceSituation.InSpaceHigh, [new Seen(Kerbin, false)]);
        Assert.False(full.Ok);
        Assert.Contains("Drives full", full.Error);
    }
}
