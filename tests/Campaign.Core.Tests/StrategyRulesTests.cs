using System.Collections.Immutable;
using Campaign.Core.Strategies;

namespace Campaign.Core.Tests;

/// <summary>The administration: which strategies can be taken, what they cost, and what they make of each transaction.</summary>
public class StrategyRulesTests
{
    private static readonly Guid Generation = new("11111111-2222-3333-4444-555555555555");
    private static readonly Span Any = new(-1000, -1000), All = new(0, 1);

    private static StrategyDefinition Strategy(string id, string tags, params StrategyEffect[] effects) =>
        new(id, id, "", "Ops", tags.Split(','), effects, Any);

    private static StrategyEffect Convert(Currency from, Currency to, double rate, Reason reasons) =>
        new(EffectKind.Convert, new(rate, rate), from, to, All, reasons, Text: "income");

    private static StrategyEffect Times(Currency currency, double most, Reason reasons) =>
        new(EffectKind.Operate, new(1, most), currency, Reasons: reasons, Operation: Operation.Multiply, Text: "off");

    // The shapes of KSP's own: converters in opposed pairs, a discount with its price in standing, a recovery
    // fitting, a bail-out.
    private static readonly StrategyDefinition
        Appreciation = Strategy("appreciation", "Basic,A", Convert(Currency.Funds, Currency.Reputation, 0.001, Reason.ContractReward | Reason.ContractAdvance))
            with { Funds = new(100, 1000) },
        Fundraising = Strategy("fundraising", "Basic,A", Convert(Currency.Reputation, Currency.Funds, 1000, Reason.ContractReward)),
        OpenSource = Strategy("opensource", "Basic,B", Convert(Currency.Science, Currency.Reputation, 2, Reason.ScienceTransmission | Reason.VesselRecovery)),
        Outsourced = Strategy("outsourced", "Basic,C", Convert(Currency.Funds, Currency.Science, 0.01, Reason.ContractReward)),
        Negotiations = Strategy("negotiations", "Misc,D",
            Times(Currency.Funds, 0.7, Reason.VesselRollout),
            Times(Currency.Funds, 0.99, Reason.StructureConstruction),
            new(EffectKind.Operate, new(-1, -6), Currency.Reputation, Reasons: Reason.VesselRollout | Reason.StructureConstruction, Text: "on each discount")),
        Transponders = Strategy("transponders", "Misc,Recovery",
            new(EffectKind.Value, new(1.05, 1.15), ValueId: StrategyRules.RecoveryMinimum, Text: "to minimum recovery"),
            new(EffectKind.Value, new(0.94, 0.90), ValueId: StrategyRules.RecoveryMaximum, Text: "from maximum recovery")),
        Bailout = Strategy("bailout", "Emergency,A", new StrategyEffect(EffectKind.Exchange, new(80, 100), Currency.Reputation, Currency.Funds, new(0.1, 1)))
            with { RequiredReputation = new(-1000, 0) };

    private static readonly StrategyCatalog Catalog = new([new("Ops", "Operations", "Gus", "")],
        [Appreciation, Fundraising, OpenSource, Outsourced, Negotiations, Transponders, Bailout]);

    private static CampaignContent Content(params double[] limits) => new CampaignContent(Fixtures.Data() with
    {
        Economy = new EconomySettings(1000,
        [
            new FacilityDefinition("admin", "Administration", [500, 2000], FacilityLimit.ActiveStrategies, limits.Length > 0 ? limits : [1, 3, 5]),
            new FacilityDefinition("pad", "Pad", [1000])
        ])
    }).WithStrategies(Catalog);

    private static CampaignState Career(int adminLevel = 3, double funds = 100_000) => Fixtures.NewState() with
    {
        Funds = funds,
        Facilities = CampaignState.NoFacilities.SetItem("admin", adminLevel)
    };

    private static CampaignState Ok(Outcome outcome)
    {
        Assert.True(outcome.Ok, outcome.Error);
        return outcome.State;
    }

