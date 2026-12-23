using System.Collections.Immutable;
using Campaign.Core.Contracts;
using Campaign.Core.Strategies;

namespace Campaign.Core.Milestones;

public readonly record struct MilestoneResult(CampaignState State, IReadOnlyList<MilestoneEntry> Awarded);

public static class MilestoneRules
{
    private static MilestoneDefinition Standard(MilestoneKind kind) =>
        MilestoneCatalog.Default.TryGet(kind.ToString(), out var definition)
            ? definition : throw new ArgumentOutOfRangeException(nameof(kind));

    public static double Score(MilestoneKind kind, bool isHome) =>
        (isHome ? Standard(kind).HomeScore : Standard(kind).OtherScore) ?? 0.1;

    public static double Score(MilestoneDefinition definition, bool isHome) =>
        (isHome ? definition.HomeScore : definition.OtherScore) ?? Score(definition.Event, isHome);

    public static bool IsOutlier(MilestoneKind kind, WorldBody? body) => IsOutlier(Standard(kind), body);

    public static bool IsOutlier(MilestoneDefinition definition, WorldBody? body) =>
        definition.Outlier || definition.AtmosphericOutlier && body is { AtmosphereHeightMeters: > 0 };

    public static Prestige PrestigeOf(MilestoneKind kind, WorldBody? body, string homeBody) => PrestigeOf(Standard(kind), body, homeBody);

    public static Prestige PrestigeOf(MilestoneDefinition definition, WorldBody? body, string homeBody)
    {
        if (IsOutlier(definition, body)) return Prestige.Exceptional;
        bool home = body is null || body.Id == homeBody;
        double score = Score(definition, home);
        if (score <= (home ? 0.5 : 0.6)) return Prestige.Trivial;
        return score >= (home ? 1 : 1.2) ? Prestige.Exceptional : Prestige.Significant;
    }

    public static double PrestigeFactor(Prestige prestige) => 1 + 0.25 * (int)prestige;

    public static double Weight(CampaignContent content, WorldBody? body) =>
        body is null ? 1 : content.Achievements.Weight(body.Id) ?? content.Contracts.Weight(body.Id)
            ?? Math.Max(content.Multiplier(body.Id, ScienceSituation.InSpaceHigh), 1);

    public static double StandardBase(Currency currency, MilestoneKind kind, WorldBody? body, string homeBody,
        MilestoneSettings settings, bool forContract, double weight = 1) =>
        StandardBase(currency, Standard(kind), body, homeBody, settings, forContract, weight);

    public static double StandardBase(Currency currency, MilestoneDefinition definition, WorldBody? body, string homeBody,
        MilestoneSettings settings, bool forContract, double weight = 1)
    {
        var specified = forContract ? definition.ContractBase : definition.PassiveReward;
        if (specified is not null) return currency switch
        {
            Currency.Funds => specified.Funds,
            Currency.Science => specified.Science,
            Currency.Reputation => specified.Reputation,
            _ => throw new ArgumentOutOfRangeException(nameof(currency))
        };
        double basis = currency switch
        {
            Currency.Funds => settings.FundsBase,
            Currency.Science => settings.ScienceBase,
            Currency.Reputation => settings.ReputationBase,
            _ => throw new ArgumentOutOfRangeException(nameof(currency))
        };
        double ratio = forContract ? 1 - settings.PassiveRatio : settings.PassiveRatio;
        double value = basis * ratio * Score(definition, body is null || body.Id == homeBody);
        if (IsOutlier(definition, body)) value *= settings.OutlierMultiplier;
        if (forContract) return value;
        value *= PrestigeFactor(PrestigeOf(definition, body, homeBody));
        if (currency == Currency.Funds && body is not null) value *= 1 + (weight - 1) * settings.BodyRatio;
        return Math.Round(value);
    }

    public static double StandardReward(Currency currency, MilestoneKind kind, WorldBody? body, string homeBody,
        MilestoneSettings settings, double weight = 1) =>
        StandardBase(currency, kind, body, homeBody, settings, forContract: false, weight);

    public static double StandardReward(Currency currency, MilestoneDefinition definition, WorldBody? body, string homeBody,
        MilestoneSettings settings, double weight = 1) =>
        StandardBase(currency, definition, body, homeBody, settings, forContract: false, weight);

