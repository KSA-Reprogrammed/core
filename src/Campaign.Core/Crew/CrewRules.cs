using System.Collections.Immutable;

namespace Campaign.Core.Crew;

/// <summary>
/// The crew's rules, as KSP1's: who applies, what hiring costs,
/// what a flight is remembered for and what that is worth. Pure, as all the campaign's rules; without crew settings
/// in the content each leaves the state as it is.
/// </summary>
public static class CrewRules
{
    public const string Flight = "Flight", Suborbit = "Suborbit", Orbit = "Orbit", Flyby = "Flyby", Escape = "Escape", Land = "Land",
        PlantFlag = "PlantFlag", Recover = "Recover", Die = "Die", Spawn = "Spawn", Training = "Training";

    /// <summary>The crew member a first name makes: courage, stupidity, daring and trait all follow from the full name.</summary>
    public static Kerbal Make(CrewSettings settings, string firstName, Gender gender) => Named(settings, firstName + " " + settings.LastName, gender);

    /// <summary>The crew member a full name makes, as <see cref="Make"/>; no trait where the settings have none.</summary>
    public static Kerbal Named(CrewSettings settings, string name, Gender gender)
    {
        int hash = KspRandom.Hash(name);
        var random = new KspRandom(hash);
        double courage = (float)random.NextDouble(), stupidity = (float)random.NextDouble();
        // The lowest int has no absolute value; no name is known to hash to it.
        string trait = settings.Traits.Count == 0 ? "" : settings.Traits[(hash == int.MinValue ? 0 : Math.Abs(hash)) % settings.Traits.Count].Id;
        return new(name, gender, trait, courage, stupidity, random.Next(10) == 0);
    }

    /// <summary>
    /// What time does: the veterans join a new space center, a missing crew member's wait ends, applicants who have
    /// waited long enough leave and the list is made up again.
    /// </summary>
    public static CampaignState Tick(CampaignState state, CampaignContent content)
    {
        var settings = content.Crew;
        if (!settings.Enabled) return state;
        var roster = state.Crew;
        double now = state.UniverseSeconds;
        if (!roster.Mustered)
            roster = roster with
            {
                Mustered = true,
                Members = roster.Members.AddRange(settings.Veterans.Where(v => roster.Find(v.Name) is null)
                    .Select(v => v with { Hired = true, Veteran = true, Status = RosterStatus.Available }))
            };
        if (roster.Members.Any(k => k.Status == RosterStatus.Missing && now >= k.Until))
            roster = roster.Each(k => k.Status != RosterStatus.Missing || now < k.Until ? k
                : settings.MissingRespawn ? Home(Logged(k, Spawn, "")) : Home(Logged(k, Die, "")) with { Status = RosterStatus.Dead });

        int before = roster.Members.Count(k => !k.Hired);
        if (roster.Members.Any(k => !k.Hired && now >= k.Until)) roster = roster with { Members = roster.Members.RemoveAll(k => !k.Hired && now >= k.Until) };
        int left = roster.Members.Count(k => !k.Hired);
        if (left == 0 || left < before)
        {
            var policy = settings.Applicants;
            var random = new KspRandom(unchecked(BitConverter.ToInt32(state.CampaignId.ToByteArray()) ^ ((roster.Drawn + 1) * 486187739)));
            int target = policy.Target + random.Next(-policy.Fewer, policy.More + 1);
            var members = roster.Members.ToBuilder();
            for (int tries = 0; left < target && tries < target * 8; tries++)
            {
                if (Applicant(settings, members, random) is not { } applicant) continue;
                members.Add(applicant with { Until = now + random.Next(policy.LeastDays, policy.MostDays + 1) * policy.DaySeconds });
                left++;
            }
            roster = roster with { Members = members.ToImmutable(), Drawn = roster.Drawn + 1 };
        }
        return roster == state.Crew ? state : state with { Crew = roster };
    }