    private static CampaignState Taken(CampaignState state, CampaignContent content, string id, double factor = 1) =>
        Ok(StrategyRules.Activate(state, content, id, factor));

    // ---- Off ----------------------------------------------------------------------------------------------

    [Fact]
    public void NoFileNoStrategies()
    {
        Assert.False(Fixtures.Content.Strategies.Enabled);
        Assert.False(StrategyRules.Activate(Career(), Fixtures.Content, "appreciation", 1).Ok);
        var input = new Tally(100, 5, 1);
        Assert.Equal(input, StrategyRules.Modified(Career(), Fixtures.Content, Reason.ContractReward, input));
    }

    [Fact]
    public void SandboxHasNoStrategies() =>
        Assert.False(StrategyRules.Activate(Fixtures.NewState(CampaignMode.Sandbox), Content(), "negotiations", 1).Ok);

    // ---- The building -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1, 1, 0.25)]
    [InlineData(2, 3, 0.6)]
    [InlineData(3, 5, 1.0)]
    public void LevelSetsCountAndCommitment(int level, int most, double commitment)
    {
        var content = Content();
        Assert.Equal(most, StrategyRules.MostActive(Career(level), content));
        Assert.Equal(commitment, StrategyRules.MostCommitment(Career(level), content));
    }

    [Fact]
    public void CommitmentAboveTheLevelIsRefused()
    {
        var content = Content();
        Assert.False(StrategyRules.Activate(Career(1), content, "negotiations", 0.3).Ok);
        Assert.True(StrategyRules.Activate(Career(1), content, "negotiations", 0.25).Ok);
        Assert.False(StrategyRules.Activate(Career(), content, "negotiations", 0).Ok);
        Assert.False(StrategyRules.Activate(Career(), content, "negotiations", 1.05).Ok);
    }

    [Fact]
    public void CountIsHeldToTheLevel()
    {
        var content = Content();
        var state = Taken(Career(1), content, "negotiations", 0.25);
        Assert.Contains("more than 1", StrategyRules.Refusal(state, content, "transponders", 0.25));
        Assert.Null(StrategyRules.Refusal(state with { Options = state.Options with { FacilityLimits = false } }, content, "transponders", 1));
    }

    // ---- Taking and leaving -------------------------------------------------------------------------------

    [Fact]
    public void SetupIsPaidAndNotRefunded()
    {
        var content = Content();
        var state = Taken(Career(), content, "appreciation", 0.5);
        Assert.Equal(100_000 - 550, state.Funds, 9);
        Assert.Equal(0.5, state.Strategies["appreciation"]);
        Assert.False(StrategyRules.Activate(state, content, "appreciation", 0.5).Ok);
        var left = Ok(StrategyRules.Deactivate(state, "appreciation"));
        Assert.Empty(left.Strategies);
        Assert.Equal(state.Funds, left.Funds);
        Assert.False(StrategyRules.Deactivate(left, "appreciation").Ok);
    }

    [Fact]
    public void SetupNeedsItsPriceAndStanding()
    {
        var content = Content();
        Assert.Contains("funds", StrategyRules.Refusal(Career(funds: 50), content, "appreciation", 1));
        Assert.Contains("Reputation must be", StrategyRules.Refusal(Career() with { Reputation = -600 }, content, "bailout", 0.5));
        Assert.Null(StrategyRules.Refusal(Career() with { Reputation = -500 }, content, "bailout", 0.5));
    }

    [Fact]
    public void SameGroupAndLetterConflict()
    {
        var content = Content();
        var state = Taken(Career(), content, "appreciation");
        Assert.Contains("rules this one out", StrategyRules.Refusal(state, content, "fundraising", 1));
        // Another letter of the group goes with it; a third of the group does not.
        state = Taken(state, content, "opensource");
        Assert.Contains("rules this one out", StrategyRules.Refusal(state, content, "outsourced", 1));
        Assert.Null(StrategyRules.Refusal(state, content, "negotiations", 1));
    }

