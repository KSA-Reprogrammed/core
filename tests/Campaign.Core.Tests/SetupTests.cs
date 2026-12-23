using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>CampaignRules.SetSetup: choosing the experiment in a configurable slot.</summary>
public class SetupTests
{
    private static readonly VesselConditions Pad = Landed().NoLink();

    /// <summary>A fresh probe (slot 0 holds rad) at KeyA, in a campaign with the given research.</summary>
    private static CampaignState Probe(params string[] nodes) => NewState().WithNodes(nodes).With(KeyA, Part("probe"));

    private static Outcome Set(CampaignState state, int slot, string experiment, VesselConditions? at = null) =>
        CampaignRules.SetSetup(state, Content, KeyA, slot, experiment, at ?? Pad);

    private static void Refused(CampaignState state, Outcome outcome, string fragment)
    {
        Assert.False(outcome.Ok);
        Assert.Contains(fragment, outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void MissingPartRefused()
    {
        var state = NewState();
        Refused(state, Set(state, 0, "rad"), "no longer exists");
    }

    [Theory]
    [InlineData("sensor")]
    [InlineData("antenna")]
    public void PartWithoutSlotsRefused(string partId)
    {
        var state = NewState().With(KeyA, Part(partId));
        Refused(state, Set(state, 0, "rad"), "no configurable slot");
    }

    [Fact]
    public void UndefinedPartRefused()
    {
        var state = NewState().With(KeyA, new EquipmentState { PartId = "tank" });
        Refused(state, Set(state, 0, "rad"), "no configurable slot");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(5)]
    public void SlotOutsideCountRefused(int slot)
    {
        var state = Probe("science");
        if (slot == 1) state = Probe();
        Refused(state, Set(state, slot, "spectro"), "slot is not available");
    }

    [Fact]
    public void InOrbitRefusedInCampaign()
    {
        var state = Probe("science");
        Refused(state, Set(state, 0, "spectro", Orbit), "only be changed on the ground at Kerbin");
    }

    [Fact]
    public void LandedElsewhereRefusedInCampaign()
    {
        var state = Probe("science");
        Refused(state, Set(state, 0, "spectro", Landed(MunFacts)), "only be changed on the ground at Kerbin");
    }

    [Fact]
    public void SplashedAtHomeAllowed() => Assert.True(Set(Probe("science"), 0, "spectro", Splashed()).Ok);

    [Fact]
    public void AnywhereAllowedInSandbox()
    {
        var state = NewState(CampaignMode.Sandbox).With(KeyA, Part("probe"));
        var outcome = Set(state, 0, "imaging", InOrbit(body: MunFacts));
        Assert.True(outcome.Ok);
        Assert.Equal(["imaging", ""], outcome.State.Equipment[KeyA].Setups.ToArray());
    }

    [Fact]
    public void SameChoiceIsNoOp()
    {
        var state = Probe();
        var outcome = Set(state, 0, "rad");
        Assert.True(outcome.Ok);
        Assert.Same(state, outcome.State);
    }

    [Theory]
    [InlineData("temp")]
    [InlineData("goo")]
    [InlineData("ghost")]
    public void ExperimentOutsideTheGroupRefused(string experiment)
    {
        var state = Probe();
        Refused(state, Set(state, 0, experiment), "does not fit this part");
    }

    [Fact]
    public void LockedSetupRefusedWithNodeName()
    {
        var state = Probe("science");
        Refused(state, Set(state, 0, "imaging"), "Imager needs \"Advanced Science\" researched first");
    }

    [Fact]
    public void DuplicateRefused()
    {
        var state = Probe("science");
        Refused(state, Set(state, 1, "rad"), "already installed in another slot");
    }

    [Fact]
    public void ReplacingSwapsTheInstrument()
    {
        var state = NewState().WithNodes("science").With(KeyA, Part("probe", "rad").WithData(RadSpace, 2));
        var outcome = Set(state, 0, "spectro");
        Assert.True(outcome.Ok);
        var probe = outcome.State.Equipment[KeyA];
        Assert.Equal(["spectro", ""], probe.Setups.ToArray());
        Assert.Equal(["spectro"], probe.Instruments.Keys);
        Assert.Equal(new InstrumentState(), probe.Instruments["spectro"]);
        Assert.Equal(2, probe.Stored(RadSpace)); // stored data is not tied to the instrument
    }

    [Fact]
    public void EmptyingASlotRemovesItsInstrument()
    {
        var outcome = Set(Probe(), 0, "");
        Assert.True(outcome.Ok);
        Assert.Equal([""], outcome.State.Equipment[KeyA].Setups.ToArray());
        Assert.Empty(outcome.State.Equipment[KeyA].Instruments);
    }

    [Fact]
    public void EmptyingAnEmptySlotIsNoOp()
    {
        var state = Probe("science").With(KeyA, Part("probe") with { Setups = ["rad", ""] });
        var outcome = Set(state, 1, "");
        Assert.True(outcome.Ok);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void FillingAnEmptySlotAddsAnInstrument()
    {
        var emptied = Set(Probe(), 0, "").State;
        var outcome = Set(emptied, 0, "rad");
        Assert.True(outcome.Ok);
        Assert.Equal(["rad"], outcome.State.Equipment[KeyA].Setups.ToArray());
        Assert.Equal(["rad"], outcome.State.Equipment[KeyA].Instruments.Keys);
    }

    [Fact]
    public void SlotUpgradePadsOlderPart()
    {
        // The probe was built with one slot; research since then gives it a second.
        var state = Probe();
        Assert.Equal(["rad"], state.Equipment[KeyA].Setups.ToArray());
        state = state.WithNodes("science");
        var outcome = Set(state, 1, "spectro");
        Assert.True(outcome.Ok);
        Assert.Equal(["rad", "spectro"], outcome.State.Equipment[KeyA].Setups.ToArray());
        Assert.Equal(["rad", "spectro"], outcome.State.Equipment[KeyA].Instruments.Keys);
    }

    [Fact]
    public void MovingAnExperimentNeedsTheOldSlotEmptiedFirst()
    {
        var state = Probe("science");
        state = Set(state, 0, "").State;
        var outcome = Set(state, 1, "rad");
        Assert.True(outcome.Ok);
        Assert.Equal(["", "rad"], outcome.State.Equipment[KeyA].Setups.ToArray());
    }

    [Fact]
    public void NewInstrumentStartsOff()
    {
        var outcome = Set(Probe("science"), 1, "spectro");
        Assert.False(outcome.State.Equipment[KeyA].Instruments["spectro"].Enabled);
    }

    [Theory]
    [InlineData(Contact.Landed, true)]
    [InlineData(Contact.Splashed, true)]
    [InlineData(Contact.None, false)]
    public void AtHomeNeedsContactWithTheHomeBody(Contact contact, bool atHome)
    {
        Assert.Equal(atHome, CampaignRules.AtHome(Content, Landed(contact: contact)));
        Assert.False(CampaignRules.AtHome(Content, Landed(MunFacts, contact: contact)));
    }
}
