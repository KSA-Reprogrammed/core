using System.Globalization;

namespace Campaign.Core.Strategies;

/// <summary>Funds, science and reputation changing hands together: what a transaction brings, or what strategies make of it.</summary>
public readonly record struct Tally(double Funds = 0, double Science = 0, double Reputation = 0)
{
    public double Of(Currency currency) => currency switch { Currency.Funds => Funds, Currency.Science => Science, _ => Reputation };
    public Tally Plus(Currency currency, double amount) => currency switch
    {
        Currency.Funds => this with { Funds = Funds + amount },
        Currency.Science => this with { Science = Science + amount },
        _ => this with { Reputation = Reputation + amount }
    };
}

/// <summary>
/// The administration's rules, as KSP1's.
/// Pure, as all the campaign's rules; without a strategy file in the content each leaves the state as it is.
/// A strategy has no least or longest duration here, and two strategies conflict by the tags of those in force.
/// </summary>
public static class StrategyRules
{
    /// <summary>The figures of the rules a Value effect can change: the most and the least a recovery pays back.</summary>
    public const string RecoveryMinimum = "RecoveryMinimumDelta", RecoveryMaximum = "RecoveryMaximumDelta";

    private const double Epsilon = 1e-9;

    private static FacilityDefinition? Building(CampaignContent content) =>
        content.Economy?.Facilities.FirstOrDefault(f => f.Limit == FacilityLimit.ActiveStrategies);

    /// <summary>How many strategies can be in force at once; no limit where no building limits it.</summary>
    public static double MostActive(CampaignState state, CampaignContent content) =>
        Building(content) is { } building ? CampaignRules.FacilityLimitNow(state, content, building.Id) : double.PositiveInfinity;

    /// <summary>The highest commitment a strategy can be taken at, by the building's level, as in KSP.</summary>
    public static double MostCommitment(CampaignState state, CampaignContent content)
    {
        if (Building(content) is not { Levels: > 1 } building || !state.Options.FacilityLimits) return 1;
        double level = (state.FacilityLevel(building.Id) - 1) / (double)(building.Levels - 1);
        return level < 0.3 ? 0.25 : level < 0.6 ? 0.6 : 1;
    }

    /// <summary>The reputation a strategy asks at a commitment, and what setting it up costs.</summary>
    public static double RequiredReputation(StrategyDefinition strategy, double factor) => strategy.RequiredReputation.At(factor);
    public static Tally SetupCost(StrategyDefinition strategy, double factor) =>
        new(strategy.Funds.At(factor), strategy.Science.At(factor), strategy.Reputation.At(factor));

    /// <summary>
    /// Two strategies of a group conflict when both their tags match; once two of a group are in force, a third
    /// conflicts on one tag alone.
    /// </summary>
    public static bool Conflicts(CampaignState state, CampaignContent content, StrategyDefinition strategy)
    {
        var shared = new List<int>();
        foreach (string id in state.Strategies.Keys)
            if (id != strategy.Id && content.Strategies.TryGet(id, out var other)
                && other.Tags.Count(t => strategy.Tags.Contains(t, StringComparer.Ordinal)) is > 0 and var count)
                shared.Add(count);
        return shared.Count > 1 || shared.Any(count => count > 1);
    }

