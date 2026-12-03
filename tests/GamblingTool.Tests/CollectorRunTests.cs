using System.Net;
using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// The collector works from the recorded state, so it can be run at any moment: it catches up after the PC was off,
/// a pass run again does nothing, and gaps and runs are recorded. Morning windows open at 08:00 in Paris
/// (07:00 UTC in December).
/// </summary>
public sealed class CollectorRunTests
{
    private const string PsgLyon = "ev-l1-psg-lyon";       // kick-off 2026-12-02 19:45Z
    private const string ArsenalChelsea = "ev-epl-ars-che"; // kick-off 2026-12-02 20:00Z, never gets a score here
    private const string LigueOneScores = "/v4/sports/soccer_france_ligue_one/scores";
    private const string EplScores = "/v4/sports/soccer_epl/scores";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static async Task<(TestApp T, BetView Bet)> MorningWithBetAsync()
    {
        var t = await TestApp.AfterMorningPassAsync();
        var bet = t.App.PlaceBet(PlaceBetRequest.Single(t.App.GetManualAccount().Id, 10, PsgLyon, "Paris Saint Germain"));
        Assert.True(bet.Accepted, bet.Message);
        t.Api.NoNewEvents()
            .AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_final.json")
            .Answer(EplScores, "[]");
        return (t, bet.Bet!);
    }

    [Fact]
    public async Task A_pass_run_again_right_after_another_makes_no_call_and_changes_nothing()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var requests = t.Api.Requests.Count;

