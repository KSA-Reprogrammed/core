using System.Text.Json.Serialization;
using Campaign.Core.Milestones;
using Campaign.Core.Strategies;

namespace Campaign.Core.Contracts;

/// <summary>What a generator draws from: the campaign as it is, chance, and the id the contract is to bear.</summary>
public readonly record struct Drawing(CampaignState State, CampaignContent Content, Random Random, string Id, Prestige Prestige)
{
    public ContractBook Book => State.Contracts;
    public string Home => Content.HomeBody;
    public T Pick<T>(IReadOnlyList<T> from) => from[Random.Next(from.Count)];
    public double Between(double least, double most) => least + Random.NextDouble() * (most - least);
}

/// <summary>
/// Makes up contracts as the career goes, as stock KSP does. A kind is one record below and one line here; a pack
/// lists the ones it wants with their pay. The pay is the base: a harder contract and a farther body pay more.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Type")]
[JsonDerivedType(typeof(SatelliteGenerator), "Satellite")]
[JsonDerivedType(typeof(ScienceGenerator), "Science")]
[JsonDerivedType(typeof(FlagGenerator), "Flag")]
[JsonDerivedType(typeof(GrandTourGenerator), "GrandTour")]
[JsonDerivedType(typeof(ExplorationGenerator), "Exploration")]
public abstract record ContractGenerator
{
    public string Pack { get; init; } = "";
    public string Agent { get; init; } = "";
    /// <summary>How often it is drawn, against the others.</summary>
    public double Weight { get; init; } = 1;
    public Payout Advance { get; init; } = Payout.None;
    public Payout Reward { get; init; } = Payout.None;
    public Payout Failure { get; init; } = Payout.None;
    public double DeadlineSeconds { get; init; }
    public IReadOnlyList<Requirement>? Requirements { get; init; }

    /// <summary>A contract, or none when the career has nothing for this kind yet.</summary>
    public abstract ContractDefinition? Draw(in Drawing drawing);

    public IEnumerable<string> Problems()
    {
        if (!double.IsFinite(Weight) || Weight <= 0 || !double.IsFinite(DeadlineSeconds) || DeadlineSeconds < 0
            || !Advance.IsValid || !Reward.IsValid || !Failure.IsValid)
            yield return $"A generator of pack '{Pack}' has a weight, deadline or pay out of range.";
        foreach (string problem in (Requirements ?? []).SelectMany(r => r is null ? ["A requirement is missing."] : r.Problems())) yield return problem;
    }

    /// <summary>
    /// The contract: every amount is the base times the prestige (1, 1.25, 1.5) times the body's weight, rounded;
    /// giving it up costs at least the advance; the time allowed grows with the body's weight too.
    /// </summary>
    protected ContractDefinition Make(in Drawing drawing, string title, string synopsis, string body, Objective goal)
    {
        double weight = drawing.Content.Contracts.Weight(body) ?? Math.Max(drawing.Content.Multiplier(body, ScienceSituation.InSpaceHigh), 1);
        double factor = (1 + 0.25 * (int)drawing.Prestige) * weight;
        Payout Scaled(Payout pay) => new(Math.Round(pay.Funds * factor), Math.Round(pay.Science * factor), Math.Round(pay.Reputation * factor));
        var advance = Scaled(Advance);
        var failure = Scaled(Failure);
        return new(drawing.Id, title, goal, synopsis, Agent, drawing.Prestige, body, advance, Scaled(Reward),
            failure with { Funds = Math.Max(failure.Funds, advance.Funds) }, DeadlineSeconds * weight, Pack: Pack);
    }

