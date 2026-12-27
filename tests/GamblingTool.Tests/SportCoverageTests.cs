using System.Net;
using GamblingTool.Core;
using GamblingTool.Core.Odds;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// Result coverage per sport and automatic exclusion. In the standard scenario the Ligue 1 scores feed gives the
/// results, the EPL one never does: Arsenal-Chelsea (2 December, 20:00Z) ends unsettleable 3 days later.
/// </summary>
public sealed class SportCoverageTests
{
    private const string LigueOne = "soccer_france_ligue_one";
    private const string Epl = "soccer_epl";
    private const string LigueOneScores = "/v4/sports/soccer_france_ligue_one/scores";
    private const string EplScores = "/v4/sports/soccer_epl/scores";
    private const string NewEpl = "ev-epl-new";     // 6 December, 15:00Z, priced by Winamax
    private const string NewLigueOne = "ev-l1-new"; // 6 December, 19:00Z

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    /// <summary>
    /// 2 December: morning capture, Ligue 1 results in the evening. 5 December, 20:30: the EPL game is past the
    /// 3-day deadline without result, and the new window lists one new game in each league.
    /// </summary>
    private static async Task<TestApp> AfterEplResultIsLostAsync(int threshold)
    {
        var t = new TestApp(sportExclusionThreshold: threshold);
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.NoNewEvents()
            .AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_final.json")
            .Answer(EplScores, "[]");
        t.Clock.SetUtcNow(Utc(2, 23));
        await t.App.RunCollectorPassAsync(Ct);

        t.Api
            .Answer($"/v4/sports/{Epl}/events", Events(NewEpl, Epl, "EPL", "Liverpool", "Everton", "2026-12-06T15:00:00Z"))
            .Answer($"/v4/sports/{Epl}/odds", Odds(NewEpl, Epl, "EPL", "Liverpool", "Everton", "2026-12-06T15:00:00Z"))
            .Answer($"/v4/sports/{LigueOne}/events", Events(NewLigueOne, LigueOne, "Ligue 1 - France", "Nantes", "Brest", "2026-12-06T19:00:00Z"))
            .Answer($"/v4/sports/{LigueOne}/odds", Odds(NewLigueOne, LigueOne, "Ligue 1 - France", "Nantes", "Brest", "2026-12-06T19:00:00Z"));
        t.Clock.SetUtcNow(Utc(5, 20, 30));
        await t.App.RunCollectorPassAsync(Ct);
        return t;
    }

    [Fact]
    public async Task Coverage_is_settled_events_over_finished_events_per_sport()
    {
        using var t = await AfterEplResultIsLostAsync(threshold: 5);

        var coverage = t.App.GetSportCoverage();

        Assert.Equal(
            [
                new SportCoverage(Epl, "EPL", 1, 0, false),
                new SportCoverage(LigueOne, "Ligue 1 - France", 2, 2, false),
            ],
            coverage);
        Assert.Equal([0.0, 1.0], coverage.Select(c => c.Coverage));
        Assert.Null(new SportCoverage("x", "X", 0, 0, false).Coverage);
    }

    [Fact]
    public async Task A_sport_whose_last_finished_events_all_got_no_result_is_excluded()
    {
        using var t = await AfterEplResultIsLostAsync(threshold: 1);

        Assert.Equal([true, false], t.App.GetSportCoverage().Select(c => c.IsExcluded));
        Assert.True(t.App.GetUpcomingEvents().Single(e => e.EventId == NewEpl).SportExcluded);
        Assert.False(t.App.GetUpcomingEvents().Single(e => e.EventId == NewLigueOne).SportExcluded);
        Assert.Equal((0.0, true), t.App.GetSportsWithUpcomingEvents().Select(s => (s.Coverage, s.IsExcluded)).First());
    }

