using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

public class CommandTests
{
    /// <summary>A campaign with <paramref name="science"/> credited (on MagSpace, worth 20).</summary>
    private static CampaignState Rich(double science) => NewState().WithCredit(MagSpace, science);

    // ---- Instruments ---------------------------------------------------------------------------------------

    [Fact]
    public void EnableInstrument()
    {
        var state = NewState().With(KeyA, Part("magboom"));
        var outcome = CampaignRules.SetInstrumentEnabled(state, KeyA, "polar", true);
        Assert.True(outcome.Ok);
        Assert.Null(outcome.Error);
        Assert.True(outcome.State.Equipment[KeyA].Instruments["polar"].Enabled);
        Assert.False(outcome.State.Equipment[KeyA].Instruments["mag"].Enabled);
        Assert.False(state.Equipment[KeyA].Instruments["polar"].Enabled);
    }

    [Fact]
    public void DisableInstrumentStopsCollectionAndKeepsMaterialUsed()
    {
        var canister = Part("canister", "goo");
        canister = canister with
        {
            Instruments = canister.Instruments.SetItem("goo", new InstrumentState(true, CollectionStatus.Running, 300))
        };
        var outcome = CampaignRules.SetInstrumentEnabled(NewState().With(KeyA, canister), KeyA, "goo", false);
        Assert.True(outcome.Ok);
        Assert.Equal(new InstrumentState(false, CollectionStatus.Stopped, 300), outcome.State.Equipment[KeyA].Instruments["goo"]);
    }

    [Fact]
    public void EnablingKeepsLastStatus()
    {
        var sensor = Part("sensor");
        sensor = sensor with { Instruments = sensor.Instruments.SetItem("temp", new InstrumentState(false, CollectionStatus.DriveFull)) };
        var outcome = CampaignRules.SetInstrumentEnabled(NewState().With(KeyA, sensor), KeyA, "temp", true);
        Assert.Equal(CollectionStatus.DriveFull, outcome.State.Equipment[KeyA].StatusOf("temp"));
    }

