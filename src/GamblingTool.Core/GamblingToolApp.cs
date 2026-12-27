using GamblingTool.Core.Export;
using GamblingTool.Core.Logging;
using GamblingTool.Core.Odds;
using GamblingTool.Core.Storage;
using GamblingTool.Core.Strategies;

namespace GamblingTool.Core;

public sealed class GamblingToolOptions
{
    /// <summary>Path of the SQLite database file; created if missing.</summary>
    public required string DatabasePath { get; init; }

    /// <summary>The Odds API key. Only needed to run collector passes.</summary>
    public string? ApiKey { get; init; }

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>HTTP transport for the odds provider; null uses the default network stack.</summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>Base address of The Odds API; defaults to the public v4 endpoint.</summary>
    public Uri? OddsApiBaseAddress { get; init; }

    /// <summary>Monthly credit cap the collector never exceeds; null means no cap.</summary>
    public int? MonthlyCreditCap { get; init; }

    /// <summary>
    /// Share of the day's credit budget morning odds may use, in percent; the rest is kept for scores (so that bets
    /// get settled) and closings. 100 keeps nothing back. Only applies with a monthly cap.
    /// </summary>
    public int MorningOddsBudgetPercent { get; init; } = 100;

    /// <summary>Whether passes take closing captures (odds shortly before kick-off).</summary>
    public bool ClosingOddsEnabled { get; init; }

    /// <summary>
    /// Closing captures only for events with a bet, the only ones whose closing line value is measured: fewer
    /// credits, and no missed closing recorded for the others.
    /// </summary>
    public bool ClosingOddsOnlyForBets { get; init; }

    /// <summary>
    /// A sport is excluded from betting when its last N finished events all ended unsettleable (no result within
    /// 3 days). 0 disables the exclusion.
    /// </summary>
    public int SportExclusionThreshold { get; init; } = GamblingToolApp.DefaultSportExclusionThreshold;

    /// <summary>Bookmaker of the manual account.</summary>
    public string ManualBookmaker { get; init; } = Bookmakers.WinamaxFr;

    /// <summary>The strategy classes strategies can use; defaults to every strategy of the Core assembly.</summary>
    public StrategyCatalog? StrategyCatalog { get; init; }

    /// <summary>Where passes and API calls are logged; the API key is always masked. Null logs nothing.</summary>
    public IAppLog? Log { get; init; }
}

/// <summary>Outcome of <see cref="GamblingToolApp.CheckApiKeyAsync"/>.</summary>
public enum ApiKeyCheckStatus
{
    /// <summary>The Odds API accepted the key.</summary>
    Valid,

    /// <summary>The Odds API refused the key (401).</summary>
    Rejected,

    /// <summary>The key could not be checked: network down, API unavailable…</summary>
    Unchecked,
}

public sealed record ApiKeyCheck(ApiKeyCheckStatus Status, string? Detail = null);

/// <summary>Running a collector pass requires an API key and none is configured.</summary>
public sealed class MissingApiKeyException()
    : Exception("No The Odds API key is configured (settings.json, \"ApiKey\").");

/// <summary>
/// The application API: the single entry point used by the collector, the UI and the tests.
/// Commands change state; queries read it.
/// </summary>
public sealed class GamblingToolApp : IDisposable
{
    /// <summary>Morning captures cover events starting within this window.</summary>
    public static readonly TimeSpan CaptureWindow = TimeSpan.FromHours(24);

    /// <summary>Scores are only asked for events that kicked off at least this long ago.</summary>
    public static readonly TimeSpan ResultCheckDelay = TimeSpan.FromHours(2);

    /// <summary>How far back the scores feed goes (The Odds API: daysFrom 1 to 3).</summary>
    public const int ScoresDaysFrom = 3;

    /// <summary>An event without result this long after kick-off becomes unsettleable (treated as cancelled).</summary>
    public static readonly TimeSpan ResultDeadline = TimeSpan.FromDays(3);

    /// <summary>Default number of consecutive unsettleable events that excludes a sport from betting.</summary>
    public const int DefaultSportExclusionThreshold = 5;

    /// <summary>Closing captures cover the events kicking off within this window.</summary>
    public static readonly TimeSpan ClosingWindow = TimeSpan.FromMinutes(30);

    /// <summary>Missed closings are only looked for this far back.</summary>
    private static readonly TimeSpan ClosingLookBack = TimeSpan.FromDays(3);

    /// <summary>
    /// Scores wait while a game of the sport is still in play, one call then settling the evening, but no longer than
    /// this after the oldest awaiting kick-off.
    /// </summary>
    public static readonly TimeSpan ScoresMaxWait = TimeSpan.FromHours(12);

    /// <summary>A sport's scores are asked for at most once in this interval.</summary>
    public static readonly TimeSpan ScoresRecheckInterval = TimeSpan.FromHours(1);

    /// <summary>Open selections on an event moved later by more than this are voided.</summary>
    public static readonly TimeSpan PostponementLimit = TimeSpan.FromHours(48);

    private readonly GamblingStore _store;
    private readonly TimeProvider _time;
    private readonly HttpClient _http;
    private readonly IAppLog _log;
    private volatile string? _apiKey;
    private volatile IOddsProvider? _provider;
    private readonly int? _monthlyCreditCap;
    private readonly int _morningOddsBudgetPercent;
    private readonly string _lockPath;
    private readonly bool _closingOddsEnabled;
    private readonly int _sportExclusionThreshold;
    private readonly bool _closingOnlyForBets;
    private readonly StrategyCatalog _catalog;
    private readonly string _manualBookmaker;