    /// <summary>The bodies a contract of this difficulty may send to: near home for an easy one, anywhere reached for the rest.</summary>
    protected static List<WorldBody> Reached(in Drawing drawing, Feat feat, bool withHome)
    {
        var catalog = drawing.Content.Contracts;
        string home = drawing.Home;
        var bodies = drawing.Book.BodiesOf(feat).Append(withHome ? home : "").Distinct()
            .Select(id => catalog.TryBody(id, out var body) ? body : null).Where(b => b is { Star: false }).Select(b => b!)
            .Where(b => withHome || b.Id != home).ToList();
        if (bodies.Count == 0) return bodies;
        var near = bodies.Where(b => b.Id == home || b.Parent == home).ToList();
        return drawing.Prestige == Prestige.Trivial && near.Count > 0 ? near : bodies;
    }
}

/// <summary>Put a new, uncrewed satellite into an orbit of a body already orbited: an altitude band, and a low, polar or free inclination.</summary>
public sealed record SatelliteGenerator : ContractGenerator
{
    public override ContractDefinition? Draw(in Drawing drawing)
    {
        var bodies = Reached(drawing, Feat.Orbit, withHome: true);
        if (bodies.Count == 0) return null;
        var body = drawing.Pick(bodies);
        // From just clear of the air to well inside its sphere of influence.
        double floor = Math.Max(body.AtmosphereHeightMeters * 1.15, body.RadiusMeters * 0.05) + 5000;
        double ceiling = Math.Max(Math.Min(body.SphereOfInfluenceMeters * 0.4 - body.RadiusMeters, body.RadiusMeters * 6), floor * 2);
        double altitude = Math.Round(drawing.Between(floor, ceiling) / 1000) * 1000, slack = Math.Max(altitude * 0.06, 2000);
        var (name, least, most) = drawing.Random.Next(3) switch
        {
            0 => ("equatorial", (double?)null, (double?)5.0), 1 => ("polar", (double?)85.0, (double?)95.0), _ => ("", (double?)null, (double?)null)
        };
        var orbit = new Orbit(body.Id, MinApoapsis: altitude - slack, MaxApoapsis: altitude + slack, MinPeriapsis: altitude - slack,
            MaxPeriapsis: altitude + slack, MinInclination: least, MaxInclination: most);
        var goal = new SameVessel([new NewVessel(), new Crew(Max: 0), orbit, new Duration(10) { Title = "Hold the orbit for ten seconds" }]);
        string kind = name.Length > 0 ? name + " " : "";
        return Make(drawing, $"Put a satellite in {kind}orbit of {body.Id}",
            $"A new uncrewed satellite in a {kind}orbit of {body.Id} near {altitude / 1000:0} km.", body.Id, goal);
    }
}

/// <summary>Bring or send back science from a body already visited: from space round it, or from its surface once landed on.</summary>
public sealed record ScienceGenerator : ContractGenerator
{
    public override ContractDefinition? Draw(in Drawing drawing)
    {
        var landed = Reached(drawing, Feat.Landing, withHome: false);
        var orbited = Reached(drawing, Feat.Orbit, withHome: true);
        bool surface = landed.Count > 0 && (orbited.Count == 0 || drawing.Random.Next(2) == 0);
        var bodies = surface ? landed : orbited;
        if (bodies.Count == 0) return null;
        var body = drawing.Pick(bodies);
        var method = drawing.Prestige == Prestige.Trivial ? ScienceMethod.Any : ScienceMethod.Recover;
        var goal = new ReturnScience(body.Id, surface ? ScienceSituation.Surface : ScienceSituation.Space, Method: method);
        string where = surface ? $"the surface of {body.Id}" : $"space around {body.Id}";
        return Make(drawing, $"Science from {where}", $"{(method == ScienceMethod.Recover ? "Recover" : "Return")} new science data from {where}.", body.Id, goal);
    }
}

/// <summary>Plant a flag on a body already landed on.</summary>
public sealed record FlagGenerator : ContractGenerator
{
    public override ContractDefinition? Draw(in Drawing drawing)
    {
        var bodies = Reached(drawing, Feat.Landing, withHome: false);
        if (bodies.Count == 0) return null;
        var body = drawing.Pick(bodies);
        return Make(drawing, $"Plant a flag on {body.Id}", $"Land a crew on {body.Id} and plant a flag.", body.Id, new PlantFlag(body.Id));
    }
}

