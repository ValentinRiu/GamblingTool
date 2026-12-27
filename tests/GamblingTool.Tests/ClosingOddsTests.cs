using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// Closing captures: odds taken in the 30 minutes before kick-off, last in the credit budget.
/// Kick-offs on 2 December: OM-Lille 17:00Z, PSG-Lyon 19:45Z (Ligue 1), Arsenal-Chelsea 20:00Z (EPL).
/// </summary>
public sealed class ClosingOddsTests
{
    private const string OmLosc = "ev-l1-om-losc";
    private const string PsgLyon = "ev-l1-psg-lyon";
    private const string LigueOne = "soccer_france_ligue_one";
    private const string LigueOneOdds = "/v4/sports/soccer_france_ligue_one/odds";
    private const string LigueOneScores = "/v4/sports/soccer_france_ligue_one/scores";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Utc(int hour, int minute = 0) => new(2026, 12, 2, hour, minute, 0, TimeSpan.Zero);

    private static async Task<TestApp> MorningAsync(bool closingEnabled = true, int? cap = null)
    {
        var t = new TestApp(monthlyCreditCap: cap, closingOddsEnabled: closingEnabled);
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.AnswerFixture(LigueOneOdds, "odds_soccer_france_ligue_one_later.json");
        return t;
    }

    [Fact]
    public async Task Events_kicking_off_within_30_minutes_get_a_closing_capture()
    {
        using var t = await MorningAsync();

        t.Clock.SetUtcNow(Utc(16, 40));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal((1, 1), (pass.ClosingCalls, pass.ClosingSnapshots));
        var request = t.Api.RequestsTo(LigueOneOdds).Last();
        Assert.Equal("2026-12-02T17:10:00Z", FakeOddsApi.Query(request, "commenceTimeTo"));

        var om = t.App.GetOddsHistory(OmLosc);
        Assert.Equal([SnapshotKind.Morning, SnapshotKind.Closing], om.Select(s => s.Kind));
        Assert.Equal(Utc(16, 40), om[1].CapturedAt);
        Assert.Contains(new BookmakerPrice("winamax_fr", "h2h", "Marseille", 2.05m), om[1].Prices);

        // PSG-Lyon, also in the answer, kicks off later: no closing capture for it yet.
        Assert.All(t.App.GetOddsHistory(PsgLyon), s => Assert.Equal(SnapshotKind.Morning, s.Kind));
        Assert.Equal(ApiCallKind.ClosingOdds, t.App.GetApiCalls(Utc(16, 40)).Single().Kind);
    }

    [Fact]
    public async Task An_event_is_never_captured_twice_at_closing()
    {
        using var t = await MorningAsync();
        t.Clock.SetUtcNow(Utc(16, 40));
        await t.App.RunCollectorPassAsync(Ct);
        var requests = t.Api.RequestsTo(LigueOneOdds).Count();

        t.Clock.SetUtcNow(Utc(16, 50));
        var again = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(0, again.ClosingCalls);
        Assert.Equal(requests, t.Api.RequestsTo(LigueOneOdds).Count());
        Assert.Single(t.App.GetOddsHistory(OmLosc), s => s.Kind == SnapshotKind.Closing);
    }

    [Fact]
    public async Task No_closing_capture_when_the_option_is_off()
    {
        using var t = await MorningAsync(closingEnabled: false);

        t.Clock.SetUtcNow(Utc(16, 40));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(0, pass.ClosingCalls);
        Assert.Single(t.Api.RequestsTo(LigueOneOdds));
        Assert.DoesNotContain(t.App.GetOddsHistory(OmLosc), s => s.Kind == SnapshotKind.Closing);
    }

    [Fact]
    public async Task No_closing_capture_when_the_budget_is_spent_and_the_closing_is_recorded_as_missed()
    {
        // Day budget 60 / 30 = 2, all spent on the morning odds.
        using var t = await MorningAsync(cap: 60);

        t.Clock.SetUtcNow(Utc(16, 40));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal([LigueOne], pass.ClosingSkippedForBudget);
        Assert.Single(t.Api.RequestsTo(LigueOneOdds));

        t.Clock.SetUtcNow(Utc(17, 30));
        var after = await t.App.RunCollectorPassAsync(Ct);

        var missed = Assert.Single(after.NewGaps);
        Assert.Equal((CollectionGapKind.ClosingMissed, OmLosc), (missed.Kind, missed.EventId));

        // Recorded once only.
        t.Clock.SetUtcNow(Utc(18, 0));
        Assert.Empty((await t.App.RunCollectorPassAsync(Ct)).NewGaps);
    }

