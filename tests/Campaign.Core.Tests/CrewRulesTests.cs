using System.Text.Json;
using System.Text.Json.Nodes;
using Campaign.Core.Crew;

namespace Campaign.Core.Tests;

/// <summary>The crew's settings, its number generator, and what time, hiring, flights and losses do to the roster.</summary>
public class CrewRulesTests
{
    private const string Orrin = "Orrin Starling", Tobin = "Tobin Starling", Ewart = "Ewart Starling", Maren = "Maren Starling";
    private const double Day = 86400;

    internal static string CrewJson()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KSA-Reprogrammed.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir?.FullName ?? "", "content", "crew", "crew.json"));
    }

    internal static readonly CrewSettings Settings = CrewSettings.Load(CrewJson());

    /// <summary>The fixtures with an Astronaut Complex taking 5 crew at level 1 and 12 at level 2, and the crew settings.</summary>
    internal static CampaignContent WithCrew(CrewSettings? settings = null) =>
        new CampaignContent(Fixtures.Data() with
        {
            Economy = new EconomySettings(1000,
                [new FacilityDefinition("astronaut", "Astronaut Complex", [100], FacilityLimit.ActiveCrew, [5, 12])])
        }).WithCrew(settings ?? Settings);

    private static readonly CampaignContent Content = WithCrew();
    private static readonly Guid Id = new("11111111-2222-3333-4444-555555555555");

    /// <summary>A new career with a fixed id and plenty of funds, ticked once: veterans mustered, applicants listed.</summary>
    private static CampaignState Mustered(CampaignMode mode = CampaignMode.Campaign, CampaignContent? content = null) =>
        CrewRules.Tick(Fixtures.NewState(mode) with { CampaignId = Id, Funds = 1_000_000 }, content ?? Content);

    private static Kerbal Member(CampaignState state, string name) => state.Crew.Find(name)!;
    private static IEnumerable<Kerbal> Applicants(CampaignState state) => state.Crew.Members.Where(k => !k.Hired);
    private static string First(string name) => name.Split(' ')[0];

    private static CampaignState Ok(Outcome outcome)
    {
        Assert.True(outcome.Ok, outcome.Error);
        return outcome.State;
    }

    private static double WeightOf(CampaignContent content, string body) =>
        content.Contracts.Weight(body) ?? Math.Max(content.Multiplier(body, ScienceSituation.InSpaceHigh), 1);

    private static Kerbal WithCareer(params LogEntry[] career) =>
        new("Test Starling", Gender.Male, "Pilot", 0.5, 0.5) { Hired = true, Career = [.. career] };

    private static LogEntry E(int flight, string type, string body = "") => new(flight, type, body);

    // ---- KspRandom ----------------------------------------------------------------------------------------

    [Fact]
    public void HashStepsByThirtyOne()
    {
        Assert.Equal(0, KspRandom.Hash(""));
        Assert.Equal(97, KspRandom.Hash("a"));
        Assert.Equal(97 * 31 + 98, KspRandom.Hash("ab"));
        Assert.Equal(KspRandom.Hash("Ada Starling"), KspRandom.Hash("Ada Starling"));
        Assert.NotEqual(KspRandom.Hash("Ada Starling"), KspRandom.Hash("Tobin Starling"));
    }

    [Fact]
    public void RandomIsDeterministicAndInRange()
    {
        var one = new KspRandom(12345);
        var two = new KspRandom(12345);
        for (int i = 0; i < 200; i++) Assert.Equal(one.NextDouble(), two.NextDouble());

        var other = new KspRandom(54321);
        Assert.NotEqual(new KspRandom(12345).NextDouble(), other.NextDouble());

        var random = new KspRandom(-7);
        for (int i = 0; i < 2000; i++)
        {
            double d = random.NextDouble();
            Assert.InRange(d, 0, 1);
            Assert.True(d < 1);
            Assert.InRange(random.Next(10), 0, 9);
            Assert.InRange(random.Next(-3, 3), -3, 2);
            Assert.InRange(random.Next(5, 8), 5, 7);
        }
        Assert.Equal(4, random.Next(4, 5));
    }

    // ---- Settings -----------------------------------------------------------------------------------------

    [Fact]
    public void ShippedSettingsLoadClean()
    {
        Assert.Empty(Settings.Problems());
        Assert.True(Settings.Enabled);
        Assert.Equal(["Pilot", "Engineer", "Scientist"], Settings.Traits.Select(t => t.Id));
        Assert.Equal([Orrin, Tobin, Ewart, Maren], Settings.Veterans.Select(v => v.Name));
    }

    [Fact]
    public void InstallNamesReplaceVeteransAndLastName()
    {
        var named = Settings.WithNames(new(["Ann"], ["Bea"], Veterans: ["A X", "B X", "C X", "D X"], LastName: "X"));
        Assert.Equal(["A X", "B X", "C X", "D X"], named.Veterans.Select(v => v.Name));
        Assert.Equal(Settings.Veterans.Select(v => v.Trait), named.Veterans.Select(v => v.Trait));
        Assert.Equal("X", named.LastName);
        Assert.Equal([Orrin, Tobin, Ewart, Maren], Settings.WithNames(new(["Ann"], ["Bea"])).Veterans.Select(v => v.Name));
    }

    [Fact]
    public void VeteranWithUnknownTraitIsRefused()
    {
        var node = JsonNode.Parse(CrewJson(), documentOptions: new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        node["Veterans"]![0]!["Trait"] = "Wizard";
        Assert.Throws<ContentException>(() => CrewSettings.Load(node.ToJsonString()));
    }

    // ---- Make ---------------------------------------------------------------------------------------------

    [Fact]
    public void MakeFollowsFromTheName()
    {
        foreach (string first in Settings.Names.Male.Take(10))
        {
            var a = CrewRules.Make(Settings, first, Gender.Male);
            var b = CrewRules.Make(Settings, first, Gender.Male);
            Assert.Equal(first + " " + Settings.LastName, a.Name);
            Assert.Equal((a.Trait, a.Courage, a.Stupidity, a.Badass), (b.Trait, b.Courage, b.Stupidity, b.Badass));
            Assert.InRange(a.Courage, 0, 1);
            Assert.InRange(a.Stupidity, 0, 1);
            Assert.Contains(a.Trait, Settings.Traits.Select(t => t.Id));
            Assert.Equal(Settings.Traits[Math.Abs(KspRandom.Hash(a.Name)) % 3].Id, a.Trait);
            Assert.False(a.Hired);
        }
    }

    // ---- Tick ---------------------------------------------------------------------------------------------

    [Fact]
    public void FirstTickMustersVeteransOnce()
    {
        var state = Mustered();
        Assert.True(state.Crew.Mustered);
        foreach (string name in new[] { Orrin, Tobin, Ewart, Maren })
        {
            var k = Member(state, name);
            Assert.True(k.Hired);
            Assert.True(k.Veteran);
            Assert.Equal(RosterStatus.Available, k.Status);
        }
        Assert.Equal(4, state.Crew.Members.Count(k => k.Hired));

        // Lost and struck off: not back.
        state = Ok(CrewRules.Dismiss(CrewRules.Killed(state, Content, Ewart), Ewart));
        state = CrewRules.Tick(state with { UniverseSeconds = state.UniverseSeconds + 3 * Day }, Content);
        Assert.Null(state.Crew.Find(Ewart));

        // Let go and gone from the applicants: not back either.
        state = Ok(CrewRules.Sack(state, Content, Tobin));
        Assert.False(Member(state, Tobin).Hired);
        state = CrewRules.Tick(state with { UniverseSeconds = state.UniverseSeconds + 3 * Day }, Content);
        Assert.Null(state.Crew.Find(Tobin));
        Assert.Equal(2, state.Crew.Members.Count(k => k.Hired));
    }

    [Fact]
    public void FirstTickListsApplicants()
    {
        var state = Mustered();
        var applicants = Applicants(state).ToList();
        Assert.InRange(applicants.Count, Settings.Applicants.Target - Settings.Applicants.Fewer, Settings.Applicants.Target + Settings.Applicants.More);
        Assert.InRange(applicants.Count, 7, 12);
        Assert.Equal(applicants.Count, applicants.Select(k => k.Name).Distinct().Count());
        Assert.Equal(state.Crew.Members.Length, state.Crew.Members.Select(k => First(k.Name)).Distinct().Count());
        foreach (var k in applicants)
        {
            Assert.InRange(k.Until, state.UniverseSeconds + Day, state.UniverseSeconds + 2 * Day);
            Assert.Equal(0, k.Until % Day);
        }
        Assert.Equal(1, state.Crew.Drawn);
    }

    [Fact]
    public void TickWithNoTimePassingChangesNothing()
    {
        var state = Mustered();
        Assert.Same(state, CrewRules.Tick(state, Content));
    }

    [Fact]
    public void TickWithinTheStayKeepsTheSameState()
    {
        var later = Mustered() with { UniverseSeconds = 100 };
        Assert.Same(later, CrewRules.Tick(later, Content));
    }

    [Fact]
    public void ApplicantsAreReplacedWhenTheyLeave()
    {
        var state = Mustered();
        var later = CrewRules.Tick(state with { UniverseSeconds = 3 * Day }, Content);
        Assert.Equal(2, later.Crew.Drawn);
        var applicants = Applicants(later).ToList();
        Assert.InRange(applicants.Count, 7, 12);
        Assert.All(applicants, k => Assert.InRange(k.Until, 4 * Day, 5 * Day));
        Assert.Equal(4, later.Crew.Members.Count(k => k.Hired));
    }

    [Fact]
    public void ApplicantsFollowFromCampaignAndDraw()
    {
        string[] Names(CampaignState s) => [.. Applicants(s).Select(k => k.Name + "|" + k.Until)];
        var a = Mustered();
        var b = Mustered();
        Assert.NotSame(a, b);
        Assert.Equal(Names(a), Names(b));
        Assert.Equal(Names(CrewRules.Tick(a with { UniverseSeconds = 3 * Day }, Content)),
            Names(CrewRules.Tick(b with { UniverseSeconds = 3 * Day }, Content)));

        var other = CrewRules.Tick(Fixtures.NewState() with { CampaignId = new Guid("99999999-8888-7777-6666-555555555555") }, Content);
        Assert.NotEqual(Names(a), Names(other));
    }

    [Fact]
    public void WithoutCrewSettingsTickDoesNothing()
    {
        var state = Fixtures.NewState();
        Assert.Same(state, CrewRules.Tick(state, Fixtures.Content));
        var later = state with { UniverseSeconds = 10 * Day };
        Assert.Same(later, CrewRules.Tick(later, Fixtures.Content));
        Assert.Same(later, CrewRules.Tick(later, WithCrew(CrewSettings.None)));
    }

    // ---- Hiring -------------------------------------------------------------------------------------------

    [Fact]
    public void HireCostRisesWithTheCrew()
    {
        var empty = Fixtures.NewState() with { Funds = 1_000_000 };
        Assert.Equal(11066, CrewRules.HireCost(empty, Content));
        double[] expected = [11066, 27185, 40594, 52075];
        for (int n = 0; n < 4; n++) Assert.Equal(expected[n], Settings.Hire.For(n));
        Assert.Equal(62113, CrewRules.HireCost(Mustered(), Content));
        Assert.Equal(0, CrewRules.HireCost(Mustered(CampaignMode.Sandbox), Content));
    }

    [Fact]
    public void HireTakesFundsAndJoins()
    {
        var state = Mustered();
        string name = Applicants(state).First().Name;
        var hired = Ok(CrewRules.Hire(state, Content, name));
        Assert.Equal(state.Funds - 62113, hired.Funds);
        var k = Member(hired, name);
        Assert.True(k.Hired);
        Assert.Equal(RosterStatus.Available, k.Status);
        Assert.Equal(0, k.Until);
        Assert.Equal(5, CrewRules.ActiveCount(hired));
    }

    [Fact]
    public void HireRefusals()
    {
        var state = Mustered();
        string first = Applicants(state).First().Name, second = Applicants(state).Skip(1).First().Name;

        var poor = state with { Funds = 62112 };
        Assert.False(CrewRules.Hire(poor, Content, first).Ok);
        Assert.Same(poor, CrewRules.Hire(poor, Content, first).State);

        Assert.False(CrewRules.Hire(state, Content, "Nobody Starling").Ok);
        Assert.False(CrewRules.Hire(state, Content, Orrin).Ok);

        var full = Ok(CrewRules.Hire(state, Content, first));
        Assert.Equal(5, CrewRules.ActiveLimit(full, Content));
        Assert.False(CrewRules.Hire(full, Content, second).Ok);
        Assert.False(CrewRules.Hire(full, Content, first).Ok);

        var unlimited = full with { Options = full.Options with { FacilityLimits = false } };
        Assert.Equal(double.PositiveInfinity, CrewRules.ActiveLimit(unlimited, Content));
        Assert.True(CrewRules.Hire(unlimited, Content, second).Ok);

        var bigger = full with { Facilities = full.Facilities.Add("astronaut", 2) };
        Assert.Equal(12, CrewRules.ActiveLimit(bigger, Content));
        Assert.True(CrewRules.Hire(bigger, Content, second).Ok);
    }

    [Fact]
    public void SackSendsBackAmongApplicants()
    {
        var state = CrewRules.Recovered(CrewRules.Log(CrewRules.Aboard(Mustered(), "v1", [Orrin]), "v1", CrewRules.Orbit, Fixtures.Kerbin), Content, "v1");
        var career = Member(state, Orrin).Career;
        var sacked = Ok(CrewRules.Sack(state, Content, Orrin));
        var k = Member(sacked, Orrin);
        Assert.False(k.Hired);
        Assert.Equal(career.ToArray(), k.Career.ToArray());
        Assert.Equal(state.UniverseSeconds + Day, k.Until);
        Assert.Equal(state.Funds, sacked.Funds);

        Assert.False(CrewRules.Sack(sacked, Content, Orrin).Ok);
        Assert.False(CrewRules.Sack(state, Content, Applicants(state).First().Name).Ok);
        var aboard = CrewRules.Aboard(state, "v2", [Tobin]);
        Assert.False(CrewRules.Sack(aboard, Content, Tobin).Ok);
        Assert.False(CrewRules.Sack(CrewRules.Killed(state, Content, Ewart), Content, Ewart).Ok);
    }

    [Fact]
    public void DismissOnlyTheLost()
    {
        var state = Mustered();
        Assert.False(CrewRules.Dismiss(state, Orrin).Ok);
        Assert.False(CrewRules.Dismiss(state, Applicants(state).First().Name).Ok);
        Assert.False(CrewRules.Dismiss(state, "Nobody Starling").Ok);

        var dead = CrewRules.Killed(state, Content, Orrin);
        Assert.Null(Ok(CrewRules.Dismiss(dead, Orrin)).Crew.Find(Orrin));

        var missing = CrewRules.Vanished(CrewRules.Aboard(state, "v1", [Tobin]), Content, "v1");
        Assert.Equal(RosterStatus.Missing, Member(missing, Tobin).Status);
        Assert.Null(Ok(CrewRules.Dismiss(missing, Tobin)).Crew.Find(Tobin));
    }

    // ---- Flights ------------------------------------------------------------------------------------------

    [Fact]
    public void AboardAssignsNamedHiredCrew()
    {
        var state = CrewRules.Killed(Mustered(), Content, Ewart);
        string applicant = Applicants(state).First().Name;
        var aboard = CrewRules.Aboard(state, "v1", [Orrin, Tobin, Ewart, applicant]);
        Assert.Equal((RosterStatus.Assigned, "v1"), (Member(aboard, Orrin).Status, Member(aboard, Orrin).Vessel));
        Assert.Equal((RosterStatus.Assigned, "v1"), (Member(aboard, Tobin).Status, Member(aboard, Tobin).Vessel));
        Assert.Equal((RosterStatus.Dead, (string?)null), (Member(aboard, Ewart).Status, Member(aboard, Ewart).Vessel));
        Assert.Equal((RosterStatus.Available, (string?)null), (Member(aboard, Maren).Status, Member(aboard, Maren).Vessel));
        Assert.False(Member(aboard, applicant).Hired);
        Assert.Null(Member(aboard, applicant).Vessel);

        Assert.Same(aboard, CrewRules.Aboard(aboard, "v1", [Orrin, Tobin, Ewart, applicant]));
        Assert.Same(state, CrewRules.Aboard(state, "v1", [applicant, Ewart, "Nobody Starling"]));

        var left = CrewRules.Aboard(aboard, "v1", [Orrin]);
        Assert.Equal("v1", Member(left, Orrin).Vessel);
        Assert.Null(Member(left, Tobin).Vessel);

        var moved = CrewRules.Aboard(aboard, "v2", [Tobin]);
        Assert.Equal((RosterStatus.Assigned, "v2"), (Member(moved, Tobin).Status, Member(moved, Tobin).Vessel));
        Assert.Equal("v1", Member(moved, Orrin).Vessel);
    }

    [Fact]
    public void LogOncePerKindAndBodyForThatVesselsCrew()
    {
        var state = CrewRules.Aboard(CrewRules.Aboard(Mustered(), "v1", [Orrin, Tobin]), "v2", [Maren]);
        var logged = CrewRules.Log(state, "v1", CrewRules.Orbit, Fixtures.Kerbin);
        Assert.Equal([new LogEntry(0, CrewRules.Orbit, Fixtures.Kerbin)], Member(logged, Orrin).Flight.ToArray());
        Assert.Equal([new LogEntry(0, CrewRules.Orbit, Fixtures.Kerbin)], Member(logged, Tobin).Flight.ToArray());
        Assert.Empty(Member(logged, Maren).Flight);
        Assert.Empty(Member(logged, Ewart).Flight);

        Assert.Same(logged, CrewRules.Log(logged, "v1", CrewRules.Orbit, Fixtures.Kerbin));
        Assert.Same(state, CrewRules.Log(state, "v9", CrewRules.Orbit, Fixtures.Kerbin));

        var more = CrewRules.Log(CrewRules.Log(logged, "v1", CrewRules.Orbit, Fixtures.Mun), "v1", CrewRules.Flyby, Fixtures.Kerbin);
        Assert.Equal(3, Member(more, Orrin).Flight.Length);
    }

    [Fact]
    public void RecoveredMovesFlightToCareer()
    {
        var state = CrewRules.Log(CrewRules.Aboard(Mustered() with { Reputation = 3 }, "v1", [Orrin, Tobin]), "v1", CrewRules.Orbit, Fixtures.Kerbin);
        var back = CrewRules.Recovered(state, Content, "v1");
        Assert.Equal(Fixtures.Standing(3, 2 * 25), back.Reputation);
        foreach (string name in new[] { Orrin, Tobin })
        {
            var k = Member(back, name);
            Assert.Equal(RosterStatus.Available, k.Status);
            Assert.Null(k.Vessel);
            Assert.Empty(k.Flight);
            Assert.Equal([new LogEntry(0, CrewRules.Orbit, Fixtures.Kerbin), new LogEntry(0, CrewRules.Recover, Fixtures.Kerbin)], k.Career.ToArray());
        }
        Assert.Same(back, CrewRules.Recovered(back, Content, "v1"));

        // The next flight is numbered on.
        var again = CrewRules.Log(CrewRules.Aboard(back, "v2", [Orrin]), "v2", CrewRules.Flyby, Fixtures.Mun);
        Assert.Equal([new LogEntry(1, CrewRules.Flyby, Fixtures.Mun)], Member(again, Orrin).Flight.ToArray());
    }

    // ---- Losses -------------------------------------------------------------------------------------------

    [Fact]
    public void LostKillsTheCrewAboard()
    {
        var state = CrewRules.Log(CrewRules.Aboard(Mustered(), "v1", [Orrin, Tobin]), "v1", CrewRules.Orbit, Fixtures.Kerbin);
        var lost = CrewRules.Lost(state, Content, "v1");
        Assert.Equal(Fixtures.Standing(0, -10, -10), lost.Reputation);
        foreach (string name in new[] { Orrin, Tobin })
        {
            var k = Member(lost, name);
            Assert.Equal(RosterStatus.Dead, k.Status);
            Assert.Null(k.Vessel);
            Assert.Equal(CrewRules.Die, k.Career[^1].Type);
            Assert.False(k.Active);
        }
        Assert.Equal(RosterStatus.Available, Member(lost, Maren).Status);
        Assert.Equal(2, CrewRules.ActiveCount(lost));
        Assert.Same(lost, CrewRules.Lost(lost, Content, "v1"));
    }

    [Fact]
    public void KilledOnlyTheLivingHired()
    {
        var state = Mustered();
        var dead = CrewRules.Killed(state, Content, Maren);
        Assert.Equal(Fixtures.Standing(0, -10), dead.Reputation);
        Assert.Equal(RosterStatus.Dead, Member(dead, Maren).Status);
        Assert.Equal([new LogEntry(0, CrewRules.Die)], Member(dead, Maren).Career.ToArray());
        Assert.Same(dead, CrewRules.Killed(dead, Content, Maren));
        Assert.Same(state, CrewRules.Killed(state, Content, Applicants(state).First().Name));
        Assert.Same(state, CrewRules.Killed(state, Content, "Nobody Starling"));
    }

    [Fact]
    public void VanishedComeBackAfterTheWait()
    {
        var state = CrewRules.Aboard(Mustered() with { UniverseSeconds = 1000 }, "v1", [Orrin]);
        var gone = CrewRules.Vanished(state, Content, "v1");
        var k = Member(gone, Orrin);
        Assert.Equal(RosterStatus.Missing, k.Status);
        Assert.Null(k.Vessel);
        Assert.Equal(1000 + 7200, k.Until);
        Assert.True(k.Active);
        Assert.Same(gone, CrewRules.Vanished(gone, Content, "v1"));

        Assert.Equal(RosterStatus.Missing, Member(CrewRules.Tick(gone with { UniverseSeconds = 8199 }, Content), Orrin).Status);
        var found = Member(CrewRules.Tick(gone with { UniverseSeconds = 8200 }, Content), Orrin);
        Assert.Equal(RosterStatus.Available, found.Status);
        Assert.Equal(0, found.Until);
        Assert.Empty(found.Flight);
        Assert.Equal(CrewRules.Spawn, found.Career[^1].Type);

        var harsh = WithCrew(Settings with { MissingRespawn = false });
        var given = Member(CrewRules.Tick(gone with { UniverseSeconds = 8200 }, harsh), Orrin);
        Assert.Equal(RosterStatus.Dead, given.Status);
        Assert.Equal(CrewRules.Die, given.Career[^1].Type);
    }

    // ---- Experience ---------------------------------------------------------------------------------------

    [Fact]
    public void OnlyTheCareerCountsUnlessLevelUpIsImmediate()
    {
        double home = WeightOf(Content, Fixtures.Kerbin);
        var k = new Kerbal("Test Starling", Gender.Male, "Pilot", 0.5, 0.5) { Hired = true, Flight = [E(0, CrewRules.Orbit, Fixtures.Kerbin)] };
        Assert.Equal(0, CrewRules.Experience(k, Content));
        Assert.Equal(2 * home, CrewRules.Experience(k, WithCrew(Settings with { ImmediateLevelUp = true })), 9);
    }

    [Fact]
    public void ExperienceIsTheBestPerBodySummed()
    {
        double home = WeightOf(Content, Fixtures.Kerbin), mun = WeightOf(Content, Fixtures.Mun), duna = WeightOf(Content, Fixtures.Duna);
        Assert.Equal(1.5, home);
        Assert.Equal(2, mun);
        Assert.Equal(7, duna);

        Assert.Equal(2 * home, CrewRules.Experience(WithCareer(E(0, CrewRules.Orbit, Fixtures.Kerbin)), Content), 9);
        Assert.Equal(0, CrewRules.Experience(WithCareer(E(0, CrewRules.Land, Fixtures.Kerbin), E(0, CrewRules.Recover, Fixtures.Kerbin)), Content));
        Assert.Equal(1.5 * home, CrewRules.Experience(WithCareer(E(0, CrewRules.Flyby, Fixtures.Kerbin)), Content), 9);

        // Away: flyby 1, escape 1, orbit 1.5, flight 2, land 2.3, flag 2.5; the best of them per body.
        Assert.Equal(1 * mun, CrewRules.Experience(WithCareer(E(0, CrewRules.Flyby, Fixtures.Mun)), Content), 9);
        Assert.Equal(2.5 * mun, CrewRules.Experience(WithCareer(
            E(0, CrewRules.Flyby, Fixtures.Mun), E(0, CrewRules.PlantFlag, Fixtures.Mun), E(0, CrewRules.Land, Fixtures.Mun)), Content), 9);
        Assert.Equal(2.3 * mun, CrewRules.Experience(WithCareer(
            E(0, CrewRules.Land, Fixtures.Mun), E(1, CrewRules.Orbit, Fixtures.Mun)), Content), 9);

        Assert.Equal(2 * home + 2.3 * mun + 1.5 * duna, CrewRules.Experience(WithCareer(
            E(0, CrewRules.Orbit, Fixtures.Kerbin), E(0, CrewRules.Land, Fixtures.Mun), E(0, CrewRules.Recover, Fixtures.Kerbin),
            E(1, CrewRules.Orbit, Fixtures.Duna), E(1, CrewRules.Spawn)), Content), 9);
    }

    [Fact]
    public void TrainingIsWorthALevel()
    {
        double home = WeightOf(Content, Fixtures.Kerbin);
        Assert.Equal(16 * home, CrewRules.Experience(WithCareer(E(0, "Training3", Fixtures.Kerbin)), Content), 9);
        Assert.Null(CrewRules.Worth(Content, E(0, "Training6", Fixtures.Kerbin)));
        Assert.Null(CrewRules.Worth(Content, E(0, "Training0", Fixtures.Kerbin)));
        Assert.Null(CrewRules.Worth(Content, E(0, "Training3")));
    }

    [Fact]
    public void DeathWipesEarlierFlights()
    {
        double home = WeightOf(Content, Fixtures.Kerbin);
        Assert.Equal(0, CrewRules.Experience(WithCareer(
            E(0, CrewRules.Land, Fixtures.Mun), E(1, CrewRules.Orbit, Fixtures.Kerbin), E(1, CrewRules.Die)), Content));
        Assert.Equal(1 * home, CrewRules.Experience(WithCareer(
            E(0, CrewRules.Land, Fixtures.Mun), E(1, CrewRules.Orbit, Fixtures.Kerbin), E(1, CrewRules.Die),
            E(2, CrewRules.Flight, Fixtures.Kerbin)), Content), 9);
    }

    [Fact]
    public void LevelFollowsTheThresholds()
    {
        // A space where every body weighs 1, so the experience is the factors themselves.
        var flat = new CampaignContent(Fixtures.Data() with
        {
            Bodies = [new BodyDefinition("*", 1, 1, 1, 1, 1, 1), new BodyDefinition(Fixtures.Kerbin, 1, 1, 1, 1, 1, 1)]
        }).WithCrew(Settings);
        var state = Fixtures.NewState();
        Assert.Equal(1, WeightOf(flat, "A"));

        Assert.Equal(0, CrewRules.Level(WithCareer(), state, flat));
        Assert.Equal(0, CrewRules.Level(WithCareer(E(0, CrewRules.Flyby, "A")), state, flat));
        Assert.Equal(1, CrewRules.Level(WithCareer(E(0, CrewRules.Flight, "A")), state, flat));
        Assert.Equal(1, CrewRules.Level(WithCareer(E(0, CrewRules.Land, "A"), E(0, CrewRules.Land, "B"), E(0, CrewRules.PlantFlag, "C")), state, flat));
        Assert.Equal(2, CrewRules.Level(WithCareer(E(0, CrewRules.Land, "A"), E(0, CrewRules.Land, "B"), E(0, CrewRules.PlantFlag, "C"),
            E(0, CrewRules.Flyby, "D")), state, flat));
        for (int level = 1; level <= 5; level++)
            Assert.Equal(level, CrewRules.Level(WithCareer(E(0, "Training" + level, "A")), state, flat));
        Assert.Equal(5, CrewRules.Level(WithCareer(E(0, "Training5", "A"), E(0, "Training5", "B")), state, flat));

        Assert.Equal(5, CrewRules.Level(WithCareer(), Fixtures.NewState(CampaignMode.Sandbox), flat));
    }

    [Fact]
    public void SkillsComeWithTheTraitAndTheBestLevelAboardCounts()
    {
        var flat = new CampaignContent(Fixtures.Data() with
        {
            Bodies = [new BodyDefinition("*", 1, 1, 1, 1, 1, 1), new BodyDefinition(Fixtures.Kerbin, 1, 1, 1, 1, 1, 1)]
        }).WithCrew(Settings);
        Kerbal Aboard(string name, string trait, int level, string vessel = "Ship") =>
            new(name, Gender.Male, trait, 0.5, 0.5) { Hired = true, Status = RosterStatus.Assigned, Vessel = vessel, Career = level > 0 ? [E(0, "Training" + level, "A")] : [] };
        var state = Fixtures.NewState() with
        {
            Crew = new([Aboard("A", "Pilot", 1), Aboard("B", "Pilot", 3), Aboard("C", "Engineer", 4), Aboard("D", "Pilot", 5, "Other")])
        };
        Assert.True(CrewRules.Has(flat, state.Crew.Find("A")!, "AutopilotSkill"));
        Assert.False(CrewRules.Has(flat, state.Crew.Find("C")!, "AutopilotSkill"));
        Assert.Equal(3, CrewRules.SkillLevel(state, flat, "Ship", "AutopilotSkill"));
        Assert.Equal(4, CrewRules.SkillLevel(state, flat, "Ship", "RepairSkill"));
        Assert.Equal(-1, CrewRules.SkillLevel(state, flat, "Ship", "ScienceSkill"));
        Assert.Equal(-1, CrewRules.SkillLevel(state, flat, "Nowhere", "AutopilotSkill"));
        // At home, not aboard: no skill on the vessel.
        state = state with { Crew = state.Crew.With(state.Crew.Find("B")! with { Status = RosterStatus.Available, Vessel = null }) };
        Assert.Equal(1, CrewRules.SkillLevel(state, flat, "Ship", "AutopilotSkill"));
        // A sandbox has every level.
        Assert.Equal(5, CrewRules.SkillLevel(state with { Mode = CampaignMode.Sandbox }, flat, "Ship", "AutopilotSkill"));
    }
}