/// <summary>One new vessel past several bodies: two for an easy tour, up to four for a hard one.</summary>
public sealed record GrandTourGenerator : ContractGenerator
{
    public override ContractDefinition? Draw(in Drawing drawing)
    {
        var bodies = Reached(drawing, Feat.Flyby, withHome: false);
        int count = 2 + (int)drawing.Prestige;
        if (bodies.Count < count) return null;
        var random = drawing.Random;
        var tour = bodies.OrderBy(_ => random.Next()).Take(count).OrderBy(b => b.Id, StringComparer.Ordinal).ToList();
        FlightSituation[] near = [FlightSituation.SubOrbital, FlightSituation.Orbiting, FlightSituation.Escaping, FlightSituation.Landed, FlightSituation.Splashed];
        var goal = new SameVessel([new NewVessel(), .. tour.Select(b => new Reach(near, b.Id) { Sticky = true, Title = "Visit " + b.Id })]);
        string names = string.Join(", ", tour.Select(b => b.Id));
        var content = drawing.Content; // paid as its hardest stop
        string hardest = tour.MaxBy(b => content.Contracts.Weight(b.Id) ?? Math.Max(content.Multiplier(b.Id, ScienceSituation.InSpaceHigh), 1))!.Id;
        return Make(drawing, $"Grand tour: {names}", $"One new vessel to visit {names}.", hardest, goal);
    }
}

public enum ExplorationAt { Any, Home, Away }
public enum ExplorationGate { None, Eva, Rendezvous, Docking }
public enum ExplorationBlock { Never, Always, NearHome }

/// <summary>How an achievement participates in offers at an eligible destination.</summary>
public sealed record ExplorationRule(ExplorationAt At = ExplorationAt.Any, int Rank = 1, int Order = 3,
    ExplorationGate Gate = ExplorationGate.None, bool CrewedVisit = false, bool AllHomeMoons = false,
    string? Requires = null, bool Deferred = false, bool DeferWithAtmosphere = false,
    ExplorationBlock Block = ExplorationBlock.Never, int? UnreachedRank = null,
    IReadOnlyList<string>? Complements = null, int RecordTier = 0)
{
    public IEnumerable<string> Problems()
    {
        if (!Enum.IsDefined(At) || !Enum.IsDefined(Gate) || !Enum.IsDefined(Block) || Rank < 1
            || UnreachedRank is < 1 || Order < 0 || RecordTier < 0)
            yield return "An exploration rule has an invalid rank, order, gate, location, or record tier.";
        if (Requires is not null && string.IsNullOrWhiteSpace(Requires) || Complements?.Any(string.IsNullOrWhiteSpace) == true)
            yield return "An exploration rule has a blank achievement reference.";
    }
}

/// <summary>Offers one World First mission at a time using the installed achievements and bodies.</summary>
public sealed record ExplorationGenerator : ContractGenerator
{
    private const string Prefix = "Exploration:";

    private readonly record struct Route(MilestoneDefinition Definition, ExplorationRule Rule)
    {
        public bool Available(MilestoneBook book, WorldBody body, string home, Unlocks unlocks) =>
            (Rule.At == ExplorationAt.Any || (Rule.At == ExplorationAt.Home) == (body.Id == home))
            && Definition.IsApplicable(body, home) && unlocks.Allows(Rule.Gate)
            && (!Rule.CrewedVisit || book.ReachedBody(body.Id, home, crewedOnly: true))
            && !book.Has(Definition.Id, Definition.IsGlobal ? "" : body.Id, Rule.RecordTier);

        public bool Deferred(WorldBody body) => Rule.Deferred || (Rule.DeferWithAtmosphere && body.AtmosphereHeightMeters > 0);
        public bool Blocks(WorldBody body, string home) => Rule.Block == ExplorationBlock.Always
            || (Rule.Block == ExplorationBlock.NearHome && (body.Id == home || body.Parent == home));
    }

