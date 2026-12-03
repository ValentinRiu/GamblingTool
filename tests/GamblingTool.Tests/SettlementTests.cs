using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

public sealed class SettlementTests
{
    private const string PsgLyon = "ev-l1-psg-lyon";   // kick-off 2026-12-02 19:45Z, Winamax 1.55 / 4.30 / 5.20
    private const string OmLosc = "ev-l1-om-losc";     // kick-off 2026-12-02 17:00Z, Winamax 2.10 / 3.35 / 3.40
    private const string Psg = "Paris Saint Germain";
    private const string LigueOneScores = "/v4/sports/soccer_france_ligue_one/scores";
    private const string EplScores = "/v4/sports/soccer_epl/scores";

    private static readonly DateTimeOffset Evening = new(2026, 12, 2, 23, 0, 0, TimeSpan.Zero);

    /// <summary>Morning pass, then later passes see no new event; EPL never reports a score.</summary>
    private static async Task<TestApp> MorningAsync()
    {
        var t = await TestApp.AfterMorningPassAsync();
        t.Api.NoNewEvents().Answer(EplScores, "[]");
        return t;
    }

    private static BetView Bet(TestApp t, decimal stake, string eventId, string outcome)
    {
        var result = t.App.PlaceBet(PlaceBetRequest.Single(t.App.GetManualAccount().Id, stake, eventId, outcome));
        Assert.True(result.Accepted, result.Message);
        return result.Bet!;
    }