    [Fact]
    public void SettingInstrumentToCurrentValueIsNoOp()
    {
        var state = NewState().With(KeyA, Part("sensor", "temp"));
        var outcome = CampaignRules.SetInstrumentEnabled(state, KeyA, "temp", true);
        Assert.True(outcome.Ok);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void InstrumentOnMissingPartRefused()
    {
        var state = NewState();
        var outcome = CampaignRules.SetInstrumentEnabled(state, KeyA, "temp", true);
        Assert.False(outcome.Ok);
        Assert.Contains("no longer exists", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Theory]
    [InlineData("antenna", "temp")]
    [InlineData("sensor", "mag")]
    [InlineData("probe", "spectro")]
    public void InstrumentNotCarriedRefused(string partId, string experiment)
    {
        var state = NewState().With(KeyA, Part(partId));
        var outcome = CampaignRules.SetInstrumentEnabled(state, KeyA, experiment, true);
        Assert.False(outcome.Ok);
        Assert.Contains("does not carry that experiment", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void SlotInstrumentCanBeSwitched()
    {
        var state = NewState().With(KeyA, Part("probe"));
        Assert.True(CampaignRules.SetInstrumentEnabled(state, KeyA, "rad", true).State.Equipment[KeyA].Instruments["rad"].Enabled);
    }

    // ---- Transmitters --------------------------------------------------------------------------------------

    [Fact]
    public void EnableAndDisableTransmitter()
    {
        var state = NewState().With(KeyA, Part("antenna").AntennaOff());
        var on = CampaignRules.SetTransmitterEnabled(state, Content, KeyA, true);
        Assert.True(on.Ok);
        Assert.True(on.State.Equipment[KeyA].TransmitterEnabled);

        var sending = on.State.With(KeyA, on.State.Equipment[KeyA] with { Transmission = TransmissionStatus.Sending });
        var off = CampaignRules.SetTransmitterEnabled(sending, Content, KeyA, false);
        Assert.True(off.Ok);
        Assert.False(off.State.Equipment[KeyA].TransmitterEnabled);
        Assert.Equal(TransmissionStatus.Disabled, off.State.Equipment[KeyA].Transmission);

        Assert.Same(on.State, CampaignRules.SetTransmitterEnabled(on.State, Content, KeyA, true).State);
    }

    [Fact]
    public void TransmitterOnMissingPartRefused()
    {
        var outcome = CampaignRules.SetTransmitterEnabled(NewState(), Content, KeyA, true);
        Assert.False(outcome.Ok);
        Assert.Contains("no longer exists", outcome.Error);
    }

    [Theory]
    [InlineData("sensor")]
    [InlineData("capsule")]
    public void TransmitterOnPartWithoutOneRefused(string partId)
    {
        var state = NewState().With(KeyA, Part(partId));
        var outcome = CampaignRules.SetTransmitterEnabled(state, Content, KeyA, true);
        Assert.False(outcome.Ok);
        Assert.Contains("no transmitter", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void CommandsOnUndefinedPartRefused()
    {
        var state = NewState().With(KeyA, new EquipmentState { PartId = "tank" });
        Assert.False(CampaignRules.SetInstrumentEnabled(state, KeyA, "temp", true).Ok);
        Assert.False(CampaignRules.SetTransmitterEnabled(state, Content, KeyA, true).Ok);
    }

    // ---- Research ------------------------------------------------------------------------------------------

    [Fact]
    public void PurchaseWithInsufficientScienceRefused()
    {
        var state = Rich(4);
        var outcome = CampaignRules.Purchase(state, Content, "comms");
        Assert.False(outcome.Ok);
        Assert.Contains("costs 5 science; 4 available", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void PurchaseWithMissingPrerequisiteRefused()
    {
        var state = Rich(20);
        var outcome = CampaignRules.Purchase(state, Content, "advanced");
        Assert.False(outcome.Ok);
        Assert.Contains("Advanced Science needs an earlier node", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void PurchaseOfOwnedNodeRefused()
    {
        var outcome = CampaignRules.Purchase(Rich(20), Content, "start");
        Assert.False(outcome.Ok);
        Assert.Contains("Start is already researched", outcome.Error);
    }

    [Fact]
    public void PurchaseInSandboxRefused()
    {
        var state = NewState(CampaignMode.Sandbox).WithCredit(MagSpace, 20);
        var outcome = CampaignRules.Purchase(state, Content, "comms");
        Assert.False(outcome.Ok);
        Assert.Contains("Sandbox", outcome.Error);
        Assert.Same(state, outcome.State);
    }

    [Fact]
    public void PurchaseOfUnknownNodeRefused()
    {
        var outcome = CampaignRules.Purchase(Rich(20), Content, "ghost");
        Assert.False(outcome.Ok);
        Assert.Contains("Unknown research node 'ghost'", outcome.Error);
    }

    [Fact]
    public void PurchaseSucceeds()
    {
        var state = Rich(12);
        var outcome = CampaignRules.Purchase(state, Content, "comms");
        Assert.True(outcome.Ok);
        Assert.Equal(7, outcome.State.ScienceBalance, 12);
        Assert.Equal(5, outcome.State.ScienceSpent);
        Assert.Contains("comms", outcome.State.UnlockedNodes);
        Assert.Equal(12, outcome.State.ScienceEarned);

        Assert.Equal(12, state.ScienceBalance);
        Assert.Equal(0, state.ScienceSpent);
        Assert.DoesNotContain("comms", state.UnlockedNodes);
    }

    [Fact]
    public void AllPrerequisitesNeededUnlessAny()
    {
        var state = CampaignRules.Purchase(Rich(20), Content, "science").State;
        Assert.Equal(NodeStatus.MissingPrerequisite, CampaignRules.Status(state, Content, Content.Node("advanced")));
        Assert.Equal(NodeStatus.Available, CampaignRules.Status(state, Content, Content.Node("either")));
        var either = CampaignRules.Purchase(state, Content, "either");
        Assert.True(either.Ok);
        Assert.Equal(7, either.State.ScienceBalance, 12);
    }

    [Fact]
    public void AnyPrerequisiteAcceptsTheOtherBranch()
    {
        var state = CampaignRules.Purchase(Rich(20), Content, "comms").State;
        Assert.True(CampaignRules.Purchase(state, Content, "either").Ok);
    }

    [Fact]
    public void AnyPrerequisiteStillNeedsOne()
    {
        var outcome = CampaignRules.Purchase(Rich(20), Content, "either");
        Assert.False(outcome.Ok);
        Assert.Contains("needs an earlier node", outcome.Error);
    }

    [Fact]
    public void PurchaseWithExactBalanceSucceedsAndChainUnlocks()
    {
        var state = Rich(20).WithCredit(TempLow, 10).WithCredit(RadSpace, 5);
        state = CampaignRules.Purchase(state, Content, "science").State;
        state = CampaignRules.Purchase(state, Content, "comms").State;
        var outcome = CampaignRules.Purchase(state, Content, "advanced");
        Assert.True(outcome.Ok);
        Assert.Equal(0, outcome.State.ScienceBalance, 12);
        Assert.Equal(["advanced", "comms", "science", "start"], outcome.State.UnlockedNodes);
    }

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "science" }, false)]
    [InlineData(new[] { "science", "comms" }, true)]
    public void PrerequisitesMetNeedsAllByDefault(string[] owned, bool met) =>
        Assert.Equal(met, CampaignRules.PrerequisitesMet(Content.Node("advanced"), owned.ToHashSet()));

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "science" }, true)]
    [InlineData(new[] { "comms" }, true)]
    [InlineData(new[] { "start" }, false)]
    public void PrerequisitesMetNeedsOneWhenAny(string[] owned, bool met) =>
        Assert.Equal(met, CampaignRules.PrerequisitesMet(Content.Node("either"), owned.ToHashSet()));

    [Fact]
    public void NodeWithoutPrerequisitesIsAlwaysMet() =>
        Assert.True(CampaignRules.PrerequisitesMet(Content.Node("start"), new HashSet<string>()));

    [Fact]
    public void StatusCoversEveryCase()
    {
        var poor = Rich(4);
        Assert.Equal(NodeStatus.Purchased, CampaignRules.Status(poor, Content, Content.Node("start")));
        Assert.Equal(NodeStatus.InsufficientScience, CampaignRules.Status(poor, Content, Content.Node("comms")));
        Assert.Equal(NodeStatus.MissingPrerequisite, CampaignRules.Status(poor, Content, Content.Node("advanced")));
        Assert.Equal(NodeStatus.Available, CampaignRules.Status(Rich(5), Content, Content.Node("comms")));
        Assert.Equal(NodeStatus.MissingPrerequisite, CampaignRules.Status(Rich(100), Content, Content.Node("advanced")));
    }

    [Fact]
    public void NewStateUnlocksInitialNodesOnly()
    {
        var state = CampaignState.New(Content, CampaignMode.Campaign, 42);
        Assert.Equal(["start"], state.UnlockedNodes);
        Assert.Equal(42, state.UniverseSeconds);
        Assert.NotEqual(Guid.Empty, state.CampaignId);
        Assert.Empty(state.Equipment);
        Assert.Equal(0, state.ScienceBalance);
        Assert.Equal(LinkOverride.None, state.LinkOverride);
    }
}
