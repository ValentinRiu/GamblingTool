using GamblingTool.Core;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// The configurable "OddsRange" strategy: bet on the lowest or the highest odds, within odds bounds, when the gap
/// between the two lowest or the two highest odds is within gap bounds.
/// </summary>
public sealed class OddsRangeStrategyTests
{
    private const string Bookmaker = "winamax_fr";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MarketEvent Event(string id, params decimal[] prices)
    {
        var kinds = prices.Length == 2 ? new[] { OutcomeKind.Home, OutcomeKind.Away }
            : new[] { OutcomeKind.Home, OutcomeKind.Draw, OutcomeKind.Away };
        var names = prices.Length == 2 ? new[] { "A", "C" } : new[] { "A", "B", "C" };
        var odds = prices.Select((p, i) => new OutcomeOdds(names[i], kinds[i], p)).ToList();
        return new MarketEvent(id, "soccer_test", "Test", "A", "C", DateTimeOffset.UnixEpoch.AddDays(1),
            new Dictionary<string, IReadOnlyList<OutcomeOdds>> { [Bookmaker] = odds });
    }

    /// <summary>The outcomes the strategy bets on, as "event:outcome".</summary>
    private static string[] Picks(IReadOnlyList<MarketEvent> events, params (string Name, object Value)[] parameters)
    {
        var context = new StrategyContext(DateTimeOffset.UnixEpoch, events, StrategyParameters.Of(parameters),
            new StrategyAccountState(1, "Test", Bookmaker, 1, 100, 0, 5));
        return new OddsRangeStrategy().Decide(context)
            .Select(p => $"{p.Selections[0].EventId}:{p.Selections[0].Outcome}").ToArray();
    }

    [Fact]
    public void Bets_on_the_favourite_when_its_odds_and_the_gap_to_the_second_lowest_are_within_bounds()
    {
        // The example: A 1.20, B 2, C 5; min odds 1.20 (inclusive), gap between the two lowest at most 1 (0.80).
        var events = new[] { Event("ex", 1.20m, 2m, 5m), Event("wide", 1.20m, 2.50m, 5m), Event("low", 1.15m, 2m, 5m) };

        Assert.Equal(["ex:A"], Picks(events, ("Target", "Lowest"), ("MinOdds", 1.2m), ("GapBetween", "Lowest"),
            ("MaxGap", 1)));
    }

    [Fact]
    public void Bets_on_the_outsider_with_a_minimum_odds_and_a_gap_between_the_two_highest()
    {
        // C 5 is 3 ahead of B; in "close", C 2.40 is under the min odds; in "near", C is only 0.20 ahead of B.
        var events = new[] { Event("ex", 1.20m, 2m, 5m), Event("close", 1.70m, 2.20m, 2.40m), Event("near", 1.5m, 4.8m, 5m) };

        Assert.Equal(["ex:C"], Picks(events, ("Target", "Highest"), ("MinOdds", 2), ("GapBetween", "Highest"),
            ("MinGap", 1)));
        // And the reverse: bet on the favourite when the outsider is far ahead.
        Assert.Equal(["ex:A"], Picks(events, ("Target", "Lowest"), ("GapBetween", "Highest"), ("MinGap", 3)));
    }

    [Fact]
    public void Bounds_are_inclusive_and_all_optional()
    {
        var events = new[] { Event("two-way", 1.50m, 2.60m), Event("three-way", 2.10m, 3.35m, 3.40m) };

        Assert.Equal(["two-way:A", "three-way:A"], Picks(events, ("Target", "Lowest"), ("GapBetween", "Lowest")));
        Assert.Equal(["two-way:C"], Picks(events, ("Target", "Highest"), ("GapBetween", "Highest"),
            ("MaxOdds", 2.6m), ("MinGap", 1.1m), ("MaxGap", 1.1m)));
    }

    [Fact]
    public void Skips_an_event_where_the_odds_bet_on_are_shared_by_two_outcomes()
    {
        var events = new[] { Event("tie", 3.20m, 3.20m, 2.10m), Event("one", 1.8m) };

        Assert.Equal(["tie:C"], Picks(events, ("Target", "Lowest"), ("GapBetween", "Lowest")));
        Assert.Empty(Picks(events, ("Target", "Highest"), ("GapBetween", "Lowest")));
    }

    [Fact]
    public async Task Bets_through_a_collector_pass()
    {
        // Winamax: PSG-Lyon 1.55 / 4.30 / 5.20 (gap 2.75 between the two lowest), OM-Lille 2.10 / 3.35 / 3.40 (1.25).
        var definition = new StrategyDefinition("Favoris serrés", "OddsRange", Staking.FixedAmount(5),
            StrategyParameters.Of(("Target", "Lowest"), ("MinOdds", 1.5m), ("GapBetween", "Lowest"), ("MaxGap", 2)));
        using var t = new TestApp(strategies: [new TestStrategy(definition, [Bookmaker])]);

        await t.App.RunCollectorPassAsync(Ct);

        var account = t.App.GetAccounts().Single(a => a.Name == $"Favoris serrés · {Bookmaker}");
        var bet = Assert.Single(t.App.GetOpenBets(account.Id));
        Assert.Equal(("ev-l1-om-losc", "Marseille", 2.10m), (bet.Selections[0].EventId, bet.Selections[0].Outcome,
            bet.Selections[0].Price));
    }

    [Fact]
    public void Parameters_are_checked_when_the_strategy_is_saved()
    {
        using var t = new TestApp();
        string? Refusal(params (string Name, object Value)[] parameters) => t.App.SaveStrategy(null,
            new StrategyDefinition("Bornes", "OddsRange", Staking.FixedAmount(1), StrategyParameters.Of(parameters))).Message;

        Assert.Equal("Paramètre « Écart entre » obligatoire.", Refusal(("Target", "Lowest")));
        Assert.Equal("Paramètre « Cote jouée » : choisir parmi « La plus faible (favori) », « La plus forte (outsider) ».",
            Refusal(("Target", "Middle"), ("GapBetween", "Lowest")));
        Assert.Equal("La cote minimale dépasse la cote maximale.",
            Refusal(("Target", "Lowest"), ("GapBetween", "Lowest"), ("MinOdds", 3), ("MaxOdds", 2)));
        Assert.Equal("L'écart minimal dépasse l'écart maximal.",
            Refusal(("Target", "Lowest"), ("GapBetween", "Highest"), ("MinGap", 1), ("MaxGap", 0.5m)));
        Assert.Equal("Paramètre « Écart minimal » : un nombre positif est attendu.",
            Refusal(("Target", "Lowest"), ("GapBetween", "Highest"), ("MinGap", -1)));
        Assert.True(t.App.SaveStrategy(null, new StrategyDefinition("Bornes", "OddsRange", Staking.FixedAmount(1),
            StrategyParameters.Of(("Target", "Highest"), ("GapBetween", "Highest"), ("MinOdds", 2)))).Accepted);
    }
}
