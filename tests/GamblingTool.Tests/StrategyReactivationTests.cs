using GamblingTool.Core;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>Taking an archived strategy out of the archive, and the "with draw only" filter.</summary>
public sealed class StrategyReactivationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StrategyDefinition Outsiders(decimal minGap) => new("Outsiders", "OddsGap", Staking.FixedAmount(5),
        StrategyParameters.Of(("MinOdds", 3), ("MinGap", minGap)));

    [Fact]
    public async Task A_reactivated_strategy_gets_its_accounts_and_history_back()
    {
        using var t = new TestApp(strategies: [new TestStrategy(Outsiders(0.5m), "winamax_fr")]);
        await t.App.RunCollectorPassAsync(Ct);
        var strategy = t.App.GetStrategies(includeArchived: true).Single();
        var accountId = strategy.Assignments.Single().AccountId;

        t.App.ArchiveStrategy(strategy.Id);
        Assert.False(t.App.GetStrategy(strategy.Id)!.Assignments.Single().Active);
        Assert.Null(t.App.ReactivateStrategy(strategy.Id));

        var back = t.App.GetStrategy(strategy.Id)!;
        Assert.False(back.IsArchived);
        Assert.Equal(("winamax_fr", accountId, true), (back.Assignments.Single().Bookmaker, back.Assignments.Single().AccountId,
            back.Assignments.Single().Active));
        Assert.Single(t.App.GetBets(accountId));
        Assert.Equal("« Outsiders » n'est pas archivée.", t.App.ReactivateStrategy(strategy.Id));
    }

    [Fact]
    public async Task An_archived_strategy_cannot_come_back_while_a_current_one_has_its_name()
    {
        using var t = new TestApp(strategies: [new TestStrategy(Outsiders(0.5m), "winamax_fr")]);
        await t.App.RunCollectorPassAsync(Ct);
        var first = t.App.GetStrategies(includeArchived: true).Single();
        t.App.ArchiveStrategy(first.Id);
        var second = t.App.SaveStrategy(null, Outsiders(0.2m)).Strategy!;
        Assert.Equal("Outsiders v2", second.DisplayName);

        Assert.Equal("« Outsiders v2 » porte déjà ce nom : archivez-la ou renommez-la d'abord.",
            t.App.ReactivateStrategy(first.Id));

        t.App.ArchiveStrategy(second.Id);
        Assert.Null(t.App.ReactivateStrategy(first.Id));
    }

    [Fact]
    public void The_with_draw_only_filter_keeps_three_way_events()
    {
        static MarketEvent Event(params OutcomeOdds[] odds) => new("e", "s", "S", "A", "B", DateTimeOffset.UnixEpoch.AddDays(1),
            new Dictionary<string, IReadOnlyList<OutcomeOdds>> { ["winamax_fr"] = odds });
        var twoWay = Event(new("A", OutcomeKind.Home, 1.5m), new("B", OutcomeKind.Away, 2.6m));
        var threeWay = Event(new("A", OutcomeKind.Home, 2.1m), new("Draw", OutcomeKind.Draw, 3.3m),
            new("B", OutcomeKind.Away, 3.4m));
        var drawOnly = StrategyParameters.Of((StrategyFilters.DrawOnly, true));

        Assert.Equal("match sans nul", StrategyFilters.EventRejection(twoWay, drawOnly, "winamax_fr", DateTimeOffset.UnixEpoch));
        Assert.Null(StrategyFilters.EventRejection(threeWay, drawOnly, "winamax_fr", DateTimeOffset.UnixEpoch));
        Assert.Equal("Filtres « Matchs sans nul uniquement » et « Matchs avec nul uniquement » : cochez l'un ou l'autre, pas les deux.",
            StrategyFilters.Validate(StrategyParameters.Of((StrategyFilters.NoDraw, true), (StrategyFilters.DrawOnly, true))));
    }
}
