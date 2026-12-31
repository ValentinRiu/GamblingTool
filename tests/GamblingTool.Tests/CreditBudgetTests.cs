using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// Credit budget. The clock starts on 2 December (30 days left, today included), so a cap of 30 × N gives a day
/// budget of N. In the standard scenario Ligue 1 has 2 events and the EPL 1; each odds call costs 1, each scores
/// call 2, listings are free.
/// </summary>
public sealed class CreditBudgetTests
{
    private const string LigueOne = "soccer_france_ligue_one";
    private const string Epl = "soccer_epl";
    private const string LigueOneOdds = "/v4/sports/soccer_france_ligue_one/odds";
    private const string EplOdds = "/v4/sports/soccer_epl/odds";
    private const string LigueOneScores = "/v4/sports/soccer_france_ligue_one/scores";
    private const string EplScores = "/v4/sports/soccer_epl/scores";
    private const string PsgLyon = "ev-l1-psg-lyon";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_call_is_logged_with_its_cost_and_the_quota_reported_by_the_api()
    {
        using var t = new TestApp(monthlyCreditCap: 500);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        var calls = t.App.GetApiCalls(TestApp.Morning);
        Assert.Equal(
            [
                (ApiCallKind.Sports, (string?)null, 0),
                (ApiCallKind.Events, LigueOne, 0),
                (ApiCallKind.Events, Epl, 0),
                (ApiCallKind.Events, "basketball_nba", 0),
                (ApiCallKind.MorningOdds, LigueOne, 1),
                (ApiCallKind.MorningOdds, Epl, 1),
            ],
            calls.Select(c => (c.Kind, c.SportKey, c.Cost)));
        Assert.All(calls, c => Assert.Equal(TestApp.Morning, c.At));
        Assert.Equal((2, 498), (calls[^1].RequestsUsed!.Value, calls[^1].RequestsRemaining!.Value));

        Assert.Equal(2, pass.CreditsSpent);
        Assert.Equal(new CreditUsage(500, 2, 2, 16, 498), pass.Credits);
        Assert.Equal(14, pass.Credits.AvailableToday);
    }

    [Fact]
    public async Task Free_calls_are_never_blocked_and_events_are_stored_even_when_their_odds_are_not_affordable()
    {
        using var t = new TestApp(monthlyCreditCap: 0);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Single(t.Api.RequestsTo("/v4/sports/"));
        Assert.Single(t.Api.RequestsTo("/v4/sports/soccer_epl/events"));
        Assert.Empty(t.Api.RequestsTo(LigueOneOdds));
        Assert.Empty(t.Api.RequestsTo(EplOdds));
        Assert.Equal([LigueOne, Epl], pass.OddsSkippedForBudget);
        Assert.Equal(0, pass.CreditsSpent);
        Assert.Equal(3, pass.EventsSeen);

        var stored = t.App.GetUpcomingEvents(new UpcomingEventsQuery { IncludeEventsWithoutOdds = true });
        Assert.Equal(3, stored.Count);
        Assert.All(stored, e => Assert.Empty(e.Odds));
    }

    [Fact]
    public async Task When_the_budget_is_short_the_sports_with_the_most_events_get_their_odds_first()
    {
        // Day budget 1: one odds call. The EPL comes first alphabetically, but Ligue 1 has more events.
        using var t = new TestApp(monthlyCreditCap: 30);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Single(t.Api.RequestsTo(LigueOneOdds));
        Assert.Empty(t.Api.RequestsTo(EplOdds));
        Assert.Equal([Epl], pass.OddsSkippedForBudget);
        Assert.Equal(1, pass.Credits.UsedToday);
        Assert.Contains(t.App.GetUpcomingEvents(), e => e.EventId == PsgLyon);
    }

