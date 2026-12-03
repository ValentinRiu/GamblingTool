using GamblingTool.Core.Odds;
using GamblingTool.Core.Storage;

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

    /// <summary>Whether passes take closing captures (odds shortly before kick-off).</summary>
    public bool ClosingOddsEnabled { get; init; }

    /// <summary>
    /// A sport is excluded from betting when its last N finished events all ended unsettleable (no result within
    /// 3 days). 0 disables the exclusion.
    /// </summary>
    public int SportExclusionThreshold { get; init; } = GamblingToolApp.DefaultSportExclusionThreshold;
}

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

    /// <summary>A sport's scores are asked for at most once in this interval.</summary>
    public static readonly TimeSpan ScoresRecheckInterval = TimeSpan.FromHours(1);

    /// <summary>Open selections on an event moved later by more than this are voided.</summary>
    public static readonly TimeSpan PostponementLimit = TimeSpan.FromHours(48);

    private readonly GamblingStore _store;
    private readonly TimeProvider _time;
    private readonly HttpClient? _http;
    private readonly IOddsProvider? _provider;
    private readonly int? _monthlyCreditCap;
    private readonly string _lockPath;
    private readonly bool _closingOddsEnabled;
    private readonly int _sportExclusionThreshold;

    private GamblingToolApp(GamblingToolOptions options)
    {
        _time = options.TimeProvider;
        _monthlyCreditCap = options.MonthlyCreditCap;
        _closingOddsEnabled = options.ClosingOddsEnabled;
        _sportExclusionThreshold = Math.Max(0, options.SportExclusionThreshold);
        _store = new GamblingStore(options.DatabasePath);
        _lockPath = Path.GetFullPath(options.DatabasePath) + ".collector.lock";
        _store.EnsureManualAccount(_time.GetUtcNow());

        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            _http = options.HttpHandler is null
                ? new HttpClient()
                : new HttpClient(options.HttpHandler, disposeHandler: false);
            _http.BaseAddress = options.OddsApiBaseAddress ?? TheOddsApiProvider.DefaultBaseAddress;
            _http.Timeout = TimeSpan.FromSeconds(30);
            _provider = new TheOddsApiProvider(_http, options.ApiKey);
        }
    }

    public static GamblingToolApp Create(GamblingToolOptions options) => new(options);

    // ---- Commands ----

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
        var provider = _provider ?? throw new MissingApiKeyException();
        using var passLock = AcquirePassLock();

        var now = _time.GetUtcNow();
        var runId = _store.StartRun(now, _closingOddsEnabled);
        var usedBefore = _store.GetCreditUsage(_monthlyCreditCap, now).UsedToday;
        try
        {
            var result = await RunPassAsync(provider, now, usedBefore, runId, cancellationToken);
            _store.FinishRun(runId, _time.GetUtcNow(), CollectorRunOutcome.Succeeded, null, result.CreditsSpent,
                result.Credits);
            return result;
        }
        catch (Exception ex)
        {
            var credits = _store.GetCreditUsage(_monthlyCreditCap, now);
            _store.FinishRun(runId, _time.GetUtcNow(), CollectorRunOutcome.Failed, ex.Message,
                credits.UsedToday - usedBefore, credits);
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

            var listed = new List<(string SportKey, int EventCount)>();
            foreach (var sport in sports.Where(s => s.Active && !s.HasOutrights))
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
        foreach (var sportKey in _store.GetPendingMorningSports(window))
        {
            if (!CanAfford(CreditCosts.Odds))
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
                     now - ResultCheckDelay, now - ResultDeadline, now - ScoresRecheckInterval))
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

        // 5. Closing captures, last in the budget.
        int closingCalls = 0, closingSnapshots = 0;
        var closingSkipped = new List<string>();
        if (_closingOddsEnabled)
        {
            var closingUntil = now + ClosingWindow;
            foreach (var (sportKey, eventIds) in _store.GetClosingDue(now, closingUntil))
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
                _store.RecordMissedClosings(since, now);
            }
        }

        var credits = _store.GetCreditUsage(_monthlyCreditCap, now);
        return new CollectorPassResult(now, sportsListed, sportsWithEvents, eventsSeen, snapshots, oddsCalls,
            scoreCalls, settlement, credits.UsedToday - usedBefore, oddsSkipped, scoresSkipped, credits, window,
            captureStarted, _store.GetCollectionGaps(lastGap), closingCalls, closingSnapshots, closingSkipped,
            scoreErrors);

        bool CanAfford(int cost) => _store.GetCreditUsage(_monthlyCreditCap, now).CanAfford(cost);

        async Task<T> CallAsync<T>(ApiCallKind kind, string? sportKey, int estimatedCost, Func<Task<T>> call)
        {
            var result = await call();
            _store.LogApiCall(now, kind, sportKey, estimatedCost, provider.LastQuota);
            return result;
        }
    }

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

    // ---- Queries ----

    /// <summary>Credits used this month and today, the day's budget and what is left of it.</summary>
    public CreditUsage GetCreditUsage() => _store.GetCreditUsage(_monthlyCreditCap, _time.GetUtcNow());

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

    public void Dispose() => _http?.Dispose();
}