    private readonly record struct Candidate(WorldBody Body, Route Route);

    private readonly record struct Unlocks(bool Eva, bool Rendezvous, bool Dock)
    {
        public static Unlocks For(CampaignState state, CampaignContent content, int progress)
        {
            var facilities = content.Economy.Facilities;
            string? astronaut = facilities.FirstOrDefault(f => f.Limit == FacilityLimit.ActiveCrew)?.Id;
            bool eva = !state.Options.FacilityLimits || astronaut is null || state.FacilityLevel(astronaut) >= 2;
            double average = facilities.Count == 0 ? 0
                : facilities.Average(f => (state.FacilityLevel(f.Id) - 1.0) / Math.Max(1, f.Levels - 1));
            bool rendezvous = progress + (int)Math.Round(average / 0.2) >= 4;
            bool dock = rendezvous && (state.Mode == CampaignMode.Sandbox
                || content.HasUnlockedPart(state, p => p.Contains("DockingPort", StringComparison.OrdinalIgnoreCase)));
            return new(eva, rendezvous, dock);
        }

        public bool Allows(ExplorationGate gate) => gate switch
        {
            ExplorationGate.Eva => Eva,
            ExplorationGate.Rendezvous => Rendezvous,
            ExplorationGate.Docking => Dock,
            _ => true
        };
    }

    internal static bool IsExploration(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);
    internal static bool InPlay(ContractBook book) => book.Active.Any(a => IsExploration(a.Id))
        || book.Offers.Any(o => IsExploration(o.Definition.Id));

    public override ContractDefinition? Draw(in Drawing drawing)
    {
        var state = drawing.State;
        var book = state.Milestones;
        var content = drawing.Content;
        string home = drawing.Home;
        if (InPlay(drawing.Book) || !content.Contracts.TryBody(home, out var homeBody)) return null;
        var intro = content.Achievements.Definitions.Where(d => d.Intro && d.IsApplicable(homeBody, home)).ToArray();
        if (intro.Any(d => !book.Has(d.Id, d.IsGlobal ? "" : home))) return null;

        var world = content.Contracts.World;
        var reached = world.Where(b => book.ReachedBody(b.Id, home)).ToList();
        bool includeStar = reached.Count >= world.Count / 2;
        var unlocks = Unlocks.For(state, content, reached.Count(b => !b.Star && b.Id != home) + Math.Min(2, intro.Length));
        var routes = content.Achievements.Definitions.SelectMany(d => (d.Exploration ?? []).Select(rule => new Route(d, rule))).ToList();
        bool homeMoonsReached = world.Where(b => b.Parent == home && !b.Minor).All(b => book.ReachedBody(b.Id, home));
        bool Ready(Route route, WorldBody body) => route.Available(book, body, home, unlocks) && Supports(route, body, content)
            && (!route.Rule.AllHomeMoons || homeMoonsReached)
            && (route.Rule.Requires is not { } id || content.Achievements.TryGet(id, out var requirement)
                && book.Has(id, requirement.IsGlobal ? "" : body.Id));
        var candidates = BuildCandidates(book, content, routes, reached, includeStar, Ready);
        if (candidates.Count == 0) return null;

        var body = drawing.Pick(candidates.Select(c => c.Body).Distinct().ToList());
        var seed = drawing.Pick(candidates.Where(c => c.Body == body).Select(c => c.Route).ToList());
        var extras = (seed.Rule.Complements ?? []).Distinct(StringComparer.Ordinal).Where(id => id != seed.Definition.Id)
            .SelectMany(id => routes.Where(r => r.Definition.Id == id && !r.Deferred(body) && Ready(r, body)).Take(1)).ToArray();
        drawing.Random.Shuffle(extras);
        var bundled = extras.Prepend(seed).Take(drawing.Random.Next(3) + 1).OrderBy(r => r.Rule.Order).ToArray();
        return Make(drawing, body, bundled);
    }

