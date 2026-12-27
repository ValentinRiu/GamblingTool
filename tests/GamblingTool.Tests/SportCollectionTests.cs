using GamblingTool.Core;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// The sports the collector spends credits on, and the share of the day's budget kept for scores. The standard
/// scenario has Ligue 1 (2 events) and EPL (1 event), priced with a draw; NBA is added here, without draw.
/// </summary>
public sealed class SportCollectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeOddsApi WithNba() => FakeOddsApi.StandardMorning()
        .Answer("/v4/sports/basketball_nba/events", """
            [ { "id": "ev-nba-bos-mia", "sport_key": "basketball_nba", "sport_title": "NBA",
                "commence_time": "2026-12-03T00:30:00Z", "home_team": "Boston Celtics", "away_team": "Miami Heat" } ]
            """)
        .Answer("/v4/sports/basketball_nba/odds", """
            [ { "id": "ev-nba-bos-mia", "sport_key": "basketball_nba", "sport_title": "NBA",
                "commence_time": "2026-12-03T00:30:00Z", "home_team": "Boston Celtics", "away_team": "Miami Heat",
                "bookmakers": [ { "key": "winamax_fr", "title": "Winamax (FR)", "last_update": "2026-12-02T06:50:00Z",
                  "markets": [ { "key": "h2h", "outcomes": [
                    { "name": "Boston Celtics", "price": 1.42 }, { "name": "Miami Heat", "price": 2.95 } ] } ] } ] } ]
            """);

    /// <summary>The next day's passes ask for the scores of the day before: none yet.</summary>
    private static void NoScoresYet(FakeOddsApi api) => api
        .Answer("/v4/sports/soccer_france_ligue_one/scores", "[]")
        .Answer("/v4/sports/soccer_epl/scores", "[]")
        .Answer("/v4/sports/basketball_nba/scores", "[]");

    private static IEnumerable<string> OddsCalls(FakeOddsApi api) =>
        api.Requests.Where(r => r.AbsolutePath.EndsWith("/odds", StringComparison.Ordinal))
            .Select(r => r.AbsolutePath.Split('/')[3]);

    [Fact]
    public async Task By_default_every_sport_is_collected_and_captured_odds_tell_which_sports_have_a_draw()
    {
        var api = WithNba();
        using var t = new TestApp(api);
        Assert.Equal(SportCollectionMode.All, t.App.GetSportCollection().Mode);

        await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(["basketball_nba", "soccer_epl", "soccer_france_ligue_one"], OddsCalls(api).Order());
        var sports = t.App.GetSportCollection().Sports.ToDictionary(s => s.Key);
        Assert.Equal((false, true, true), (sports["basketball_nba"].HasDraw, sports["basketball_nba"].IsTwoWay,
            sports["basketball_nba"].OutcomesObserved));
        Assert.Equal((true, false), (sports["soccer_epl"].HasDraw, sports["soccer_epl"].IsTwoWay));
        // Never captured: guessed from its group; outrights are not listed.
        Assert.Equal((null, true, false), (sports["americanfootball_nfl"].HasDraw, sports["americanfootball_nfl"].IsTwoWay,
            sports["americanfootball_nfl"].OutcomesObserved));
        Assert.DoesNotContain("soccer_fifa_world_cup_winner", sports.Keys);
        Assert.Equal(1, sports["basketball_nba"].UpcomingEvents);
    }

    [Fact]
    public async Task Without_draw_only_the_two_way_sports_are_listed_and_priced_even_before_any_capture()
    {
        var api = WithNba();
        using var t = new TestApp(api);
        // The sports are known from an earlier listing, never captured.
        t.App.SetSportCollectionMode(SportCollectionMode.TwoWayOnly);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(["basketball_nba"], OddsCalls(api));
        Assert.DoesNotContain(api.Requests, r => r.AbsolutePath.StartsWith("/v4/sports/soccer", StringComparison.Ordinal));
        Assert.Equal((1, 1, 1), (pass.SportsWithEvents, pass.EventsSeen, pass.CreditsSpent));
        Assert.Equal(["Boston Celtics – Miami Heat"], t.App.GetUpcomingEvents(new UpcomingEventsQuery())
            .Select(e => $"{e.HomeTeam} – {e.AwayTeam}"));
    }

    [Fact]
    public async Task With_a_selection_only_the_checked_sports_are_collected()
    {
        var api = WithNba();
        using var t = new TestApp(api);
        await t.App.RunCollectorPassAsync(Ct); // lists the sports
        Assert.False(t.App.SetSportsSelected(["soccer_epl", "unknown_sport"], true));
        Assert.True(t.App.SetSportsSelected(["soccer_epl"], true));
        t.App.SetSportCollectionMode(SportCollectionMode.Selected);
        var collection = t.App.GetSportCollection();
        Assert.Equal(["soccer_epl"], collection.CollectedKeys);

        // The next morning, only EPL is priced.
        api.Requests.Clear();
        NoScoresYet(api);
        t.Clock.Advance(TimeSpan.FromDays(1));
        await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(["soccer_epl"], OddsCalls(api));
    }

    [Fact]
    public async Task A_sport_unchecked_during_its_window_is_dropped_without_credit_nor_gap()
    {
        var api = WithNba();
        // 2 credits a day: Ligue 1 (2 events) and NBA (first by name) are priced, EPL is left pending.
        using var t = new TestApp(api, monthlyCreditCap: 60);
        var first = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(["soccer_epl"], first.OddsSkippedForBudget);

        t.App.SetSportCollectionMode(SportCollectionMode.TwoWayOnly);
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var second = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal((0, 0), (second.OddsCalls, second.CreditsSpent));
        Assert.Empty(second.OddsSkippedForBudget);
        NoScoresYet(api);
        t.Clock.Advance(TimeSpan.FromDays(1));
        var next = await t.App.RunCollectorPassAsync(Ct);
        Assert.DoesNotContain(next.NewGaps, g => g.Kind == CollectionGapKind.MorningOddsMissed);
    }

    [Fact]
    public async Task Morning_odds_keep_within_their_share_of_the_day_budget_and_the_rest_goes_to_scores()
    {
        // 90 credits over the 30 days left: 3 a day; morning odds may use 60 %, i.e. 1.
        var api = FakeOddsApi.StandardMorning();
        using var t = new TestApp(api, monthlyCreditCap: 90, morningOddsBudgetPercent: 60);
        Assert.Equal(1, t.App.GetMorningOddsBudget());

        var morning = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal((1, 1), (morning.OddsCalls, morning.CreditsSpent));
        Assert.Equal(["soccer_epl"], morning.OddsSkippedForBudget);

        // In the evening the 2 credits kept back pay for scores (2 credits a call).
        api.NoNewEvents()
            .AnswerFixture("/v4/sports/soccer_france_ligue_one/scores", "scores_soccer_france_ligue_one_final.json")
            .Answer("/v4/sports/soccer_epl/scores", "[]");
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 22, 30, 0, TimeSpan.Zero));
        var evening = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal((0, 1, 2), (evening.OddsCalls, evening.ScoreCalls, evening.CreditsSpent));
        Assert.Equal(3, evening.Credits.UsedToday);
    }

    [Fact]
    public async Task Without_a_share_morning_odds_may_use_the_whole_day_budget()
    {
        using var t = new TestApp(monthlyCreditCap: 90);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(2, pass.OddsCalls);
        Assert.Equal(3, t.App.GetMorningOddsBudget());
    }

    [Fact]
    public void The_no_draw_filter_keeps_only_matches_nobody_prices_with_a_draw()
    {
        var now = new DateTimeOffset(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);
        MarketEvent Match(params (string Bookmaker, OutcomeOdds[] Odds)[] books) => new("ev", "s", "S", "A", "B",
            now.AddHours(5), books.ToDictionary(b => b.Bookmaker, b => (IReadOnlyList<OutcomeOdds>)b.Odds));
        var twoWay = Match(("winamax_fr", [new("A", OutcomeKind.Home, 1.4m), new("B", OutcomeKind.Away, 2.9m)]));
        // Winamax has no draw, but another bookmaker prices it: the match can end in a draw.
        var threeWay = Match(
            ("winamax_fr", [new("A", OutcomeKind.Home, 1.4m), new("B", OutcomeKind.Away, 2.9m)]),
            ("betclic_fr", [new("A", OutcomeKind.Home, 1.5m), new("Draw", OutcomeKind.Draw, 4m), new("B", OutcomeKind.Away, 3m)]));
        var noDraw = StrategyParameters.Of((StrategyFilters.NoDraw, true));

        Assert.Null(StrategyFilters.EventRejection(twoWay, noDraw, "winamax_fr", now));
        Assert.Equal("match avec nul possible", StrategyFilters.EventRejection(threeWay, noDraw, "winamax_fr", now));
        Assert.Null(StrategyFilters.EventRejection(threeWay, StrategyParameters.Of(), "winamax_fr", now));
        Assert.Contains(StrategyFilters.ParameterInfos, p => p is { Name: "NoDraw", Kind: StrategyParameterKind.Boolean });
    }

    [Fact]
    public async Task Strategies_only_bet_on_the_sports_collected_now_even_on_odds_captured_before()
    {
        // Morning capture of every sport, then the collection is narrowed to Ligue 1 and a strategy is added.
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(Ct);
        t.App.SetSportCollectionMode(SportCollectionMode.Selected);
        Assert.True(t.App.SetSportsSelected(["soccer_france_ligue_one"], true));
        t.AddStrategy(new TestStrategy(new StrategyDefinition("Favoris", "OddsRange", Staking.FixedAmount(5),
            StrategyParameters.Of(("Target", "Lowest"), ("GapBetween", "Lowest"))), "betclic_fr"));

        t.Clock.SetUtcNow(TestApp.Morning.AddMinutes(30));
        await t.App.RunCollectorPassAsync(Ct);

        // Betclic prices PSG-Lyon (Ligue 1) and Arsenal-Chelsea (EPL): only the first one is bet on.
        var account = t.App.GetAccounts().Single(a => a.Name == "Favoris · betclic_fr");
        Assert.Equal(["ev-l1-psg-lyon"], t.App.GetOpenBets(account.Id).Select(b => b.Selections.Single().EventId));
    }
}
