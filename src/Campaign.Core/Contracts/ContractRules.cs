using System.Collections.Immutable;

namespace Campaign.Core.Contracts;

public enum NewsKind { Accepted, Objective, Completed, Failed, Offered }

/// <summary>Something that happened to a contract, for whoever tells the player.</summary>
public sealed record ContractNews(NewsKind Kind, string Contract, string Title, string Text, Payout Paid);

/// <summary>The campaign after contracts were looked at, and what happened to them.</summary>
public readonly record struct ContractResult(CampaignState State, IReadOnlyList<ContractNews> News);

/// <summary>
/// Every contract transition. All functions are pure, and do nothing in a sandbox or without contract packs.
/// The game side feeds it what it sees (<see cref="Observe"/>, <see cref="ScienceReturned"/>,
/// <see cref="FlagPlanted"/>, <see cref="VesselGone"/>, <see cref="VesselLost"/>, <see cref="VesselMerged"/>, <see cref="Tick"/>);
/// the player takes and gives up contracts. <c>fleet</c>, where asked, is every vessel flying as last seen: contracts about
/// a vessel already up (<see cref="ContractDefinition.Target"/>) are on offer while one fits, and pick it when taken.
/// </summary>
public static class ContractRules
{
    private static readonly IReadOnlyList<ContractNews> NoNews = [];

    private static bool Runs(CampaignState state, CampaignContent content) =>
        state.Mode == CampaignMode.Campaign && content.Contracts.Packs.Count > 0;

    /// <summary>A contract's definition wherever it lives: its pack, an offer, or the active contract's own.</summary>
    public static ContractDefinition? Definition(CampaignState state, CampaignContent content, string id) =>
        state.Contracts.Active.FirstOrDefault(a => a.Id == id)?.Own
        ?? (content.Contracts.TryGet(id, out var contract) ? contract : state.Contracts.Offers.FirstOrDefault(o => o.Definition.Id == id)?.Definition);

    /// <summary>The contracts that can be taken now: written-out ones whose requirements hold, then generated offers.</summary>
    public static IEnumerable<ContractDefinition> Available(CampaignState state, CampaignContent content, IReadOnlyList<Sighting>? fleet = null)
    {
        if (!Runs(state, content)) return [];
        var book = state.Contracts;
        fleet ??= [];
        return content.Contracts.Contracts.Where(c => !book.IsActive(c.Id)
                && (c.MaxCompletions == 0 || book.Completed.GetValueOrDefault(c.Id) < c.MaxCompletions)
                && c.Supported(content)
                && (c.Requirements ?? []).All(r => r.Met(state, content, fleet))
                && (c.Target is null || ContractBinding.Candidates(c, state, content, fleet).Any()))
            .Concat(book.Offers.Where(o => o.Definition.Supported(content) && (o.Definition.Requirements ?? []).All(r => r.Met(state, content, fleet)))
                .Select(o => o.Definition));
    }

