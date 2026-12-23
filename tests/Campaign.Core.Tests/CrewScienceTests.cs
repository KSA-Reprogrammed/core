using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>Crew science: experiments that need crew or a building's level, samples gathered on the spot, carrying data, laboratories.</summary>
public class CrewScienceTests
{
    /// <summary>2 MB at 1 MB/s, 1 J/s, worth 4; needs crew.</summary>
    private static ExperimentDefinition Report() => new("report", "Report", 4, 2, 2, 1, ["Surface@Biomes", "Space"], Crewed: true);
    /// <summary>A sample gathered on the spot: 512 MB at 8 MB/s, no power, worth 16; the astronaut building at level 2.</summary>
    private static ExperimentDefinition Soil() => new("soil", "Soil", 16, 512, 64, 0, ["SrfLanded@Biomes"], Gathered: true,
        Needs: new FacilityNeed("astronaut", 2));

    private static readonly CampaignContent Crewed = new(Data() with
    {
        Experiments = [.. Data().Experiments, Report(), Soil()],
        Equipment =
        [
            .. Data().Equipment,
            new EquipmentDefinition("pod", Experiments: ["report"], Drive: new DriveDefinition(10, 1)),
            new EquipmentDefinition("suit", Experiments: ["soil"], Drive: new DriveDefinition(0, 0, Unlimited: true)),
            new EquipmentDefinition("lab", Drive: new DriveDefinition(1000, 2), Lab: new LabDefinition(1, 1, "Scientist"))
        ],
        TechNodes = [.. Data().TechNodes.Select(n => n.Id == "start" ? n with { Parts = [.. n.Parts, "pod", "suit", "lab"] } : n)],
        Economy = new EconomySettings(0, [new FacilityDefinition("astronaut", "Astronaut Complex", [100])])
    });

    private static readonly SubjectId SoilTropics = Subject("soil", Kerbin, ScienceSituation.SrfLanded, "Tropics");
    private static readonly SubjectId SoilNorth = Subject("soil", Kerbin, ScienceSituation.SrfLanded, "NorthMid");
    private static readonly SubjectId ReportSpace = Subject("report", Kerbin, ScienceSituation.Space);

    private static CampaignState State(CampaignMode mode = CampaignMode.Campaign) => CampaignState.New(Crewed, mode, 0);

    private static EquipmentState Fitted(string partId, params string[] enabled)
    {
        Crewed.TryEquipment(partId, out var definition);
        var equipment = CampaignRules.NewEquipment(State(), Crewed, definition);
        foreach (string id in enabled) equipment = equipment.Enable(id);
        return equipment;
    }

    private static VesselConditions With(VesselConditions conditions, params Crewman[] crew) => conditions with { Crew = crew };
    private static Crewman Scientist(PartKey part, int level = 0) => new("Bob", part, "Scientist", level);

    private static VesselStepResult Run(CampaignState state, VesselConditions conditions, double seconds, IPowerSource? power = null) =>
        VesselSimulation.Step(Crewed, state, state.Equipment, conditions, seconds, power ?? Unlimited());

    [Fact]
    public void CrewedExperimentWaitsForSomeoneAboard()
    {
        var state = State().With(KeyA, Fitted("pod", "report"));
        var empty = Run(state, OrbitBlocked, 10);
        Assert.Equal(CollectionStatus.NoCrew, empty.Get(KeyA).StatusOf("report"));
        Assert.Equal(0, empty.Get(KeyA).StoredMb);

        var manned = Run(state, With(OrbitBlocked, new Crewman("Jeb", KeyA, "Pilot", 0)), 10);
        Assert.Equal(2, manned.Get(KeyA).Stored(ReportSpace), 12);
    }

