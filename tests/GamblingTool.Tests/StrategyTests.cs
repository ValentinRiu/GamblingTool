using System.Text.Json;
using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// Automatic strategies. Morning odds (2 December): PSG-Lyon at Winamax 1.55 / 4.30 / 5.20, at Betclic
/// 1.57 / 4.20 / 5.00; OM-Lille at Winamax 2.10 / 3.35 / 3.40; Arsenal-Chelsea at Betclic only, 1.95 / 3.60 / 3.80.
/// PSG beat Lyon 2-1.
/// </summary>
public sealed class StrategyTests
{
    private const string PsgLyon = "ev-l1-psg-lyon";
    private const string OmLosc = "ev-l1-om-losc";
    private const string ArsenalChelsea = "ev-epl-ars-che";
    private static readonly DateTimeOffset Evening = new(2026, 12, 2, 23, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StrategyInstance OddsGap(string name, decimal minOdds, decimal minGap, Staking staking,
        string bookmaker = "winamax_fr") =>
        new(name, "OddsGap", bookmaker, staking, StrategyParameters.Of(("MinOdds", minOdds), ("MinGap", minGap)));

    private static StrategyInstance Custom(string name, string strategy, Staking? staking = null) =>
        new(name, strategy, "winamax_fr", staking ?? Staking.FixedAmount(5), new StrategyParameters());

    private static AccountSummary Account(TestApp t, string name) => t.App.GetAccounts().Single(a => a.Name == name);

    private static async Task<TestApp> MorningAsync(IReadOnlyList<StrategyInstance> strategies, StrategyCatalog? catalog = null)
    {
        var t = new TestApp(strategies: strategies, catalog: catalog);
        await t.App.RunCollectorPassAsync(Ct);
        return t;
    }

    [Fact]
    public async Task The_example_strategy_bets_on_the_highest_odds_when_above_X_and_ahead_of_the_second_by_Y()
    {
        // Lyon 5.20 is above 3 and 0.90 ahead of the draw; Lille 3.40 is only 0.05 ahead; the EPL has no Winamax odds.
        using var t = await MorningAsync([OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))]);

        var account = Account(t, "Outsiders");
        var bet = Assert.Single(t.App.GetOpenBets(account.Id));
        Assert.Equal((PsgLyon, "Lyon", 5.20m, 5m), (bet.Selections[0].EventId, bet.Selections[0].Outcome,
            bet.Selections[0].Price, bet.Stake));
        Assert.Equal((AccountKind.Strategy, "winamax_fr", 95m), (account.Kind, account.Bookmaker, account.Balance));

        var log = Assert.Single(t.App.GetStrategyLog(account.Id));
        Assert.Equal(StrategyLogKind.Placed, log.Kind);
        Assert.Equal("Pari placé : Paris Saint Germain – Lyon (Lyon), 5 € à 5,20.", log.Message);
        Assert.Equal(bet.Id, log.BetId);