    private GamblingToolApp(GamblingToolOptions options)
    {
        _time = options.TimeProvider;
        _monthlyCreditCap = options.MonthlyCreditCap;
        _morningOddsBudgetPercent = Math.Clamp(options.MorningOddsBudgetPercent, 0, 100);
        _closingOddsEnabled = options.ClosingOddsEnabled;
        _closingOnlyForBets = options.ClosingOddsOnlyForBets;
        _sportExclusionThreshold = Math.Max(0, options.SportExclusionThreshold);
        _store = new GamblingStore(options.DatabasePath);
        _lockPath = Path.GetFullPath(options.DatabasePath) + ".collector.lock";
        _store.EnsureManualAccount(_time.GetUtcNow());
        _manualBookmaker = string.IsNullOrWhiteSpace(options.ManualBookmaker)
            ? Bookmakers.WinamaxFr
            : options.ManualBookmaker;
        _store.SetManualBookmaker(_manualBookmaker);
        _catalog = options.StrategyCatalog ?? StrategyCatalog.CreateDefault();

        _log = new RedactingLog(options.Log ?? NullLog.Instance, () => [_apiKey]);
        _http = options.HttpHandler is null
            ? new HttpClient()
            : new HttpClient(options.HttpHandler, disposeHandler: false);
        _http.BaseAddress = options.OddsApiBaseAddress ?? TheOddsApiProvider.DefaultBaseAddress;
        _http.Timeout = TimeSpan.FromSeconds(30);
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            SetApiKey(options.ApiKey);
        }
    }

    public static GamblingToolApp Create(GamblingToolOptions options) => new(options);

    // ---- Commands ----

    /// <summary>Whether an API key is set, i.e. collector passes can run.</summary>
    public bool HasApiKey => _provider is not null;

    /// <summary>Uses this The Odds API key from now on (after the user entered it, for example).</summary>
    public void SetApiKey(string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        var key = apiKey.Trim();
        _apiKey = key;
        _provider = new TheOddsApiProvider(_http, key, _log);
    }

    /// <summary>
    /// Checks a key with the sports list, a call that costs no credit. Nothing is recorded but the log line.
    /// </summary>
    public async Task<ApiKeyCheck> CheckApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        var key = apiKey.Trim();
        var log = new RedactingLog(_log, () => [key]);
        try
        {
            await new TheOddsApiProvider(_http, key, log).GetSportsAsync(cancellationToken);
            log.Info("Clé API vérifiée : acceptée.");
            return new ApiKeyCheck(ApiKeyCheckStatus.Valid);
        }
        catch (OddsProviderException ex) when (ex.StatusCode == 401)
        {
            log.Warning("Clé API vérifiée : refusée par The Odds API.");
            return new ApiKeyCheck(ApiKeyCheckStatus.Rejected, ex.Message);
        }
        catch (OddsProviderException ex)
        {
            log.Warning($"Clé API non vérifiée : {ex.Message}");
            return new ApiKeyCheck(ApiKeyCheckStatus.Unchecked, ex.Message);
        }
    }

    /// <summary>
    /// Runs one collector pass. It works from the recorded state, not from the time of day, so it can run at any
    /// moment and as often as wanted: it only does what is left to do, within the day's credit budget
    /// (see <see cref="CreditUsage"/>).
    /// <list type="number">
    /// <item>Morning capture of the current window (<see cref="MorningWindows"/>): the first pass of the window lists
    /// sports and the events of the next 24 hours (free calls) and records the gaps since the previous capture; then
    /// the odds of the sports not captured yet are fetched, the sports with the most events first.</item>
    /// <item>Scores of the sports whose events kicked off at least <see cref="ResultCheckDelay"/> ago and still wait
    /// for a result, the sports with open bets first, each sport at most once per
    /// <see cref="ScoresRecheckInterval"/>.</item>
    /// <item>Settlement (wins, losses, cancellations, postponements, unsettleable events, recorded as lost scores).</item>
    /// <item>When enabled, closing captures (last priority): the odds of the sports with events kicking off within
    /// <see cref="ClosingWindow"/> that have no closing capture yet. Events that kicked off since the previous run
    /// without one are recorded as missed closings.</item>
    /// </list>
    /// Every run is recorded with its outcome. Only one pass runs at a time on a database
    /// (<see cref="CollectorBusyException"/> otherwise).
    /// </summary>
    public async Task<CollectorPassResult> RunCollectorPassAsync(CancellationToken cancellationToken = default)
    {
        if (_provider is not { } provider)
        {
            _log.Error("Passe refusée : aucune clé The Odds API configurée.");
            throw new MissingApiKeyException();
        }
        IDisposable passLock;
        try
        {
            passLock = AcquirePassLock();
        }
        catch (CollectorBusyException ex)
        {
            _log.Warning($"Passe refusée : {ex.Message}");
            throw;
        }
        using var _ = passLock;

        var now = _time.GetUtcNow();
        var runId = _store.StartRun(now, _closingOddsEnabled);
        _log.Info($"Passe {runId} démarrée (clôtures {(_closingOddsEnabled ? "activées" : "désactivées")}).");
        var usedBefore = _store.GetCreditUsage(_monthlyCreditCap, now).UsedToday;
        try
        {
            var result = await RunPassAsync(provider, now, usedBefore, runId, cancellationToken);
            _store.FinishRun(runId, _time.GetUtcNow(), CollectorRunOutcome.Succeeded, null, result.CreditsSpent,
                result.Credits);
            _log.Info($"Passe {runId} réussie : {result.EventsSeen} événements, {result.SnapshotsCaptured} captures " +
                $"du matin, {result.ClosingSnapshots} clôtures, {result.ScoreCalls} appels de scores, " +
                $"{result.CreditsSpent} crédits dépensés ({result.Credits.UsedToday}/{result.Credits.DayBudget} " +
                $"aujourd'hui, {result.Credits.UsedThisMonth}/{result.Credits.MonthlyCap} ce mois-ci).");
            foreach (var gap in result.NewGaps)
            {
                _log.Warning($"Trou de collecte {gap.Kind} : " + string.Join(" · ",
                    new[] { gap.SportKey, gap.EventId, gap.Detail }.Where(p => p is not null)));
            }
            return result;
        }
        catch (Exception ex)
        {
            var credits = _store.GetCreditUsage(_monthlyCreditCap, now);
            _store.FinishRun(runId, _time.GetUtcNow(), CollectorRunOutcome.Failed, ex.Message,
                credits.UsedToday - usedBefore, credits);
            _log.Error($"Passe {runId} en échec", ex);
            throw;
        }
    }

    private async Task<CollectorPassResult> RunPassAsync(IOddsProvider provider, DateTimeOffset now, int usedBefore,
        long runId, CancellationToken cancellationToken)
    {
        var until = now + CaptureWindow;
        var lastGap = _store.LastGapId();

        // 1. Morning capture of the current window.
        var window = MorningWindows.StartOf(now);
        int sportsListed = 0, sportsWithEvents = 0, eventsSeen = 0;
        var captureStarted = !_store.MorningCaptureExists(window);
        if (captureStarted)
        {
            var sports = await CallAsync(ApiCallKind.Sports, null, CreditCosts.Free,
                () => provider.GetSportsAsync(cancellationToken));
            _store.UpsertSports(sports);
            sportsListed = sports.Count;

            // Only the collected sports are listed: the others would get events without odds.
            var collected = _store.GetSportCollection(now, _sportExclusionThreshold).CollectedKeys;
            var listed = new List<(string SportKey, int EventCount)>();
            foreach (var sport in sports.Where(s => s.Active && !s.HasOutrights && collected.Contains(s.Key)))
            {
                var events = await CallAsync(ApiCallKind.Events, sport.Key, CreditCosts.Free,
                    () => provider.GetEventsAsync(sport.Key, now, until, cancellationToken));
                if (events.Count > 0)
                {
                    // Events are stored right away: nothing listed is lost, even if its odds never fit the budget.
                    _store.SaveEventsAndOdds(events, [], SnapshotKind.Morning, now);
                    listed.Add((sport.Key, events.Count));
                }
            }
            sportsWithEvents = listed.Count;
            eventsSeen = listed.Sum(l => l.EventCount);
            _store.StartMorningCapture(window, now, listed);
        }

        int snapshots = 0, oddsCalls = 0;
        var oddsSkipped = new List<string>();
        var collectedNow = _store.GetSportCollection(now, _sportExclusionThreshold).CollectedKeys;
        foreach (var sportKey in _store.GetPendingMorningSports(window))
        {
            if (!collectedNow.Contains(sportKey))
            {
                // Unchecked since the window's listing.
                _store.DropMorningSport(window, sportKey);
                continue;
            }
            if (!CanAffordMorningOdds())
            {
                oddsSkipped.Add(sportKey);
                continue;
            }
            var odds = await CallAsync(ApiCallKind.MorningOdds, sportKey, CreditCosts.Odds,
                () => provider.GetOddsAsync(sportKey, now, until, cancellationToken));
            oddsCalls++;
            snapshots += _store.SaveEventsAndOdds([], odds, SnapshotKind.Morning, now);
            _store.MarkMorningSportCaptured(window, sportKey, now);
        }

        // 2-3. Scores: sports with open bets first, then the others.
        var scoreCalls = 0;
        var scoresSkipped = new List<string>();
        var scoreErrors = new List<string>();
        foreach (var sportKey in _store.GetSportsAwaitingResults(
                     now - ResultCheckDelay, now - ResultDeadline, now - ScoresRecheckInterval, now,
                     now - ScoresMaxWait))
        {
            if (!CanAfford(CreditCosts.ScoresWithDaysFrom))
            {
                scoresSkipped.Add(sportKey);
                continue;
            }
            IReadOnlyList<ProviderScore> games;
            try
            {
                games = await CallAsync(ApiCallKind.Scores, sportKey, CreditCosts.ScoresWithDaysFrom,
                    () => provider.GetScoresAsync(sportKey, ScoresDaysFrom, cancellationToken));
            }
            catch (OddsProviderException ex) when (ex.IsRequestSpecific)
            {
                // A sport without scores feed must not stop the pass: its events end unsettleable, which counts
                // against its coverage and eventually excludes it from betting.
                _store.LogApiCall(now, ApiCallKind.Scores, sportKey, CreditCosts.ScoresWithDaysFrom,
                    provider.LastQuota ?? new ProviderQuota(null, null, 0));
                scoreErrors.Add(sportKey);
                continue;
            }
            scoreCalls++;
            _store.SaveScores(games, now);
        }

        // 4. Settlement.
        var settlement = _store.Settle(now, PostponementLimit, ResultDeadline);

        // 5. Strategies: dry strategy accounts refill, then each decides once on the window's morning capture.
        var strategies = RunStrategies(window, now);

        // 6. Closing captures, last in the budget.
        int closingCalls = 0, closingSnapshots = 0;
        var closingSkipped = new List<string>();
        if (_closingOddsEnabled)
        {
            var closingUntil = now + ClosingWindow;
            foreach (var (sportKey, eventIds) in _store.GetClosingDue(now, closingUntil, _closingOnlyForBets))
            {
                if (!CanAfford(CreditCosts.Odds))
                {
                    closingSkipped.Add(sportKey);
                    continue;
                }
                var odds = await CallAsync(ApiCallKind.ClosingOdds, sportKey, CreditCosts.Odds,
                    () => provider.GetOddsAsync(sportKey, now, closingUntil, cancellationToken));
                closingCalls++;
                closingSnapshots += _store.SaveClosing(eventIds, odds, now);
            }

            if (_store.PreviousClosingRunStart(runId) is { } previous)
            {
                var since = previous > now - ClosingLookBack ? previous : now - ClosingLookBack;
                _store.RecordMissedClosings(since, now, _closingOnlyForBets);
            }
        }

        var credits = _store.GetCreditUsage(_monthlyCreditCap, now);
        return new CollectorPassResult(now, sportsListed, sportsWithEvents, eventsSeen, snapshots, oddsCalls,
            scoreCalls, settlement, credits.UsedToday - usedBefore, oddsSkipped, scoresSkipped, credits, window,
            captureStarted, _store.GetCollectionGaps(lastGap), closingCalls, closingSnapshots, closingSkipped,
            scoreErrors, strategies);

        bool CanAfford(int cost) => _store.GetCreditUsage(_monthlyCreditCap, now).CanAfford(cost);

        // Morning odds stay within their share of the day's budget: the rest waits for scores and closings.
        bool CanAffordMorningOdds()
        {
            var usage = _store.GetCreditUsage(_monthlyCreditCap, now);
            return usage.CanAfford(CreditCosts.Odds) &&
                   (usage.DayBudget is not { } budget || _morningOddsBudgetPercent >= 100 ||
                    _store.GetMorningOddsCreditsToday(now) + CreditCosts.Odds <= budget * _morningOddsBudgetPercent / 100);
        }

        async Task<T> CallAsync<T>(ApiCallKind kind, string? sportKey, int estimatedCost, Func<Task<T>> call)
        {
            var result = await call();
            _store.LogApiCall(now, kind, sportKey, estimatedCost, provider.LastQuota);
            return result;
        }
    }

    /// <summary>
    /// What strategies bet on: upcoming events with odds, of the sports collected now only, so that a change of the
    /// collected sports applies at once, even to odds captured before it.
    /// </summary>
    private List<MarketEvent> CollectedMarket(DateTimeOffset now)
    {
        var collected = _store.GetSportCollection(now, _sportExclusionThreshold).CollectedKeys;
        return _store.GetMarketEvents(now).Where(e => collected.Contains(e.SportKey)).ToList();
    }

    private StrategyPassResult RunStrategies(DateTimeOffset window, DateTimeOffset now)
    {
        var assignments = _store.GetActiveAssignments();
        if (assignments.Count == 0)
        {
            return StrategyPassResult.None;
        }

        var refilled = 0;
        foreach (var (_, _, accountId) in assignments)
        {
            if (_store.GetAccount(accountId) is { IsDry: true } && _store.Refill(accountId, now).Accepted)
            {
                refilled++;
            }
        }

        // Decide on the morning odds: wait while the window's capture has not got any odds yet (budget).
        var (listed, captured) = _store.GetMorningCaptureProgress(window);
        if (!_store.MorningCaptureExists(window) || (listed > 0 && captured == 0))
        {
            return new StrategyPassResult(refilled, 0, 0, 0, 0);
        }

        int decided = 0, placed = 0, refused = 0, failed = 0, filtered = 0;
        IReadOnlyList<MarketEvent>? market = null;
        foreach (var (strategy, _, accountId) in assignments)
        {
            if (_store.HasDecided(window, accountId))
            {
                continue;
            }
            market ??= CollectedMarket(now);
            var (p, r, f, x, proposals) = Decide(strategy, accountId, market, window, now);
            _store.RecordDecision(window, accountId, now, proposals, p, r, f, x);
            decided++;
            placed += p;
            refused += r;
            failed += f;
            filtered += x;
        }
        return new StrategyPassResult(refilled, decided, placed, refused, failed, filtered);
    }

    /// <summary>
    /// One decision of one strategy account. The strategy sees the events that pass its match filters; each proposal
    /// must pass every filter, then the bet validation. Never throws: failures, filtered and refused proposals are
    /// logged.
    /// </summary>
    private (int Placed, int Refused, int Failed, int Filtered, int Proposals) Decide(StrategyView instance, long accountId,
        IReadOnlyList<MarketEvent> market, DateTimeOffset window, DateTimeOffset now)
    {
        var account = _store.GetAccount(accountId)!;
        IReadOnlyList<BetProposal> proposals;
        try
        {
            var strategy = _catalog.Create(instance.Strategy);
            var visible = StrategyFilters.FilterEvents(market, instance.Parameters, account.Bookmaker, now);
            proposals = strategy.Decide(new StrategyContext(now, visible, instance.Parameters,
                new StrategyAccountState(accountId, account.Name, account.Bookmaker, account.CycleNumber,
                    account.Balance, account.OpenBetCount, instance.Staking.StakeFor(account.Balance))))
                ?? [];
        }
        catch (Exception ex)
        {
            _store.LogStrategy(now, accountId, window, StrategyLogKind.Failed,
                $"La stratégie a échoué : {ex.GetType().Name} : {ex.Message}");
            return (0, 0, 1, 0, 0);
        }

        int placed = 0, refused = 0, filtered = 0;
        foreach (var proposal in proposals)
        {
            var filterReason = (proposal.Selections ?? [])
                .Select(sel => market.FirstOrDefault(m => m.EventId == sel.EventId) is { } e
                    ? StrategyFilters.SelectionRejection(e, sel.Outcome, instance.Parameters, account.Bookmaker, now)
                    : null)
                .FirstOrDefault(reason => reason is not null);
            if (filterReason is not null)
            {
                filtered++;
                _store.LogStrategy(now, accountId, window, StrategyLogKind.Filtered,
                    $"Proposition écartée par les filtres ({filterReason}) : {DescribeProposal(proposal, market)}.");
                continue;
            }

            PlaceBetResult result;
            try
            {
                // The stake follows the balance as bets are placed (percentage staking).
                var balance = _store.GetAccount(accountId)!.Balance;
                var stake = proposal.Stake ?? instance.Staking.StakeFor(balance);
                result = PlaceBet(new PlaceBetRequest(accountId, stake, proposal.Selections ?? []));
            }
            catch (Exception ex)
            {
                result = PlaceBetResult.Rejected(BetRejectionReason.NoSelection, $"Proposition illisible : {ex.Message}");
            }

            var what = DescribeProposal(proposal, market);
            if (result.Accepted)
            {
                placed++;
                _store.LogStrategy(now, accountId, window, StrategyLogKind.Placed,
                    string.Create(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                        $"Pari placé : {what}, {result.Bet!.Stake:0} € à {result.Bet.TotalOdds:0.00}."), result.Bet.Id);
            }
            else
            {
                refused++;
                _store.LogStrategy(now, accountId, window, StrategyLogKind.Refused,
                    $"Proposition refusée ({result.Rejection}) : {what}. {result.Message}");
            }
        }
        return (placed, refused, 0, filtered, proposals.Count);
    }

    private static string DescribeProposal(BetProposal proposal, IReadOnlyList<MarketEvent> market) =>
        string.Join(" + ", (proposal.Selections ?? []).Select(s =>
        {
            var e = market.FirstOrDefault(m => m.EventId == s.EventId);
            var match = e is null ? s.EventId : $"{e.HomeTeam} – {e.AwayTeam}";
            return $"{match} ({s.Outcome})";
        }));

    /// <summary>An exclusive lock file next to the database: one pass at a time, across processes.</summary>
    private FileStream AcquirePassLock()
    {
        try
        {
            return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            throw new CollectorBusyException();
        }
    }

    /// <summary>
    /// Places a bet for an account: one selection makes a single, 2 to <see cref="MaxSelections"/> selections on
    /// distinct events make an accumulator paying stake × product of the odds. Stakes are whole euros, at least 1 €, within the balance; the stake is
    /// debited immediately and each selection's odds are frozen from the bookmaker's latest snapshot.
    /// </summary>
    public PlaceBetResult PlaceBet(PlaceBetRequest request)
    {
        if (request.Selections.Count == 0)
        {
            return PlaceBetResult.Rejected(BetRejectionReason.NoSelection, "Le panier est vide.");
        }
        if (request.Selections.Count > MaxSelections)
        {
            return PlaceBetResult.Rejected(BetRejectionReason.TooManySelections,
                $"Un combiné compte au maximum {MaxSelections} sélections.");
        }
        if (request.Selections.Select(s => s.EventId).Distinct().Count() != request.Selections.Count)
        {
            return PlaceBetResult.Rejected(BetRejectionReason.DuplicateEvent,
                "Un combiné ne peut pas contenir deux sélections du même match.");
        }
        if (request.Stake != decimal.Truncate(request.Stake))
        {
            return PlaceBetResult.Rejected(BetRejectionReason.StakeNotWhole,
                "La mise doit être un montant entier en euros.");
        }
        if (request.Stake < Accounts.MinimumStake)
        {
            return PlaceBetResult.Rejected(BetRejectionReason.StakeBelowMinimum, "La mise minimale est de 1 €.");
        }

        return _store.PlaceBet(request, _time.GetUtcNow(), _sportExclusionThreshold);
    }

    /// <summary>Most selections allowed in one bet (an accumulator).</summary>
    public const int MaxSelections = 10;

    /// <summary>
    /// Refills a dry account (balance below 1 € and no open bet): its cycle closes and a new one starts with
    /// exactly 100 €. Refused otherwise.
    /// </summary>
    public RefillResult Refill(long accountId) => _store.Refill(accountId, _time.GetUtcNow());

    // ---- Exports ----

    /// <summary>
    /// Writes the bets placed in the period as CSV, one line per selection (an accumulator gives one line per
    /// selection, the bet columns repeated). Returns the number of lines, header excluded. Columns: docs/schema.md.
    /// </summary>
    public int ExportBets(TextWriter writer, ExportPeriod period, CsvFormat format = CsvFormat.Standard) =>
        Exports.WriteBets(_store, writer, period, format);

    /// <summary>
    /// Writes the odds captured in the period as CSV, one line per capture, bookmaker and outcome, with the
    /// capture kind and the event's result. Returns the number of lines, header excluded. Columns: docs/schema.md.
    /// </summary>
    public int ExportOdds(TextWriter writer, ExportPeriod period, CsvFormat format = CsvFormat.Standard) =>
        Exports.WriteOdds(_store, writer, period, format);

    /// <summary>Writes an export to a file, in the encoding of its format. Returns the number of lines.</summary>
    public int ExportToFile(string path, ExportKind kind, ExportPeriod period, CsvFormat format = CsvFormat.Standard)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var writer = new StreamWriter(path, append: false, CsvWriter.EncodingFor(format));
        return kind == ExportKind.Bets ? ExportBets(writer, period, format) : ExportOdds(writer, period, format);
    }

    // ---- Strategies ----

    /// <summary>
    /// Creates a strategy (<paramref name="id"/> null) or changes one in place: same strategy, same accounts, bets
    /// and history, renamed with it. New rules apply from the next decision; bets already placed keep theirs.
    /// </summary>
    public StrategySaveResult SaveStrategy(long? id, StrategyDefinition definition)
    {
        var name = definition.Name?.Trim() ?? "";
        var problem = ValidateStrategy(id, name, definition);
        if (problem is not null)
        {
            return StrategySaveResult.Rejected(problem);
        }
        var normalized = definition with { Name = name, Strategy = _catalog.Resolve(definition.Strategy) };

        if (id is null)
        {
            var created = _store.InsertStrategy(normalized, null, _time.GetUtcNow());
            return new StrategySaveResult(StrategySaveOutcome.Created, _store.GetStrategy(created),
                $"Stratégie « {name} » créée. Cochez les bookmakers sur lesquels elle doit parier.");
        }

        _store.UpdateStrategy(id.Value, normalized);
        var saved = _store.GetStrategy(id.Value)!;
        return new StrategySaveResult(StrategySaveOutcome.Updated, saved,
            saved.HasBets
                ? $"Stratégie « {saved.DisplayName} » enregistrée : les nouveaux réglages comptent dès sa prochaine " +
                  "décision, ses paris déjà placés et son historique restent."
                : $"Stratégie « {saved.DisplayName} » enregistrée.");
    }

    private string? ValidateStrategy(long? id, string name, StrategyDefinition definition)
    {
        if (id is { } existing)
        {
            var current = _store.GetStrategy(existing);
            if (current is null)
            {
                return "Stratégie introuvable.";
            }
            if (current.IsArchived)
            {
                return "Une stratégie archivée ne se modifie plus.";
            }
        }
        if (name.Length == 0)
        {
            return "Donnez un nom à la stratégie.";
        }
        if (name.Length > 60)
        {
            return "Nom trop long (60 caractères au plus).";
        }
        if (string.Equals(name, Accounts.ManualName, StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"\sv\d+$") || name.Contains(" · ", StringComparison.Ordinal))
        {
            return $"Nom « {name} » réservé : choisissez-en un autre.";
        }
        if (_store.StrategyNameTaken(name, id))
        {
            return $"Une autre stratégie s'appelle déjà « {name} ».";
        }
        if (string.IsNullOrWhiteSpace(definition.Strategy) || !_catalog.Contains(definition.Strategy))
        {
            return $"Type de stratégie inconnu « {definition.Strategy} » (disponibles : {string.Join(", ", _catalog.Names)}).";
        }
        var staking = definition.Staking;
        if (staking.Mode == StakingMode.Fixed &&
            (staking.Value < Accounts.MinimumStake || staking.Value != decimal.Truncate(staking.Value)))
        {
            return "Mise fixe invalide : un montant en euros entiers, 1 € minimum.";
        }
        if (staking.Mode == StakingMode.PercentOfBalance && (staking.Value <= 0 || staking.Value > 100))
        {
            return "Pourcentage de mise invalide : entre 0 et 100.";
        }

        var info = _catalog.Describe().Single(c => c.Name == _catalog.Resolve(definition.Strategy));
        foreach (var parameter in info.Parameters.Concat(StrategyFilters.ParameterInfos))
        {
            var present = definition.Parameters.Values.TryGetValue(parameter.Name, out var value);
            if (!present)
            {
                if (parameter.Required)
                {
                    return $"Paramètre « {parameter.Label} » obligatoire.";
                }
                continue;
            }
            var valid = parameter.Kind switch
            {
                StrategyParameterKind.Number => value.ValueKind == System.Text.Json.JsonValueKind.Number,
                StrategyParameterKind.Boolean => value.ValueKind is System.Text.Json.JsonValueKind.True
                    or System.Text.Json.JsonValueKind.False,
                StrategyParameterKind.Choice => value.ValueKind == System.Text.Json.JsonValueKind.String &&
                    (parameter.Choices ?? []).Any(c => c.Value == value.GetString()),
                _ => value.ValueKind == System.Text.Json.JsonValueKind.String,
            };
            if (!valid)
            {
                return parameter.Kind switch
                {
                    StrategyParameterKind.Number => $"Paramètre « {parameter.Label} » : un nombre est attendu.",
                    StrategyParameterKind.Boolean => $"Paramètre « {parameter.Label} » : oui ou non est attendu.",
                    StrategyParameterKind.Choice => $"Paramètre « {parameter.Label} » : choisir parmi " +
                        string.Join(", ", (parameter.Choices ?? []).Select(c => $"« {c.Label} »")) + ".",
                    _ => $"Paramètre « {parameter.Label} » : un texte est attendu.",
                };
            }
        }
        if (_catalog.Create(definition.Strategy) is IDescribedStrategy described &&
            described.Validate(definition.Parameters) is { } refusal)
        {
            return refusal;
        }
        return StrategyFilters.Validate(definition.Parameters);
    }

    /// <summary>
    /// Starts the simulation over: deletes every strategy, account and bet (manual ones included), gives the manual
    /// account a fresh 100 € cycle, then installs <see cref="StarterStrategies"/> on their bookmakers.
    /// The collected data (events, odds, scores) and the settings stay. Refused while a collector pass runs.
    /// </summary>
    public SimulationResetResult ResetSimulation()
    {
        IDisposable passLock;
        try
        {
            passLock = AcquirePassLock();
        }
        catch (CollectorBusyException ex)
        {
            return new SimulationResetResult(false, $"Remise à zéro impossible : {ex.Message}", []);
        }
        using var _ = passLock;

        var now = _time.GetUtcNow();
        _store.ResetSimulation();
        _store.EnsureManualAccount(now);
        _store.SetManualBookmaker(_manualBookmaker);
        var installed = new List<string>();
        foreach (var definition in StarterStrategies.All)
        {
            var saved = SaveStrategy(null, definition);
            if (saved.Strategy is { } strategy)
            {
                foreach (var bookmaker in StarterStrategies.Bookmakers)
                {
                    SetStrategyBookmaker(strategy.Id, bookmaker, true);
                }
                installed.Add(strategy.DisplayName);
            }
        }
        var where = string.Join(" et ", StarterStrategies.Bookmakers);
        _log.Info($"Simulation remise à zéro : {installed.Count} stratégies installées sur {where}.");
        return new SimulationResetResult(true,
            $"Simulation remise à zéro : comptes et paris effacés, {installed.Count} stratégies installées sur " +
            $"{where}. Les cotes et résultats collectés sont conservés.", installed);
    }

    /// <summary>Archives a strategy: it stops betting; its accounts, bets and journal stay.</summary>
    public void ArchiveStrategy(long id) => _store.ArchiveStrategy(id, _time.GetUtcNow());

    /// <summary>
    /// Takes an archived strategy out of the archive, with the same rules, accounts and history: it bets again from
    /// the next morning capture at every bookmaker where it has an account. Refused while a current strategy has the
    /// same name (e.g. its own later version). Returns why it was refused, or null.
    /// </summary>
    public string? ReactivateStrategy(long id)
    {
        if (_store.GetStrategy(id) is not { } strategy)
        {
            return "Stratégie introuvable.";
        }
        if (!strategy.IsArchived)
        {
            return $"« {strategy.DisplayName} » n'est pas archivée.";
        }
        if (_store.StrategyNameTaken(strategy.Name, id))
        {
            var current = _store.GetStrategies(includeArchived: false)
                .First(s => string.Equals(s.Name, strategy.Name, StringComparison.OrdinalIgnoreCase));
            return $"« {current.DisplayName} » porte déjà ce nom : archivez-la ou renommez-la d'abord.";
        }
        _store.ReactivateStrategy(id);
        return null;
    }

    /// <summary>
    /// Switches a strategy on or off at a bookmaker. Switched on for the first time, it gets its account there (100 €);
    /// an account switched off keeps its history and gets it back when switched on again. Returns why it was refused,
    /// or null.
    /// </summary>
    public string? SetStrategyBookmaker(long strategyId, string bookmaker, bool active)
    {
        if (_store.GetStrategy(strategyId) is not { } strategy)
        {
            return "Stratégie introuvable.";
        }
        if (strategy.IsArchived && active)
        {
            return "Une stratégie archivée ne parie plus.";
        }
        if (string.IsNullOrWhiteSpace(bookmaker))
        {
            return "Bookmaker manquant.";
        }
        _store.SetAssignment(strategyId, bookmaker.Trim(), active, _time.GetUtcNow());
        return null;
    }

    /// <summary>The current strategies, and the archived ones when asked.</summary>
    public IReadOnlyList<StrategyView> GetStrategies(bool includeArchived = false) => _store.GetStrategies(includeArchived);

    public StrategyView? GetStrategy(long id) => _store.GetStrategy(id);

    /// <summary>The filters every strategy can use, set in its parameters (see <see cref="StrategyFilters"/>).</summary>
    public IReadOnlyList<StrategyParameterInfo> GetStrategyFilters() => StrategyFilters.ParameterInfos;

    /// <summary>The strategy classes with their descriptions and parameters, for the strategy editor.</summary>
    public IReadOnlyList<StrategyClassInfo> GetStrategyClasses() => _catalog.Describe();

    /// <summary>The bookmakers priced in the last two weeks of captures, plus Winamax and those used by an account.</summary>
    public IReadOnlyList<string> GetBookmakers() => _store.GetKnownBookmakers(_time.GetUtcNow());

    // ---- Queries ----

    /// <summary>Credits used this month and today, the day's budget and what is left of it.</summary>
    public CreditUsage GetCreditUsage() => _store.GetCreditUsage(_monthlyCreditCap, _time.GetUtcNow());

    /// <summary>The strategy journal (bets placed, proposals refused, failures), newest first.</summary>
    public IReadOnlyList<StrategyLogEntry> GetStrategyLog(long? accountId = null, int limit = 200) =>
        _store.GetStrategyLog(accountId, limit);

    /// <summary>Upcoming events with every bookmaker's odds from their latest capture, as strategies see them.</summary>
    public IReadOnlyList<MarketEvent> GetMarketEvents() => _store.GetMarketEvents(_time.GetUtcNow());

    /// <summary>The latest collector runs, newest first.</summary>
    public IReadOnlyList<CollectorRunView> GetCollectorRuns(int limit = 20) => _store.GetRuns(limit);

    /// <summary>The latest collector run, or null if the collector never ran.</summary>
    public CollectorRunView? GetLastCollectorRun() => _store.GetRuns(1).FirstOrDefault();

    /// <summary>Every recorded collection gap, oldest first.</summary>
    public IReadOnlyList<CollectionGapView> GetCollectionGaps() => _store.GetCollectionGaps();

    /// <summary>Logged API calls made at or after <paramref name="since"/>, oldest first.</summary>
    public IReadOnlyList<ApiCallView> GetApiCalls(DateTimeOffset since) => _store.GetApiCalls(since);

    /// <summary>Every cycle of an account, oldest first, with its statistics.</summary>
    public IReadOnlyList<CycleView> GetCycles(long accountId) => _store.GetCycles(accountId);

    /// <summary>Balance after each movement of a cycle (the open one by default): the points of its curve.</summary>
    public IReadOnlyList<BalancePoint> GetBalanceHistory(long accountId, int? cycleNumber = null) =>
        _store.GetBalanceHistory(accountId, cycleNumber);

    /// <summary>Every account with the state of its open cycle; the manual account comes first.</summary>
    public IReadOnlyList<AccountSummary> GetAccounts() => _store.GetAccounts();

    /// <summary>
    /// Every account side by side (manual first, then strategies): ROI, bets, win rate, cycles used, net result and
    /// average gap with the closing odds. See <see cref="AccountComparison"/> for the formulas.
    /// </summary>
    public IReadOnlyList<AccountComparison> GetAccountComparison() =>
        _store.GetAccounts()
            .Select(a => AccountComparison.Of(a, _store.GetBets(a.Id, null), _store.GetCycles(a.Id).Count))
            .ToList();

    public AccountSummary? GetAccount(long accountId) => _store.GetAccount(accountId);

    /// <summary>The "Manuel" account, created with its first 100 € cycle on first start.</summary>
    public AccountSummary GetManualAccount() => _store.GetAccounts().First(a => a.Kind == AccountKind.Manual);

    /// <summary>Bets of an account, newest first; <paramref name="status"/> null means every bet.</summary>
    public IReadOnlyList<BetView> GetBets(long accountId, BetStatus? status = null) => _store.GetBets(accountId, status);

    /// <summary>Bets of an account still waiting for a result, newest first.</summary>
    public IReadOnlyList<BetView> GetOpenBets(long accountId) => GetBets(accountId, BetStatus.Open);

    /// <summary>Events that have not started yet, with the latest odds of the requested bookmaker.</summary>
    public IReadOnlyList<UpcomingEvent> GetUpcomingEvents(UpcomingEventsQuery? query = null)
    {
        var excluded = ExcludedSportKeys();
        return _store.GetUpcomingEvents(query ?? new UpcomingEventsQuery(), _time.GetUtcNow())
            .Select(e => excluded.Contains(e.SportKey) ? e with { SportExcluded = true } : e)
            .ToList();
    }

    /// <summary>Result coverage of every sport with stored events, and whether it is excluded from betting.</summary>
    /// <summary>Which sports the collector spends credits on, and every known sport.</summary>
    public SportCollection GetSportCollection() =>
        _store.GetSportCollection(_time.GetUtcNow(), _sportExclusionThreshold);

    /// <summary>Collects every sport, the sports without draw only, or the checked sports.</summary>
    public void SetSportCollectionMode(SportCollectionMode mode) => _store.SetSportCollectionMode(mode);

    /// <summary>Checks or unchecks sports for <see cref="SportCollectionMode.Selected"/>; false if one is unknown.</summary>
    public bool SetSportsSelected(IReadOnlyCollection<string> sportKeys, bool selected) =>
        _store.SetSportsSelected(sportKeys, selected);

    /// <summary>Credits morning odds may use today at most; null without monthly cap.</summary>
    public int? GetMorningOddsBudget() =>
        GetCreditUsage().DayBudget is { } budget ? budget * _morningOddsBudgetPercent / 100 : null;

    public IReadOnlyList<SportCoverage> GetSportCoverage() => _store.GetSportCoverage(_sportExclusionThreshold);

    private HashSet<string> ExcludedSportKeys() =>
        GetSportCoverage().Where(c => c.IsExcluded).Select(c => c.Key).ToHashSet();

    /// <summary>Sports with at least one upcoming event priced by the bookmaker.</summary>
    public IReadOnlyList<SportSummary> GetSportsWithUpcomingEvents(string bookmaker = Bookmakers.WinamaxFr)
    {
        var coverage = GetSportCoverage().ToDictionary(c => c.Key);
        return _store.GetSportsWithUpcomingEvents(bookmaker, _time.GetUtcNow())
            .Select(s => coverage.TryGetValue(s.Key, out var c)
                ? s with { Coverage = c.Coverage, IsExcluded = c.IsExcluded }
                : s)
            .ToList();
    }

    /// <summary>An event with its status and result, or null if unknown.</summary>
    public EventView? GetEvent(string eventId) => _store.GetEvent(eventId);

    /// <summary>Every stored snapshot of an event, oldest first, all bookmakers.</summary>
    public IReadOnlyList<OddsSnapshot> GetOddsHistory(string eventId) => _store.GetOddsHistory(eventId);

    public void Dispose() => _http.Dispose();
}
