using GamblingTool.Core.Odds;
using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

internal sealed partial class GamblingStore
{
    /// <summary>Logs a call. Its cost is the provider's x-requests-last when reported, else the estimate.</summary>
    public void LogApiCall(DateTimeOffset at, ApiCallKind kind, string? sportKey, int estimatedCost, ProviderQuota? quota)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            INSERT INTO api_calls (at, kind, sport_key, estimated_cost, cost, requests_used, requests_remaining)
            VALUES ($at, $kind, $sport, $estimated, $cost, $used, $remaining);
            """,
            ("$at", Iso.Format(at)), ("$kind", kind.ToString()), ("$sport", sportKey),
            ("$estimated", estimatedCost), ("$cost", quota?.Last ?? estimatedCost),
            ("$used", quota?.Used), ("$remaining", quota?.Remaining));
        tx.Commit();
    }

    public CreditUsage GetCreditUsage(int? monthlyCap, DateTimeOffset now)
    {
        var utc = now.UtcDateTime;
        var monthStart = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
        // A budget day runs from one morning capture to the next (08:00 Paris), so that the night's closings and
        // scores never take the credits of the next morning capture. It never starts before the month.
        var windowStart = MorningWindows.StartOf(now);
        var dayStart = windowStart > monthStart ? windowStart : monthStart;

        using var connection = Open();
        var usedThisMonth = Convert.ToInt32(Scalar(connection, null,
            "SELECT COALESCE(SUM(cost), 0) FROM api_calls WHERE at >= $from;",
            ("$from", Iso.Format(monthStart))));
        var usedToday = Convert.ToInt32(Scalar(connection, null,
            "SELECT COALESCE(SUM(cost), 0) FROM api_calls WHERE at >= $from;",
            ("$from", Iso.Format(dayStart))));
        var remaining = Scalar(connection, null, """
            SELECT requests_remaining FROM api_calls
            WHERE at >= $from AND requests_remaining IS NOT NULL
            ORDER BY at DESC, id DESC LIMIT 1;
            """,
            ("$from", Iso.Format(monthStart)));

        return new CreditUsage(
            monthlyCap,
            usedThisMonth,
            usedToday,
            CreditUsage.ComputeDayBudget(monthlyCap, usedThisMonth - usedToday, dayStart),
            remaining is null or DBNull ? null : Convert.ToInt32(remaining));
    }

    /// <summary>Logged calls made at or after <paramref name="since"/>, oldest first.</summary>
    public IReadOnlyList<ApiCallView> GetApiCalls(DateTimeOffset since)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, at, kind, sport_key, estimated_cost, cost, requests_used, requests_remaining
            FROM api_calls WHERE at >= $since ORDER BY at, id;
            """;
        Bind(cmd, ("$since", Iso.Format(since)));
        using var reader = cmd.ExecuteReader();
        var calls = new List<ApiCallView>();
        while (reader.Read())
        {
            calls.Add(new ApiCallView(
                reader.GetInt64(0),
                Iso.Parse(reader.GetString(1)),
                Enum.Parse<ApiCallKind>(reader.GetString(2)),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7)));
        }
        return calls;
    }
}