    [Fact]
    public async Task Closings_come_after_scores_in_the_budget()
    {
        // Day budget 120 / 30 = 4: 2 for the morning odds, 2 left at 19:30 for the Ligue 1 scores (OM-Lille is
        // over), nothing left for the closings of PSG-Lyon (19:45) and Arsenal-Chelsea (20:00).
        using var t = await MorningAsync(cap: 120);
        t.Api.AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_om_final_only.json");

        t.Clock.SetUtcNow(Utc(19, 30));
        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(1, pass.ScoreCalls);
        Assert.Equal(0, pass.ClosingCalls);
        Assert.Equal([LigueOne, "soccer_epl"], pass.ClosingSkippedForBudget);
    }

    [Fact]
    public async Task Only_events_with_a_bet_get_a_closing_capture_when_asked()
    {
        var t = new TestApp(closingOddsEnabled: true, closingOnlyForBets: true);
        using var _ = t;
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.AnswerFixture(LigueOneOdds, "odds_soccer_france_ligue_one_later.json")
            .Answer(LigueOneScores, "[]").Answer("/v4/sports/soccer_epl/scores", "[]");
        var account = t.App.GetManualAccount().Id;
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(account, 10, PsgLyon, "Lyon")).Accepted);

        // OM-Lille has no bet: no call, and no missed closing recorded after kick-off.
        t.Clock.SetUtcNow(Utc(16, 40));
        Assert.Equal(0, (await t.App.RunCollectorPassAsync(Ct)).ClosingCalls);
        t.Clock.SetUtcNow(Utc(17, 30));
        Assert.Empty((await t.App.RunCollectorPassAsync(Ct)).NewGaps);

        // PSG-Lyon has one.
        t.Clock.SetUtcNow(Utc(19, 20));
        Assert.Equal(1, (await t.App.RunCollectorPassAsync(Ct)).ClosingCalls);
        Assert.Contains(t.App.GetOddsHistory(PsgLyon), s => s.Kind == SnapshotKind.Closing);
        Assert.DoesNotContain(t.App.GetOddsHistory(OmLosc), s => s.Kind == SnapshotKind.Closing);
    }

    [Fact]
    public async Task A_bet_shows_the_closing_odds_of_its_selection()
    {
        using var t = await MorningAsync();
        var account = t.App.GetManualAccount().Id;
        var placed = t.App.PlaceBet(PlaceBetRequest.Single(account, 10, OmLosc, "Marseille"));
        Assert.True(placed.Accepted, placed.Message);
        Assert.Null(placed.Bet!.Selections[0].ClosingPrice);

        t.Clock.SetUtcNow(Utc(16, 40));
        await t.App.RunCollectorPassAsync(Ct);

        var selection = t.App.GetBets(account).Single().Selections[0];
        Assert.Equal(2.10m, selection.Price);
        Assert.Equal(2.05m, selection.ClosingPrice);
        Assert.Equal(0.0244m, decimal.Round(selection.ClosingLineValue!.Value, 4));
    }

    [Fact]
    public async Task Turning_the_option_on_does_not_record_past_kick_offs_as_missed()
    {
        using var t = await MorningAsync(closingEnabled: false);
        t.Api.AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_om_final_only.json");

        t.Clock.SetUtcNow(Utc(19, 30));
        using var enabled = new TestAppWithClosing(t).App;
        var pass = await enabled.RunCollectorPassAsync(Ct);

        Assert.Equal(2, pass.ClosingCalls);   // PSG-Lyon 19:45, Arsenal-Chelsea 20:00
        Assert.Empty(pass.NewGaps);           // OM-Lille kicked off before closings were turned on
    }

    /// <summary>Another instance on the same database with closing captures turned on.</summary>
    private sealed class TestAppWithClosing(TestApp t)
    {
        public GamblingToolApp App { get; } = GamblingToolApp.Create(new GamblingToolOptions
        {
            DatabasePath = t.DatabasePath,
            ApiKey = TestApp.ApiKey,
            TimeProvider = t.Clock,
            HttpHandler = t.Api,
            ClosingOddsEnabled = true,
        });
    }
}
