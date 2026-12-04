using GamblingTool.Core;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// The account comparison on a known set of bets. Morning odds at Winamax: OM-Lille 2.10 / 3.35 / 3.40, PSG-Lyon
/// 1.55 / 4.30 / 5.20. Closing odds: OM-Lille 2.05 / 3.40 / 3.50, PSG-Lyon 1.50 / 4.40 / 5.60. Results: OM-Lille 1-1,
/// PSG-Lyon 2-1.
/// </summary>
public sealed class AccountComparisonTests
{
    private const string OmLosc = "ev-l1-om-losc";
    private const string PsgLyon = "ev-l1-psg-lyon";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Utc(int hour, int minute = 0) => new(2026, 12, 2, hour, minute, 0, TimeSpan.Zero);

    /// <summary>
    /// The known data set: a strategy all in on Lyon (lost, refilled) and three manual bets, with closing captures
    /// before each Ligue 1 kick-off and the results at 23:00.
    /// </summary>
    internal static async Task<TestApp> KnownBetsAsync()
    {
        // The strategy stakes everything on Lyon at 5.20; it loses and the account refills (2 cycles).
        var t = new TestApp(closingOddsEnabled: true, strategies:
        [
            new TestStrategy(new StrategyDefinition("Tapis", "OddsGap", Staking.FixedAmount(100),
                StrategyParameters.Of(("MinOdds", 3), ("MinGap", 0.5m))), "winamax_fr"),
        ]);
        await t.App.RunCollectorPassAsync(Ct);

        // Manual: Marseille 10 € at 2.10 (lost), Lyon 5 € at 5.20 (lost), PSG + draw OM-Lille 4 € at 5.1925 (won).
        var manual = t.App.GetManualAccount().Id;
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual, 10, OmLosc, "Marseille")).Accepted);
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual, 5, PsgLyon, "Lyon")).Accepted);
        Assert.True(t.App.PlaceBet(new PlaceBetRequest(manual, 4,
            [new SelectionRequest(PsgLyon, "Paris Saint Germain"), new SelectionRequest(OmLosc, "Draw")])).Accepted);

        // Closing captures before each kick-off, then the results.
        t.Api.AnswerFixture("/v4/sports/soccer_france_ligue_one/odds", "odds_soccer_france_ligue_one_later.json")
            .Answer("/v4/sports/soccer_france_ligue_one/scores", "[]")
            .Answer("/v4/sports/soccer_epl/scores", "[]");
        t.Clock.SetUtcNow(Utc(16, 40));
        await t.App.RunCollectorPassAsync(Ct);
        t.Clock.SetUtcNow(Utc(19, 20));
        await t.App.RunCollectorPassAsync(Ct);
        t.Api.NoNewEvents()
            .AnswerFixture("/v4/sports/soccer_france_ligue_one/scores", "scores_soccer_france_ligue_one_final.json");
        t.Clock.SetUtcNow(Utc(23, 0));
        await t.App.RunCollectorPassAsync(Ct);

        return t;
    }

    [Fact]
    public async Task The_comparison_gives_roi_bets_win_rate_cycles_net_result_and_closing_line_value_per_account()
    {
        using var t = await KnownBetsAsync();

        var rows = t.App.GetAccountComparison();
        Assert.Equal(["Manuel", "Tapis · winamax_fr"], rows.Select(r => r.Name));

        var m = rows[0];
        Assert.Equal((3, 0, 1, 2, 0, 3), (m.BetCount, m.OpenBetCount, m.WonCount, m.LostCount, m.RefundedCount, m.SettledBetCount));
        Assert.Equal(19m, m.TotalStaked);
        // Payouts 4 × 5.1925 = 20.77 €: net +1.77 €, ROI 1.77 / 19.
        Assert.Equal((1.77m, 0.0932m), (m.NetResult, decimal.Round(m.Roi!.Value, 4)));
        Assert.Equal(0.3333m, decimal.Round(m.WinRate!.Value, 4));
        Assert.Equal(1, m.CycleCount);
        // 2.10 / 2.05 − 1 = +2.44 %, 5.20 / 5.60 − 1 = −7.14 %, (1.55 × 3.35) / (1.50 × 3.40) − 1 = +1.81 %.
        Assert.Equal((-0.0096m, 3), (decimal.Round(m.ClosingLineValue!.Value, 4), m.ClosingLineBetCount));

        var s = rows[1];
        Assert.Equal((AccountKind.Strategy, "OddsGap", true), (s.Kind, s.Strategy, s.IsActive));
        Assert.Equal((1, 0, 1), (s.BetCount, s.WonCount, s.LostCount));
        Assert.Equal((-1m, 0m, 2, -100m), (s.Roi, s.WinRate, s.CycleCount, s.NetResult));
        Assert.Equal((-0.0714m, 1), (decimal.Round(s.ClosingLineValue!.Value, 4), s.ClosingLineBetCount));
    }

    [Fact]
    public async Task Accounts_without_bets_or_closing_odds_have_no_rates()
    {
        using var t = new TestApp();
        await t.App.RunCollectorPassAsync(Ct);
        var manual = t.App.GetManualAccount().Id;
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual, 10, OmLosc, "Marseille")).Accepted);

        var row = Assert.Single(t.App.GetAccountComparison());

        Assert.Equal((1, 1, 0), (row.BetCount, row.OpenBetCount, row.SettledBetCount));
        Assert.Null(row.Roi);
        Assert.Null(row.WinRate);
        Assert.Null(row.ClosingLineValue);
        Assert.Equal((0, 1, 0m), (row.ClosingLineBetCount, row.CycleCount, row.NetResult));
    }
}