    [Fact]
    public async Task The_day_budget_spreads_what_is_left_of_the_cap_over_the_days_left_in_the_month()
    {
        using var t = new TestApp(monthlyCreditCap: 500);
        await t.App.RunCollectorPassAsync(Ct);

        // 2 December: 500 / 30 days.
        Assert.Equal(16, t.App.GetCreditUsage().DayBudget);

        // 3 December: (500 − 2 used before today) / 29 days.
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero));
        Assert.Equal(new CreditUsage(500, 2, 0, 17, 498), t.App.GetCreditUsage());

        // 31 December: everything left of the cap can be spent on the last day.
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 31, 7, 0, 0, TimeSpan.Zero));
        Assert.Equal(498, t.App.GetCreditUsage().DayBudget);

        // 1 January: a new month starts from the full cap (31 days).
        t.Clock.SetUtcNow(new DateTimeOffset(2027, 1, 1, 7, 0, 0, TimeSpan.Zero));
        Assert.Equal(new CreditUsage(500, 0, 0, 16, null), t.App.GetCreditUsage());
    }

    [Fact]
    public async Task A_budget_day_runs_from_one_morning_capture_to_the_next_not_from_midnight_utc()
    {
        // Day budget 1: only Ligue 1 the first morning.
        using var t = new TestApp(monthlyCreditCap: 30);

        var first = await t.App.RunCollectorPassAsync(Ct);
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var second = await t.App.RunCollectorPassAsync(Ct);

        // 01:30 in Paris: a new UTC day, but still the budget day opened at 08:00: nothing more to spend.
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 3, 0, 30, 0, TimeSpan.Zero));
        var third = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(1, t.App.GetCreditUsage().UsedToday);

        Assert.Equal([1, 0, 0], new[] { first, second, third }.Select(p => p.CreditsSpent));
        Assert.Equal([Epl], third.OddsSkippedForBudget);
        Assert.Single(t.Api.RequestsTo(LigueOneOdds));
        Assert.Empty(t.Api.RequestsTo(EplOdds));

        // 08:00 in Paris: a new budget day, (30 − 1) / 29 = 1 credit, spent on the new morning capture first.
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero));
        Assert.Equal((0, 1), (t.App.GetCreditUsage().UsedToday, t.App.GetCreditUsage().DayBudget));
    }

    [Fact]
    public async Task A_whole_month_of_passes_never_exceeds_the_monthly_cap()
    {
        var api = FakeOddsApi.StandardMorning().Answer(LigueOneScores, "[]").Answer(EplScores, "[]");
        using var t = new TestApp(api, monthlyCreditCap: 45);

        for (var day = 2; day <= 31; day++)
        {
            for (var hour = 7; hour <= 23; hour += 5)
            {
                t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, day, hour, 0, 0, TimeSpan.Zero));
                await t.App.RunCollectorPassAsync(Ct);
                var usage = t.App.GetCreditUsage();
                Assert.True(usage.UsedToday <= usage.DayBudget, $"day {day} {hour}h: {usage}");
            }
        }

        var december = t.App.GetApiCalls(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(december.Sum(c => c.Cost), t.App.GetCreditUsage().UsedThisMonth);
        // A full month would need 60 credits of morning odds alone: the whole cap is used (what one day leaves rolls
        // over to the next) and never exceeded.
        Assert.Equal(45, december.Sum(c => c.Cost));
    }

    [Fact]
    public async Task The_credits_left_at_the_api_also_limit_spending()
    {
        var api = FakeOddsApi.StandardMorning();
        api.MonthlyQuota = 1;
        using var t = new TestApp(api, monthlyCreditCap: 500);

        await t.App.RunCollectorPassAsync(Ct);
        t.Clock.Advance(TimeSpan.FromHours(1));
        var second = await t.App.RunCollectorPassAsync(Ct);

        // The first pass learns that only 1 credit was left after its first odds call; nothing is paid after that.
        Assert.Single(t.Api.RequestsTo(LigueOneOdds));
        Assert.Equal(0, second.CreditsSpent);
        Assert.Equal(0, second.Credits.AvailableToday);
    }

    [Fact]
    public async Task Morning_odds_come_before_scores()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        t.Api.Answer(LigueOneScores, "[]").Answer(EplScores, "[]");

        // Next morning: a new capture is due and yesterday's games await their scores.
        // Day budget (60 − 2) / 29 = 2: the odds of both sports take it all.
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero));
        using var capped = t.OpenAnother(monthlyCreditCap: 60);
        var pass = await capped.RunCollectorPassAsync(Ct);

        Assert.Equal(2, pass.OddsCalls);
        Assert.Equal(0, pass.ScoreCalls);
        Assert.Equal([LigueOne, Epl], pass.ScoresSkippedForBudget);
    }

    [Fact]
    public async Task Scores_of_sports_with_open_bets_come_before_other_scores()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        t.Api.NoNewEvents().Answer(EplScores, "[]");
        var account = t.App.GetManualAccount().Id;
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(account, 10, PsgLyon, "Paris Saint Germain")).Accepted);

        // 19:00: OM-Lille (17:00) is over, PSG-Lyon (19:45) and Arsenal-Chelsea (20:00) have not started.
        t.Api.AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_om_final_only.json");
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 19, 0, 0, TimeSpan.Zero));
        await t.App.RunCollectorPassAsync(Ct);

        // 23:00: one event awaits a result in each sport; only Ligue 1 has an open bet. Room for one scores call.
        t.Api.AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_final.json");
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 23, 0, 0, TimeSpan.Zero));
        var usedToday = t.App.GetCreditUsage().UsedToday;   // 2 odds + 2 scores
        using var capped = t.OpenAnother(monthlyCreditCap: 30 * (usedToday + 2));
        var pass = await capped.RunCollectorPassAsync(Ct);

        Assert.Equal(1, pass.ScoreCalls);
        Assert.Equal([Epl], pass.ScoresSkippedForBudget);
        Assert.Empty(t.Api.RequestsTo(EplScores));
        Assert.Equal(BetStatus.Won, capped.GetBets(account).Single().Status);
    }
}