    /// <summary>Why a strategy cannot be taken at this commitment; null when it can.</summary>
    public static string? Refusal(CampaignState state, CampaignContent content, string id, double factor)
    {
        if (state.Mode == CampaignMode.Sandbox) return "Strategies belong to a career.";
        if (!content.Strategies.TryGet(id, out var strategy)) return $"Unknown strategy '{id}'.";
        if (state.Strategies.ContainsKey(id)) return $"{strategy.Title} is already active.";
        if (!(factor > 0 && factor <= 1)) return "Commitment runs from 1% to 100%.";
        double most = MostActive(state, content);
        if (state.Strategies.Count >= most)
            return $"The Administration cannot support more than {most:0} active strategies at this level.";
        if (Conflicts(state, content, strategy)) return "Another strategy that rules this one out is already active.";
        double commitment = MostCommitment(state, content);
        if (factor > commitment + Epsilon)
            return $"The Administration cannot handle more than {commitment * 100:0}% commitment on any strategy at this level.";
        var cost = SetupCost(strategy, factor);
        if (cost.Funds > 0 && state.Funds < cost.Funds) return "Cannot afford the setup cost: not enough funds.";
        if (cost.Reputation > 0 && state.Reputation < cost.Reputation) return "Cannot afford the setup cost: not enough reputation.";
        if (cost.Science > 0 && state.ScienceBalance + Epsilon < cost.Science) return "Cannot afford the setup cost: not enough science.";
        double required = RequiredReputation(strategy, factor);
        if (required != 0 && state.Reputation <= Math.Floor(required) - 1)  // short by a whole point, as the text shows it
            return $"Reputation must be at {required:N0} or higher to activate at this level (current reputation: {state.Reputation:N0}).";
        foreach (var effect in strategy.Effects.Where(e => e.Kind == EffectKind.Convert))
        {
            // As KSP counts it: this effect's share, and every converter of the same currency already in force.
            double share = effect.Share.At(factor);
            foreach (var (active, commitment_) in Active(state, content))
                share += active.Effects.Where(e => e.Kind == EffectKind.Convert && e.Input == effect.Input).Sum(e => e.Share.At(commitment_));
            if (share > 1 + Epsilon) return $"With this one, more than all of the {Name(effect.Input)} would be committed.";
        }
        return null;
    }

    /// <summary>
    /// Takes a strategy at a commitment, for its setup cost; nothing comes back when it is cancelled. One that only
    /// trades does so at once and is over, to be taken again at will.
    /// </summary>
    public static Outcome Activate(CampaignState state, CampaignContent content, string id, double factor)
    {
        if (Refusal(state, content, id, factor) is { } refusal) return new(state, refusal);
        content.Strategies.TryGet(id, out var strategy);
        var cost = SetupCost(strategy, factor);
        state = Add(state, content, new(-cost.Funds, -cost.Science, -cost.Reputation));
        if (!strategy.Instant) return new(state with { Strategies = state.Strategies.SetItem(id, factor) }, null);
        foreach (var effect in strategy.Effects)
        {
            double given = Exchanged(state, effect, factor);
            state = Add(state, content, new Tally().Plus(effect.Input, -given).Plus(effect.Output, given * effect.Rate.At(factor)));
        }
        return new(state, null);
    }

    public static Outcome Deactivate(CampaignState state, string id) =>
        state.Strategies.ContainsKey(id) ? new(state with { Strategies = state.Strategies.Remove(id) }, null)
            : new(state, "That strategy is not active.");

    /// <summary>What an exchange gives away: a share of what is held; of reputation, of what stands above its floor of -1000.</summary>
    public static double Exchanged(CampaignState state, StrategyEffect effect, double factor) => effect.Share.At(factor) * Math.Max(0, effect.Input switch
    {
        Currency.Funds => state.Funds,
        Currency.Science => state.ScienceBalance,
        _ => state.Reputation + 1000
    });

    /// <summary>
    /// What a transaction comes to once the strategies in force have had their say, as in KSP:
    /// each acts on what came in, not on what another made of it. Amounts are signed: a cost comes in below zero.
    /// </summary>
    public static Tally Modified(CampaignState state, CampaignContent content, Reason reason, Tally input)
    {
        if (state.Strategies.IsEmpty) return input;
        var total = input;
        foreach (var (strategy, factor) in Active(state, content))
            foreach (var effect in strategy.Effects)
            {
                if ((effect.Reasons & reason) == 0) continue;
                double came = input.Of(effect.Input), rate = effect.Rate.At(factor);
                if (effect.Kind == EffectKind.Convert)
                {
                    double taken = came * effect.Share.At(factor);
                    total = total.Plus(effect.Input, -taken).Plus(effect.Output, rate * taken);
                }
                else if (effect.Kind == EffectKind.Operate)
                    total = total.Plus(effect.Input, effect.Operation switch
                    {
                        Operation.Add => rate,
                        Operation.Multiply => rate * came - came,
                        _ => rate - came
                    });
            }
        return total;
    }