        var again = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(requests, t.Api.Requests.Count);
        Assert.False(again.MorningCaptureStarted);
        Assert.Equal((0, 0, 0, 0), (again.OddsCalls, again.ScoreCalls, again.SnapshotsCaptured, again.CreditsSpent));
        Assert.Empty(again.NewGaps);
    }

    [Fact]
    public async Task After_the_results_a_pass_run_again_pays_nothing_and_changes_nothing()
    {
        var (t, bet) = await MorningWithBetAsync();
        using var _ = t;
        t.Clock.SetUtcNow(Utc(2, 23));
        var settling = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(2, settling.ScoreCalls);
        var state = Snapshot(t);
        var requests = t.Api.Requests.Count;

        t.Clock.Advance(TimeSpan.FromMinutes(5));
        var again = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(requests, t.Api.Requests.Count);
        Assert.Equal(0, again.CreditsSpent);
        Assert.Equal(new SettlementResult(0, 0, 0), again.Settlement);
        Assert.Equal(state, Snapshot(t));
        Assert.Equal(BetStatus.Won, t.App.GetBets(bet.AccountId).Single().Status);
    }

    [Fact]
    public async Task Scores_still_missing_are_asked_for_again_an_hour_later()
    {
        var (t, _) = await MorningWithBetAsync();
        using var __ = t;
        t.Clock.SetUtcNow(Utc(2, 23));
        await t.App.RunCollectorPassAsync(Ct);

        t.Clock.Advance(TimeSpan.FromMinutes(30));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Single(t.Api.RequestsTo(EplScores));

        t.Clock.Advance(TimeSpan.FromMinutes(30));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(2, t.Api.RequestsTo(EplScores).Count());
    }

    [Fact]
    public async Task After_two_days_off_a_pass_catches_up_and_records_the_gaps()
    {
        var (t, bet) = await MorningWithBetAsync();
        using var _ = t;

        // The PC was off from the morning of 2 December until 4 December, 15:00 in Paris.
        t.Clock.SetUtcNow(Utc(4, 14));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        // The morning capture of the current window is made, late; the bet placed before is settled.
        Assert.True(pass.MorningCaptureStarted);
        Assert.Equal(Utc(4, 7), pass.MorningWindowStart);
        Assert.Equal(BetStatus.Won, t.App.GetBets(bet.AccountId).Single().Status);
        Assert.Equal(105.50m, t.App.GetManualAccount().Balance);

        Assert.Equal(
            [
                (CollectionGapKind.MorningCaptureMissed, (DateTimeOffset?)Utc(3, 7)),
                (CollectionGapKind.MorningCaptureLate, (DateTimeOffset?)Utc(4, 7)),
            ],
            pass.NewGaps.Select(g => (g.Kind, g.WindowStart)));
        Assert.Equal("Capture du matin faite avec 7 h 00 de retard.", pass.NewGaps[1].Detail);
        Assert.Equal(pass.NewGaps, t.App.GetCollectionGaps());
    }

    [Fact]
    public async Task An_event_still_without_score_three_days_after_kick_off_is_recorded_as_lost()
    {
        var (t, _) = await MorningWithBetAsync();
        using var __ = t;
        t.Clock.SetUtcNow(Utc(2, 23));
        await t.App.RunCollectorPassAsync(Ct);   // Ligue 1 games settled, the EPL feed has nothing.

        t.Clock.SetUtcNow(Utc(5, 20, 30));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        var lost = Assert.Single(pass.NewGaps, g => g.Kind == CollectionGapKind.ScoresLost);
        Assert.Equal((ArsenalChelsea, "soccer_epl"), (lost.EventId, lost.SportKey));
        Assert.Equal(EventStatus.Unsettleable, t.App.GetEvent(ArsenalChelsea)!.Status);

        // Recorded once only.
        t.Clock.Advance(TimeSpan.FromHours(2));
        await t.App.RunCollectorPassAsync(Ct);
        Assert.Single(t.App.GetCollectionGaps(), g => g.Kind == CollectionGapKind.ScoresLost);
    }

    [Fact]
    public async Task Sports_whose_odds_never_fit_the_budget_are_recorded_when_the_window_ends()
    {
        // Day budget 1: the EPL is never captured in the window of 2 December.
        using var t = new TestApp(monthlyCreditCap: 30);
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.NoNewEvents().Answer(LigueOneScores, "[]").Answer(EplScores, "[]");

        // Next window: the EPL was still waiting for its odds when the previous one ended.
        t.Clock.SetUtcNow(Utc(3, 7));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        var missed = Assert.Single(pass.NewGaps);
        Assert.Equal((CollectionGapKind.MorningOddsMissed, "soccer_epl", (DateTimeOffset?)Utc(2, 7)),
            (missed.Kind, missed.SportKey, missed.WindowStart));
    }

    [Fact]
    public async Task Each_run_is_recorded_with_its_times_outcome_and_credits_left()
    {
        using var t = new TestApp(monthlyCreditCap: 500);
        Assert.Null(t.App.GetLastCollectorRun());

        await t.App.RunCollectorPassAsync(Ct);

        var run = t.App.GetLastCollectorRun()!;
        Assert.Equal(CollectorRunOutcome.Succeeded, run.Outcome);
        Assert.Equal((TestApp.Morning, (DateTimeOffset?)TestApp.Morning), (run.StartedAt, run.FinishedAt));
        Assert.Null(run.Error);
        Assert.Equal((2, 14, 498), (run.CreditsSpent!.Value, run.CreditsLeftToday!.Value, run.RequestsRemaining!.Value));
    }

    [Fact]
    public async Task A_failed_run_is_recorded_with_its_error_without_the_api_key()
    {
        var api = FakeOddsApi.StandardMorning()
            .Answer("/v4/sports/soccer_epl/odds", """{"message":"boom"}""", HttpStatusCode.InternalServerError);
        using var t = new TestApp(api);

        await Assert.ThrowsAsync<GamblingTool.Core.Odds.OddsProviderException>(() => t.App.RunCollectorPassAsync(Ct));

        var run = t.App.GetLastCollectorRun()!;
        Assert.Equal(CollectorRunOutcome.Failed, run.Outcome);
        Assert.Contains("500", run.Error);
        Assert.DoesNotContain(TestApp.ApiKey, run.Error);
        Assert.Equal(1, run.CreditsSpent);   // Ligue 1, captured before the error, is kept.

        // The next pass only does what is left: the EPL odds.
        t.Api.AnswerFixture("/v4/sports/soccer_epl/odds", "odds_soccer_epl.json");
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var retry = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(1, retry.OddsCalls);
        Assert.Single(t.Api.RequestsTo("/v4/sports/soccer_france_ligue_one/odds"));
        Assert.Equal(CollectorRunOutcome.Succeeded, t.App.GetLastCollectorRun()!.Outcome);
        Assert.Equal(2, t.App.GetCollectorRuns().Count);
    }

    [Fact]
    public async Task Only_one_pass_runs_at_a_time()
    {
        using var t = new TestApp();
        using var running = t.OpenAnother();
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        t.Api.OnRequest = async () =>
        {
            holding.TrySetResult();
            await release.Task;
        };

        var first = running.RunCollectorPassAsync(Ct);
        await holding.Task;
        await Assert.ThrowsAsync<CollectorBusyException>(() => t.App.RunCollectorPassAsync(Ct));

        t.Api.OnRequest = null;
        release.SetResult();
        await first;
        Assert.Equal(CollectorRunOutcome.Succeeded, t.App.GetLastCollectorRun()!.Outcome);
    }

    private static object Snapshot(TestApp t)
    {
        var account = t.App.GetManualAccount();
        return string.Join("|",
            account,
            string.Join(",", t.App.GetBets(account.Id).Select(b => $"{b.Id}:{b.Status}:{b.Payout}")),
            string.Join(",", new[] { PsgLyon, ArsenalChelsea }.Select(id => t.App.GetEvent(id))),
            t.App.GetOddsHistory(PsgLyon).Count,
            t.App.GetCollectionGaps().Count,
            t.App.GetBalanceHistory(account.Id).Count);
    }
}
