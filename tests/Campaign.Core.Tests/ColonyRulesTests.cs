using System.Collections.Immutable;
using Campaign.Core.Colonies;
using Campaign.Core.Crew;
using Xunit;

namespace Campaign.Core.Tests;

/// <summary>The colony settings as shipped, and what founding, building, time, shortage and the save do to a colony.</summary>
public class ColonyRulesTests
{
    private const double Day = 86400;
    private const string Air = "O2(g)", Scrub = "LiOH(s)", Water = "H2O(l)", Food = "Food(s)";

    private static string Json()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KSA-Reprogrammed.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir?.FullName ?? "", "content", "colonies", "colonies.json"));
    }

    // Founded at once, as a colony is where the settings say nothing of founding; what founding takes has its own test.
    private static readonly ColonySettings Settings = ColonySettings.Load(Json()) with { Founding = null };
    private static readonly CampaignContent Content = CrewRulesTests.WithCrew().WithColonies(Settings);
    private static readonly Dictionary<string, double> Supplies = new() { [Air] = 30, [Scrub] = 50, [Water] = 100, [Food] = 30, ["Metal"] = 800 };

    private static Kerbal Colonist(string name) => new(name, Gender.Female, "Engineer", 0.5, 0.5) { Hired = true };

    /// <summary>A campaign with two crew at the space center and a colony on the Moon holding a full core's supplies.</summary>
    private static CampaignState Founded(double ore = 0.5)
    {
        var state = Fixtures.NewState(CampaignMode.Sandbox) with { Crew = new CrewRoster([Colonist("Ada"), Colonist("Mae")]) };
        var founded = ColonyRules.Found(state, Content, "Tranquility", "Luna", 0.67, 23.47, Supplies, new Dictionary<string, double> { ["Ore"] = ore });
        Assert.True(founded.Ok, founded.Error);
        return founded.State;
    }

    private static CampaignState At(CampaignState state, double seconds) => ColonyRules.Advance(state with { UniverseSeconds = seconds }, Content);

    private static CampaignState Do(Outcome outcome)
    {
        Assert.True(outcome.Ok, outcome.Error);
        return outcome.State;
    }

    [Fact]
    public void AColonyIsFoundedWithItsCoreAndWhatTheCoreCanHold()
    {
        var state = Fixtures.NewState(CampaignMode.Sandbox);
        var founded = Do(ColonyRules.Found(state, Content, " Tranquility ", "Luna", 0.67, 23.47, new Dictionary<string, double> { [Water] = 5000 }, new Dictionary<string, double>()));
        var colony = Assert.Single(founded.Colonies.Colonies);
        Assert.Equal(("Luna-1", "Tranquility", 100.0), (colony.Id, colony.Name, colony.Stock(Water)));
        Assert.Equal(2, ColonyRules.Housing(colony, Settings, 0));
        Assert.False(ColonyRules.Found(state, Content, "", "Luna", 0, 0, Supplies, Supplies).Ok);
        Assert.False(ColonyRules.Found(state, CrewRulesTests.WithCrew(), "Tranquility", "Luna", 0, 0, Supplies, Supplies).Ok);
    }

    [Fact]
    public void ABuildingIsBuiltInTheLookChosenWhichMayGiveFiguresOfItsOwn()
    {
        // As shipped the looks differ only in model and ground; here the single array gives 2 kW of the farm's 6.
        var solar = Settings.Find("solar")!;
        var settings = Settings with { Buildings = [.. Settings.Buildings.Select(b => b.Id != "solar" ? b : b with { Variants = [solar.Variants![0], solar.Variants[1] with { Power = 2 }] })] };
        var content = Content.WithColonies(settings);
        var state = Do(ColonyRules.Order(Founded(), content, "Luna-1", "solar", 200, 0, "array"));
        var built = state.Colonies.Find("Luna-1")!.Buildings[^1];
        var kind = settings.Kind(built)!;
        Assert.Equal(("array", "Colony_solar_array", 2.0, 6.0), (built.Variant, kind.Model, kind.Power, kind.Footprint));
        // A building saved before its kind had looks stands in the first.
        Assert.Equal("Colony_solar_farm", settings.Kind(built with { Variant = null })!.Model);
        Assert.False(ColonyRules.Order(Founded(), content, "Luna-1", "solar", 200, 0, "nope").Ok);
        var later = ColonyRules.Advance(state with { UniverseSeconds = 3 * Day }, content).Colonies.Find("Luna-1")!;
        Assert.Equal(Settings.Find("core")!.Power + 2, ColonyRules.Power(later, settings, later.Clock).Made, 6);
    }

    [Fact]
    public void ABuildingTakesItsMaterialsAtOnceAndWorksWhenFinished()
    {
        var state = Do(ColonyRules.Order(Founded(), Content, "Luna-1", "solar"));
        Assert.Equal(650, state.Colonies.Find("Luna-1")!.Stock("Metal"));
        state = Do(ColonyRules.Order(state, Content, "Luna-1", "drill"));
        Assert.False(ColonyRules.Order(state, Content, "Luna-1", "habitat").Ok);   // 350 kg of metal left, 400 wanted
        Assert.False(ColonyRules.Order(state, Content, "Luna-1", "core").Ok);

        // The drill is finished on day 4 and digs at half rate on this ground: 250 kg a day, two days of it by day 6.
        var colony = At(state, 6 * Day).Colonies.Find("Luna-1")!;
        Assert.Equal(500, colony.Stock("Ore"), 6);
        Assert.Contains(colony.Log, l => l.Text == "Drill finished." && l.At == 4 * Day);
    }

    [Fact]
    public void AnyStepLengthGivesTheSameColony()
    {
        var ordered = Do(ColonyRules.Order(Do(ColonyRules.Order(Do(ColonyRules.Order(Founded(), Content, "Luna-1", "solar")), Content, "Luna-1", "drill")), Content, "Luna-1", "smelter") is { Ok: true } all
            ? all : ColonyRules.Order(Founded(), Content, "Luna-1", "solar"));
        ordered = Do(ColonyRules.Post(ordered, Content, "Luna-1", "Ada"));
        var once = At(ordered, 20 * Day).Colonies.Find("Luna-1")!;
        var stepped = ordered;
        for (int hour = 1; hour <= 20 * 24; hour++) stepped = At(stepped, hour * 3600.0);
        var many = stepped.Colonies.Find("Luna-1")!;
        foreach (string resource in once.Stocks.Keys.Union(many.Stocks.Keys))
            Assert.Equal(once.Stock(resource), many.Stock(resource), 4);
    }

    [Fact]
    public void BuildingsBeyondThePowerGoDarkLastBuiltFirst()
    {
        // The core gives 3 kW: a drill (4 kW) cannot run until a solar field (6 kW) stands; a smelter (5 more) then just fits, a second does not.
        var state = Founded() with { UniverseSeconds = 0 };
        state = Do(ColonyRules.Move(state, Content, "Luna-1", "Metal", 0));
        state = Do(ColonyRules.Order(state, Content, "Luna-1", "drill"));
        Assert.DoesNotContain(ColonyRules.Running(At(state, 5 * Day).Colonies.Find("Luna-1")!, Settings, 5 * Day), b => b.Id == "drill");
        state = Do(ColonyRules.Order(At(state, 5 * Day), Content, "Luna-1", "solar"));
        state = Do(ColonyRules.Order(state, Content, "Luna-1", "smelter"));
        var colony = At(state, 10 * Day).Colonies.Find("Luna-1")!;
        var running = ColonyRules.Running(colony, Settings, 10 * Day).Select(b => b.Id).ToList();
        Assert.Equal(["core", "drill", "solar", "smelter"], running);
        Assert.Equal((9.0, 9.0), ColonyRules.Power(colony, Settings, 10 * Day));
        state = Do(ColonyRules.Move(At(state, 10 * Day), Content, "Luna-1", "Metal", 350 - At(state, 10 * Day).Colonies.Find("Luna-1")!.Stock("Metal")));
        state = At(Do(ColonyRules.Order(state, Content, "Luna-1", "smelter")), 15 * Day);
        Assert.Equal(1, ColonyRules.Running(state.Colonies.Find("Luna-1")!, Settings, 15 * Day).Count(b => b.Id == "smelter"));
        Assert.Equal((9.0, 14.0), ColonyRules.Power(state.Colonies.Find("Luna-1")!, Settings, 15 * Day));
    }

    [Fact]
    public void ColonistsUseTheGamesRationsAndTheForecastSaysForHowLong()
    {
        var state = Do(ColonyRules.Post(Founded(), Content, "Luna-1", "Ada"));
        state = Do(ColonyRules.Post(state, Content, "Luna-1", "Mae"));
        Assert.False(ColonyRules.Post(state, Content, "Luna-1", "Ada").Ok);
        var colony = state.Colonies.Find("Luna-1")!;
        var left = ColonyRules.Forecast(colony, Settings, 2);
        Assert.Equal(30 / (0.895 * 2), left[Air] / Day, 6);     // 16.8 days of oxygen for two
        Assert.Equal(100 / (3.2 * 2), left[Water] / Day, 6);
        Assert.Equal(0, ColonyRules.SelfSufficiency(colony, Settings, 2));
        Assert.Equal(double.PositiveInfinity, ColonyRules.Forecast(colony, Settings, 0)[Air]);

        var later = At(state, 10 * Day).Colonies.Find("Luna-1")!;
        Assert.Equal(30 - 0.895 * 2 * 10, later.Stock(Air), 6);
        Assert.Equal(2, ColonyRules.Colonists(At(state, 10 * Day), later).Count());

        // A third has no bed in a core for two.
        var crowded = state with { Crew = new CrewRoster(state.Crew.Members.Add(Colonist("Zoe"))) };
        Assert.False(ColonyRules.Post(crowded, Content, "Luna-1", "Zoe").Ok);
        Assert.Equal(RosterStatus.Available, Do(ColonyRules.Recall(state, Content, "Mae")).Crew.Find("Mae")!.Status);
    }

    [Fact]
    public void LeftWithoutSuppliesTheColonistsDieAsCrewDo()
    {
        var state = Do(ColonyRules.Post(Founded(), Content, "Luna-1", "Ada"));
        // Scrubber canisters go first: 50 kg at 1.5333 a day is 32.6 days, and 8 hours without kill.
        var alive = At(state, 32 * Day);
        Assert.Equal(RosterStatus.Assigned, alive.Crew.Find("Ada")!.Status);
        var dead = At(alive, 33 * Day);
        Assert.Equal(RosterStatus.Dead, dead.Crew.Find("Ada")!.Status);
        Assert.Equal(RosterStatus.Available, dead.Crew.Find("Mae")!.Status);
        var colony = dead.Colonies.Find("Luna-1")!;
        Assert.Contains(colony.Log, l => l.Text.Contains("died"));
        Assert.Empty(ColonyRules.Colonists(dead, colony));
        // And a delivery in time saves them.
        var saved = At(Do(ColonyRules.Move(alive, Content, "Luna-1", Scrub, 40)), 33 * Day);
        Assert.Equal(RosterStatus.Assigned, saved.Crew.Find("Ada")!.Status);
        Assert.False(ColonyRules.Move(alive, Content, "Luna-1", Scrub, 500).Ok);
        Assert.False(ColonyRules.Move(alive, Content, "Luna-1", "Metal", -5000).Ok);
    }

    [Fact]
    public void CrewMoveInOffAVesselStandingThereAndLeaveAboardOne()
    {
        var founded = Founded();
        var state = founded with { Crew = founded.Crew.With(founded.Crew.Find("Ada")! with { Status = RosterStatus.Assigned, Vessel = "Lander" }) };
        state = Do(ColonyRules.Post(state, Content, "Luna-1", "Ada"));
        Assert.False(ColonyRules.Post(state, Content, "Luna-1", "Ada").Ok);   // already lives there
        state = Do(ColonyRules.Recall(state, Content, "Ada", "Lander"));
        Assert.Equal((RosterStatus.Assigned, "Lander"), (state.Crew.Find("Ada")!.Status, state.Crew.Find("Ada")!.Vessel));
        Assert.Empty(ColonyRules.Colonists(state, state.Colonies.Find("Luna-1")!));

        // A sandbox's crew is the game's alone: one the campaign does not list is listed as they move in; a career's must be hired.
        var bill = Do(ColonyRules.Post(state, Content, "Luna-1", "Ben Starling")).Crew.Find("Ben Starling");
        Assert.Equal((true, "colony:Luna-1"), (bill?.Hired, bill?.Vessel));
        Assert.False(ColonyRules.Post(state with { Mode = CampaignMode.Campaign }, Content, "Luna-1", "Ben Starling").Ok);
    }

    [Fact]
    public void FoundingTakesBuildersMaterialsAndTime()
    {
        var content = Content.WithColonies(Settings with { Founding = new Founding(2, new Dictionary<string, double> { ["Metal"] = 500 }, 3) });
        var state = Fixtures.NewState(CampaignMode.Sandbox);
        var none = new Dictionary<string, double>();
        Assert.False(ColonyRules.Found(state, content, "Tranquility", "Luna", 0, 0, Supplies, none, builders: 1).Ok);
        Assert.False(ColonyRules.Found(state, content, "Tranquility", "Luna", 0, 0, new Dictionary<string, double> { ["Metal"] = 499 }, none, builders: 2).Ok);
        var founded = Do(ColonyRules.Found(state, content, "Tranquility", "Luna", 0, 0, Supplies, none, builders: 2));
        var colony = founded.Colonies.Find("Luna-1")!;
        Assert.Equal((300.0, 3 * Day), (colony.Stock("Metal"), colony.Buildings[0].Ready));
        // Until the core stands there is no power, no bed and no room for a delivery.
        Assert.Equal((0, 0.0), (ColonyRules.Housing(colony, content.Colonies, Day), ColonyRules.Power(colony, content.Colonies, Day).Made));
        Assert.False(ColonyRules.Move(founded, content, "Luna-1", Water, 1).Ok);
        var built = ColonyRules.Advance(founded with { UniverseSeconds = 3 * Day }, content).Colonies.Find("Luna-1")!;
        Assert.Equal(2, ColonyRules.Housing(built, content.Colonies, 3 * Day));
        Assert.Contains(built.Log, l => l.Text == "Core finished." && l.At == 3 * Day);
    }

    [Fact]
    public void BuildingsThatTakeGroundStandClearOfEachOther()
    {
        var state = Do(ColonyRules.Order(Founded(), Content, "Luna-1", "pad"));
        state = Do(ColonyRules.Move(state, Content, "Luna-1", "Metal", 300));
        state = Do(ColonyRules.Order(state, Content, "Luna-1", "pad"));
        state = Do(ColonyRules.Order(state, Content, "Luna-1", "solar"));
        var built = state.Colonies.Find("Luna-1")!.Buildings;
        var (first, second) = (built[1], built[2]);
        Assert.Equal((230.0, 0.0), (first.East, first.North));
        Assert.True(Math.Sqrt(Math.Pow(first.East - second.East, 2) + Math.Pow(first.North - second.North, 2)) >= 240);
        // The solar field takes ground too, clear of both pads; so does everything with a model.
        Assert.Null(ColonyRules.Blocked(state.Colonies.Find("Luna-1")! with { Buildings = built.RemoveAt(3) }, Settings, Settings.Find("solar")!, built[3].East, built[3].North));
        Assert.NotEqual((0.0, 0.0), (built[3].East, built[3].North));
        var back = ColonySave.Decode(ColonySave.Encode(state.Colonies)).Find("Luna-1")!.Buildings;
        Assert.Equal(built.AsEnumerable(), back.AsEnumerable());
    }

    [Fact]
    public void ColoniesComeBackFromTheirSaveElement()
    {
        var state = At(Do(ColonyRules.Order(Do(ColonyRules.Post(Founded(), Content, "Luna-1", "Ada")), Content, "Luna-1", "solar")), 3 * Day);
        var back = ColonySave.Decode(ColonySave.Encode(state.Colonies));
        var (was, now) = (state.Colonies.Find("Luna-1")!, back.Find("Luna-1")!);
        Assert.Equal(was with { Buildings = [], Stocks = was.Stocks.Clear(), Deposits = was.Deposits.Clear(), Deprived = was.Deprived.Clear(), Log = [] },
            now with { Buildings = [], Stocks = now.Stocks.Clear(), Deposits = now.Deposits.Clear(), Deprived = now.Deprived.Clear(), Log = [] });
        Assert.Equal(was.Buildings.AsEnumerable(), now.Buildings.AsEnumerable());
        Assert.Equal(was.Stocks.AsEnumerable(), now.Stocks.AsEnumerable());
        Assert.Equal(was.Log.AsEnumerable(), now.Log.AsEnumerable());
        Assert.Null(ColonySave.Encode(ColonyBook.Empty));
        Assert.Same(ColonyBook.Empty, ColonySave.Decode(null));
        Assert.Throws<SaveException>(() => ColonySave.Decode(ColonySave.Encode(new ColonyBook([was, was]))));
    }
}
