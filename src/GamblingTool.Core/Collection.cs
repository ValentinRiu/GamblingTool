namespace GamblingTool.Core;

/// <summary>
/// Morning capture windows. A window starts every day at <see cref="MorningTime"/> in Paris and lasts until the next
/// one; its capture covers the events of the 24 hours after the pass that makes it.
/// </summary>
public static class MorningWindows
{
    /// <summary>Paris time at which a new morning capture becomes due.</summary>
    public static readonly TimeOnly MorningTime = new(8, 0);

    /// <summary>A capture made later than this after its window start is recorded as late.</summary>
    public static readonly TimeSpan LateAfter = TimeSpan.FromHours(1);

    /// <summary>Start (UTC) of the window <paramref name="now"/> falls in.</summary>
    public static DateTimeOffset StartOf(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(ParisTime.ToParis(now).DateTime);
        var start = ParisTime.At(today, MorningTime);
        return start <= now ? start : ParisTime.At(today.AddDays(-1), MorningTime);
    }

    /// <summary>Start of the window after the one starting at <paramref name="windowStart"/>.</summary>
    public static DateTimeOffset Next(DateTimeOffset windowStart) =>
        ParisTime.At(DateOnly.FromDateTime(ParisTime.ToParis(windowStart).DateTime).AddDays(1), MorningTime);
}

/// <summary>Kinds of collection gaps, kept so that statistics can account for missing data.</summary>
public enum CollectionGapKind
{
    /// <summary>No morning capture at all for a window (the PC was off, for instance).</summary>
    MorningCaptureMissed,

    /// <summary>The morning capture was made more than <see cref="MorningWindows.LateAfter"/> after its window start.</summary>
    MorningCaptureLate,

    /// <summary>A sport's morning odds were never captured in their window (the credit budget ran out).</summary>
    MorningOddsMissed,

    /// <summary>No result was obtained within 3 days of kick-off: the event became unsettleable.</summary>
    ScoresLost,

    /// <summary>A closing capture could not be made before kick-off.</summary>
    ClosingMissed,
}

public sealed record CollectionGapView(
    long Id,
    CollectionGapKind Kind,
    DateTimeOffset DetectedAt,
    DateTimeOffset? WindowStart,
    string? SportKey,
    string? EventId,
    string? Detail);

public enum CollectorRunOutcome
{
    Running,
    Succeeded,
    Failed,
}

/// <summary>One collector run: when, how it ended, and the credits left afterwards.</summary>
public sealed record CollectorRunView(
    long Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    CollectorRunOutcome Outcome,
    string? Error,
    int? CreditsSpent,
    int? CreditsLeftToday,
    int? RequestsRemaining);

/// <summary>Another collector pass is running on the same database.</summary>
public sealed class CollectorBusyException()
    : Exception("Une passe du collecteur est déjà en cours.");
