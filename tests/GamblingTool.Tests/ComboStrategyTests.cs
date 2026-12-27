using GamblingTool.Core;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>The "Combo" strategy: accumulators built from the picks of OddsRange.</summary>
public sealed class ComboStrategyTests
{
    private const string Bookmaker = "winamax_fr";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MarketEvent Event(string id, int hours, decimal home, decimal away) =>
        new(id, "basketball_nba", "NBA", "H", "A", DateTimeOffset.UnixEpoch.AddHours(hours),
            new Dictionary<string, IReadOnlyList<OutcomeOdds>>
            {
                [Bookmaker] = [new($"{id}-home", OutcomeKind.Home, home), new($"{id}-away", OutcomeKind.Away, away)],
            });

    private static string[] Combos(IReadOnlyList<MarketEvent> events, params (string Name, object Value)[] parameters)
    {
        var context = new StrategyContext(DateTimeOffset.UnixEpoch, events, StrategyParameters.Of(parameters),
            new StrategyAccountState(1, "Test", Bookmaker, 1, 100, 0, 5));
        return new ComboStrategy().Decide(context)
            .Select(b => string.Join("+", b.Selections.Select(s => s.Outcome))).ToArray();
    }

    // Favourites: e1 1.40 (in 5 h), e2 1.25 (in 2 h), e3 1.55 away (in 9 h), e4 1.80 (out of range), e5 1.35 away (in 1 h).
    private static readonly MarketEvent[] Day =
    [
        Event("e1", 5, 1.40m, 2.90m), Event("e2", 2, 1.25m, 3.80m), Event("e3", 9, 2.40m, 1.55m),
        Event("e4", 3, 1.80m, 2.00m), Event("e5", 1, 3.10m, 1.35m),
    ];

    [Fact]
    public void Groups_the_safest_picks_by_the_number_of_legs()
    {
        Assert.Equal(["e2-home+e5-away"], Combos(Day, ("Legs", 2), ("Order", "Safest"), ("Target", "Lowest"),
            ("GapBetween", "Lowest"), ("MinOdds", 1.2m), ("MaxOdds", 1.6m)));
        Assert.Equal(["e2-home+e5-away", "e1-home+e3-away"], Combos(Day, ("Legs", 2), ("Combos", 3), ("Order", "Safest"),
            ("Target", "Lowest"), ("GapBetween", "Lowest"), ("MinOdds", 1.2m), ("MaxOdds", 1.6m)));
        // Three legs: four picks make one full group; the incomplete one is dropped.
        Assert.Equal(["e2-home+e5-away+e1-home"], Combos(Day, ("Legs", 3), ("Combos", 2), ("Order", "Safest"),
            ("Target", "Lowest"), ("GapBetween", "Lowest"), ("MinOdds", 1.2m), ("MaxOdds", 1.6m)));
    }

    [Fact]
    public void Can_take_the_soonest_matches_and_apply_the_filters_leg_by_leg()
    {
        Assert.Equal(["e5-away+e2-home"], Combos(Day, ("Legs", 2), ("Order", "Soonest"), ("Target", "Lowest"),
            ("GapBetween", "Lowest"), ("MaxOdds", 1.6m)));
        // Away teams only: e5 and e3, the home favourites are left out rather than spoiling the accumulator.
        Assert.Equal(["e5-away+e3-away"], Combos(Day, ("Legs", 2), ("Order", "Safest"), ("Target", "Lowest"),
            ("GapBetween", "Lowest"), ("MaxOdds", 1.6m), (StrategyFilters.Outcomes, "2")));
        Assert.Empty(Combos(Day, ("Legs", 3), ("Order", "Safest"), ("Target", "Lowest"), ("GapBetween", "Lowest"),
            ("MaxOdds", 1.6m), (StrategyFilters.Outcomes, "2")));
    }

    [Fact]
    public async Task Places_an_accumulator_through_a_collector_pass()
    {
        // Winamax favourites: PSG 1.55 (PSG-Lyon), Marseille 2.10 (OM-Lille).
        var definition = new StrategyDefinition("Combiné", "Combo", Staking.FixedAmount(5), StrategyParameters.Of(
            ("Legs", 2), ("Order", "Safest"), ("Target", "Lowest"), ("GapBetween", "Lowest"), ("MaxOdds", 2.2m)));
        using var t = new TestApp(strategies: [new TestStrategy(definition, Bookmaker)]);

        await t.App.RunCollectorPassAsync(Ct);

        var account = t.App.GetAccounts().Single(a => a.Name == $"Combiné · {Bookmaker}");
        var bet = Assert.Single(t.App.GetOpenBets(account.Id));
        Assert.Equal(["Paris Saint Germain", "Marseille"], bet.Selections.Select(s => s.Outcome));
        Assert.Equal((5m, 95m), (bet.Stake, t.App.GetAccounts().Single(a => a.Id == account.Id).Balance));
    }

    [Fact]
    public void Parameters_are_checked_when_the_strategy_is_saved()
    {
        using var t = new TestApp();
        string? Refusal(params (string Name, object Value)[] parameters) => t.App.SaveStrategy(null,
            new StrategyDefinition("Combiné", "Combo", Staking.FixedAmount(1),
                StrategyParameters.Of([("Order", "Safest"), ("Target", "Lowest"), ("GapBetween", "Lowest"), .. parameters])))
            .Message;

        Assert.Equal("Paramètre « Sélections par combiné » obligatoire.", Refusal());
        Assert.Equal("Paramètre « Sélections par combiné » : un nombre entier de 2 à 10.", Refusal(("Legs", 1)));
        Assert.Equal("Paramètre « Combinés par jour » : un nombre entier, 1 au moins.", Refusal(("Legs", 2), ("Combos", 0)));
        Assert.Equal("La cote minimale dépasse la cote maximale.", Refusal(("Legs", 2), ("MinOdds", 2), ("MaxOdds", 1.5m)));
        Assert.Equal("Stratégie « Combiné » créée. Cochez les bookmakers sur lesquels elle doit parier.",
            Refusal(("Legs", 3), ("Combos", 2)));
    }
}