    public static double IntervalReward(Currency currency, MilestoneKind kind, WorldBody? body, string homeBody,
        MilestoneSettings settings, int tier, int totalTiers, double weight = 1) =>
        IntervalReward(currency, Standard(kind), body, homeBody, settings, tier, totalTiers, weight);

    public static double IntervalReward(Currency currency, MilestoneDefinition definition, WorldBody? body, string homeBody,
        MilestoneSettings settings, int tier, int totalTiers, double weight = 1)
    {
        double standard = StandardReward(currency, definition, body, homeBody, settings, weight);
        if (definition.PassiveReward is not null)
            return (tier == totalTiers ? standard : Math.Floor(standard * tier / totalTiers))
                - Math.Floor(standard * (tier - 1) / totalTiers);
        double step = standard / totalTiers;
        if (step > 1) return Math.Round(step);
        if (step <= 0) return 0;
        if (Math.Floor(step * (tier - 1)) < Math.Floor(step * tier)) return 1;
        return tier == totalTiers ? Math.Round(standard % 1) : 0;
    }

    public static IReadOnlyList<double> RecordThresholds(MilestoneKind kind, WorldBody homeBody, MilestoneSettings settings)
    {
        if (!kind.IsRecord()) return [];
        (double maximum, double step) = kind switch
        {
            MilestoneKind.AltitudeRecord => (homeBody.AtmosphereHeightMeters > 0
                ? homeBody.AtmosphereHeightMeters : settings.FallbackMaxAltitudeMeters, 500d),
            MilestoneKind.SpeedRecord => (settings.MaxSpeedMetersPerSecond, 5d),
            MilestoneKind.DistanceRecord => (settings.MaxDistanceMeters, 1000d),
            _ => (settings.MaxDepthMeters, 10d)
        };
        var thresholds = new List<double>();
        double previous = 0;
        for (int i = 0; i < settings.RecordSplit - 1; i++)
        {
            double raw = maximum * 0.01 * Math.Pow(100, i / (settings.RecordSplit - 1d));
            double threshold = Math.Round(raw / step) * step;
            if (threshold <= previous || threshold >= maximum) continue;
            thresholds.Add(threshold);
            previous = threshold;
        }
        thresholds.Add(maximum);
        return thresholds;
    }

    public static IReadOnlyList<double> RecordThresholds(MilestoneDefinition definition, WorldBody body, MilestoneSettings settings) =>
        definition.Thresholds ?? RecordThresholds(definition.Event, body, settings);

    public static MilestoneResult ObserveRecords(CampaignState state, CampaignContent content, WorldBody body,
        string vessel, bool crewed, FlightSituation situation, double altitudeMeters, double speedMetersPerSecond,
        double distanceFromLaunchMeters, double depthMeters)
    {
        if (situation == FlightSituation.Prelaunch) return new(state, []);
        List<MilestoneEntry> awarded = [];
        Observe(MilestoneKind.AltitudeRecord, altitudeMeters);
        Observe(MilestoneKind.SpeedRecord, speedMetersPerSecond);
        Observe(MilestoneKind.DistanceRecord, distanceFromLaunchMeters);
        if (situation == FlightSituation.Splashed) Observe(MilestoneKind.DepthRecord, depthMeters);
        return new(state, awarded);

        void Observe(MilestoneKind kind, double value)
        {
            if (!double.IsFinite(value) || value <= 0) return;
            foreach (var definition in content.Achievements.ForEvent(kind))
            {
                if (!definition.Accepts(body, content.HomeBody, crewed)) continue;
                var book = state.Milestones;
                string key = MilestoneBook.RecordKey(definition, body.Id);
                if (value > book.BestRecords.GetValueOrDefault(key))
                    state = state with { Milestones = book with { BestRecords = book.BestRecords.SetItem(key, value) } };
                int previous = book.RecordTiers.GetValueOrDefault(key);
                if (previous >= (definition.Thresholds?.Count ?? content.Milestones.RecordSplit)) continue;
                WorldBody scale = definition.IsGlobal && content.Contracts.TryBody(content.HomeBody, out var home) ? home : body;
                var thresholds = RecordThresholds(definition, scale, content.Milestones);
                for (int index = previous; index < thresholds.Count && thresholds[index] <= value; index++)
                    state = Award(state, content, definition, body, vessel, crewed, awarded, index + 1, thresholds[index], thresholds.Count);
            }
        }
    }

