using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

public sealed class AccumulatorTests
{
    private const string PsgLyon = "ev-l1-psg-lyon";   // Winamax 1.55 / 4.30 / 5.20
    private const string OmLosc = "ev-l1-om-losc";     // Winamax 2.10 / 3.35 / 3.40
    private const string Psg = "Paris Saint Germain";
    private const string LigueOneScores = "/v4/sports/soccer_france_ligue_one/scores";

    private static readonly DateTimeOffset Evening = new(2026, 12, 2, 23, 0, 0, TimeSpan.Zero);

    private static async Task<TestApp> MorningAsync()
    {
        var t = await TestApp.AfterMorningPassAsync();
        t.Api.NoNewEvents().Answer("/v4/sports/soccer_epl/scores", "[]");
        return t;
    }

    private static PlaceBetRequest Accumulator(TestApp t, decimal stake, params (string EventId, string Outcome)[] picks) =>
        new(t.App.GetManualAccount().Id, stake, picks.Select(p => new SelectionRequest(p.EventId, p.Outcome)).ToList());

    private static BetView Place(TestApp t, decimal stake, params (string, string)[] picks)
    {
        var result = t.App.PlaceBet(Accumulator(t, stake, picks));
        Assert.True(result.Accepted, result.Message);
        return result.Bet!;
    }

    private static async Task<BetView> SettleAtAsync(TestApp t, DateTimeOffset now, string scoresFixture, BetView bet)
    {
        t.Clock.SetUtcNow(now);
        t.Api.AnswerFixture(LigueOneScores, scoresFixture);
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);
        return t.App.GetBets(bet.AccountId).Single(b => b.Id == bet.Id);
    }

    [Fact]
    public async Task An_accumulator_multiplies_the_odds_and_debits_the_stake_once()
    {
        using var t = await MorningAsync();

        var bet = Place(t, 10, (PsgLyon, Psg), (OmLosc, "Draw"));

        Assert.Equal(2, bet.Selections.Count);
        Assert.Equal(1.55m * 3.35m, bet.TotalOdds);
        Assert.Equal(51.92m, bet.PotentialPayout); // 10 × 5.1925 = 51.925, truncated to the cent
        Assert.Equal(10m, bet.Stake);
        var account = t.App.GetManualAccount();
        Assert.Equal(90m, account.Balance);
        Assert.Equal(1, account.OpenBetCount);
    }

    [Fact]
    public async Task A_winning_accumulator_pays_stake_times_the_product_of_the_odds()
    {
        using var t = await MorningAsync();
        var bet = Place(t, 10, (PsgLyon, Psg), (OmLosc, "Draw"));

        var settled = await SettleAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json", bet);

        Assert.Equal(BetStatus.Won, settled.Status);
        Assert.Equal(51.92m, settled.Payout);
        Assert.All(settled.Selections, s => Assert.Equal(SelectionStatus.Won, s.Status));
        Assert.Equal(141.92m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task One_losing_selection_loses_the_accumulator()
    {
        using var t = await MorningAsync();
        var bet = Place(t, 10, (PsgLyon, Psg), (OmLosc, "Marseille"));

        var settled = await SettleAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json", bet);

        Assert.Equal(BetStatus.Lost, settled.Status);
        Assert.Equal(0m, settled.Payout);
        Assert.Equal([SelectionStatus.Won, SelectionStatus.Lost],
            settled.Selections.OrderBy(s => s.EventId == OmLosc).Select(s => s.Status));
        Assert.Equal(90m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task A_cancelled_selection_counts_at_odds_1()
    {
        using var t = await MorningAsync();
        var bet = Place(t, 10, (PsgLyon, Psg), (OmLosc, "Marseille"));

        t.Clock.SetUtcNow(Evening);
        t.Api.AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_om_cancelled.json");
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);
        var settled = await SettleAtAsync(t, Evening.AddMinutes(30), "scores_soccer_france_ligue_one_final.json", bet);

        Assert.Equal(BetStatus.Won, settled.Status);
        Assert.Equal(15.50m, settled.Payout);
        var om = settled.Selections.Single(s => s.EventId == OmLosc);
        Assert.Equal(SelectionStatus.Void, om.Status);
        Assert.Equal(VoidReason.Cancelled, om.VoidReason);
        Assert.Equal(105.50m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task An_accumulator_whose_selections_are_all_void_is_refunded()
    {
        using var t = await MorningAsync();
        var bet = Place(t, 10, (PsgLyon, Psg), (OmLosc, "Marseille"));

        var settled = await SettleAtAsync(t, Evening, "scores_soccer_france_ligue_one_all_cancelled.json", bet);

        Assert.Equal(BetStatus.Refunded, settled.Status);
        Assert.Equal(10m, settled.Payout);
        Assert.Equal(100m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task An_accumulator_stays_open_until_every_selection_is_settled_even_after_a_loss()
    {
        using var t = await MorningAsync();
        var bet = Place(t, 10, (PsgLyon, Psg), (OmLosc, "Marseille"));

        var partial = await SettleAtAsync(t, new DateTimeOffset(2026, 12, 2, 20, 30, 0, TimeSpan.Zero),
            "scores_soccer_france_ligue_one_om_final_only.json", bet);

        Assert.Equal(BetStatus.Open, partial.Status);
        Assert.Null(partial.Payout);
        Assert.Equal(SelectionStatus.Lost, partial.Selections.Single(s => s.EventId == OmLosc).Status);
        Assert.Equal(SelectionStatus.Open, partial.Selections.Single(s => s.EventId == PsgLyon).Status);
        Assert.Equal(1, t.App.GetManualAccount().OpenBetCount);

        var final = await SettleAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json", bet);
        Assert.Equal(BetStatus.Lost, final.Status);
    }

    [Fact]
    public async Task Two_selections_on_the_same_event_are_refused()
    {
        using var t = await MorningAsync();

        var result = t.App.PlaceBet(Accumulator(t, 10, (PsgLyon, Psg), (PsgLyon, "Draw")));

        Assert.Equal(BetRejectionReason.DuplicateEvent, result.Rejection);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Equal(100m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task More_than_ten_selections_are_refused()
    {
        using var t = await MorningAsync();
        var picks = Enumerable.Range(1, GamblingToolApp.MaxSelections + 1).Select(i => ($"ev-{i}", "x")).ToArray();

        var result = t.App.PlaceBet(Accumulator(t, 10, picks));

        Assert.Equal(BetRejectionReason.TooManySelections, result.Rejection);
        Assert.Empty(t.App.GetBets(t.App.GetManualAccount().Id));
    }

    [Fact]
    public async Task Each_selection_is_validated_like_a_single()
    {
        using var t = await MorningAsync();

        var noOdds = t.App.PlaceBet(Accumulator(t, 10, (PsgLyon, Psg), ("ev-epl-ars-che", "Arsenal")));
        Assert.Equal(BetRejectionReason.NoOddsAtBookmaker, noOdds.Rejection);

        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 17, 30, 0, TimeSpan.Zero));
        var started = t.App.PlaceBet(Accumulator(t, 10, (PsgLyon, Psg), (OmLosc, "Draw")));
        Assert.Equal(BetRejectionReason.EventStarted, started.Rejection);

        Assert.Equal(100m, t.App.GetManualAccount().Balance);
        Assert.Empty(t.App.GetBets(t.App.GetManualAccount().Id));
    }
}
