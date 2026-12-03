namespace GamblingTool.Core;

/// <summary>Why an odds snapshot was taken.</summary>
public enum SnapshotKind
{
    /// <summary>The morning capture covering the next 24 hours.</summary>
    Morning,

    /// <summary>The capture taken shortly before kick-off.</summary>
    Closing,
}

public enum EventStatus
{
    /// <summary>No result yet (not started, in play, or waiting for its score).</summary>
    Upcoming,

    /// <summary>Finished with a final score.</summary>
    Completed,

    /// <summary>Reported finished without a usable score: treated as cancelled.</summary>
    Cancelled,

    /// <summary>No result obtained within 3 days of kick-off: treated as cancelled.</summary>
    Unsettleable,
}

/// <summary>Why a selection was voided (counted at odds 1.00).</summary>
public enum VoidReason
{
    Cancelled,
    Postponed,
    Unsettleable,
    TieWithoutDraw,
}

/// <summary>An event with its result, if any.</summary>
public sealed record EventView(
    string Id,
    string SportKey,
    string? HomeTeam,
    string? AwayTeam,
    DateTimeOffset CommenceTime,
    EventStatus Status,
    int? HomeScore,
    int? AwayScore,
    IReadOnlyList<TeamScore> Scores,
    DateTimeOffset? ResultAt);

public sealed record TeamScore(string Name, string Score);

/// <summary>Role of an h2h outcome relative to the event's participants.</summary>
public enum OutcomeKind
{
    Home,
    Draw,
    Away,
    Other,
}

public static class Bookmakers
{
    public const string WinamaxFr = "winamax_fr";
}

public static class Markets
{
    public const string HeadToHead = "h2h";
}

/// <summary>An upcoming event with the odds of one bookmaker taken from its most recent snapshot.</summary>
public sealed record UpcomingEvent(
    string EventId,
    string SportKey,
    string SportTitle,
    string? HomeTeam,
    string? AwayTeam,
    DateTimeOffset CommenceTime,
    IReadOnlyList<OutcomeOdds> Odds,
    long? SnapshotId,
    DateTimeOffset? OddsCapturedAt,
    bool SportExcluded = false);

public sealed record OutcomeOdds(string Outcome, OutcomeKind Kind, decimal Price);

/// <summary>A sport that has upcoming events, for filtering, with its result coverage.</summary>
public sealed record SportSummary(
    string Key, string Title, int UpcomingEventCount, double? Coverage = null, bool IsExcluded = false);

/// <summary>
/// How well results come back for a sport: <see cref="SettledEvents"/> (a result was obtained, cancellation
/// included) out of <see cref="FinishedEvents"/> (settled or unsettleable). An excluded sport can no longer be bet
/// on; its odds are still collected and its scores still asked for, so it comes back once results return.
/// </summary>
public sealed record SportCoverage(string Key, string Title, int FinishedEvents, int SettledEvents, bool IsExcluded)
{
    /// <summary>Settled / finished, null before any event finished.</summary>
    public double? Coverage => FinishedEvents == 0 ? null : (double)SettledEvents / FinishedEvents;
}

/// <summary>One stored capture of an event's odds, across all bookmakers.</summary>
public sealed record OddsSnapshot(
    long Id, string EventId, SnapshotKind Kind, DateTimeOffset CapturedAt, IReadOnlyList<BookmakerPrice> Prices);

public sealed record BookmakerPrice(string Bookmaker, string Market, string Outcome, decimal Price);

public sealed record UpcomingEventsQuery
{
    /// <summary>Bookmaker whose odds are shown.</summary>
    public string Bookmaker { get; init; } = Bookmakers.WinamaxFr;

    /// <summary>Restrict to one sport; null means every sport.</summary>
    public string? SportKey { get; init; }

    /// <summary>When false (default), events without odds at <see cref="Bookmaker"/> are left out.</summary>
    public bool IncludeEventsWithoutOdds { get; init; }
}

/// <summary>What a collector pass did.</summary>
public sealed record CollectorPassResult(
    DateTimeOffset StartedAt,
    int SportsListed,
    int SportsWithEvents,
    int EventsSeen,
    int SnapshotsCaptured,
    int OddsCalls,
    int ScoreCalls,
    SettlementResult Settlement,
    int CreditsSpent,
    IReadOnlyList<string> OddsSkippedForBudget,
    IReadOnlyList<string> ScoresSkippedForBudget,
    CreditUsage Credits,
    DateTimeOffset MorningWindowStart,
    bool MorningCaptureStarted,
    IReadOnlyList<CollectionGapView> NewGaps,
    int ClosingCalls,
    int ClosingSnapshots,
    IReadOnlyList<string> ClosingSkippedForBudget,
    IReadOnlyList<string> ScoresRefused,
    StrategyPassResult Strategies);

/// <summary>What a settlement step did.</summary>
public sealed record SettlementResult(int SelectionsSettled, int BetsSettled, int EventsMarkedUnsettleable);