    public static MilestoneResult RecordArrival(CampaignState state, CampaignContent content, ContractCatalog world,
        string vessel, bool crewed, string bodyId, FlightSituation situation, FlightSituation? fromSituation,
        string? leftBodyId, bool nearLaunchSite)
    {
        List<MilestoneEntry> awarded = [];
        bool changedBody = !string.IsNullOrEmpty(leftBodyId) && leftBodyId != bodyId;
        if (changedBody && world.TryBody(leftBodyId!, out var left) && !left.Star)
            state = AwardEvent(state, content, MilestoneKind.Escape, left, vessel, crewed, awarded);
        if (situation == FlightSituation.Prelaunch || !world.TryBody(bodyId, out var body)) return new(state, awarded);

        bool home = bodyId == content.HomeBody;
        if ((changedBody || fromSituation is null) && !body.Star)
        {
            state = AwardEvent(state, content, MilestoneKind.Flyby, body, vessel, crewed, awarded);
            if (!home) state = MarkTrip(state, vessel, bodyId, TripMarks.Flyby);
        }

        MilestoneKind? kind = situation switch
        {
            FlightSituation.SubOrbital => MilestoneKind.Suborbit,
            FlightSituation.Flying => MilestoneKind.Flight,
            FlightSituation.Orbiting => MilestoneKind.Orbit,
            FlightSituation.Landed when !home || (!nearLaunchSite &&
                fromSituation is FlightSituation.Flying or FlightSituation.SubOrbital or FlightSituation.Splashed) => MilestoneKind.Landing,
            FlightSituation.Splashed => MilestoneKind.Splashdown,
            _ => null
        };
        if (kind is { } achieved)
        {
            state = AwardEvent(state, content, achieved, body, vessel, crewed, awarded);
            TripMarks mark = achieved switch
            {
                MilestoneKind.Suborbit when !home && !body.Star => TripMarks.Flyby,
                MilestoneKind.Orbit when !body.Star => TripMarks.Orbit,
                MilestoneKind.Landing when !home && body.HasSurface && !body.Star => TripMarks.Surface,
                MilestoneKind.Splashdown when !home && body.HasOcean && !body.Star => TripMarks.Surface,
                _ => TripMarks.None
            };
            if (mark != TripMarks.None) state = MarkTrip(state, vessel, bodyId, mark);
        }
        if (home && !nearLaunchSite && situation is FlightSituation.Landed or FlightSituation.Splashed)
            state = ReturnHome(state, content, world, vessel, crewed, awarded);
        return new(state, awarded);
    }

    public static MilestoneResult FirstLaunch(CampaignState state, CampaignContent content, WorldBody homeBody,
        string vessel, bool crewed) => ForEvent(state, content, MilestoneKind.FirstLaunch, homeBody, vessel, crewed);

    public static MilestoneResult ReachSpace(CampaignState state, CampaignContent content, WorldBody homeBody,
        string vessel, bool crewed) => ForEvent(state, content, MilestoneKind.ReachSpace, homeBody, vessel, crewed);

    public static MilestoneResult Rendezvous(CampaignState state, CampaignContent content, ContractCatalog world,
        string bodyId, string vessel, bool crewed, bool distinctLaunch) =>
        distinctLaunch && world.TryBody(bodyId, out var body)
            ? ForEvent(state, content, MilestoneKind.Rendezvous, body, vessel, crewed) : new(state, []);