    [Fact]
    public void SharesOfOneCurrencyStayWithinTheWhole()
    {
        var both = new StrategyCatalog(Catalog.Departments,
            [Appreciation with { Funds = default }, Strategy("other", "X,Y", Convert(Currency.Funds, Currency.Science, 0.01, Reason.Progression))]);
        var content = Content().WithStrategies(both);
        var state = Taken(Career(), content, "appreciation", 0.6);
        Assert.Contains("all of the Funds", StrategyRules.Refusal(state, content, "other", 0.5));
        Assert.Null(StrategyRules.Refusal(state, content, "other", 0.4));
    }

    [Fact]
    public void ExchangeTradesOnceAndIsOver()
    {
        var content = Content();
        var state = Taken(Career(funds: 0), content, "bailout", 1);
        // All of what stands above -1000 is traded, at the highest rate; what that takes off the standing follows its curve.
        Assert.Equal(Fixtures.Standing(0, -1000), state.Reputation, 9);
        Assert.Equal(1000 * 100, state.Funds, 6);
        Assert.Empty(state.Strategies);
    }

    // ---- What strategies make of a transaction -----------------------------------------------------------

    [Fact]
    public void ConverterTakesItsShareOfWhatComesIn()
    {
        var content = Content();
        var state = Taken(Career(), content, "appreciation", 0.5);
        var made = StrategyRules.Modified(state, content, Reason.ContractReward, new(10_000, 3, 4));
        Assert.Equal(5_000, made.Funds, 9);
        Assert.Equal(4 + 5, made.Reputation, 9);
        Assert.Equal(3, made.Science);
        Assert.Equal(new Tally(10_000), StrategyRules.Modified(state, content, Reason.VesselRecovery, new(10_000)));
    }

    [Fact]
    public void ScienceTakenAwayIsSpending()
    {
        var content = Content();
        var state = Taken(Career(), content, "opensource", 0.5);
        var after = StrategyRules.Transact(state, content, Reason.ScienceTransmission, new(0, 10, 0));
        Assert.Equal(5, after.ScienceBonus - after.ScienceSpent - (state.ScienceBonus - state.ScienceSpent), 9);
        Assert.Equal(Fixtures.Standing(state.Reputation, 10), after.Reputation, 9);
        Assert.True(after.ScienceBonus >= 0 && after.ScienceSpent >= 0);
    }

    [Fact]
    public void LaunchIsCheaperAndCostsStanding()
    {
        var content = Content();
        var state = Taken(Career(), content, "negotiations", 1);
        Assert.Equal(700, CampaignRules.LaunchCost(state, content, 1000), 9);
        var paid = Ok(CampaignRules.PayForLaunch(state, content, 1000));
        Assert.Equal(state.Funds - 700, paid.Funds, 9);
        Assert.Equal(Fixtures.Standing(state.Reputation, -6), paid.Reputation, 9);
        Assert.True(CampaignRules.PayForLaunch(state with { Funds = 700 }, content, 1000).Ok);
        Assert.False(CampaignRules.PayForLaunch(state with { Funds = 699 }, content, 1000).Ok);
    }

    [Fact]
    public void UpgradeIsCheaperAndCostsStanding()
    {
        var content = Content();
        var state = Taken(Career(), content, "negotiations", 1);
        Assert.Equal(990, CampaignRules.UpgradeCost(state, content, "pad"));
        var built = Ok(CampaignRules.UpgradeFacility(state, content, "pad"));
        Assert.Equal(state.Funds - 990, built.Funds, 9);
        Assert.Equal(Fixtures.Standing(state.Reputation, -6), built.Reputation, 9);
    }