    /// <summary>Applies a transaction to the state, after the strategies.</summary>
    public static CampaignState Transact(CampaignState state, CampaignContent content, Reason reason, Tally input) =>
        Add(state, content, Modified(state, content, reason, input));

    /// <summary>How far the strategies in force move a figure of the rules, to be added to it (as in KSP, on 1).</summary>
    public static double ValueDelta(CampaignState state, CampaignContent content, string valueId)
    {
        double delta = 0;
        if (state.Strategies.IsEmpty) return delta;
        foreach (var (strategy, factor) in Active(state, content))
            foreach (var effect in strategy.Effects)
                if (effect.Kind == EffectKind.Value && effect.ValueId == valueId) delta += effect.Rate.At(factor) - 1;
        return delta;
    }

    /// <summary>Science has no purse of its own: a gain is a bonus, a loss is spending.</summary>
    internal static CampaignState Add(CampaignState state, CampaignContent content, Tally amount) => state with
    {
        Funds = state.Funds + amount.Funds,
        Reputation = content.Economy.Standing(state.Reputation, amount.Reputation),
        ScienceBonus = state.ScienceBonus + Math.Max(amount.Science, 0),
        ScienceSpent = state.ScienceSpent + Math.Max(-amount.Science, 0)
    };

    private static IEnumerable<(StrategyDefinition Strategy, double Factor)> Active(CampaignState state, CampaignContent content)
    {
        foreach (var (id, factor) in state.Strategies)
            if (content.Strategies.TryGet(id, out var strategy)) yield return (strategy, factor);
    }

    public static string Name(Currency currency) => currency switch { Currency.Funds => "Funds", Currency.Science => "Science", _ => "Reputation" };

    /// <summary>An effect in words at a commitment, as KSP words it. <paramref name="state"/> gives an exchange its amounts.</summary>
    public static string Describe(StrategyEffect effect, double factor, CampaignState? state = null)
    {
        var inv = CultureInfo.InvariantCulture;
        double rate = effect.Rate.At(factor);
        string Percent(double value) { double p = value * 100 - 100; return (p > 0 ? "+" : "") + p.ToString("0.##", inv) + "%"; }
        switch (effect.Kind)
        {
            case EffectKind.Convert:
                string takes = $"Takes {(effect.Share.At(factor) * 100).ToString("0.##", inv)}% {Name(effect.Input)} {effect.Text}";
                return rate < 1 && rate > 0
                    ? $"{takes}\nYields 1 {Name(effect.Output)} for each {(1 / rate).ToString("0.###", inv)} {Name(effect.Input)}."
                    : $"{takes}\nYields {rate.ToString("0.###", inv)} {Name(effect.Output)} for each 1 unit of {Name(effect.Input)}.";
            case EffectKind.Exchange:
                string once = "Takes effect at once, then ends: it can be taken again as often as wanted.";
                if (state is null)
                    return $"Trades {(effect.Share.At(factor) * 100).ToString("0.##", inv)}% of our {Name(effect.Input)} for {rate.ToString("0.###", inv)} {Name(effect.Output)} each.\n{once}";
                double given = Exchanged(state, effect, factor);
                return $"+{(given * rate).ToString("0.###", inv)} {Name(effect.Output)}\n-{given.ToString("0.##", inv)} {Name(effect.Input)}\n{once}";
            case EffectKind.Operate:
                return effect.Operation switch
                {
                    Operation.Add => $"{(rate > 0 ? "+" : "")}{rate.ToString("N1", inv)} {Name(effect.Input)} {effect.Text}",
                    Operation.Multiply => $"{Percent(rate)} {Name(effect.Input)} {effect.Text}.",
                    _ => $"Sets {Name(effect.Input)} to {rate.ToString("N1", inv)} {effect.Text}."
                };
            default:
                return $"{Percent(rate)} {effect.Text}.";
        }
    }
}