    public static MilestoneResult Docked(CampaignState state, CampaignContent content, ContractCatalog world,
        string bodyId, FlightSituation situation, string intoVessel, string goneVessel, bool crewed, bool distinctLaunch)
    {
        state = MergeTrips(state, goneVessel, intoVessel, removeSource: true);
        if (!distinctLaunch || !world.TryBody(bodyId, out var body)) return new(state, []);
        List<MilestoneEntry> awarded = [];
        state = AwardEvent(state, content, MilestoneKind.Docking, body, intoVessel, crewed, awarded);
        if (situation == FlightSituation.Orbiting)
            state = AwardEvent(state, content, MilestoneKind.StationConstruction, body, intoVessel, crewed, awarded);
        if (situation is FlightSituation.Landed or FlightSituation.Splashed)
            state = AwardEvent(state, content, MilestoneKind.BaseConstruction, body, intoVessel, crewed, awarded);
        return new(state, awarded);
    }

    public static MilestoneResult Eva(CampaignState state, CampaignContent content, ContractCatalog world, string bodyId,
        FlightSituation situation, string evaVessel)
    {
        if (!world.TryBody(bodyId, out var body)) return new(state, []);
        return situation switch
        {
            FlightSituation.Orbiting or FlightSituation.SubOrbital => ForEvent(state, content, MilestoneKind.Spacewalk, body, evaVessel, true),
            FlightSituation.Landed or FlightSituation.Splashed => ForEvent(state, content, MilestoneKind.SurfaceEva, body, evaVessel, true),
            _ => new(state, [])
        };
    }

    public static MilestoneResult FlagPlanted(CampaignState state, CampaignContent content, ContractCatalog world,
        string bodyId, string plantedBy) =>
        world.TryBody(bodyId, out var body) ? ForEvent(state, content, MilestoneKind.FlagPlant, body, plantedBy, true) : new(state, []);

    public static MilestoneResult CrewTransferred(CampaignState state, CampaignContent content, ContractCatalog world,
        string bodyId, string fromVessel, string toVessel, bool distinctLaunch)
    {
        state = MergeTrips(state, fromVessel, toVessel, removeSource: false);
        return distinctLaunch && world.TryBody(bodyId, out var body)
            ? ForEvent(state, content, MilestoneKind.CrewTransfer, body, toVessel, true) : new(state, []);
    }

    public static MilestoneResult ScienceCredited(CampaignState state, CampaignContent content, ContractCatalog world,
        IEnumerable<string> bodyIds, string vessel = "", bool? crewed = null)
    {
        List<MilestoneEntry> awarded = [];
        foreach (string bodyId in bodyIds.Distinct(StringComparer.Ordinal))
            if (world.TryBody(bodyId, out var body))
                state = AwardEvent(state, content, MilestoneKind.Science, body, vessel, crewed, awarded);
        return new(state, awarded);
    }

    public static MilestoneResult CrewRecovered(CampaignState state, CampaignContent content, ContractCatalog world,
        string vessel, int crewCount, bool hadLaunched)
    {
        List<MilestoneEntry> awarded = [];
        state = ReturnHome(state, content, world, vessel, crewCount > 0, awarded);
        if (hadLaunched && crewCount > 0 && world.TryBody(content.HomeBody, out var home))
            state = AwardEvent(state, content, MilestoneKind.CrewRecovery, home, vessel, true, awarded);
        return new(state, awarded);
    }

    public static CampaignState VesselLost(CampaignState state, string vessel)
    {
        var book = state.Milestones;
        var trips = book.Trips.Remove(vessel);
        return trips == book.Trips ? state : state with { Milestones = book with { Trips = trips } };
    }

    public static CampaignState MarkSeen(CampaignState state) =>
        state.Milestones.Unseen == 0 ? state : state with { Milestones = state.Milestones with { Unseen = 0 } };

    private static MilestoneResult ForEvent(CampaignState state, CampaignContent content, MilestoneKind kind, WorldBody body,
        string vessel, bool crewed)
    {
        List<MilestoneEntry> awarded = [];
        return new(AwardEvent(state, content, kind, body, vessel, crewed, awarded), awarded);
    }

    private static CampaignState AwardEvent(CampaignState state, CampaignContent content, MilestoneKind kind, WorldBody body,
        string vessel, bool? crewed, List<MilestoneEntry> awarded)
    {
        foreach (var definition in content.Achievements.ForEvent(kind))
            if (definition.Accepts(body, content.HomeBody, crewed))
                state = Award(state, content, definition, body, vessel, crewed == true, awarded);
        return state;
    }