    [Fact]
    public void GatheredSampleWaitsForTheBuildingThenNeverRunsOut()
    {
        var state = State().With(KeyA, Fitted("suit", "soil"));
        var locked = Run(state, Landed().NoLink(), 100);
        Assert.Equal(CollectionStatus.Locked, locked.Get(KeyA).StatusOf("soil"));

        state = state with { Facilities = state.Facilities.SetItem("astronaut", 2) };
        var here = Run(state, Landed().NoLink(), 100);
        Assert.Equal(512, here.Get(KeyA).Stored(SoilTropics), 9);
        Assert.Equal(0, here.Get(KeyA).Instruments["soil"].SampleUsedMb);
        Assert.Empty(here.Deliveries);

        // Another biome: a second full sample, the pockets have no limit.
        state = CampaignRules.Commit(state, Crewed, here, 100);
        var there = Run(state, Landed(latitude: 45).NoLink(), 100);
        Assert.Equal(512, there.Get(KeyA).Stored(SoilNorth), 9);
        Assert.Equal(1024, VesselSimulation.Stored(Crewed, there.Get(KeyA), samples: true), 9);

        Assert.Null(VesselSimulation.Barred(State(CampaignMode.Sandbox), Soil(), Landed()));
    }

    [Fact]
    public void LabTurnsSamplesIntoFilesAtItsRate()
    {
        var state = State().With(KeyA, Fitted("pod").WithData(SoilTropics, 512)).With(KeyB, Fitted("lab"));
        var power = Unlimited();
        var result = Run(state, With(OrbitBlocked, Scientist(KeyB)), 100, power);
        Assert.Equal(LabStatus.Analysing, result.Get(KeyB).Lab);
        Assert.Equal(412, result.Get(KeyA).Stored(SoilTropics), 9);
        Assert.Equal(100, result.Get(KeyB).Analysed[SoilTropics], 9);
        Assert.Equal(100, power.SuppliedTo(KeyB), 9);

        // Each level adds a fifth, up to twice the rate.
        Assert.Equal(140, Run(state, With(OrbitBlocked, Scientist(KeyB, 2)), 100).Get(KeyB).Analysed[SoilTropics], 9);
        Assert.Equal(200, Run(state, With(OrbitBlocked, Scientist(KeyB, 5), Scientist(KeyB, 3)), 100).Get(KeyB).Analysed[SoilTropics], 9);
    }

    [Fact]
    public void LabNeedsItsResearcherInItsOwnPart()
    {
        var state = State().With(KeyA, Fitted("pod").WithData(SoilTropics, 512)).With(KeyB, Fitted("lab"));
        Assert.Equal(LabStatus.NoResearcher, Run(state, With(OrbitBlocked, Scientist(KeyA)), 100).Get(KeyB).Lab);
        Assert.Equal(LabStatus.NoResearcher, Run(state, With(OrbitBlocked, new Crewman("Jeb", KeyB, "Pilot", 5)), 100).Get(KeyB).Lab);
        Assert.Equal(LabStatus.Idle, Run(State().With(KeyB, Fitted("lab")), With(OrbitBlocked, Scientist(KeyB)), 100).Get(KeyB).Lab);
        // A sample whose subject is fully credited is not worth the lab's time.
        Assert.Equal(LabStatus.Idle, Run(state.WithCredit(SoilTropics, 16), With(OrbitBlocked, Scientist(KeyB)), 100).Get(KeyB).Lab);
    }

    [Fact]
    public void AnalysedFilesGoOutLikeAnyFileAndCountWhenRecovered()
    {
        var state = State().With(KeyA, Fitted("pod").WithData(SoilTropics, 512)).With(KeyB, Fitted("lab")).With(KeyC, Fitted("antenna"));
        var linked = Run(state, With(Orbit, Scientist(KeyB)), 100);
        Assert.Equal(100, linked.Delivered(SoilTropics), 9);
        Assert.True(linked.Get(KeyB).Analysed.IsEmpty);

        var offline = CampaignRules.Commit(state, Crewed, Run(state, With(OrbitBlocked, Scientist(KeyB)), 100), 100);
        var sent = Run(offline, Orbit, 10);
        Assert.Equal(10, sent.Delivered(SoilTropics), 9);
        Assert.Equal(90, sent.Get(KeyB).Analysed[SoilTropics], 9);

        var home = CampaignRules.Recover(offline, Crewed, [KeyA, KeyB, KeyC], Landed());
        Assert.True(home.Ok);
        Assert.Equal(16, home.State.Credited(SoilTropics), 9);
        Assert.False(home.State.Equipment[KeyB].HoldsData);
    }

