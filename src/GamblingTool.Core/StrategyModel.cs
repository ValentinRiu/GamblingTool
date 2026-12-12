namespace GamblingTool.Core;

public enum StrategyLogKind
{
    /// <summary>A proposal was placed as a bet.</summary>
    Placed,

    /// <summary>A proposal was refused by the bet validation.</summary>
    Refused,

    /// <summary>The strategy threw, or is badly configured: nothing was placed.</summary>
    Failed,

    /// <summary>A proposal did not pass the strategy's filters and was not placed.</summary>
    Filtered,
}

/// <summary>One line of the strategy journal.</summary>
public sealed record StrategyLogEntry(
    long Id,
    DateTimeOffset At,
    long AccountId,
    string AccountName,
    DateTimeOffset? WindowStart,
    StrategyLogKind Kind,
    string Message,
    long? BetId);

/// <summary>What the strategies did during a pass.</summary>
public sealed record StrategyPassResult(int AccountsRefilled, int Decided, int Placed, int Refused, int Failed,
    int Filtered = 0)
{
    public static readonly StrategyPassResult None = new(0, 0, 0, 0, 0);
}

/// <summary>
/// A saved strategy. Changing the class, parameters or staking of a strategy that has bets makes a new version
/// (a new strategy with fresh accounts) and archives this one with its history.
/// </summary>
public sealed record StrategyView(
    long Id,
    string Name,
    int Version,
    string Strategy,
    Strategies.Staking Staking,
    Strategies.StrategyParameters Parameters,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ArchivedAt,
    long? PreviousVersionId,
    bool HasBets,
    IReadOnlyList<StrategyAssignmentView> Assignments)
{
    public bool IsArchived => ArchivedAt is not null;

    /// <summary>The name, with the version from v2 on: "Outsiders v2".</summary>
    public string DisplayName => Version > 1 ? $"{Name} v{Version}" : Name;
}

/// <summary>A strategy assigned to a bookmaker: its account there, and whether it bets now.</summary>
public sealed record StrategyAssignmentView(string Bookmaker, long AccountId, bool Active);

public enum StrategySaveOutcome
{
    Created,
    Updated,

    /// <summary>The strategy had bets: a new version was created and the previous one archived.</summary>
    NewVersion,
    Rejected,
}

public sealed record StrategySaveResult(StrategySaveOutcome Outcome, StrategyView? Strategy, string? Message)
{
    public bool Accepted => Outcome != StrategySaveOutcome.Rejected;

    internal static StrategySaveResult Rejected(string message) => new(StrategySaveOutcome.Rejected, null, message);
}

/// <summary>The outcome of <c>ResetSimulation</c>: done or refused, a message, and the strategies installed.</summary>
public sealed record SimulationResetResult(bool Done, string Message, IReadOnlyList<string> InstalledStrategies);