    private static CampaignState ReturnHome(CampaignState state, CampaignContent content, ContractCatalog world, string vessel,
        bool crewed, List<MilestoneEntry> awarded)
    {
        if (!state.Milestones.Trips.TryGetValue(vessel, out var trip)) return state;
        foreach (var (bodyId, marks) in trip)
        {
            if (!world.TryBody(bodyId, out var body)) continue;
            if ((marks & TripMarks.Surface) != 0)
                state = AwardEvent(state, content, MilestoneKind.ReturnFromSurface, body, vessel, crewed, awarded);
            if ((marks & TripMarks.Orbit) != 0)
                state = AwardEvent(state, content, MilestoneKind.ReturnFromOrbit, body, vessel, crewed, awarded);
            if ((marks & TripMarks.Flyby) != 0)
                state = AwardEvent(state, content, MilestoneKind.ReturnFromFlyby, body, vessel, crewed, awarded);
        }
        return VesselLost(state, vessel);
    }

    private static CampaignState MarkTrip(CampaignState state, string vessel, string body, TripMarks mark)
    {
        var book = state.Milestones;
        var trip = book.Trips.GetValueOrDefault(vessel) ?? ImmutableSortedDictionary.Create<string, TripMarks>(StringComparer.Ordinal);
        var marked = trip.SetItem(body, trip.GetValueOrDefault(body) | mark);
        return marked == trip ? state : state with { Milestones = book with { Trips = book.Trips.SetItem(vessel, marked) } };
    }

    private static CampaignState MergeTrips(CampaignState state, string source, string destination, bool removeSource)
    {
        if (source == destination || !state.Milestones.Trips.TryGetValue(source, out var trip)) return state;
        foreach (var (body, marks) in trip) state = MarkTrip(state, destination, body, marks);
        return removeSource ? VesselLost(state, source) : state;
    }

    private static CampaignState Award(CampaignState state, CampaignContent content, MilestoneDefinition definition, WorldBody body,
        string vessel, bool crewed, List<MilestoneEntry> awarded, int tier = 0, double value = 0, int totalTiers = 0)
    {
        var book = state.Milestones;
        string bodyId = definition.IsGlobal ? "" : body.Id;
        int existing = book.Find(definition.Id, bodyId, tier);
        if (existing >= 0)
        {
            var entry = book.Entries[existing];
            return crewed && !entry.Crewed
                ? state with { Milestones = book with { Entries = book.Entries.SetItem(existing, entry with { Crewed = true }) } }
                : state;
        }

        Payout paid = Payout.None;
        if (state.Mode == CampaignMode.Campaign)
        {
            WorldBody? rewardBody = definition.IsGlobal ? null : body;
            double weight = Weight(content, rewardBody);
            double Reward(Currency currency) => tier > 0
                ? IntervalReward(currency, definition, rewardBody, content.HomeBody, content.Milestones, tier, totalTiers, weight)
                : StandardReward(currency, definition, rewardBody, content.HomeBody, content.Milestones, weight);

            var raw = new Payout(Reward(Currency.Funds), Reward(Currency.Science), Reward(Currency.Reputation));
            if (!raw.IsNone)
            {
                var next = StrategyRules.Transact(state, content, Reason.Progression,
                    new(raw.Funds * state.Options.FundsRewards, raw.Science, raw.Reputation));
                paid = new(next.Funds - state.Funds, next.ScienceEarned - state.ScienceEarned, next.Reputation - state.Reputation);
                state = next;
            }
        }
        string? headline = body.Id == content.HomeBody ? definition.HomeHeadline ?? definition.Headline : definition.Headline;
        var achieved = new MilestoneEntry(definition.Event, bodyId, tier, value, state.UniverseSeconds, vessel, paid, crewed,
            definition.Id, definition.Title, headline, definition.IsGlobal ? body.Id : null);
        awarded.Add(achieved);
        return state with
        {
            Milestones = book with
            {
                Entries = book.Entries.Add(achieved),
                RecordTiers = tier > 0 ? book.RecordTiers.SetItem(MilestoneBook.RecordKey(definition, body.Id), tier) : book.RecordTiers,
                Unseen = book.Unseen + 1
            }
        };
    }
}
