using System.Net;
using GamblingTool.Core;
using GamblingTool.Core.Odds;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

public sealed class MorningCaptureTests
{
    [Fact]
    public async Task Pass_lists_events_of_active_non_outright_sports_and_buys_odds_only_where_there_are_events()
    {
        using var t = new TestApp();

        var result = await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        var eventCalls = t.Api.Requests.Where(r => r.AbsolutePath.EndsWith("/events")).Select(r => r.AbsolutePath);
        Assert.Equal(
            ["/v4/sports/soccer_france_ligue_one/events", "/v4/sports/soccer_epl/events", "/v4/sports/basketball_nba/events"],
            eventCalls);
        var oddsCalls = t.Api.Requests.Where(r => r.AbsolutePath.EndsWith("/odds")).Select(r => r.AbsolutePath);
        Assert.Equal(["/v4/sports/soccer_france_ligue_one/odds", "/v4/sports/soccer_epl/odds"], oddsCalls);

        Assert.Equal(5, result.SportsListed);
        Assert.Equal(2, result.SportsWithEvents);
        Assert.Equal(3, result.EventsSeen);
        Assert.Equal(3, result.SnapshotsCaptured);
        Assert.Equal(2, result.OddsCalls);
    }

    [Fact]
    public async Task Odds_are_requested_for_the_french_region_h2h_market_over_the_next_24_hours()
    {
        using var t = new TestApp();

        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        foreach (var request in t.Api.Requests.Where(r => r.AbsolutePath.EndsWith("/odds")))
        {
            Assert.Equal("fr", FakeOddsApi.Query(request, "regions"));
            Assert.Equal("h2h", FakeOddsApi.Query(request, "markets"));
            Assert.Equal("decimal", FakeOddsApi.Query(request, "oddsFormat"));
            Assert.Equal("2026-12-02T07:00:00Z", FakeOddsApi.Query(request, "commenceTimeFrom"));
            Assert.Equal("2026-12-03T07:00:00Z", FakeOddsApi.Query(request, "commenceTimeTo"));
            Assert.Equal(TestApp.ApiKey, FakeOddsApi.Query(request, "apiKey"));
        }
        foreach (var request in t.Api.Requests.Where(r => r.AbsolutePath.EndsWith("/events")))
        {
            Assert.Equal("2026-12-02T07:00:00Z", FakeOddsApi.Query(request, "commenceTimeFrom"));
            Assert.Equal("2026-12-03T07:00:00Z", FakeOddsApi.Query(request, "commenceTimeTo"));
        }
    }

    [Fact]
    public async Task Upcoming_events_show_the_winamax_odds_in_home_draw_away_order_sorted_by_kick_off()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        var events = t.App.GetUpcomingEvents();