    /// <summary>How many contracts can run at once, which Mission Control's level decides; automatic ones do not count.</summary>
    public static double ActiveLimit(CampaignState state, CampaignContent content) =>
        content.Economy.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.ActiveContracts) is { } facility
            ? CampaignRules.FacilityLimitNow(state, content, facility.Id) : double.PositiveInfinity;

    public static int ActiveCount(CampaignState state, CampaignContent content) =>
        state.Contracts.Active.Count(a => (a.Own ?? Definition(state, content, a.Id)) is not { AutoAccept: true });

    public static Outcome Accept(CampaignState state, CampaignContent content, string id, IReadOnlyList<Sighting>? fleet = null)
    {
        if (Available(state, content, fleet).FirstOrDefault(c => c.Id == id) is not { } contract) return new(state, "That contract is not on offer.");
        if (!contract.AutoAccept && ActiveCount(state, content) >= ActiveLimit(state, content))
            return new(state, $"Mission Control runs {ActiveLimit(state, content):0} contracts at its level. Upgrade it or finish one.");
        return Take(state, content, contract, fleet ?? []) is { } taken ? new(taken, null) : new(state, "No vessel flying fits that contract.");
    }

    /// <summary>Turns down a generated offer: it is gone. Written-out contracts stay on offer.</summary>
    public static Outcome Decline(CampaignState state, CampaignContent content, string id)
    {
        var book = state.Contracts;
        return book.Offers.Any(o => o.Definition.Id == id && o.Definition.Declinable)
            ? new(state with { Contracts = book with { Offers = book.Offers.RemoveAll(o => o.Definition.Id == id) } }, null)
            : new(state, "That contract cannot be turned down.");
    }

    /// <summary>Gives up a contract taken, at its failure price.</summary>
    public static Outcome Cancel(CampaignState state, CampaignContent content, string id)
    {
        if (state.Contracts.Active.FirstOrDefault(a => a.Id == id) is not { } active) return new(state, "That contract is not active.");
        var contract = active.Own ?? Definition(state, content, id);
        if (contract is { Cancellable: false }) return new(state, "That contract cannot be given up.");
        return new(Fail(state, content, active, contract), null);
    }

    /// <summary>A vessel as it is now: records what it has done, and judges every active contract against it.</summary>
    public static ContractResult Observe(CampaignState state, CampaignContent content, Sighting sighting)
    {
        if (!Runs(state, content)) return new(state, NoNews);
        state = state with { Contracts = WithFeats(state.Contracts, sighting, content.HomeBody) };
        return Judge(state, content, new Scene(content.HomeBody, state.UniverseSeconds, 0, sighting, State: state));
    }

    /// <summary>Science newly credited for these subjects, by recovery or by transmission.</summary>
    public static ContractResult ScienceReturned(CampaignState state, CampaignContent content, IReadOnlyList<SubjectId> subjects, bool recovered) =>
        Runs(state, content) && subjects.Count > 0
            ? Judge(state, content, new Scene(content.HomeBody, state.UniverseSeconds, 0, Science: subjects, Recovered: recovered, State: state)) : new(state, NoNews);

    public static ContractResult FlagPlanted(CampaignState state, CampaignContent content, string body) =>
        Runs(state, content) ? Judge(state, content, new Scene(content.HomeBody, state.UniverseSeconds, 0, FlagBody: body, State: state)) : new(state, NoNews);

    /// <summary>A vessel destroyed, as last seen: contracts that wanted it lost (an impact) are judged on it, then it is gone.</summary>
    public static ContractResult VesselLost(CampaignState state, CampaignContent content, Sighting last)
    {
        var judged = Runs(state, content)
            ? Judge(state, content, new Scene(content.HomeBody, state.UniverseSeconds, 0, last, Lost: true, State: state)) : new(state, NoNews);
        return new(VesselGone(judged.State, last.Vessel), judged.News);
    }

    /// <summary>A vessel recovered or destroyed: what only it had done counts no longer.</summary>
    public static CampaignState VesselGone(CampaignState state, string vessel)
    {
        var book = state.Contracts;
        var members = book.MembersOf(vessel);
        if (book.Active.IsEmpty && !book.Trips.ContainsKey(vessel) && !book.Seen.ContainsKey(vessel) && members.Count == 0) return state;
        return state with
        {
            Contracts = book with
            {
                Trips = book.Trips.Remove(vessel),
                Seen = book.Seen.Remove(vessel),
                Merged = book.Merged.RemoveRange(members),
                Active = [.. book.Active.Select(a => a with { Progress = a.Progress.Without(vessel) })]
            }
        };
    }

    /// <summary>
    /// A vessel docked into another, which lives on: what it had done is the survivor's now, the survivor counts as
    /// launched when the newer of the two was, and it answers for the one docked into it (<see cref="Sighting.Members"/>).
    /// </summary>
    public static CampaignState VesselMerged(CampaignState state, string consumed, string survivor)
    {
        if (consumed == survivor) return state;
        var book = state.Contracts;
        string tail = "@" + consumed, into = "@" + survivor;
        string Swap(string key) => key.EndsWith(tail, StringComparison.Ordinal) ? key[..^tail.Length] + into : key;
        var seen = book.Seen;
        if (seen.TryGetValue(consumed, out double launched))
            seen = seen.Remove(consumed).SetItem(survivor, Math.Max(launched, seen.GetValueOrDefault(survivor, launched)));
        var trips = book.Trips;
        if (trips.TryGetValue(consumed, out var trip))
            trips = trips.Remove(consumed).SetItem(survivor, trip.Union(trips.GetValueOrDefault(survivor) ?? ContractBook.Names()));
        return state with
        {
            Contracts = book with
            {
                Merged = book.Merged.SetItem(consumed, survivor),
                Seen = seen,
                Trips = trips,
                Active = [.. book.Active.Select(a => a with
                {
                    Progress = new(ContractBook.Names(a.Progress.Done.Select(Swap)), ContractProgress.None.Since.AddRange(
                        a.Progress.Since.GroupBy(s => Swap(s.Key)).Select(g => KeyValuePair.Create(g.Key, g.Min(s => s.Value)))))
                })]
            }
        };
    }

    /// <summary>
    /// What time alone does: contracts past their deadline fail, automatic ones on offer are taken, generated offers
    /// lapse and new ones are drawn. Active contracts whose pack was taken away are dropped at no cost.
    /// </summary>
    public static ContractResult Tick(CampaignState state, CampaignContent content, IReadOnlyList<Sighting>? fleet = null)
    {
        if (!Runs(state, content)) return new(state, NoNews);
        double now = state.UniverseSeconds;
        List<ContractNews>? news = null;
        foreach (var active in state.Contracts.Active)
        {
            var contract = active.Own ?? Definition(state, content, active.Id);
            if (contract is null || !contract.Supported(content))
                state = state with { Contracts = state.Contracts with { Active = state.Contracts.Active.Remove(active) } };
            else if (contract.DeadlineSeconds > 0 && now > active.AcceptedAt + contract.DeadlineSeconds)
            {
                state = Fail(state, content, active, contract);
                (news ??= []).Add(new(NewsKind.Failed, contract.Id, contract.Title, "Out of time.", contract.Failure ?? Payout.None));
            }
        }
        foreach (var contract in Available(state, content, fleet).Where(c => c.AutoAccept).ToList())
        {
            if (Take(state, content, contract, fleet ?? []) is not { } taken) continue;
            state = taken;
            var own = state.Contracts.Active[^1].Own ?? contract;
            (news ??= []).Add(new(NewsKind.Accepted, contract.Id, own.Title, "", contract.Advance ?? Payout.None));
        }
        // What waits on no vessel (crew back home, a map filled in) is judged once a pass as well.
        var still = Judge(state, content, new Scene(content.HomeBody, now, 0, State: state));
        state = still.State;
        if (still.News.Count > 0) (news ??= []).AddRange(still.News);
        var book = state.Contracts;
        var offers = book.Offers.RemoveAll(o => o.ExpiresAt <= now
            || !o.Definition.Supported(content)
            || (o.Definition.Requirements ?? []).Any(r => !r.Met(state, content, fleet)));
        if (!offers.Equals(book.Offers)) state = state with { Contracts = book = book with { Offers = offers } };
        state = Generators.DrawExploration(state, content, fleet, out var exploration);
        if (exploration is not null)
            (news ??= []).Add(new(NewsKind.Offered, exploration.Id, exploration.Title, "", Payout.None));
        if (content.Contracts.Generators.Any(g => g is not ExplorationGenerator) && now >= book.NextDrawAt)
        {
            state = Generators.Draw(state, content, out var drawn);
            foreach (var contract in drawn) (news ??= []).Add(new(NewsKind.Offered, contract.Id, contract.Title, "", Payout.None));
        }
        return new(state, news ?? NoNews);
    }

    /// <summary>How each objective of an active contract stands, against a vessel if one is given.</summary>
    public static IReadOnlyList<ObjectiveStatus> Status(CampaignState state, CampaignContent content, ActiveContract active, Sighting? vessel)
    {
        var contract = active.Own ?? Definition(state, content, active.Id);
        return contract is null ? []
            : Objectives.Judge(contract.Goal, new Scene(content.HomeBody, state.UniverseSeconds, active.AcceptedAt, vessel, State: state, Content: content), active.Progress).Status;
    }

    /// <summary>The contract taken, fitted to its target and sites; null when it needs a target and none fits.</summary>
    private static CampaignState? Take(CampaignState state, CampaignContent content, ContractDefinition contract, IReadOnlyList<Sighting> fleet)
    {
        var book = state.Contracts;
        bool generated = !content.Contracts.TryGet(contract.Id, out _);
        var own = generated ? contract : null;
        if (ContractBinding.Needs(contract) && (own = ContractBinding.Bind(contract, state, content, fleet)) is null) return null;
        var active = new ActiveContract(contract.Id, state.UniverseSeconds, ContractProgress.None, own);
        return Pay(state, content, contract.Advance, Strategies.Reason.ContractAdvance) with
        {
            Contracts = book with { Active = book.Active.Add(active), Offers = book.Offers.RemoveAll(o => o.Definition.Id == contract.Id) }
        };
    }

    private static CampaignState Fail(CampaignState state, CampaignContent content, ActiveContract active, ContractDefinition? contract)
    {
        var penalty = contract?.Failure ?? Payout.None;
        // As in KSP, a penalty is owed in full: funds and reputation can go below nothing.
        return Strategies.StrategyRules.Transact(state, content, Strategies.Reason.ContractPenalty, new(-penalty.Funds, 0, -penalty.Reputation)) with
        {
            Contracts = state.Contracts with { Active = state.Contracts.Active.Remove(active) }
        };
    }

    private static CampaignState Pay(CampaignState state, CampaignContent content, Payout? payout, Strategies.Reason reason) =>
        payout is null || payout.IsNone ? state : Strategies.StrategyRules.Transact(state, content, reason,
            new(payout.Funds * state.Options.FundsRewards, payout.Science, payout.Reputation));

    private static ContractResult Judge(CampaignState state, CampaignContent content, Scene scene)
    {
        List<ContractNews>? news = null;
        foreach (var active in state.Contracts.Active)
        {
            if ((active.Own ?? Definition(state, content, active.Id)) is not { } contract || !contract.Supported(content)) continue;
            var verdict = Objectives.Judge(contract.Goal, scene with { AcceptedAt = active.AcceptedAt, Content = content }, active.Progress);
            foreach (var (name, vessel) in verdict.Defined)
            {
                var known = state.Contracts.Defined.GetValueOrDefault(name) ?? ContractBook.Names();
                if (!known.Contains(vessel))
                    state = state with { Contracts = state.Contracts with { Defined = state.Contracts.Defined.SetItem(name, known.Add(vessel)) } };
            }
            if (!verdict.Complete && verdict.Progress == active.Progress && verdict.Rewarded.Count == 0) continue;
            foreach (var objective in verdict.Rewarded)
            {
                state = Pay(state, content, objective.Reward, Strategies.Reason.ContractReward);
                if (objective != contract.Goal) (news ??= []).Add(new(NewsKind.Objective, contract.Id, contract.Title, objective.TextFor(content), objective.Reward!));
            }
            var book = state.Contracts;
            if (verdict.Complete)
            {
                state = Pay(state, content, contract.Reward, Strategies.Reason.ContractReward) with
                {
                    Contracts = book with
                    {
                        Active = book.Active.Remove(active),
                        Completed = book.Completed.SetItem(contract.Id, book.Completed.GetValueOrDefault(contract.Id) + 1),
                        CompletedAt = book.CompletedAt.SetItem(contract.Id, scene.Now)
                    }
                };
                (news ??= []).Add(new(NewsKind.Completed, contract.Id, contract.Title, "", contract.Reward ?? Payout.None));
            }
            else state = state with { Contracts = book with { Active = book.Active.Replace(active, active with { Progress = verdict.Progress }) } };
        }
        return new(state, news ?? NoNews);
    }

    /// <summary>The book with what this vessel is doing written down, and its trip closed when it is back home.</summary>
    private static ContractBook WithFeats(ContractBook book, Sighting sighting, string home)
    {
        bool atHome = sighting.Body == home, down = sighting.Situation is FlightSituation.Landed or FlightSituation.Splashed;
        var done = new List<string>(3);
        void Add(Feat feat) => done.Add(ContractBook.Name(feat, sighting.Body));
        switch (sighting.Situation)
        {
            case FlightSituation.Flying when atHome: Add(Feat.Flight); break;
            case FlightSituation.SubOrbital or FlightSituation.Escaping: Add(atHome ? Feat.Space : Feat.Flyby); break;
            case FlightSituation.Orbiting: Add(atHome ? Feat.Space : Feat.Flyby); Add(Feat.Orbit); break;
            case FlightSituation.Landed when !atHome: Add(Feat.Flyby); Add(Feat.Landing); break;
            case FlightSituation.Splashed when !atHome: Add(Feat.Flyby); Add(Feat.Splashdown); break;
        }
        var trips = book.Trips;
        var trip = trips.GetValueOrDefault(sighting.Vessel) ?? ContractBook.Names();
        if (atHome && down && !trip.IsEmpty)
        {
            // Home again: everything it did out there becomes a return from it.
            foreach (string feat in trip)
            {
                string[] parts = feat.Split(':', 2);
                Feat? back = Enum.Parse<Feat>(parts[0]) switch
                {
                    Feat.Flyby => Feat.ReturnFromFlyby, Feat.Orbit or Feat.Space => Feat.ReturnFromOrbit,
                    Feat.Landing or Feat.Splashdown => Feat.ReturnFromSurface, _ => null
                };
                if (back is { } returned) done.Add(ContractBook.Name(returned, parts[1]));
            }
            trips = trips.Remove(sighting.Vessel);
        }
        else
        {
            var further = trip.Union(done.Where(f => !f.StartsWith(nameof(Feat.Flight), StringComparison.Ordinal)));
            if (further.Count != trip.Count) trips = trips.SetItem(sighting.Vessel, further);
        }
        var feats = book.Feats.Union(done);
        var seen = sighting.Situation == FlightSituation.Prelaunch || book.Seen.ContainsKey(sighting.Vessel)
            ? book.Seen : book.Seen.Add(sighting.Vessel, sighting.LaunchedAtSeconds);
        return feats.Count == book.Feats.Count && ReferenceEquals(trips, book.Trips) && ReferenceEquals(seen, book.Seen)
            ? book : book with { Feats = feats, Trips = trips, Seen = seen };
    }

    /// <summary>When a vessel left the pad as far as the book knows: when it was first seen flying, or now for one not seen yet.</summary>
    public static double LaunchedAt(CampaignState state, string vessel) => state.Contracts.Seen.GetValueOrDefault(vessel, state.UniverseSeconds);
}