    private static bool Supports(Route route, WorldBody body, CampaignContent content) =>
        !route.Definition.IsRecord || route.Rule.RecordTier <= MilestoneRules.RecordThresholds(route.Definition, body, content.Milestones).Count;

    private static List<Candidate> BuildCandidates(MilestoneBook book, CampaignContent content, IReadOnlyList<Route> routes,
        IReadOnlyList<WorldBody> reached, bool includeStar, Func<Route, WorldBody, bool> ready)
    {
        string home = content.HomeBody;
        var primary = new List<Candidate>();
        var fallback = new List<Candidate>();
        foreach (var body in reached)
        {
            if (body.Star && !includeStar) continue;
            foreach (var rank in routes.Where(r => ready(r, body)).GroupBy(r => r.Rule.Rank).OrderBy(g => g.Key))
            {
                int previous = primary.Count;
                foreach (var route in rank)
                    (route.Deferred(body) ? fallback : primary).Add(new(body, route));
                if (primary.Count > previous) break;
            }
        }

        if (!primary.Any(candidate => candidate.Route.Blocks(candidate.Body, home)))
        {
            var firstVisits = routes.Where(r => r.Rule.UnreachedRank is not null).OrderBy(r => r.Rule.UnreachedRank).ToArray();
            foreach (var body in Unreached(content, book, includeStar))
            {
                var match = firstVisits.Where(r => ready(r, body) && !r.Deferred(body)).Take(1).ToArray();
                if (match.Length == 0) continue;
                primary.Add(new(body, match[0]));
                break;
            }
        }
        return primary.Count > 0 ? primary : fallback;
    }

    private static IEnumerable<WorldBody> Unreached(CampaignContent content, MilestoneBook book, bool includeStar)
    {
        var world = content.Contracts.World;
        var children = world.ToLookup(b => b.Parent, StringComparer.Ordinal);
        var known = world.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var stack = new Stack<WorldBody>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Push(IEnumerable<WorldBody> bodies)
        {
            foreach (var body in bodies.OrderByDescending(b => content.Achievements.Weight(b.Id) ?? content.Contracts.Weight(b.Id)
                ?? content.Multiplier(b.Id, ScienceSituation.InSpaceHigh)).ThenByDescending(b => b.Id, StringComparer.Ordinal))
                stack.Push(body);
        }

        Push(world.Where(b => b.Star || b.Parent is null || !known.Contains(b.Parent)
            || content.Contracts.TryBody(b.Parent, out var parent) && parent.Star));
        while (stack.TryPop(out var body))
        {
            if (!visited.Add(body.Id)) continue;
            if ((includeStar || !body.Star) && !book.ReachedBody(body.Id, content.HomeBody)) yield return body;
            if (!body.Star) Push(children[body.Id]);
        }
    }

    private ContractDefinition Make(in Drawing drawing, WorldBody body, IReadOnlyList<Route> bundled)
    {
        var content = drawing.Content;
        string home = drawing.Home;
        var prestige = bundled.Any(r => MilestoneRules.IsOutlier(r.Definition, body)) ? Prestige.Exceptional : (Prestige)(bundled.Count - 1);
        double factor = MilestoneRules.PrestigeFactor(prestige);
        double weight = MilestoneRules.Weight(content, body);
        double Base(Currency currency, MilestoneDefinition definition) =>
            Math.Ceiling(MilestoneRules.StandardBase(currency, definition, body, home, content.Milestones, forContract: true) / 2);
        Payout Scale(Payout pay) => new(Math.Round(pay.Funds * factor * weight),
            Math.Round(pay.Science * factor), Math.Round(pay.Reputation * factor));

        var parts = new List<Objective>(bundled.Count);
        var total = Payout.None;
        foreach (var route in bundled)
        {
            var definition = route.Definition;
            var pay = new Payout(Base(Currency.Funds, definition), Base(Currency.Science, definition), Base(Currency.Reputation, definition));
            total += pay;
            parts.Add(new Milestone(definition.Id, body.Id, route.Rule.RecordTier) { Reward = Scale(pay) });
        }

        return new(Prefix + drawing.Id, "Explore " + body.Id, parts.Count == 1 ? parts[0] : new All(parts),
            Agent: Agent.Length > 0 ? Agent : "Exploration", Prestige: prestige, Body: body.Id,
            Advance: Scale(new(total.Funds * 0.35)), Reward: Scale(total with { Funds = total.Funds * 0.65 }),
            Failure: Payout.None, Requirements: [.. bundled.Select(r => new MilestoneDone(r.Definition.Id, body.Id, Invert: true, Tier: r.Rule.RecordTier))],
            Cancellable: false, Pack: Pack, Declinable: false);
    }
}

