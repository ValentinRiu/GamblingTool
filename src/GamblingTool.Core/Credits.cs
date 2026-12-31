namespace GamblingTool.Core;

/// <summary>What an API call was for. Sports and events listings are free.</summary>
public enum ApiCallKind
{
    Sports,
    Events,
    MorningOdds,
    Scores,
    ClosingOdds,
}

/// <summary>
/// Credit costs of The Odds API, estimated before a call: odds cost markets × regions (h2h × fr = 1) and nothing
/// when the sport has no event; scores cost 2 with <c>daysFrom</c>, 1 without. Listings are free.
/// </summary>
public static class CreditCosts
{
    public const int Odds = 1;
    public const int ScoresWithDaysFrom = 2;
    public const int Free = 0;

    /// <summary>Default monthly cap: The Odds API free plan.</summary>
    public const int FreePlanMonthlyCap = 500;
}

/// <summary>One logged call: its estimated and actual cost (x-requests-last) and the quota the API reported.</summary>
public sealed record ApiCallView(
    long Id,
    DateTimeOffset At,
    ApiCallKind Kind,
    string? SportKey,
    int EstimatedCost,
    int Cost,
    int? RequestsUsed,
    int? RequestsRemaining);

/// <summary>
/// Credit state at a moment. Months and days are UTC (The Odds API resets its quota each month).
/// A budget day runs from one morning capture to the next (08:00 Paris), never before the month (UTC) starts.
/// The day's budget is (monthly cap − credits used this month before today) / days left in the month, today included:
/// credits left unused one day are spread over the following days.
/// </summary>
public sealed record CreditUsage(
    int? MonthlyCap,
    int UsedThisMonth,
    int UsedToday,
    int? DayBudget,
    int? ProviderRemaining)
{
    /// <summary>Credits that can still be spent today; null when nothing limits spending.</summary>
    public int? AvailableToday
    {
        get
        {
            int? available = DayBudget is { } budget ? Math.Max(0, budget - UsedToday) : null;
            if (ProviderRemaining is { } remaining)
            {
                available = Math.Max(0, Math.Min(available ?? int.MaxValue, remaining));
            }
            return available;
        }
    }

    /// <summary>True when a call estimated at <paramref name="cost"/> credits fits in what is left today.</summary>
    public bool CanAfford(int cost) => cost <= 0 || AvailableToday is not { } available || cost <= available;

    /// <param name="dayStart">Start of the budget day: the morning window's start, or the month's if later.</param>
    internal static int? ComputeDayBudget(int? monthlyCap, int usedBeforeToday, DateTimeOffset dayStart)
    {
        if (monthlyCap is not { } cap)
        {
            return null;
        }
        var utc = dayStart.UtcDateTime;
        var daysLeft = DateTime.DaysInMonth(utc.Year, utc.Month) - utc.Day + 1;
        return Math.Max(0, cap - usedBeforeToday) / daysLeft;
    }
}