    [Fact]
    public async Task Results_lost_while_the_collector_did_not_run_do_not_exclude_a_sport()
    {
        using var t = new TestApp(sportExclusionThreshold: 1);
        await t.App.RunCollectorPassAsync(Ct);

        // The computer stays off until 6 December: every game of 2 December is past the deadline, never asked for.
        t.Api.NoNewEvents().Answer(LigueOneScores, "[]").Answer(EplScores, "[]");
        t.Clock.SetUtcNow(Utc(6, 7));
        await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(EventStatus.Unsettleable, t.App.GetEvent("ev-l1-psg-lyon")!.Status);
        Assert.All(t.App.GetSportCoverage(), c => Assert.Equal((0, false), (c.FinishedEvents, c.IsExcluded)));
        Assert.DoesNotContain(t.App.GetSportCollection().Sports, s => s.NoResults);
    }

    [Fact]
    public async Task Scores_wait_until_no_game_of_the_sport_is_in_play()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.NoNewEvents()
            .AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_final.json")
            .Answer(EplScores, "[]");

        // 20:30: OM-Lille (17:00) is over, but PSG-Lyon (19:45) is still in play: Ligue 1 waits.
        t.Clock.SetUtcNow(Utc(2, 20, 30));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Empty(t.Api.RequestsTo(LigueOneScores));

