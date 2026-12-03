namespace GamblingTool.Core;

public enum StrategyLogKind
{
    /// <summary>A proposal was placed as a bet.</summary>
    Placed,

    /// <summary>A proposal was refused by the bet validation.</summary>
    Refused,

    /// <summary>The strategy threw, or is badly configured: nothing was placed.</summary>
    Failed,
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
public sealed record StrategyPassResult(int AccountsRefilled, int Decided, int Placed, int Refused, int Failed)
{
    public static readonly StrategyPassResult None = new(0, 0, 0, 0, 0);
}