    [Fact]
    public void TranspondersNarrowRecovery()
    {
        var content = Content();
        const double radius = 600_000, quarter = Math.PI * radius / 2;
        var plain = Career();
        Assert.Equal(CampaignRules.FarRecoveryShare, CampaignRules.RecoveryShare(plain, content, quarter, radius, true), 9);
        var fitted = Taken(plain, content, "transponders", 1);
        Assert.Equal(CampaignRules.FarRecoveryShare + 0.15, CampaignRules.RecoveryShare(fitted, content, quarter, radius, true), 9);
        Assert.Equal(CampaignRules.NearRecoveryShare - 0.10, CampaignRules.RecoveryShare(fitted, content, CampaignRules.FullRecoveryMeters + 1e-6, radius, true), 6);
        Assert.Equal(1, CampaignRules.RecoveryShare(fitted, content, quarter, radius, false));
    }

    // ---- File and save ------------------------------------------------------------------------------------

    [Fact]
    public void FileIsReadWithItsReasons()
    {
        const string json = """
            { "Departments": [ { "Id": "Ops", "Title": "Operations", "Head": "Gus", "Description": "", "Color": "feb200" } ],
              "Strategies": [ { "Id": "s", "Title": "S", "Description": "", "Department": "Ops", "Tags": [ "Misc", "D" ],
                "Effects": [ { "Kind": "Operate", "Rate": { "Min": 1, "Max": 0.7 }, "Input": "Funds", "Operation": "Multiply",
                               "Reasons": "VesselRollout, RnDPartPurchase", "Text": "off" } ],
                "Reputation": { "Min": 10, "Max": 100 } } ] }
            """;
        var catalog = StrategyCatalog.Load(json);
        Assert.True(catalog.TryGet("s", out var strategy));
        Assert.Equal(Reason.VesselRollout | Reason.RnDPartPurchase, strategy.Effects[0].Reasons);
        Assert.Equal(55, StrategyRules.SetupCost(strategy, 0.5).Reputation, 9);
        Assert.Throws<InvalidDataException>(() => StrategyCatalog.Load(json.Replace("\"Ops\", \"Tags\"", "\"Nope\", \"Tags\"")));
        Assert.Throws<InvalidDataException>(() => StrategyCatalog.Load(json.Replace("\"Input\": \"Funds\"", "\"Input\": \"Gold\"")));
    }

    [Fact]
    public void ActiveStrategiesSurviveASave()
    {
        var content = Content();
        var state = Taken(Taken(Career(), content, "negotiations", 0.35), content, "transponders", 1);
        byte[] bytes = SaveCodec.Encode(new(Generation, state, ImmutableSortedDictionary<PartKey, PartLocation>.Empty));
        var read = SaveCodec.Decode(bytes, content).State;
        Assert.Equal(state.Strategies, read.Strategies);
        // Without the file the career goes on, and the strategies with it are gone.
        Assert.Empty(SaveCodec.Decode(bytes, Content().WithStrategies(StrategyCatalog.Empty)).State.Strategies);
    }

    [Fact]
    public void EffectsReadAsKspWordsThem()
    {
        Assert.Equal("-30% Funds off.", StrategyRules.Describe(Negotiations.Effects[0], 1));
        Assert.Equal("-6.0 Reputation on each discount", StrategyRules.Describe(Negotiations.Effects[2], 1));
        Assert.Equal("+15% to minimum recovery.", StrategyRules.Describe(Transponders.Effects[0], 1));
        Assert.Equal("Takes 50% Funds income\nYields 1 Reputation for each 1000 Funds.", StrategyRules.Describe(Appreciation.Effects[0], 0.5));
    }

    [Fact]
    public void ReputationStaysInRangeAndCountsByWhereItStands()
    {
        var rules = ReputationSettings.Default;
        Assert.Equal(1000, rules.Add(990, 5000), 6);
        Assert.Equal(-1000, rules.Add(-990, -5000), 6);
        Assert.Equal(1000, rules.Add(4000, 0));
        Assert.True(rules.Add(-900, 10) - -900 > rules.Add(0, 10) && rules.Add(0, 10) > rules.Add(900, 10) - 900);
        Assert.True(900 - rules.Add(900, -10) > -rules.Add(0, -10) && -rules.Add(0, -10) > -900 - rules.Add(-900, -10));
        Assert.Equal(5, rules.Add(5, double.NaN));
    }
}