    /// <summary>A new applicant, or none when the name drawn is already someone's.</summary>
    private static Kerbal? Applicant(CrewSettings settings, IReadOnlyCollection<Kerbal> members, KspRandom random)
    {
        var gender = random.Next(2) == 0 ? Gender.Male : Gender.Female;
        var names = gender == Gender.Male ? settings.Names.Male : settings.Names.Female;
        if ((gender == Gender.Male ? settings.Names.SpecialMale : settings.Names.SpecialFemale) is { Count: > 0 } special
            && settings.Applicants.SpecialNameOneIn > 0 && random.Next(settings.Applicants.SpecialNameOneIn) == 0) names = special;
        string first = names[random.Next(names.Count)];
        return members.Any(k => k.Name.Contains(first, StringComparison.Ordinal)) ? null : Make(settings, first, gender);
    }

    public static int ActiveCount(CampaignState state) => state.Crew.Members.Count(k => k.Active);

    /// <summary>How many the space center may employ: what the building that limits it allows at its level.</summary>
    public static double ActiveLimit(CampaignState state, CampaignContent content) =>
        content.Economy?.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.ActiveCrew) is { } facility && state.Options.FacilityLimits
            ? CampaignRules.FacilityLimitNow(state, content, facility.Id) : double.PositiveInfinity;

    /// <summary>What the next recruit costs: nothing in a sandbox.</summary>
    public static double HireCost(CampaignState state, CampaignContent content) =>
        state.Mode == CampaignMode.Sandbox ? 0 : content.Crew.Hire.For(ActiveCount(state));

    public static Outcome Hire(CampaignState state, CampaignContent content, string name)
    {
        if (state.Crew.Find(name) is not { Hired: false } applicant) return new(state, "No such applicant.");
        if (ActiveCount(state) >= ActiveLimit(state, content)) return new(state, "The Astronaut Complex is full.");
        double cost = HireCost(state, content);
        if (cost > state.Funds) return new(state, "Not enough funds.");
        return new(state with
        {
            Funds = state.Funds - cost,
            Crew = state.Crew.With(applicant with { Hired = true, Status = RosterStatus.Available, Until = 0 })
        }, null);
    }

    /// <summary>Lets one go who is at the space center: back among the applicants, experience kept, nothing refunded.</summary>
    public static Outcome Sack(CampaignState state, CampaignContent content, string name)
    {
        if (state.Crew.Find(name) is not { Hired: true, Status: RosterStatus.Available } member) return new(state, "Only crew at the space center can be let go.");
        var policy = content.Crew.Applicants;
        return new(state with { Crew = state.Crew.With(member with { Hired = false, Until = state.UniverseSeconds + policy.LeastDays * policy.DaySeconds }) }, null);
    }

    /// <summary>Strikes the dead or the missing off the list.</summary>
    public static Outcome Dismiss(CampaignState state, string name)
    {
        if (state.Crew.Find(name) is not { Status: RosterStatus.Dead or RosterStatus.Missing } lost) return new(state, "Only the lost can be struck off.");
        return new(state with { Crew = state.Crew with { Members = state.Crew.Members.Remove(lost) } }, null);
    }

    /// <summary>
    /// Who is aboard a vessel, as seen: those named and hired are assigned to it (a flight begins for one who was at
    /// the space center), and one thought aboard who is not named is not aboard any more.
    /// </summary>
    public static CampaignState Aboard(CampaignState state, string vessel, IReadOnlyCollection<string> names)
    {
        bool Changes(Kerbal k) => k.Hired && k.Status is RosterStatus.Available or RosterStatus.Assigned or RosterStatus.Missing
            && (names.Contains(k.Name) ? k.Vessel != vessel || k.Status != RosterStatus.Assigned : k.Vessel == vessel && k.Status == RosterStatus.Assigned);
        if (!state.Crew.Members.Any(Changes)) return state;
        return state with
        {
            Crew = state.Crew.Each(k => !Changes(k) ? k
                : names.Contains(k.Name) ? k with { Status = RosterStatus.Assigned, Vessel = vessel, Until = 0 }
                // Left the vessel without it being recovered or lost: its flight goes on, wherever it is.
                : k with { Vessel = null })
        };
    }

    /// <summary>Notes what a vessel's crew has just done at a body, once a flight for each.</summary>
    public static CampaignState Log(CampaignState state, string vessel, string type, string body) =>
        LogWhere(state, k => k.Vessel == vessel, type, body);

    /// <summary>Notes what one crew member on a flight has just done at a body.</summary>
    public static CampaignState LogFor(CampaignState state, string name, string type, string body) =>
        LogWhere(state, k => k.Name == name, type, body);

    private static CampaignState LogWhere(CampaignState state, Func<Kerbal, bool> who, string type, string body)
    {
        bool Fresh(Kerbal k) => k.Status == RosterStatus.Assigned && who(k) && !k.Flight.Any(e => e.Type == type && e.Body == body);
        return state.Crew.Members.Any(Fresh) ? state with { Crew = state.Crew.Each(k => Fresh(k) ? Logged(k, type, body) : k) } : state;
    }

    /// <summary>
    /// A vessel seen at a body: its crew is noted as flying, landed, in orbit and so on there, and as having flown
    /// by when in a body's space after being at another on the same flight.
    /// </summary>
    public static CampaignState Observe(CampaignState state, string vessel, string body, Contracts.FlightSituation situation)
    {
        string? type = situation switch
        {
            Contracts.FlightSituation.Landed or Contracts.FlightSituation.Splashed => Land,
            Contracts.FlightSituation.Flying => Flight,
            Contracts.FlightSituation.SubOrbital => Suborbit,
            Contracts.FlightSituation.Orbiting => Orbit,
            Contracts.FlightSituation.Escaping => Escape,
            _ => null
        };
        if (type is null) return state;
        state = Log(state, vessel, type, body);
        return type is Suborbit or Orbit or Escape
            ? LogWhere(state, k => k.Vessel == vessel && k.Flight.Any(e => e.Body.Length > 0 && e.Body != body), Flyby, body) : state;
    }

    /// <summary>One who was on a flight is at the space center again with no vessel recovered (taken off a craft not yet flown, say): the flight goes to the record as it is.</summary>
    public static CampaignState Returned(CampaignState state, string name) =>
        state.Crew.Find(name) is { Hired: true, Status: RosterStatus.Assigned } member ? state with { Crew = state.Crew.With(Home(member)) } : state;

    /// <summary>A vessel is recovered: its crew is back at the space center, the flight goes to each one's record, and each is worth reputation.</summary>
    public static CampaignState Recovered(CampaignState state, CampaignContent content, string vessel)
    {
        int back = state.Crew.Members.Count(k => k.Status == RosterStatus.Assigned && k.Vessel == vessel);
        if (back == 0) return state;
        return state with
        {
            Reputation = content.Economy.Standing(state.Reputation, back * content.Crew.RecoveryReputation),
            Crew = state.Crew.Each(k => k.Status == RosterStatus.Assigned && k.Vessel == vessel ? Home(Logged(k, Recover, content.HomeBody)) : k)
        };
    }

    /// <summary>A vessel is destroyed with its crew aboard: each dies, at a cost in reputation.</summary>
    public static CampaignState Lost(CampaignState state, CampaignContent content, string vessel)
    {
        var dead = state.Crew.Members.Where(k => k.Status == RosterStatus.Assigned && k.Vessel == vessel).Select(k => k.Name).ToList();
        foreach (string name in dead) state = Killed(state, content, name);
        return state;
    }

    public static CampaignState Killed(CampaignState state, CampaignContent content, string name)
    {
        if (state.Crew.Find(name) is not { Hired: true, Status: not RosterStatus.Dead } member) return state;
        return state with
        {
            Reputation = content.Economy.Standing(state.Reputation, -content.Crew.DeathReputation),
            Crew = state.Crew.With(Home(Logged(member, Die, "")) with { Status = RosterStatus.Dead })
        };
    }

    /// <summary>A vessel is gone with no word of its crew: missing, for as long as the settings wait.</summary>
    public static CampaignState Vanished(CampaignState state, CampaignContent content, string vessel)
    {
        bool Aboard(Kerbal k) => k.Status == RosterStatus.Assigned && k.Vessel == vessel;
        return state.Crew.Members.Any(Aboard)
            ? state with { Crew = state.Crew.Each(k => Aboard(k) ? k with { Status = RosterStatus.Missing, Vessel = null, Until = state.UniverseSeconds + content.Crew.RespawnSeconds } : k) }
            : state;
    }

    /// <summary>Experience, KSP1's way: for each body, the best thing done there. A flight that ended in death wipes what came before.</summary>
    public static double Experience(Kerbal kerbal, CampaignContent content)
    {
        var best = new Dictionary<string, double>(StringComparer.Ordinal);
        IEnumerable<IEnumerable<LogEntry>> flights = kerbal.Career.GroupBy(e => e.Flight).OrderBy(g => g.Key);
        if (content.Crew.ImmediateLevelUp && !kerbal.Flight.IsEmpty) flights = flights.Prepend(kerbal.Flight);
        foreach (var flight in flights)
        {
            if (flight.Last().Type == Die) { best.Clear(); continue; }
            foreach (var entry in flight)
                if (Worth(content, entry) is { } worth && !(best.GetValueOrDefault(entry.Body, double.NegativeInfinity) >= worth)) best[entry.Body] = worth;
        }
        return best.Values.Sum();
    }

    /// <summary>The level that experience gives; all of them where a sandbox asks for none.</summary>
    public static int Level(Kerbal kerbal, CampaignState state, CampaignContent content)
    {
        var steps = content.Crew.LevelExperience;
        if (state.Mode == CampaignMode.Sandbox) return steps.Count;
        double experience = Experience(kerbal, content);
        int level = 0;
        while (level < steps.Count && experience >= steps[level]) level++;
        return level;
    }

    /// <summary>Whether a crew member's trait brings the skill.</summary>
    public static bool Has(CampaignContent content, Kerbal kerbal, string skill) =>
        content.Crew.Traits.FirstOrDefault(t => t.Id == kerbal.Trait)?.Skills?.Contains(skill) == true;

    /// <summary>The best level of the skill among those aboard a vessel, -1 for nobody. (One on EVA: <see cref="Has"/> and <see cref="Level"/> of that kerbal.)</summary>
    public static int SkillLevel(CampaignState state, CampaignContent content, string vessel, string skill)
    {
        int best = -1;
        foreach (var k in state.Crew.Members)
            if (k.Status == RosterStatus.Assigned && k.Vessel == vessel && Has(content, k, skill)) best = Math.Max(best, Level(k, state, content));
        return best;
    }

    /// <summary>What an entry is worth: the body's recovery value times its kind's factor, at home or away; training is worth a level's experience.</summary>
    public static double? Worth(CampaignContent content, LogEntry entry)
    {
        if (entry.Body.Length == 0) return null;
        var settings = content.Crew;
        double weight = content.Contracts.Weight(entry.Body) ?? Math.Max(content.Multiplier(entry.Body, ScienceSituation.InSpaceHigh), 1);
        if (entry.Type.StartsWith(Training, StringComparison.Ordinal) && int.TryParse(entry.Type.AsSpan(Training.Length), out int level))
            return level >= 1 && level <= settings.LevelExperience.Count ? settings.LevelExperience[level - 1] * weight : null;
        return (entry.Body == content.HomeBody ? settings.HomeExperience : settings.AwayExperience).TryGetValue(entry.Type, out double factor) ? weight * factor : null;
    }

    private static int FlightNumber(Kerbal k) => k.Career.IsEmpty ? 0 : k.Career[^1].Flight + 1;
    private static Kerbal Logged(Kerbal k, string type, string body) => k with { Flight = k.Flight.Add(new(FlightNumber(k), type, body)) };
    /// <summary>Back at the space center, the flight gone to the record.</summary>
    private static Kerbal Home(Kerbal k) => k with { Status = RosterStatus.Available, Vessel = null, Until = 0, Career = k.Career.AddRange(k.Flight), Flight = [] };
}
