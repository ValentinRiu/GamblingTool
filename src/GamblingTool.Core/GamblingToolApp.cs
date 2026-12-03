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

    private GamblingToolApp(GamblingToolOptions options)
    {
        _time = options.TimeProvider;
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
    /// Runs one collector pass:
    /// <list type="number">
    /// <item>lists sports and the events of the next 24 hours (free calls), then captures the French bookmakers'
    /// h2h odds for the sports that have events;</item>
    /// <item>fetches the scores of the sports whose events kicked off at least <see cref="ResultCheckDelay"/> ago
    /// and still wait for a result;</item>
    /// <item>settles selections and bets (wins, losses, cancellations, postponements, unsettleable events).</item>
    /// </list>
    /// </summary>
    public async Task<CollectorPassResult> RunCollectorPassAsync(CancellationToken cancellationToken = default)
    {
        var provider = _provider ?? throw new MissingApiKeyException();
        var now = _time.GetUtcNow();
        var until = now + CaptureWindow;

        var sports = await provider.GetSportsAsync(cancellationToken);
        _store.UpsertSports(sports);

        int sportsWithEvents = 0, eventsSeen = 0, snapshots = 0, oddsCalls = 0;
        foreach (var sport in sports.Where(s => s.Active && !s.HasOutrights))
        {
            var events = await provider.GetEventsAsync(sport.Key, now, until, cancellationToken);
            if (events.Count == 0)
            {
                continue;
            }

            sportsWithEvents++;
            eventsSeen += events.Count;
            var odds = await provider.GetOddsAsync(sport.Key, now, until, cancellationToken);
            oddsCalls++;
            snapshots += _store.SaveEventsAndOdds(events, odds, SnapshotKind.Morning, now);
        }

        var scoreCalls = 0;
        foreach (var sportKey in _store.GetSportsAwaitingResults(now - ResultCheckDelay, now - ResultDeadline))
        {
            var games = await provider.GetScoresAsync(sportKey, ScoresDaysFrom, cancellationToken);
            scoreCalls++;
            _store.SaveScores(games, now);
        }

        var settlement = _store.Settle(now, PostponementLimit, ResultDeadline);

        return new CollectorPassResult(now, sports.Count, sportsWithEvents, eventsSeen, snapshots, oddsCalls,
            scoreCalls, settlement);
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