/// <summary>Draws generated offers: which kinds, how hard, and under which ids.</summary>
internal static class Generators
{
    public static CampaignState DrawExploration(CampaignState state, CampaignContent content, IReadOnlyList<Sighting>? fleet,
        out ContractDefinition? drawn)
    {
        drawn = null;
        var book = state.Contracts;
        if (ExplorationGenerator.InPlay(book)) return state;
        foreach (var generator in content.Contracts.Generators.OfType<ExplorationGenerator>())
        {
            if ((generator.Requirements ?? []).Any(r => !r.Met(state, content, fleet))) continue;
            var random = Seed(state, book.Drawn);
            var drawing = new Drawing(state, content, random, $"{generator.Pack}#{book.Drawn}", Prestige.Trivial);
            if (generator.Draw(drawing) is not { } contract || contract.Problems().Any()) continue;
            drawn = contract;
            return state with { Contracts = book with
            {
                Offers = book.Offers.Add(new(contract, state.UniverseSeconds + 21600 * random.Next(1, 8))),
                Drawn = book.Drawn + 1
            } };
        }
        return state;
    }

    /// <summary>Fills the offers up to what the policy allows, and sets the next draw.</summary>
    public static CampaignState Draw(CampaignState state, CampaignContent content, out List<ContractDefinition> drawn)
    {
        drawn = [];
        var catalog = content.Contracts;
        var policy = catalog.Offers;
        var book = state.Contracts;
        var offers = book.Offers;
        int count = book.Drawn;
        var eligible = catalog.Generators.Where(g => g is not ExplorationGenerator
            && (g.Requirements ?? []).All(r => r.Met(state, content))).ToList();
        int offered = offers.Count(o => !ExplorationGenerator.IsExploration(o.Definition.Id));
        double total = eligible.Sum(g => g.Weight);
        for (int tries = 0; eligible.Count > 0 && offered < policy.Most && tries < policy.Most * 3; tries++, count++)
        {
            // Each draw has its own seed from the campaign and its number: the same again after a reload.
            var random = Seed(state, count);
            double roll = random.NextDouble() * total;
            var generator = eligible[^1];
            foreach (var candidate in eligible)
                if ((roll -= candidate.Weight) < 0) { generator = candidate; break; }
            int hardest = state.Reputation >= policy.ExceptionalReputation ? 2 : state.Reputation >= policy.SignificantReputation ? 1 : 0;
            var drawing = new Drawing(state, content, random, $"{generator.Pack}#{count}", (Prestige)random.Next(hardest + 1));
            if (generator.Draw(drawing) is not { } contract || contract.Problems().Any()) continue;
            // Never two of the same on the board or in hand.
            if (offers.Any(o => o.Definition.Title == contract.Title) || book.Active.Any(a => a.Own?.Title == contract.Title)) continue;
            offers = offers.Add(new(contract, state.UniverseSeconds + policy.StandsSeconds));
            offered++;
            drawn.Add(contract);
        }
        return state with { Contracts = book with { Offers = offers, Drawn = count, NextDrawAt = state.UniverseSeconds + policy.EverySeconds } };
    }

    private static Random Seed(CampaignState state, int count) =>
        new(unchecked(BitConverter.ToInt32(state.CampaignId.ToByteArray()) ^ (count * 486187739)));
}
