using GamblingTool.Core;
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

    private static StrategyDefinition OddsGapDefinition(string name, decimal minOdds, decimal minGap, Staking staking) =>
        new(name, "OddsGap", staking, StrategyParameters.Of(("MinOdds", minOdds), ("MinGap", minGap)));

    private static TestStrategy OddsGap(string name, decimal minOdds, decimal minGap, Staking staking,
        params string[] bookmakers) =>
        new(OddsGapDefinition(name, minOdds, minGap, staking), bookmakers.Length == 0 ? ["winamax_fr"] : bookmakers);

    private static TestStrategy Custom(string name, string strategy, Staking? staking = null) =>
        new(new StrategyDefinition(name, strategy, staking ?? Staking.FixedAmount(5), new StrategyParameters()), "winamax_fr");

    /// <summary>The account of a strategy at a bookmaker: "Outsiders · winamax_fr".</summary>
    private static AccountSummary Account(TestApp t, string name, string bookmaker = "winamax_fr") =>
        t.App.GetAccounts().Single(a => a.Name == $"{name} · {bookmaker}");

    private static StrategyView Strategy(TestApp t, string name) =>
        t.App.GetStrategies(includeArchived: true).Single(s => s.DisplayName == name);

    private static async Task<TestApp> MorningAsync(IReadOnlyList<TestStrategy> strategies, StrategyCatalog? catalog = null)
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
    public async Task A_strategy_on_two_bookmakers_bets_at_each_ones_odds_with_one_account_each()
    {
        using var t = await MorningAsync([OddsGap("Outsiders", 3, 0.15m, Staking.FixedAmount(5), "winamax_fr", "betclic_fr")]);

        // Winamax: Lyon 5.20 (Lille 3.40 is only 0.05 ahead). Betclic: Lyon 5.00 and Chelsea 3.80 (0.20 ahead).
        var winamax = t.App.GetOpenBets(Account(t, "Outsiders").Id);
        var betclic = t.App.GetOpenBets(Account(t, "Outsiders", "betclic_fr").Id);
        Assert.Equal([("Lyon", 5.20m, "winamax_fr")],
            winamax.Select(b => (b.Selections[0].Outcome, b.Selections[0].Price, b.Bookmaker)));
        Assert.Equal([("Chelsea", 3.80m, "betclic_fr"), ("Lyon", 5.00m, "betclic_fr")],
            betclic.Select(b => (b.Selections[0].Outcome, b.Selections[0].Price, b.Bookmaker)).OrderBy(x => x.Outcome));
        Assert.Equal(("betclic_fr", 90m), (Account(t, "Outsiders", "betclic_fr").Bookmaker,
            Account(t, "Outsiders", "betclic_fr").Balance));
    }

    [Fact]
    public async Task Percentage_staking_is_rounded_down_to_the_euro_with_a_minimum_of_1()
    {
        using var t = await MorningAsync([OddsGap("Pourcentage", 3, 0.15m, Staking.Percent(10), "betclic_fr")]);

        // 10 % of 100 € then 10 % of 90 €.
        Assert.Equal([9m, 10m], t.App.GetOpenBets(Account(t, "Pourcentage", "betclic_fr").Id).Select(b => b.Stake).Order());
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
        Assert.Equal(("Combiné · winamax_fr", "winamax_fr", 1, 100m, 10m),
            (seen.Account.Name, seen.Account.Bookmaker, seen.Account.CycleNumber, seen.Account.Balance,
                seen.Account.StakePerBet));
        Assert.Equal(TestApp.Morning, seen.Now);
    }

    [Fact]
    public void Invalid_strategies_are_refused_with_the_reason()
    {
        using var t = new TestApp(strategies: [OddsGap("Bon", 3, 0.5m, Staking.FixedAmount(5))]);
        string? Refusal(StrategyDefinition definition) => t.App.SaveStrategy(null, definition).Message;

        Assert.Equal("Une autre stratégie s'appelle déjà « bon ».",
            Refusal(OddsGapDefinition("bon", 3, 0.5m, Staking.FixedAmount(5))));
        Assert.Equal("Nom « Manuel » réservé : choisissez-en un autre.",
            Refusal(OddsGapDefinition("Manuel", 3, 0.5m, Staking.FixedAmount(5))));
        Assert.Equal("Nom « Bon v2 » réservé : choisissez-en un autre.",
            Refusal(OddsGapDefinition("Bon v2", 3, 0.5m, Staking.FixedAmount(5))));
        Assert.Equal("Donnez un nom à la stratégie.", Refusal(OddsGapDefinition("  ", 3, 0.5m, Staking.FixedAmount(5))));
        Assert.StartsWith("Type de stratégie inconnu « Nope »",
            Refusal(new StrategyDefinition("Inconnue", "Nope", Staking.FixedAmount(5), new StrategyParameters())));
        Assert.Equal("Mise fixe invalide : un montant en euros entiers, 1 € minimum.",
            Refusal(OddsGapDefinition("Mise", 3, 0.5m, Staking.FixedAmount(2.5m))));
        Assert.Equal("Pourcentage de mise invalide : entre 0 et 100.",
            Refusal(OddsGapDefinition("Pourcent", 3, 0.5m, Staking.Percent(150))));
        Assert.Equal("Paramètre « Écart minimal » obligatoire.",
            Refusal(new StrategyDefinition("Incomplet", "OddsGap", Staking.FixedAmount(5), StrategyParameters.Of(("MinOdds", 3)))));
        Assert.Equal("Paramètre « Cote minimale » : un nombre est attendu.",
            Refusal(new StrategyDefinition("Texte", "OddsGap", Staking.FixedAmount(5),
                StrategyParameters.Of(("MinOdds", "trois"), ("MinGap", 1)))));

        Assert.Equal(["Bon"], t.App.GetStrategies().Select(s => s.Name));
        Assert.Equal(["Manuel", "Bon · winamax_fr"], t.App.GetAccounts().Select(a => a.Name));
    }

    [Fact]
    public async Task Changing_a_strategy_that_has_bets_makes_a_new_version_and_archives_the_old_one()
    {
        using var t = await MorningAsync([OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5), "winamax_fr", "betclic_fr")]);
        var v1 = Strategy(t, "Outsiders");
        Assert.Null(t.App.SetStrategyBookmaker(v1.Id, "betclic_fr", active: false));

        var saved = t.App.SaveStrategy(v1.Id, OddsGapDefinition("Outsiders", 3, 0.15m, Staking.FixedAmount(2)));

        Assert.Equal(StrategySaveOutcome.NewVersion, saved.Outcome);
        Assert.Equal("« Outsiders » avait déjà des paris : elle est archivée avec son historique et « Outsiders v2 » " +
            "la remplace, avec un compte neuf de 100 € par bookmaker.", saved.Message);
        var v2 = saved.Strategy!;
        Assert.Equal(("Outsiders v2", 2, v1.Id), (v2.DisplayName, v2.Version, v2.PreviousVersionId));
        // Only the bookmakers switched on follow: Winamax, not Betclic.
        Assert.Equal([("winamax_fr", true)], v2.Assignments.Select(a => (a.Bookmaker, a.Active)));
        Assert.True(Strategy(t, "Outsiders").IsArchived);
        Assert.Equal(["Outsiders v2"], t.App.GetStrategies().Select(s => s.DisplayName));

        // The old account keeps its bet and stops; the new one starts at 100 € and bets on the same morning.
        var old = Account(t, "Outsiders");
        Assert.Equal((false, 95m), (old.IsActive, old.Balance));
        Assert.Single(t.App.GetBets(old.Id));
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var pass = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(1, pass.Strategies.Decided);
        var fresh = Account(t, "Outsiders v2");
        Assert.Equal((true, "OddsGap", 98m), (fresh.IsActive, fresh.Strategy, fresh.Balance));
        Assert.Single(t.App.GetBets(old.Id));

        // An archived version is not edited any more.
        Assert.Equal("Une stratégie archivée ne se modifie plus.",
            t.App.SaveStrategy(v1.Id, OddsGapDefinition("Outsiders", 2, 1, Staking.FixedAmount(5))).Message);
        Assert.Equal("Une stratégie archivée ne parie plus.", t.App.SetStrategyBookmaker(v1.Id, "winamax_fr", true));
    }

    [Fact]
    public async Task A_strategy_without_bets_or_only_renamed_is_changed_in_place()
    {
        using var t = await MorningAsync(
            [OddsGap("Prudente", 9, 0.5m, Staking.FixedAmount(5)), OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))]);
        var prudent = Strategy(t, "Prudente");
        var outsiders = Strategy(t, "Outsiders");

        // No bet yet: new parameters in place, same account.
        var changed = t.App.SaveStrategy(prudent.Id, OddsGapDefinition("Prudente", 8, 0.5m, Staking.Percent(2)));
        Assert.Equal(StrategySaveOutcome.Updated, changed.Outcome);
        Assert.Equal((prudent.Id, 8m, Staking.Percent(2)),
            (changed.Strategy!.Id, changed.Strategy.Parameters.Decimal("MinOdds"), changed.Strategy.Staking));
        Assert.Equal(prudent.Assignments[0].AccountId, changed.Strategy.Assignments[0].AccountId);

        // A bet already, but only the name changes: same version, accounts renamed with their bets.
        var renamed = t.App.SaveStrategy(outsiders.Id, OddsGapDefinition("Gros écarts", 3, 0.5m, Staking.FixedAmount(5)));
        Assert.Equal((StrategySaveOutcome.Updated, "Gros écarts"), (renamed.Outcome, renamed.Strategy!.DisplayName));
        Assert.Single(t.App.GetBets(Account(t, "Gros écarts").Id));
        Assert.Equal(2, t.App.GetStrategies(includeArchived: true).Count);
    }

    [Fact]
    public async Task A_strategy_switched_off_at_a_bookmaker_stops_betting_there_and_gets_its_account_back_when_switched_on()
    {
        using var t = await MorningAsync([OddsGap("Outsiders", 3, 0.5m, Staking.FixedAmount(5))]);
        var strategy = Strategy(t, "Outsiders");
        var account = Account(t, "Outsiders");
        Assert.Null(t.App.SetStrategyBookmaker(strategy.Id, "winamax_fr", active: false));
        Assert.False(Account(t, "Outsiders").IsActive);

        t.Api.NoNewEvents().Answer("/v4/sports/soccer_france_ligue_one/scores", "[]")
            .Answer("/v4/sports/soccer_epl/scores", "[]");
        t.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero));
        var off = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(0, off.Strategies.Decided);

        Assert.Null(t.App.SetStrategyBookmaker(strategy.Id, "winamax_fr", active: true));
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var on = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(1, on.Strategies.Decided);
        Assert.Equal(account.Id, Strategy(t, "Outsiders").Assignments.Single().AccountId);
        Assert.Equal(["Manuel", "Outsiders · winamax_fr"], t.App.GetAccounts().Select(a => a.Name));
    }

    [Fact]
    public async Task The_editor_gets_the_strategy_classes_with_their_parameters_and_the_known_bookmakers()
    {
        using var t = await MorningAsync([]);

        var oddsGap = t.App.GetStrategyClasses().Single(c => c.Name == "OddsGap");
        Assert.NotEmpty(oddsGap.Description);
        Assert.Equal([("MinOdds", true), ("MinGap", true), ("MaxOdds", false), ("Sport", false)],
            oddsGap.Parameters.Select(p => (p.Name, p.Required)));
        Assert.Equal(["betclic_fr", "winamax_fr"], t.App.GetBookmakers());

        // The full class name works too and is saved as the short one.
        var saved = t.App.SaveStrategy(null, new StrategyDefinition("Complet", "OddsGapStrategy", Staking.FixedAmount(1),
            StrategyParameters.Of(("MinOdds", 2), ("MinGap", 1))));
        Assert.Equal("OddsGap", saved.Strategy!.Strategy);
    }

    [Fact]
    public void Each_account_has_a_configurable_bookmaker_including_the_manual_one()
    {
        using var t = new TestApp(manualBookmaker: "betclic_fr");

        Assert.Equal("betclic_fr", t.App.GetManualAccount().Bookmaker);
    }

    private static TestStrategy WithParameters(string name, string strategy, string bookmaker,
        params (string Name, object Value)[] parameters) =>
        new(new StrategyDefinition(name, strategy, Staking.FixedAmount(5), StrategyParameters.Of(parameters)), bookmaker);

    private static TestStrategy OddsGapFiltered(string name, string bookmaker, params (string Name, object Value)[] filters) =>
        WithParameters(name, "OddsGap", bookmaker, [("MinOdds", 3), ("MinGap", 0.15m), .. filters]);

    [Fact]
    public async Task Match_filters_decide_which_events_a_strategy_sees()
    {
        // Wednesday 2 December, 08:00 in Paris. Winamax margins: OM-Lille 6.88 %, PSG-Lyon 7.01 %; Arsenal-Chelsea is
        // only priced by Betclic. Kick-offs in 10 h (OM-Lille), 12.75 h (PSG-Lyon) and 13 h (Arsenal-Chelsea).
        var seen = new Dictionary<string, IReadOnlyList<string>>();
        var catalog = StrategyCatalog.CreateDefault().Register("Seen", () => new ProposeStrategy(
            context => seen[context.Account.Name] = context.Events.Select(e => e.EventId).Order().ToList()));
        using var t = await MorningAsync(
        [
            WithParameters("Marge", "Seen", "winamax_fr", ("MaxMargin", 6.95m)),
            WithParameters("Délai", "Seen", "winamax_fr", ("MinHours", 11), ("MaxHours", 12.9m)),
            WithParameters("Deux bookmakers", "Seen", "winamax_fr", ("MinBookmakers", 2)),
            WithParameters("Week-end", "Seen", "winamax_fr", ("Days", "sam,dim")),
            WithParameters("Mercredi", "Seen", "winamax_fr", ("Days", "mer")),
        ], catalog);

        Assert.Equal([OmLosc], seen["Marge · winamax_fr"]);
        Assert.Equal([PsgLyon], seen["Délai · winamax_fr"]);
        Assert.Equal([PsgLyon], seen["Deux bookmakers · winamax_fr"]);
        Assert.Empty(seen["Week-end · winamax_fr"]);
        Assert.Equal([ArsenalChelsea, OmLosc, PsgLyon], seen["Mercredi · winamax_fr"]);
    }

    [Fact]
    public async Task Pick_filters_set_aside_proposals_and_log_why()
    {
        // OddsGap picks Lyon: 5.20 at Winamax (4 % above Betclic's 5.00), 5.00 at Betclic; and Chelsea 3.80 at Betclic.
        using var t = await MorningAsync(
        [
            OddsGapFiltered("Value 3", "winamax_fr", ("MinValue", 3)),
            OddsGapFiltered("Value 5", "winamax_fr", ("MinValue", 5)),
            OddsGapFiltered("Meilleure", "winamax_fr", ("BestPrice", true)) with { Bookmakers = ["winamax_fr", "betclic_fr"] },
            OddsGapFiltered("Domicile", "winamax_fr", ("Outcomes", "1")),
        ]);

        Assert.Single(t.App.GetOpenBets(Account(t, "Value 3").Id));
        Assert.Empty(t.App.GetOpenBets(Account(t, "Value 5").Id));
        Assert.Equal("Proposition écartée par les filtres (cote 4 % par rapport à la moyenne (5), moins de 5 %) : " +
            "Paris Saint Germain – Lyon (Lyon).", Assert.Single(t.App.GetStrategyLog(Account(t, "Value 5").Id)).Message);
        Assert.Single(t.App.GetOpenBets(Account(t, "Meilleure").Id));
        // At Betclic: Lyon is set aside (Winamax pays 5.20); Chelsea, priced by Betclic alone, is placed.
        var betclic = Account(t, "Meilleure", "betclic_fr");
        Assert.Equal(["Chelsea"], t.App.GetOpenBets(betclic.Id).Select(b => b.Selections[0].Outcome));
        Assert.Contains(t.App.GetStrategyLog(betclic.Id), l => l.Kind == StrategyLogKind.Filtered &&
            l.Message.StartsWith("Proposition écartée par les filtres (un autre bookmaker paie plus (5,2))"));
        var home = Assert.Single(t.App.GetStrategyLog(Account(t, "Domicile").Id));
        Assert.Equal((StrategyLogKind.Filtered, "Proposition écartée par les filtres (issue 2 non retenue) : " +
            "Paris Saint Germain – Lyon (Lyon)."), (home.Kind, home.Message));
    }

    [Fact]
    public async Task A_proposal_on_a_match_the_filters_hide_is_set_aside()
    {
        var catalog = StrategyCatalog.CreateDefault().Register("Blind", () => new ProposeStrategy(
            BetProposal.Single(OmLosc, "Marseille")));
        using var t = await MorningAsync([WithParameters("Aveugle", "Blind", "winamax_fr", ("MaxHours", 5))], catalog);

        var log = Assert.Single(t.App.GetStrategyLog(Account(t, "Aveugle").Id));
        Assert.Equal("Proposition écartée par les filtres (coup d'envoi dans 10 h, plus de 5 h) : Marseille – Lille (Marseille).",
            log.Message);
        Assert.Empty(t.App.GetOpenBets(Account(t, "Aveugle").Id));
    }

    [Fact]
    public void Filter_values_are_checked_when_a_strategy_is_saved()
    {
        using var t = new TestApp();
        string? Refusal(params (string Name, object Value)[] filters) => t.App.SaveStrategy(null,
            OddsGapFiltered("Filtrée", "winamax_fr", filters).Definition).Message;

        Assert.Equal("Filtre « Issues » : utilisez 1, N et 2, séparés par des virgules.", Refusal(("Outcomes", "X")));
        Assert.Equal("Filtre « Jours du match » : utilisez lun, mar, mer, jeu, ven, sam, dim, séparés par des virgules.",
            Refusal(("Days", "demain")));
        Assert.Equal("Filtres de délai : le délai min dépasse le délai max.", Refusal(("MinHours", 5), ("MaxHours", 2)));
        Assert.Equal("Paramètre « Meilleure cote du marché » : oui ou non est attendu.", Refusal(("BestPrice", "oui")));
        Assert.Equal("Filtre « Bookmakers min sur le match » : un nombre entier est attendu.", Refusal(("MinBookmakers", 1.5m)));
        Assert.Equal("Filtre « Marge max du bookmaker (%) » : une valeur positive est attendue.", Refusal(("MaxMargin", -1)));
        Assert.True(t.App.SaveStrategy(null, OddsGapFiltered("Valide", "winamax_fr",
            ("Outcomes", "1, n"), ("Days", "samedi,dim"), ("BestPrice", false)).Definition).Accepted);
        Assert.Equal(["MaxMargin", "MinValue", "BestPrice", "Outcomes", "MinHours", "MaxHours", "MinBookmakers", "Days",
                "NoDraw", "DrawOnly"],
            t.App.GetStrategyFilters().Select(f => f.Name));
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
