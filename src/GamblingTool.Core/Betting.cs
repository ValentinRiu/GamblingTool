namespace GamblingTool.Core;

public enum AccountKind
{
    /// <summary>The account used for bets placed by hand.</summary>
    Manual,

    /// <summary>An account driven by one strategy instance.</summary>
    Strategy,
}

public enum BetStatus
{
    Open,
    Won,
    Lost,
    Refunded,
}

public enum SelectionStatus
{
    Open,
    Won,
    Lost,
    Void,
}

public enum BalanceMovementKind
{
    Deposit,
    Stake,
    Winnings,
    Refund,
}

public static class Accounts
{
    public const string ManualName = "Manuel";

    /// <summary>Every cycle starts with exactly this deposit.</summary>
    public const decimal CycleDeposit = 100m;

    /// <summary>Smallest stake accepted, in euros. Stakes are whole euros.</summary>
    public const decimal MinimumStake = 1m;
}

/// <summary>A fictitious account and the state of its open cycle.</summary>
public sealed record AccountSummary(
    long Id,
    string Name,
    AccountKind Kind,
    string Bookmaker,
    int CycleNumber,
    decimal Balance,
    decimal OpenStakes,
    int OpenBetCount);

/// <summary>One pick of a bet: an outcome of an event.</summary>
public sealed record SelectionRequest(string EventId, string Outcome);

/// <summary>A bet to place. One selection makes a single bet; several make an accumulator.</summary>
public sealed record PlaceBetRequest(long AccountId, decimal Stake, IReadOnlyList<SelectionRequest> Selections)
{
    public static PlaceBetRequest Single(long accountId, decimal stake, string eventId, string outcome) =>
        new(accountId, stake, [new SelectionRequest(eventId, outcome)]);
}

public enum BetRejectionReason
{
    UnknownAccount,
    NoSelection,
    TooManySelections,
    DuplicateEvent,
    StakeNotWhole,
    StakeBelowMinimum,
    InsufficientBalance,
    UnknownEvent,
    EventStarted,
    NoOddsAtBookmaker,
}

/// <summary>Outcome of a bet placement: either the placed bet or why it was refused.</summary>
public sealed record PlaceBetResult(BetView? Bet, BetRejectionReason? Rejection, string? Message)
{
    public bool Accepted => Bet is not null;

    internal static PlaceBetResult Rejected(BetRejectionReason reason, string message) => new(null, reason, message);
}

public sealed record BetView(
    long Id,
    long AccountId,
    int CycleNumber,
    DateTimeOffset PlacedAt,
    decimal Stake,
    string Bookmaker,
    BetStatus Status,
    decimal TotalOdds,
    decimal PotentialPayout,
    decimal? Payout,
    DateTimeOffset? SettledAt,
    IReadOnlyList<SelectionView> Selections);

public sealed record SelectionView(
    long Id,
    string EventId,
    string SportTitle,
    string? HomeTeam,
    string? AwayTeam,
    DateTimeOffset CommenceTime,
    string Market,
    string Outcome,
    OutcomeKind OutcomeKind,
    decimal Price,
    long SnapshotId,
    SelectionStatus Status,
    VoidReason? VoidReason,
    int? HomeScore,
    int? AwayScore);

internal static class Money
{
    public static long ToCents(decimal euros) => (long)decimal.Round(euros * 100m, 0, MidpointRounding.AwayFromZero);

    public static decimal FromCents(long cents) => cents / 100m;

    /// <summary>Payout of a stake at the given odds, truncated to the cent (never rounded up in the player's favour).</summary>
    public static long PayoutCents(long stakeCents, decimal totalOdds) =>
        (long)decimal.Truncate(stakeCents * totalOdds);
}
