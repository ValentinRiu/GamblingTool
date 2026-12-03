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

    /// <summary>Open selections on an event moved later by more than this are voided.</summary>
    public static readonly TimeSpan PostponementLimit = TimeSpan.FromHours(48);

    private readonly GamblingStore _store;
    private readonly TimeProvider _time;
    private readonly HttpClient? _http;
    private readonly IOddsProvider? _provider;
    private readonly int? _monthlyCreditCap;

    private GamblingToolApp(GamblingToolOptions options)
    {
        _time = options.TimeProvider;
        _monthlyCreditCap = options.MonthlyCreditCap;
        _store = new GamblingStore(options.DatabasePath);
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
    /// Runs one collector pass within the day's credit budget (see <see cref="CreditUsage"/>):
    /// <list type="number">
    /// <item>lists sports and the events of the next 24 hours (free calls), then captures the French bookmakers'
    /// h2h odds of the sports that have events, the sports with the most events first;</item>
    /// <item>fetches the scores of the sports whose events kicked off at least <see cref="ResultCheckDelay"/> ago
    /// and still wait for a result, the sports with open bets first;</item>
    /// <item>settles selections and bets (wins, losses, cancellations, postponements, unsettleable events).</item>
    /// </list>
    /// A paid call whose estimated cost does not fit in what is left of the day's budget is skipped.
    /// </summary>
    public async Task<CollectorPassResult> RunCollectorPassAsync(CancellationToken cancellationToken = default)
    {
        var provider = _provider ?? throw new MissingApiKeyException();
        var now = _time.GetUtcNow();
        var until = now + CaptureWindow;
        var usedBefore = _store.GetCreditUsage(_monthlyCreditCap, now).UsedToday;

        // 1. Morning odds: list everything for free, then pay for the busiest sports first.
        var sports = await CallAsync(ApiCallKind.Sports, null, CreditCosts.Free,
            () => provider.GetSportsAsync(cancellationToken));
        _store.UpsertSports(sports);

        var listed = new List<(string SportKey, IReadOnlyList<ProviderEvent> Events)>();
        foreach (var sport in sports.Where(s => s.Active && !s.HasOutrights))
        {
            var events = await CallAsync(ApiCallKind.Events, sport.Key, CreditCosts.Free,
                () => provider.GetEventsAsync(sport.Key, now, until, cancellationToken));
            if (events.Count > 0)
            {
                listed.Add((sport.Key, events));
            }
        }

        int snapshots = 0, oddsCalls = 0;
        var oddsSkipped = new List<string>();
        foreach (var (sportKey, events) in listed
                     .OrderByDescending(l => l.Events.Count)
                     .ThenBy(l => l.SportKey, StringComparer.Ordinal))
        {
            IReadOnlyList<ProviderEventOdds> odds = [];
            if (CanAfford(CreditCosts.Odds))
            {
                odds = await CallAsync(ApiCallKind.MorningOdds, sportKey, CreditCosts.Odds,
                    () => provider.GetOddsAsync(sportKey, now, until, cancellationToken));
                oddsCalls++;
            }
            else
            {
                oddsSkipped.Add(sportKey);
            }
            // Events are stored even without odds: nothing listed is lost.
            snapshots += _store.SaveEventsAndOdds(events, odds, SnapshotKind.Morning, now);
        }

        // 2-3. Scores: sports with open bets first, then the others.
        var scoreCalls = 0;
        var scoresSkipped = new List<string>();
        foreach (var sportKey in _store.GetSportsAwaitingResults(now - ResultCheckDelay, now - ResultDeadline))
        {
            if (!CanAfford(CreditCosts.ScoresWithDaysFrom))
            {
                scoresSkipped.Add(sportKey);
                continue;
            }
            var games = await CallAsync(ApiCallKind.Scores, sportKey, CreditCosts.ScoresWithDaysFrom,
                () => provider.GetScoresAsync(sportKey, ScoresDaysFrom, cancellationToken));
            scoreCalls++;
            _store.SaveScores(games, now);
        }

        var settlement = _store.Settle(now, PostponementLimit, ResultDeadline);

        var credits = _store.GetCreditUsage(_monthlyCreditCap, now);
        return new CollectorPassResult(now, sports.Count, listed.Count, listed.Sum(l => l.Events.Count), snapshots,
            oddsCalls, scoreCalls, settlement, credits.UsedToday - usedBefore, oddsSkipped, scoresSkipped, credits);

        bool CanAfford(int cost) => _store.GetCreditUsage(_monthlyCreditCap, now).CanAfford(cost);

        async Task<T> CallAsync<T>(ApiCallKind kind, string? sportKey, int estimatedCost, Func<Task<T>> call)
        {
            var result = await call();
            _store.LogApiCall(now, kind, sportKey, estimatedCost, provider.LastQuota);
            return result;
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

        return _store.PlaceBet(request, _time.GetUtcNow());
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
    public IReadOnlyList<UpcomingEvent> GetUpcomingEvents(UpcomingEventsQuery? query = null) =>
        _store.GetUpcomingEvents(query ?? new UpcomingEventsQuery(), _time.GetUtcNow());

    /// <summary>Sports with at least one upcoming event priced by the bookmaker.</summary>
    public IReadOnlyList<SportSummary> GetSportsWithUpcomingEvents(string bookmaker = Bookmakers.WinamaxFr) =>
        _store.GetSportsWithUpcomingEvents(bookmaker, _time.GetUtcNow());

    /// <summary>An event with its status and result, or null if unknown.</summary>
    public EventView? GetEvent(string eventId) => _store.GetEvent(eventId);

    /// <summary>Every stored snapshot of an event, oldest first, all bookmakers.</summary>
    public IReadOnlyList<OddsSnapshot> GetOddsHistory(string eventId) => _store.GetOddsHistory(eventId);

    public void Dispose() => _http?.Dispose();
}