        // The manual account is not touched.
        Assert.Empty(t.App.GetOpenBets(t.App.GetManualAccount().Id));
    }

    [Fact]
    public async Task A_strategy_decides_once_per_morning_capture()
    {
        using var t = await MorningAsync([OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))]);

        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var again = await t.App.RunCollectorPassAsync(Ct);
        using (var restarted = t.OpenAnother())
        {
            t.Clock.Advance(TimeSpan.FromMinutes(30));
            await restarted.RunCollectorPassAsync(Ct);
        }

        Assert.Equal(0, again.Strategies.Decided);
        Assert.Single(t.App.GetBets(Account(t, "Outsiders").Id));

        // The next morning, a new capture: a new decision (nothing to bet on: no new event).
        t.Api.NoNewEvents().Answer("/v4/sports/soccer_france_ligue_one/scores", "[]")
            .Answer("/v4/sports/soccer_epl/scores", "[]");
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero));
        var nextDay = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(1, nextDay.Strategies.Decided);
        Assert.Single(t.App.GetBets(Account(t, "Outsiders").Id));
    }

    [Fact]
    public async Task Strategies_wait_until_the_morning_capture_has_odds()
    {
        // Budget 0: events are listed but no odds can be captured; the strategy must not decide on nothing.
        using var t = new TestApp(monthlyCreditCap: 0, strategies: [OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))]);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(0, pass.Strategies.Decided);
    }

    [Fact]
    public async Task Invalid_proposals_are_refused_and_logged_without_stopping_anything()
    {
        var catalog = StrategyCatalog.CreateDefault().Register("Sloppy", () => new ProposeStrategy(
            BetProposal.Single("ev-unknown", "X"),
            BetProposal.Single(PsgLyon, "Lyon", stake: 1000),
            BetProposal.Single(PsgLyon, "Lyon", stake: 2.5m),
            BetProposal.Single(OmLosc, "Marseille")));
        using var t = await MorningAsync(
            [Custom("Brouillon", "Sloppy"), OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))], catalog);

        var sloppy = Account(t, "Brouillon");
        var bet = Assert.Single(t.App.GetOpenBets(sloppy.Id));
        Assert.Equal(OmLosc, bet.Selections[0].EventId);
        Assert.Equal(
            [
                (StrategyLogKind.Refused, BetRejectionReason.UnknownEvent),
                (StrategyLogKind.Refused, BetRejectionReason.InsufficientBalance),
                (StrategyLogKind.Refused, BetRejectionReason.StakeNotWhole),
            ],
            t.App.GetStrategyLog(sloppy.Id).Where(l => l.Kind == StrategyLogKind.Refused).Reverse()
                .Select(l => (l.Kind, Enum.Parse<BetRejectionReason>(l.Message.Split('(', ')')[1]))));
        Assert.Single(t.App.GetOpenBets(Account(t, "Outsiders").Id));
        Assert.Equal(CollectorRunOutcome.Succeeded, t.App.GetLastCollectorRun()!.Outcome);
    }

    [Fact]
    public async Task A_crashing_strategy_is_logged_and_the_others_still_bet()
    {
        var catalog = StrategyCatalog.CreateDefault().Register("Crash", () => new CrashingStrategy());
        using var t = await MorningAsync(
            [Custom("Plantage", "Crash"), OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))], catalog);

        var failure = Assert.Single(t.App.GetStrategyLog(Account(t, "Plantage").Id));
        Assert.Equal(StrategyLogKind.Failed, failure.Kind);
        Assert.Contains("InvalidOperationException : boom", failure.Message);
        Assert.Single(t.App.GetOpenBets(Account(t, "Outsiders").Id));
        Assert.Equal(CollectorRunOutcome.Succeeded, t.App.GetLastCollectorRun()!.Outcome);
    }

    [Fact]
    public async Task A_missing_parameter_is_a_logged_failure()
    {
        using var t = await MorningAsync(
            [new StrategyInstance("Incomplet", "OddsGap", "winamax_fr", Staking.FixedAmount(5), StrategyParameters.Of(("MinOdds", 3)))]);

        var failure = Assert.Single(t.App.GetStrategyLog(Account(t, "Incomplet").Id));
        Assert.Contains("Paramètre numérique « MinGap » manquant ou invalide.", failure.Message);
    }

    [Fact]
    public async Task A_dry_strategy_account_refills_automatically_during_the_pass()
    {
        // All in on Lyon at 5.20; PSG wins 2-1: the account is dry after settlement and refills in the same pass.
        using var t = await MorningAsync([OddsGap("Tapis", 3, 0.5m, Staking.FixedAmount(100))]);
        Assert.Equal(0m, Account(t, "Tapis").Balance);
        t.Api.NoNewEvents()
            .AnswerFixture("/v4/sports/soccer_france_ligue_one/scores", "scores_soccer_france_ligue_one_final.json")
            .Answer("/v4/sports/soccer_epl/scores", "[]");
        t.Clock.SetUtcNow(Evening);

        var pass = await t.App.RunCollectorPassAsync(Ct);

        Assert.Equal(1, pass.Strategies.AccountsRefilled);
        var account = Account(t, "Tapis");
        Assert.Equal((2, 100m, 200m), (account.CycleNumber, account.Balance, account.TotalDeposited));
        Assert.Equal([0m, 100m], t.App.GetCycles(account.Id).Select(c => c.Balance));
        Assert.Equal(BetStatus.Lost, t.App.GetBets(account.Id).Single().Status);
    }

    [Fact]
    public async Task Two_instances_on_different_bookmakers_bet_at_their_own_odds()
    {
        using var t = await MorningAsync(
        [
            OddsGap("Winamax", 3, 0.15m, Staking.FixedAmount(5)),
            OddsGap("Betclic", 3, 0.15m, Staking.FixedAmount(5), bookmaker: "betclic_fr"),
        ]);

        // Winamax: Lyon 5.20 (Lille 3.40 is only 0.05 ahead). Betclic: Lyon 5.00 and Chelsea 3.80 (0.20 ahead).
        var winamax = t.App.GetOpenBets(Account(t, "Winamax").Id);
        var betclic = t.App.GetOpenBets(Account(t, "Betclic").Id);
        Assert.Equal([("Lyon", 5.20m, "winamax_fr")],
            winamax.Select(b => (b.Selections[0].Outcome, b.Selections[0].Price, b.Bookmaker)));
        Assert.Equal([("Chelsea", 3.80m, "betclic_fr"), ("Lyon", 5.00m, "betclic_fr")],
            betclic.Select(b => (b.Selections[0].Outcome, b.Selections[0].Price, b.Bookmaker)).OrderBy(x => x.Outcome));
        Assert.Equal("betclic_fr", Account(t, "Betclic").Bookmaker);
    }

    [Fact]
    public async Task Percentage_staking_is_rounded_down_to_the_euro_with_a_minimum_of_1()
    {
        using var t = await MorningAsync([OddsGap("Pourcentage", 3, 0.15m, Staking.Percent(10), bookmaker: "betclic_fr")]);

        // 10 % of 100 € then 10 % of 90 €.
        Assert.Equal([9m, 10m], t.App.GetOpenBets(Account(t, "Pourcentage").Id).Select(b => b.Stake).Order());
        Assert.Equal(1m, Staking.Percent(10).StakeFor(5m));
        Assert.Equal(3m, Staking.Percent(3.5m).StakeFor(99m));
        Assert.Equal(7m, Staking.FixedAmount(7).StakeFor(3m));
    }

    [Fact]
    public async Task A_strategy_can_propose_an_accumulator_and_sees_every_bookmaker()
    {
        StrategyContext? seen = null;
        var catalog = StrategyCatalog.CreateDefault().Register("Combo", () => new ProposeStrategy(
            context => seen = context,
            new BetProposal([new SelectionRequest(PsgLyon, "Paris Saint Germain"), new SelectionRequest(OmLosc, "Marseille")])));
        using var t = await MorningAsync([Custom("Combiné", "Combo", Staking.FixedAmount(10))], catalog);

        var bet = Assert.Single(t.App.GetOpenBets(Account(t, "Combiné").Id));
        Assert.Equal(2, bet.Selections.Count);
        Assert.Equal(1.55m * 2.10m, bet.TotalOdds);

        Assert.NotNull(seen);
        Assert.Equal([PsgLyon, OmLosc, ArsenalChelsea], seen.Events.Select(e => e.EventId).Order().Reverse());
        Assert.Equal(3.80m, seen.Events.Single(e => e.EventId == ArsenalChelsea).OddsAt("betclic_fr")[2].Price);
        Assert.Empty(seen.Events.Single(e => e.EventId == ArsenalChelsea).OddsAt("winamax_fr"));
        Assert.Equal(("Combiné", "winamax_fr", 1, 100m, 10m),
            (seen.Account.Name, seen.Account.Bookmaker, seen.Account.CycleNumber, seen.Account.Balance,
                seen.Account.StakePerBet));
        Assert.Equal(TestApp.Morning, seen.Now);
    }

    [Fact]
    public void Invalid_instances_are_skipped_with_a_warning()
    {
        using var t = new TestApp(strategies:
        [
            OddsGap("Bon", 3, 0.5m, Staking.FixedAmount(5)),
            OddsGap("Bon", 3, 0.5m, Staking.FixedAmount(5)),
            OddsGap("Manuel", 3, 0.5m, Staking.FixedAmount(5)),
            Custom("Inconnue", "Nope"),
            OddsGap("Mise", 3, 0.5m, Staking.FixedAmount(2.5m)),
            OddsGap("Pourcent", 3, 0.5m, Staking.Percent(150)),
        ]);

        Assert.Equal(["Manuel", "Bon"], t.App.GetAccounts().Select(a => a.Name));
        Assert.Equal(5, t.App.ConfigurationWarnings.Count);
        Assert.Contains(t.App.ConfigurationWarnings, w => w.StartsWith("Stratégie « Inconnue » ignorée : stratégie inconnue « Nope »"));
    }

    [Fact]
    public void Each_account_has_a_configurable_bookmaker_including_the_manual_one()
    {
        using var t = new TestApp(manualBookmaker: "betclic_fr");

        Assert.Equal("betclic_fr", t.App.GetManualAccount().Bookmaker);
    }

    [Fact]
    public void Strategy_instances_are_read_from_settings_json()
    {
        var directory = Path.Combine(Path.GetTempPath(), "gamblingtool-tests", Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(directory);
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(paths.SettingsPath, """
                {
                  "ApiKey": "abc",
                  "ManualBookmaker": "unibet_fr",
                  "Strategies": [
                    { "Name": "Outsiders", "Strategy": "OddsGap", "Bookmaker": "betclic_fr",
                      "Staking": { "Mode": "PercentOfBalance", "Value": 5 },
                      "Parameters": { "MinOdds": 3.0, "MinGap": 0.5, "Sport": "soccer" } },
                    { "Name": "Défaut", "Strategy": "OddsGap", "Parameters": { "MinOdds": 2, "MinGap": 1 } }
                  ]
                }
                """);

            var settings = AppSettings.Load(paths.SettingsPath);
            var instances = settings.ToStrategyInstances();

            Assert.Equal("unibet_fr", settings.ManualBookmaker);
            Assert.Equal(("Outsiders", "OddsGap", "betclic_fr", Staking.Percent(5)),
                (instances[0].Name, instances[0].Strategy, instances[0].Bookmaker, instances[0].Staking));
            Assert.Equal((3.0m, 0.5m, "soccer"), (instances[0].Parameters.Decimal("MinOdds"),
                instances[0].Parameters.Decimal("mingap"), instances[0].Parameters.String("Sport")));
            Assert.Equal(("winamax_fr", Staking.FixedAmount(1)), (instances[1].Bookmaker, instances[1].Staking));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class ProposeStrategy(Action<StrategyContext>? onDecide, params BetProposal[] proposals) : IStrategy
    {
        public ProposeStrategy(params BetProposal[] proposals) : this(null, proposals)
        {
        }

        public IReadOnlyList<BetProposal> Decide(StrategyContext context)
        {
            onDecide?.Invoke(context);
            return proposals;
        }
    }

    private sealed class CrashingStrategy : IStrategy
    {
        public IReadOnlyList<BetProposal> Decide(StrategyContext context) => throw new InvalidOperationException("boom");
    }
}