        Assert.Equal(["ev-l1-om-losc", "ev-l1-psg-lyon"], events.Select(e => e.EventId));
        var psg = events[1];
        Assert.Equal("Ligue 1 - France", psg.SportTitle);
        Assert.Equal("Paris Saint Germain", psg.HomeTeam);
        Assert.Equal("Lyon", psg.AwayTeam);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 19, 45, 0, TimeSpan.Zero), psg.CommenceTime);
        Assert.Equal(
            [
                new OutcomeOdds("Paris Saint Germain", OutcomeKind.Home, 1.55m),
                new OutcomeOdds("Draw", OutcomeKind.Draw, 4.3m),
                new OutcomeOdds("Lyon", OutcomeKind.Away, 5.2m),
            ],
            psg.Odds);
        Assert.Equal(TestApp.Morning, psg.OddsCapturedAt);
    }

    [Fact]
    public async Task Another_bookmaker_odds_are_stored_too()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        var betclic = t.App.GetUpcomingEvents(new UpcomingEventsQuery { Bookmaker = "betclic_fr" });

        Assert.Equal(["ev-l1-psg-lyon", "ev-epl-ars-che"], betclic.Select(e => e.EventId));
        Assert.Equal(1.57m, betclic[0].Odds.Single(o => o.Kind == OutcomeKind.Home).Price);
    }

    [Fact]
    public async Task Events_without_winamax_odds_are_stored_but_hidden_unless_asked_for()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(t.App.GetUpcomingEvents(), e => e.EventId == "ev-epl-ars-che");

        var all = t.App.GetUpcomingEvents(new UpcomingEventsQuery { IncludeEventsWithoutOdds = true });
        var arsenal = Assert.Single(all, e => e.EventId == "ev-epl-ars-che");
        Assert.Empty(arsenal.Odds);
        Assert.Null(arsenal.OddsCapturedAt);
    }

    [Fact]
    public async Task An_event_listed_without_any_odds_is_still_stored()
    {
        var api = FakeOddsApi.StandardMorning().Answer("/v4/sports/soccer_epl/odds", "[]");
        using var t = new TestApp(api);
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        var all = t.App.GetUpcomingEvents(new UpcomingEventsQuery { IncludeEventsWithoutOdds = true });

        Assert.Contains(all, e => e.EventId == "ev-epl-ars-che");
        Assert.Empty(t.App.GetOddsHistory("ev-epl-ars-che"));
    }

    [Fact]
    public async Task A_new_capture_never_overwrites_the_previous_one_and_the_latest_is_shown()
    {
        // 04:00 in Paris: the capture of the window opened the day before at 08:00, then the new window's at 08:00.
        using var t = new TestApp(now: TestApp.Morning.AddHours(-5));
        var ct = TestContext.Current.CancellationToken;
        await t.App.RunCollectorPassAsync(ct);

        t.Clock.Advance(TimeSpan.FromHours(5));
        t.Api.AnswerFixture("/v4/sports/soccer_france_ligue_one/odds", "odds_soccer_france_ligue_one_later.json");
        await t.App.RunCollectorPassAsync(ct);

        var history = t.App.GetOddsHistory("ev-l1-psg-lyon");
        Assert.Equal(2, history.Count);
        Assert.All(history, s => Assert.Equal(SnapshotKind.Morning, s.Kind));
        Assert.Equal([TestApp.Morning.AddHours(-5), TestApp.Morning], history.Select(s => s.CapturedAt));
        Assert.Contains(new BookmakerPrice("winamax_fr", "h2h", "Paris Saint Germain", 1.55m), history[0].Prices);
        Assert.Contains(new BookmakerPrice("betclic_fr", "h2h", "Paris Saint Germain", 1.57m), history[0].Prices);
        Assert.Contains(new BookmakerPrice("winamax_fr", "h2h", "Paris Saint Germain", 1.5m), history[1].Prices);

        var psg = t.App.GetUpcomingEvents().Single(e => e.EventId == "ev-l1-psg-lyon");
        Assert.Equal(1.5m, psg.Odds.Single(o => o.Kind == OutcomeKind.Home).Price);
        Assert.Equal(TestApp.Morning, psg.OddsCapturedAt);
        Assert.Equal(history[1].Id, psg.SnapshotId);
    }

    [Fact]
    public async Task Latest_odds_of_a_bookmaker_come_from_its_latest_snapshot_even_if_it_was_absent_later()
    {
        using var t = new TestApp();
        var ct = TestContext.Current.CancellationToken;
        await t.App.RunCollectorPassAsync(ct);

        // The later capture has no Betclic price for PSG - Lyon: Betclic's morning price stays the latest.
        t.Clock.Advance(TimeSpan.FromHours(5));
        t.Api.AnswerFixture("/v4/sports/soccer_france_ligue_one/odds", "odds_soccer_france_ligue_one_later.json");
        await t.App.RunCollectorPassAsync(ct);

        var psg = t.App.GetUpcomingEvents(new UpcomingEventsQuery { Bookmaker = "betclic_fr" })
            .Single(e => e.EventId == "ev-l1-psg-lyon");
        Assert.Equal(TestApp.Morning, psg.OddsCapturedAt);
        Assert.Equal(1.57m, psg.Odds.Single(o => o.Kind == OutcomeKind.Home).Price);
    }

    [Fact]
    public async Task Events_that_have_started_are_no_longer_upcoming()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero));

        Assert.Equal(["ev-l1-psg-lyon"], t.App.GetUpcomingEvents().Select(e => e.EventId));
    }

    [Fact]
    public async Task Upcoming_events_can_be_filtered_by_sport()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        var query = new UpcomingEventsQuery { Bookmaker = "betclic_fr", SportKey = "soccer_epl" };

        Assert.Equal(["ev-epl-ars-che"], t.App.GetUpcomingEvents(query).Select(e => e.EventId));
    }

    [Fact]
    public async Task Sport_filter_lists_sports_with_upcoming_events_priced_by_the_bookmaker()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);

        Assert.Equal([new SportSummary("soccer_france_ligue_one", "Ligue 1 - France", 2)],
            t.App.GetSportsWithUpcomingEvents());
        Assert.Equal(
            [
                new SportSummary("soccer_epl", "EPL", 1),
                new SportSummary("soccer_france_ligue_one", "Ligue 1 - France", 1),
            ],
            t.App.GetSportsWithUpcomingEvents("betclic_fr"));
    }

    [Fact]
    public async Task A_pass_without_api_key_is_refused()
    {
        using var t = new TestApp(apiKey: null);

        await Assert.ThrowsAsync<MissingApiKeyException>(
            () => t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken));
        Assert.Empty(t.Api.Requests);
    }

    [Fact]
    public async Task Provider_errors_are_reported_without_leaking_the_api_key()
    {
        var api = new FakeOddsApi().Answer("/v4/sports/", """{"message":"Invalid API key"}""", HttpStatusCode.Unauthorized);
        using var t = new TestApp(api);

        var error = await Assert.ThrowsAsync<OddsProviderException>(
            () => t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken));

        Assert.Contains("401", error.Message);
        Assert.DoesNotContain(TestApp.ApiKey, error.ToString());
    }

    [Fact]
    public void Queries_work_on_an_empty_database_without_api_key()
    {
        using var t = new TestApp(apiKey: null);

        Assert.Empty(t.App.GetUpcomingEvents());
        Assert.Empty(t.App.GetSportsWithUpcomingEvents());
    }
}