        // 22:00: both are over, one call settles the evening.
        t.Clock.SetUtcNow(Utc(2, 22));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Single(t.Api.RequestsTo(LigueOneScores));
        Assert.Equal(EventStatus.Completed, t.App.GetEvent("ev-l1-psg-lyon")!.Status);
    }

    [Fact]
    public async Task A_sport_without_results_is_no_longer_collected_whatever_the_mode()
    {
        using var t = await AfterEplResultIsLostAsync(threshold: 1);
        t.App.SetSportCollectionMode(SportCollectionMode.Selected);
        Assert.True(t.App.SetSportsSelected([Epl, LigueOne], true));

        var collection = t.App.GetSportCollection();
        Assert.True(collection.Sports.Single(s => s.Key == Epl).NoResults);
        Assert.Equal([LigueOne], collection.CollectedKeys);

        // The next window lists and prices Ligue 1 only.
        t.Api.Requests.Clear();
        t.Api.NoNewEvents().Answer(LigueOneScores, "[]").Answer(EplScores, "[]");
        t.Clock.SetUtcNow(Utc(6, 7));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Empty(t.Api.RequestsTo($"/v4/sports/{Epl}/events"));
        Assert.Empty(t.Api.RequestsTo($"/v4/sports/{Epl}/odds"));
        Assert.NotEmpty(t.Api.RequestsTo($"/v4/sports/{LigueOne}/events"));

        // A week after its latest event (6 December), it is tried again.
        t.Clock.SetUtcNow(Utc(13, 16));
        Assert.Contains(Epl, t.App.GetSportCollection().CollectedKeys);
    }

    [Fact]
    public async Task The_threshold_needs_that_many_unsettleable_events_in_a_row()
    {
        using var t = await AfterEplResultIsLostAsync(threshold: 2);

        Assert.All(t.App.GetSportCoverage(), c => Assert.False(c.IsExcluded));
    }

    [Fact]
    public async Task Singles_and_accumulators_on_an_excluded_sport_are_refused()
    {
        using var t = await AfterEplResultIsLostAsync(threshold: 1);
        var account = t.App.GetManualAccount().Id;

        var single = t.App.PlaceBet(PlaceBetRequest.Single(account, 10, NewEpl, "Liverpool"));
        var accumulator = t.App.PlaceBet(new PlaceBetRequest(account, 10,
            [new SelectionRequest(NewLigueOne, "Nantes"), new SelectionRequest(NewEpl, "Liverpool")]));

        Assert.Equal(BetRejectionReason.SportExcluded, single.Rejection);
        Assert.Equal("EPL est exclu des paris : ses résultats ne sont pas fournis.", single.Message);
        Assert.Equal(BetRejectionReason.SportExcluded, accumulator.Rejection);
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(account, 10, NewLigueOne, "Nantes")).Accepted);
        Assert.Single(t.App.GetOpenBets(account));
    }

    [Fact]
    public async Task The_scores_of_an_excluded_sport_are_still_asked_for_and_a_result_brings_it_back()
    {
        using var t = await AfterEplResultIsLostAsync(threshold: 1);
        Assert.NotEmpty(t.App.GetOddsHistory(NewEpl));

        // Next window: the EPL is no longer priced, but the scores of its stored events are still asked for.
        t.Clock.SetUtcNow(Utc(6, 7));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Single(t.App.GetOddsHistory(NewEpl));

        // The EPL feed finally gives a result: the sport can be bet on again.
        t.Api.Answer(EplScores, $$"""
            [{ "id": "{{NewEpl}}", "sport_key": "{{Epl}}", "commence_time": "2026-12-06T15:00:00Z", "completed": true,
               "home_team": "Liverpool", "away_team": "Everton",
               "scores": [{ "name": "Liverpool", "score": "2" }, { "name": "Everton", "score": "0" }] }]
            """);
        t.Api.Answer(LigueOneScores, "[]");
        t.Clock.SetUtcNow(Utc(6, 18));
        await t.App.RunCollectorPassAsync(Ct);

        var epl = t.App.GetSportCoverage().Single(c => c.Key == Epl);
        Assert.Equal((2, 1, false), (epl.FinishedEvents, epl.SettledEvents, epl.IsExcluded));
    }

    [Fact]
    public async Task A_sport_whose_scores_request_is_refused_does_not_stop_the_pass()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.NoNewEvents()
            .AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_final.json")
            .Answer(EplScores, """{"message":"Unknown sport"}""", HttpStatusCode.UnprocessableEntity);
        t.Clock.SetUtcNow(Utc(2, 23));

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal([Epl], pass.ScoresRefused);
        Assert.Equal(1, pass.ScoreCalls);
        Assert.Equal(EventStatus.Completed, t.App.GetEvent("ev-l1-psg-lyon")!.Status);
        Assert.Equal(CollectorRunOutcome.Succeeded, t.App.GetLastCollectorRun()!.Outcome);

        // Not asked again within the hour.
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Single(t.Api.RequestsTo(EplScores));
    }

    [Fact]
    public async Task Key_or_quota_errors_on_scores_still_fail_the_pass()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.NoNewEvents()
            .AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_final.json")
            .Answer(EplScores, """{"message":"Usage quota has been reached"}""", (HttpStatusCode)429);
        t.Clock.SetUtcNow(Utc(2, 23));

        var error = await Assert.ThrowsAsync<OddsProviderException>(() => t.App.RunCollectorPassAsync(Ct));
        Assert.Equal(429, error.StatusCode);
    }

    private static string Events(string id, string sport, string title, string home, string away, string kickOff) => $$"""
        [{ "id": "{{id}}", "sport_key": "{{sport}}", "sport_title": "{{title}}", "commence_time": "{{kickOff}}",
           "home_team": "{{home}}", "away_team": "{{away}}" }]
        """;

    private static string Odds(string id, string sport, string title, string home, string away, string kickOff) => $$"""
        [{ "id": "{{id}}", "sport_key": "{{sport}}", "sport_title": "{{title}}", "commence_time": "{{kickOff}}",
           "home_team": "{{home}}", "away_team": "{{away}}",
           "bookmakers": [{ "key": "winamax_fr", "title": "Winamax (FR)", "last_update": "2026-12-05T20:00:00Z",
             "markets": [{ "key": "h2h", "last_update": "2026-12-05T20:00:00Z", "outcomes": [
               { "name": "{{home}}", "price": 1.8 }, { "name": "Draw", "price": 3.6 }, { "name": "{{away}}", "price": 4.2 }
             ] }] }] }]
        """;
}