    [Fact]
    public void LabStopsWhenItsDriveIsFull()
    {
        var full = Fitted("lab") with { Analysed = Fitted("lab").Analysed.Add(SoilNorth, 1000) };
        var state = State().With(KeyA, Fitted("pod").WithData(SoilTropics, 512)).With(KeyB, full);
        var result = Run(state, With(OrbitBlocked, Scientist(KeyB)), 100);
        Assert.Equal(LabStatus.NoRoom, result.Get(KeyB).Lab);
        Assert.Equal(512, result.Get(KeyA).Stored(SoilTropics));
    }

    [Fact]
    public void TransferMovesTheMostValuableFirstAsFarAsThereIsRoom()
    {
        var suit = Fitted("suit").WithData(SoilTropics, 512).WithData(SoilNorth, 512).WithData(ReportSpace, 2);
        var state = State().WithCredit(SoilNorth, 8).With(KeyA, suit).With(KeyB, Fitted("pod").WithData(GooKerbin, 400)).With(KeyC, Fitted("canister"));
        var moved = CampaignRules.Transfer(state, Crewed, [KeyA], [KeyB, KeyC]);
        Assert.True(moved.Ok);
        var pod = moved.State.Equipment[KeyB];
        // 624 MB of sample room: the untouched subject goes whole, then what fits of the half-credited one; the
        // canister's private drive takes nothing.
        Assert.Equal(2, pod.Stored(ReportSpace));
        Assert.Equal(512, pod.Stored(SoilTropics));
        Assert.Equal(112, pod.Stored(SoilNorth), 9);
        Assert.Equal(400, moved.State.Equipment[KeyA].Stored(SoilNorth), 9);
        Assert.True(moved.State.Equipment[KeyC].Drive.IsEmpty);
        Assert.Equal(1, pod.DriveResets);
        Assert.Equal(1, moved.State.Equipment[KeyA].DriveResets);

        Assert.False(CampaignRules.Transfer(State().With(KeyA, Fitted("suit")).With(KeyB, Fitted("pod")), Crewed, [KeyA], [KeyB]).Ok);
    }

    [Fact]
    public void AStepComputedBeforeATransferIsDropped()
    {
        var state = State().With(KeyA, Fitted("pod", "report").WithData(ReportSpace, 1)).With(KeyB, Fitted("suit"));
        var stale = Run(state, With(OrbitBlocked, new Crewman("Jeb", KeyA, "Pilot", 0)), 1);
        var moved = CampaignRules.Transfer(state, Crewed, [KeyA], [KeyB]).State;
        var after = CampaignRules.Commit(moved, Crewed, stale, 1);
        Assert.Equal(1, after.Equipment[KeyB].Stored(ReportSpace));
        Assert.Equal(0, after.Equipment[KeyA].Stored(ReportSpace));
    }

    [Fact]
    public void CleaningReadiesUsedSampleInstruments()
    {
        var state = State().With(KeyA, Fitted("canister").WithSampleUsed("goo", 1024));
        var cleaned = CampaignRules.Clean(state, [KeyA]);
        Assert.True(cleaned.Ok);
        Assert.Equal(0, cleaned.State.Equipment[KeyA].Instruments["goo"].SampleUsedMb);
        Assert.False(CampaignRules.Clean(cleaned.State, [KeyA]).Ok);
    }

    [Fact]
    public void AnalysedFilesAreSaved()
    {
        var state = State().With(KeyB, Fitted("lab") with { Analysed = Fitted("lab").Analysed.Add(SoilTropics, 12.5) });
        var save = new CampaignSave(Guid.NewGuid(), state, Locations(state));
        var decoded = SaveCodec.Decode(SaveCodec.Encode(save), Crewed);
        Assert.Equal(12.5, decoded.State.Equipment[KeyB].Analysed[SoilTropics]);
    }

    [Fact]
    public void ContentChecksTheNewFields()
    {
        Assert.Throws<ContentException>(() => new CampaignContent(Data() with { Experiments = [.. Data().Experiments, Soil()] }));
        Assert.Throws<ContentException>(() => new CampaignContent(Data() with
        {
            Equipment = [.. Data().Equipment, new EquipmentDefinition("lab", Lab: new LabDefinition(1, 1, "Scientist"))],
            TechNodes = [.. Data().TechNodes.Select(n => n.Id == "start" ? n with { Parts = [.. n.Parts, "lab"] } : n)]
        }));
    }
}