    private static async Task<CollectorPassResult> PassAtAsync(TestApp t, DateTimeOffset now, string? ligueOneScores)
    {
        t.Clock.SetUtcNow(now);
        if (ligueOneScores is not null)
        {
            t.Api.AnswerFixture(LigueOneScores, ligueOneScores);
        }
        return await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);
    }

    private static BetView Reload(TestApp t, BetView bet) =>
        t.App.GetBets(bet.AccountId).Single(b => b.Id == bet.Id);

    [Fact]
    public async Task A_winning_single_pays_stake_times_odds_and_stores_the_final_score()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, PsgLyon, Psg);

        var pass = await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");

        var settled = Reload(t, bet);
        Assert.Equal(BetStatus.Won, settled.Status);
        Assert.Equal(15.50m, settled.Payout);
        Assert.Equal(Evening, settled.SettledAt);
        Assert.Equal(SelectionStatus.Won, settled.Selections[0].Status);
        Assert.Null(settled.Selections[0].VoidReason);
        Assert.Equal(2, settled.Selections[0].HomeScore);
        Assert.Equal(1, settled.Selections[0].AwayScore);

        var account = t.App.GetManualAccount();
        Assert.Equal(105.50m, account.Balance);
        Assert.Equal(0, account.OpenBetCount);
        Assert.Empty(t.App.GetOpenBets(account.Id));

        var e = t.App.GetEvent(PsgLyon)!;
        Assert.Equal(EventStatus.Completed, e.Status);
        Assert.Equal((2, 1), (e.HomeScore, e.AwayScore));
        Assert.Equal([new TeamScore(Psg, "2"), new TeamScore("Lyon", "1")], e.Scores);
        Assert.Equal(Evening, e.ResultAt);

        Assert.Equal(1, pass.Settlement.BetsSettled);
        Assert.Equal(2, pass.ScoreCalls);
    }

    [Fact]
    public async Task A_losing_single_pays_nothing()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, PsgLyon, "Lyon");

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");

        var settled = Reload(t, bet);
        Assert.Equal(BetStatus.Lost, settled.Status);
        Assert.Equal(0m, settled.Payout);
        Assert.Equal(SelectionStatus.Lost, settled.Selections[0].Status);
        Assert.Equal(90m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task A_draw_wins_the_draw_outcome_and_loses_both_teams()
    {
        using var t = await MorningAsync();
        var draw = Bet(t, 10, OmLosc, "Draw");
        var home = Bet(t, 10, OmLosc, "Marseille");
        var away = Bet(t, 10, OmLosc, "Lille");

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");

        Assert.Equal(BetStatus.Won, Reload(t, draw).Status);
        Assert.Equal(33.50m, Reload(t, draw).Payout);
        Assert.Equal(BetStatus.Lost, Reload(t, home).Status);
        Assert.Equal(BetStatus.Lost, Reload(t, away).Status);
        Assert.Equal(70m + 33.50m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task A_cancelled_event_refunds_the_stake()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, OmLosc, "Marseille");

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_om_cancelled.json");

        var settled = Reload(t, bet);
        Assert.Equal(BetStatus.Refunded, settled.Status);
        Assert.Equal(10m, settled.Payout);
        Assert.Equal(SelectionStatus.Void, settled.Selections[0].Status);
        Assert.Equal(VoidReason.Cancelled, settled.Selections[0].VoidReason);
        Assert.Equal(EventStatus.Cancelled, t.App.GetEvent(OmLosc)!.Status);
        Assert.Equal(100m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task An_event_postponed_by_more_than_48_hours_refunds_open_bets_and_can_be_bet_on_again()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, OmLosc, "Marseille");

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_om_postponed_3_days.json");

        var settled = Reload(t, bet);
        Assert.Equal(BetStatus.Refunded, settled.Status);
        Assert.Equal(VoidReason.Postponed, settled.Selections[0].VoidReason);
        Assert.Equal(100m, t.App.GetManualAccount().Balance);

        var e = t.App.GetEvent(OmLosc)!;
        Assert.Equal(EventStatus.Upcoming, e.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 17, 0, 0, TimeSpan.Zero), e.CommenceTime);

        // The rescheduled event is a normal upcoming event: a new bet stays open on later passes.
        var newBet = Bet(t, 5, OmLosc, "Lille");
        await PassAtAsync(t, Evening.AddHours(1), null);
        Assert.Equal(BetStatus.Open, Reload(t, newBet).Status);
    }

    [Fact]
    public async Task An_event_postponed_by_less_than_48_hours_keeps_its_bets_open()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, OmLosc, "Marseille");

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_om_postponed_1_day.json");

        Assert.Equal(BetStatus.Open, Reload(t, bet).Status);
        Assert.Equal(90m, t.App.GetManualAccount().Balance);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 17, 0, 0, TimeSpan.Zero), t.App.GetEvent(OmLosc)!.CommenceTime);
    }

    [Fact]
    public async Task A_game_still_in_play_is_not_settled()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, OmLosc, "Marseille");

        await PassAtAsync(t, new DateTimeOffset(2026, 12, 2, 19, 0, 0, TimeSpan.Zero),
            "scores_soccer_france_ligue_one_in_play.json");

        Assert.Equal(BetStatus.Open, Reload(t, bet).Status);
        Assert.Equal(EventStatus.Upcoming, t.App.GetEvent(OmLosc)!.Status);
    }

    [Fact]
    public async Task An_event_without_result_three_days_after_kick_off_becomes_unsettleable_and_is_refunded()
    {
        using var t = await MorningAsync();
        var bet = Bet(t, 10, OmLosc, "Marseille");

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_om_new_id.json");
        Assert.Equal(BetStatus.Open, Reload(t, bet).Status);

        // Just before the deadline: still waiting.
        await PassAtAsync(t, OmKickOff + TimeSpan.FromDays(3) - TimeSpan.FromMinutes(1), null);
        Assert.Equal(BetStatus.Open, Reload(t, bet).Status);

        var pass = await PassAtAsync(t, OmKickOff + TimeSpan.FromDays(3), null);

        var settled = Reload(t, bet);
        Assert.Equal(BetStatus.Refunded, settled.Status);
        Assert.Equal(VoidReason.Unsettleable, settled.Selections[0].VoidReason);
        Assert.Equal(EventStatus.Unsettleable, t.App.GetEvent(OmLosc)!.Status);
        Assert.Equal(100m, t.App.GetManualAccount().Balance);
        Assert.True(pass.Settlement.EventsMarkedUnsettleable >= 1);
        Assert.Null(t.App.GetEvent("ev-l1-om-losc-rescheduled"));
    }

    private static readonly DateTimeOffset OmKickOff = new(2026, 12, 2, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Scores_are_asked_two_hours_after_kick_off_only_for_sports_waiting_for_a_result()
    {
        using var t = await MorningAsync();
        t.Api.AnswerFixture(LigueOneScores, "scores_soccer_france_ligue_one_in_play.json");

        await PassAtAsync(t, OmKickOff + TimeSpan.FromMinutes(119), null);
        Assert.Empty(t.Api.RequestsTo(LigueOneScores));

        await PassAtAsync(t, OmKickOff + TimeSpan.FromHours(2), null);
        var request = Assert.Single(t.Api.RequestsTo(LigueOneScores));
        Assert.Equal("3", FakeOddsApi.Query(request, "daysFrom"));
        Assert.Empty(t.Api.RequestsTo(EplScores));
        Assert.Empty(t.Api.RequestsTo("/v4/sports/basketball_nba/scores"));

        // Once every event has a result, the sport is no longer asked.
        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");
        await PassAtAsync(t, Evening.AddHours(1), null);
        Assert.Equal(2, t.Api.RequestsTo(LigueOneScores).Count());
    }

    [Fact]
    public async Task Running_the_pass_again_never_pays_a_bet_twice()
    {
        using var t = await MorningAsync();
        Bet(t, 10, PsgLyon, Psg);

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");
        var second = await PassAtAsync(t, Evening.AddMinutes(30), null);

        Assert.Equal(0, second.Settlement.BetsSettled);
        Assert.Equal(105.50m, t.App.GetManualAccount().Balance);
    }

    [Fact]
    public async Task Unknown_games_in_the_scores_feed_are_ignored()
    {
        using var t = await MorningAsync();

        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");

        Assert.Null(t.App.GetEvent("ev-l1-older"));
        Assert.Equal(EventStatus.Completed, t.App.GetEvent(OmLosc)!.Status);
    }

    [Fact]
    public async Task Settled_bets_stay_in_the_history_of_the_account()
    {
        using var t = await MorningAsync();
        var won = Bet(t, 10, PsgLyon, Psg);
        var open = Bet(t, 5, "ev-l1-om-losc", "Marseille");

        t.Api.Answer(LigueOneScores, "[]");
        await PassAtAsync(t, new DateTimeOffset(2026, 12, 2, 22, 0, 0, TimeSpan.Zero), null);
        Assert.Equal(2, t.App.GetOpenBets(t.App.GetManualAccount().Id).Count);
        await PassAtAsync(t, Evening, "scores_soccer_france_ligue_one_final.json");

        var all = t.App.GetBets(t.App.GetManualAccount().Id);
        Assert.Equal(2, all.Count);
        Assert.Equal([BetStatus.Won, BetStatus.Lost], all.Select(b => b.Status).Order());
        Assert.Contains(all, b => b.Id == won.Id);
        Assert.Contains(all, b => b.Id == open.Id);
        Assert.Empty(t.App.GetBets(t.App.GetManualAccount().Id, BetStatus.Open));
    }
}
