using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

public sealed class CycleTests
{
    private const string PsgLyon = "ev-l1-psg-lyon";   // ends 2 – 1, Winamax 1.55 / 4.30 / 5.20
    private const string OmLosc = "ev-l1-om-losc";     // ends 1 – 1, Winamax 2.10 / 3.35 / 3.40
    private static readonly DateTimeOffset Evening = new(2026, 12, 2, 23, 0, 0, TimeSpan.Zero);

    private static async Task<TestApp> MorningAsync()
    {
        var t = await TestApp.AfterMorningPassAsync();
        t.Api.NoNewEvents()
            .Answer("/v4/sports/soccer_epl/scores", "[]")
            .AnswerFixture("/v4/sports/soccer_france_ligue_one/scores", "scores_soccer_france_ligue_one_final.json");
        return t;
    }

    private static void Bet(TestApp t, decimal stake, string eventId, string outcome) =>
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(t.App.GetManualAccount().Id, stake, eventId, outcome)).Accepted);

    private static async Task ResultsAsync(TestApp t)
    {
        t.Clock.SetUtcNow(Evening);
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_new_account_has_one_open_cycle_and_a_neutral_result()
    {
        using var t = new TestApp();
        var manual = t.App.GetManualAccount();

        Assert.False(manual.IsDry);
        Assert.Equal(100m, manual.TotalDeposited);
        Assert.Equal(0m, manual.NetResult);
        Assert.Null(manual.Roi);

        var cycle = Assert.Single(t.App.GetCycles(manual.Id));
        Assert.Equal(new CycleView(1, TestApp.Morning, null, 100m, 100m, 100m, 0), cycle);
        Assert.True(cycle.IsOpen);
        Assert.Equal([new BalancePoint(TestApp.Morning, BalanceMovementKind.Deposit, 100m, 100m)],
            t.App.GetBalanceHistory(manual.Id));
    }

    [Fact]
    public void Refill_is_refused_while_the_balance_still_allows_a_bet()
    {
        using var t = new TestApp();
        var manual = t.App.GetManualAccount();

        var result = t.App.Refill(manual.Id);

        Assert.False(result.Accepted);
        Assert.Equal(RefillRejectionReason.NotDry, result.Rejection);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Single(t.App.GetCycles(manual.Id));
        Assert.Equal(100m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task Refill_is_refused_while_bets_are_open_even_with_an_empty_balance()
    {
        using var t = await MorningAsync();
        Bet(t, 100, PsgLyon, "Lyon");

        var account = t.App.GetManualAccount();
        Assert.Equal(0m, account.Balance);
        Assert.False(account.IsDry);
        Assert.Equal(RefillRejectionReason.NotDry, t.App.Refill(account.Id).Rejection);
    }

    [Fact]
    public async Task A_dry_account_refills_into_a_new_cycle_of_exactly_100_euros()
    {
        using var t = await MorningAsync();
        Bet(t, 60, PsgLyon, "Lyon");
        Bet(t, 40, OmLosc, "Marseille");
        await ResultsAsync(t);

        var dry = t.App.GetManualAccount();
        Assert.True(dry.IsDry);
        Assert.Equal(-100m, dry.NetResult);
        Assert.Equal(-1m, dry.Roi);

        t.Clock.Advance(TimeSpan.FromMinutes(10));
        var refill = t.App.Refill(dry.Id);

        Assert.True(refill.Accepted, refill.Message);
        Assert.Equal(new CycleView(2, Evening.AddMinutes(10), null, 100m, 100m, 100m, 0), refill.Cycle);

        var account = t.App.GetManualAccount();
        Assert.Equal(2, account.CycleNumber);
        Assert.Equal(100m, account.Balance);
        Assert.False(account.IsDry);
        Assert.Equal(200m, account.TotalDeposited);
        Assert.Equal(-100m, account.NetResult);
        Assert.Equal(-1m, account.Roi);
        Assert.Equal([new BalancePoint(Evening.AddMinutes(10), BalanceMovementKind.Deposit, 100m, 100m)],
            t.App.GetBalanceHistory(account.Id));

        // Refilling again right away is refused: the new cycle can bet.
        Assert.Equal(RefillRejectionReason.NotDry, t.App.Refill(account.Id).Rejection);
    }

    [Fact]
    public async Task A_closed_cycle_keeps_its_dates_peak_final_result_and_curve()
    {
        using var t = await MorningAsync();
        Bet(t, 60, PsgLyon, "Lyon");
        Bet(t, 40, OmLosc, "Marseille");
        await ResultsAsync(t);
        t.Clock.Advance(TimeSpan.FromMinutes(10));
        t.App.Refill(t.App.GetManualAccount().Id);

        var accountId = t.App.GetManualAccount().Id;
        var cycles = t.App.GetCycles(accountId);

        Assert.Equal(2, cycles.Count);
        var closed = cycles[0];
        Assert.Equal(new CycleView(1, TestApp.Morning, Evening.AddMinutes(10), 100m, 0m, 100m, 2), closed);
        Assert.False(closed.IsOpen);
        Assert.Equal(-100m, closed.Result);
        Assert.True(cycles[1].IsOpen);

        Assert.Equal(
            [
                new BalancePoint(TestApp.Morning, BalanceMovementKind.Deposit, 100m, 100m),
                new BalancePoint(TestApp.Morning, BalanceMovementKind.Stake, -60m, 40m),
                new BalancePoint(TestApp.Morning, BalanceMovementKind.Stake, -40m, 0m),
            ],
            t.App.GetBalanceHistory(accountId, cycleNumber: 1));
    }

    [Fact]
    public async Task Peak_net_result_and_roi_follow_the_wins()
    {
        using var t = await MorningAsync();
        Bet(t, 50, OmLosc, "Draw");   // wins 167.50
        Bet(t, 50, PsgLyon, "Lyon");  // lost
        await ResultsAsync(t);

        var account = t.App.GetManualAccount();
        Assert.Equal(167.50m, account.Balance);
        Assert.Equal(67.50m, account.NetResult);
        Assert.Equal(0.675m, account.Roi);
        Assert.False(account.IsDry);

        var cycle = Assert.Single(t.App.GetCycles(account.Id));
        Assert.Equal(167.50m, cycle.Peak);
        Assert.Equal(67.50m, cycle.Result);

        var history = t.App.GetBalanceHistory(account.Id);
        Assert.Equal([100m, 50m, 0m, 167.50m], history.Select(p => p.Balance));
        Assert.Equal(BalanceMovementKind.Winnings, history[^1].Kind);
        Assert.Equal(Evening, history[^1].At);
    }

    [Fact]
    public async Task Open_stakes_count_in_the_net_result_but_not_in_the_roi()
    {
        using var t = await MorningAsync();
        Bet(t, 30, PsgLyon, "Paris Saint Germain");

        var account = t.App.GetManualAccount();
        Assert.Equal(0m, account.NetResult);
        Assert.Null(account.Roi);
    }

    [Fact]
    public void Refilling_an_unknown_account_is_refused()
    {
        using var t = new TestApp();

        Assert.Equal(RefillRejectionReason.UnknownAccount, t.App.Refill(999).Rejection);
    }
}
