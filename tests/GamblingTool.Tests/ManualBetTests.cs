using GamblingTool.Core;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

public sealed class ManualBetTests
{
    private const string PsgLyon = "ev-l1-psg-lyon";
    private const string OmLosc = "ev-l1-om-losc";
    private const string ArsenalChelsea = "ev-epl-ars-che";
    private const string Psg = "Paris Saint Germain";

    [Fact]
    public void The_manual_account_starts_with_a_first_cycle_of_exactly_100_euros()
    {
        using var t = new TestApp();

        var manual = t.App.GetManualAccount();

        Assert.Equal(Accounts.ManualName, manual.Name);
        Assert.Equal(AccountKind.Manual, manual.Kind);
        Assert.Equal(Bookmakers.WinamaxFr, manual.Bookmaker);
        Assert.Equal(1, manual.CycleNumber);
        Assert.Equal(100m, manual.Balance);
        Assert.Equal(0m, manual.OpenStakes);
        Assert.Equal(0, manual.OpenBetCount);
        Assert.Empty(t.App.GetOpenBets(manual.Id));
    }

    [Fact]
    public async Task Restarting_the_app_keeps_a_single_manual_account_and_its_balance()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var manual = t.App.GetManualAccount();
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 10, PsgLyon, Psg)).Accepted);

        using var restarted = t.OpenAnother();

        var account = Assert.Single(restarted.GetAccounts());
        Assert.Equal(manual.Id, account.Id);
        Assert.Equal(90m, account.Balance);
        Assert.Single(restarted.GetOpenBets(account.Id));
    }

    [Fact]
    public async Task A_single_bet_debits_the_stake_and_freezes_the_odds_of_the_latest_capture()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var manual = t.App.GetManualAccount();
        var snapshotId = t.App.GetUpcomingEvents().Single(e => e.EventId == PsgLyon).SnapshotId;

        var result = t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 10, PsgLyon, Psg));

        Assert.True(result.Accepted);
        Assert.Null(result.Rejection);
        var bet = result.Bet!;
        Assert.Equal(manual.Id, bet.AccountId);
        Assert.Equal(1, bet.CycleNumber);
        Assert.Equal(TestApp.Morning, bet.PlacedAt);
        Assert.Equal(10m, bet.Stake);
        Assert.Equal(Bookmakers.WinamaxFr, bet.Bookmaker);
        Assert.Equal(BetStatus.Open, bet.Status);
        Assert.Equal(1.55m, bet.TotalOdds);
        Assert.Equal(15.50m, bet.PotentialPayout);

        var selection = Assert.Single(bet.Selections);
        Assert.Equal(PsgLyon, selection.EventId);
        Assert.Equal(Psg, selection.Outcome);
        Assert.Equal(OutcomeKind.Home, selection.OutcomeKind);
        Assert.Equal(Markets.HeadToHead, selection.Market);
        Assert.Equal(1.55m, selection.Price);
        Assert.Equal(snapshotId, selection.SnapshotId);
        Assert.Equal(SelectionStatus.Open, selection.Status);
        Assert.Equal("Ligue 1 - France", selection.SportTitle);

        var after = t.App.GetManualAccount();
        Assert.Equal(90m, after.Balance);
        Assert.Equal(10m, after.OpenStakes);
        Assert.Equal(1, after.OpenBetCount);
        var open = Assert.Single(t.App.GetOpenBets(manual.Id));
        Assert.Equal(bet with { Selections = [] }, open with { Selections = [] });
        Assert.Equal(bet.Selections, open.Selections);
    }

    [Fact]
    public async Task The_odds_come_from_the_latest_capture_and_stay_frozen_afterwards()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var ct = TestContext.Current.CancellationToken;
        var manual = t.App.GetManualAccount();

        t.Clock.Advance(TimeSpan.FromHours(5));
        t.Api.AnswerFixture("/v4/sports/soccer_france_ligue_one/odds", "odds_soccer_france_ligue_one_later.json");
        await t.App.RunCollectorPassAsync(ct);
        var latestSnapshot = t.App.GetOddsHistory(PsgLyon)[^1].Id;

        var bet = t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 10, PsgLyon, "Lyon")).Bet!;
        Assert.Equal(5.6m, bet.Selections[0].Price);
        Assert.Equal(latestSnapshot, bet.Selections[0].SnapshotId);

        // A later capture with other odds does not change the bet.
        t.Clock.Advance(TimeSpan.FromHours(1));
        t.Api.AnswerFixture("/v4/sports/soccer_france_ligue_one/odds", "odds_soccer_france_ligue_one_morning.json");
        await t.App.RunCollectorPassAsync(ct);

        var stored = Assert.Single(t.App.GetOpenBets(manual.Id));
        Assert.Equal(5.6m, stored.Selections[0].Price);
        Assert.Equal(56m, stored.PotentialPayout);
    }

    [Fact]
    public async Task Several_bets_can_be_placed_until_the_balance_runs_out()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var manual = t.App.GetManualAccount();

        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 60, PsgLyon, "Draw")).Accepted);
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 40, OmLosc, "Marseille")).Accepted);

        var account = t.App.GetManualAccount();
        Assert.Equal(0m, account.Balance);
        Assert.Equal(100m, account.OpenStakes);
        Assert.Equal(2, account.OpenBetCount);
        Assert.Equal(["Marseille", "Draw"], t.App.GetOpenBets(manual.Id).Select(b => b.Selections[0].Outcome));

        var refused = t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 1, OmLosc, "Lille"));
        Assert.Equal(BetRejectionReason.InsufficientBalance, refused.Rejection);
    }

    public static TheoryData<string, decimal, string, string, BetRejectionReason> Refusals => new()
    {
        { "stake with cents", 2.5m, PsgLyon, Psg, BetRejectionReason.StakeNotWhole },
        { "zero stake", 0m, PsgLyon, Psg, BetRejectionReason.StakeBelowMinimum },
        { "negative stake", -5m, PsgLyon, Psg, BetRejectionReason.StakeBelowMinimum },
        { "stake above balance", 101m, PsgLyon, Psg, BetRejectionReason.InsufficientBalance },
        { "no Winamax odds for the event", 5m, ArsenalChelsea, "Arsenal", BetRejectionReason.NoOddsAtBookmaker },
        { "outcome not priced", 5m, PsgLyon, "Nantes", BetRejectionReason.NoOddsAtBookmaker },
        { "unknown event", 5m, "ev-unknown", Psg, BetRejectionReason.UnknownEvent },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Refused_bets_leave_the_account_untouched(
        string because, decimal stake, string eventId, string outcome, BetRejectionReason expected)
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var manual = t.App.GetManualAccount();

        var result = t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, stake, eventId, outcome));

        AssertRefused(t, result, expected, because);
    }

    [Fact]
    public async Task A_bet_on_an_event_that_has_started_is_refused()
    {
        using var t = await TestApp.AfterMorningPassAsync();
        var manual = t.App.GetManualAccount();
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero));

        var result = t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 5, OmLosc, "Marseille"));

        AssertRefused(t, result, BetRejectionReason.EventStarted, "kick-off reached");
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 5, PsgLyon, Psg)).Accepted);
    }

    [Fact]
    public async Task A_bet_for_an_unknown_account_is_refused()
    {
        using var t = await TestApp.AfterMorningPassAsync();

        var result = t.App.PlaceBet(PlaceBetRequest.Single(999, 5, PsgLyon, Psg));

        AssertRefused(t, result, BetRejectionReason.UnknownAccount, "no such account");
    }

    [Fact]
    public async Task An_empty_bet_slip_is_refused()
    {
        using var t = await TestApp.AfterMorningPassAsync();

        var result = t.App.PlaceBet(new PlaceBetRequest(t.App.GetManualAccount().Id, 5, []));

        AssertRefused(t, result, BetRejectionReason.NoSelection, "empty slip");
    }

    [Fact]
    public async Task Accumulators_are_not_accepted_yet()
    {
        using var t = await TestApp.AfterMorningPassAsync();

        var result = t.App.PlaceBet(new PlaceBetRequest(t.App.GetManualAccount().Id, 5,
            [new SelectionRequest(PsgLyon, Psg), new SelectionRequest(OmLosc, "Marseille")]));

        AssertRefused(t, result, BetRejectionReason.TooManySelections, "two selections");
    }

    private static void AssertRefused(TestApp t, PlaceBetResult result, BetRejectionReason expected, string because)
    {
        Assert.False(result.Accepted, because);
        Assert.Equal(expected, result.Rejection);
        Assert.False(string.IsNullOrWhiteSpace(result.Message), because);
        Assert.Null(result.Bet);

        var manual = t.App.GetManualAccount();
        Assert.Equal(100m, manual.Balance);
        Assert.Equal(0, manual.OpenBetCount);
        Assert.Empty(t.App.GetBets(manual.Id));
    }
}
