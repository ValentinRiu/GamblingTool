using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>Collector state: morning captures per window, runs and collection gaps.</summary>
internal sealed partial class GamblingStore
{
    public bool MorningCaptureExists(DateTimeOffset windowStart)
    {
        using var connection = Open();
        return Scalar(connection, null, "SELECT 1 FROM morning_captures WHERE window_start = $w;",
            ("$w", Iso.Format(windowStart))) is not null;
    }

    /// <summary>
    /// Records the start of a window's morning capture with the sports that have events (still to capture), and the
    /// gaps it reveals: windows without any capture since the previous one, a late start, and the sports of the
    /// previous window whose odds were never captured.
    /// </summary>
    public void StartMorningCapture(DateTimeOffset windowStart, DateTimeOffset now,
        IEnumerable<(string SportKey, int EventCount)> sports)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();

        var previous = Scalar(connection, tx, "SELECT MAX(window_start) FROM morning_captures;") as string;
        if (previous is not null)
        {
            var previousStart = Iso.Parse(previous);
            Execute(connection, tx, """
                INSERT INTO collection_gaps (kind, detected_at, window_start, sport_key, detail)
                SELECT 'MorningOddsMissed', $now, window_start, sport_key,
                       event_count || ' événement(s) sans cotes du matin (budget de crédits épuisé).'
                FROM morning_capture_sports WHERE window_start = $previous AND captured_at IS NULL;
                """,
                ("$now", Iso.Format(now)), ("$previous", previous));

            for (var missed = MorningWindows.Next(previousStart); missed < windowStart; missed = MorningWindows.Next(missed))
            {
                RecordGap(connection, tx, CollectionGapKind.MorningCaptureMissed, now, missed, null, null,
                    "Aucune passe du collecteur pendant cette fenêtre.");
            }
        }

        var delay = now - windowStart;
        if (delay > MorningWindows.LateAfter)
        {
            RecordGap(connection, tx, CollectionGapKind.MorningCaptureLate, now, windowStart, null, null,
                $"Capture du matin faite avec {FormatDelay(delay)} de retard.");
        }

        Execute(connection, tx, "INSERT INTO morning_captures (window_start, started_at) VALUES ($w, $now);",
            ("$w", Iso.Format(windowStart)), ("$now", Iso.Format(now)));
        foreach (var (sportKey, eventCount) in sports)
        {
            Execute(connection, tx, """
                INSERT INTO morning_capture_sports (window_start, sport_key, event_count) VALUES ($w, $sport, $count);
                """,
                ("$w", Iso.Format(windowStart)), ("$sport", sportKey), ("$count", eventCount));
        }
        tx.Commit();
    }

    /// <summary>Sports of a window whose morning odds are still to capture, the most events first.</summary>
    public IReadOnlyList<string> GetPendingMorningSports(DateTimeOffset windowStart)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT sport_key FROM morning_capture_sports
            WHERE window_start = $w AND captured_at IS NULL
            ORDER BY event_count DESC, sport_key;
            """;
        Bind(cmd, ("$w", Iso.Format(windowStart)));
        using var reader = cmd.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }

    public void MarkMorningSportCaptured(DateTimeOffset windowStart, string sportKey, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            UPDATE morning_capture_sports SET captured_at = $now WHERE window_start = $w AND sport_key = $sport;
            """,
            ("$now", Iso.Format(now)), ("$w", Iso.Format(windowStart)), ("$sport", sportKey));
        tx.Commit();
    }

    public long StartRun(DateTimeOffset now, bool closingEnabled)
    {
        using var connection = Open();
        return (long)Scalar(connection, null,
            "INSERT INTO collector_runs (started_at, outcome, closing_enabled) VALUES ($now, 'Running', $closing) RETURNING id;",
            ("$now", Iso.Format(now)), ("$closing", closingEnabled))!;
    }

    public void FinishRun(long runId, DateTimeOffset now, CollectorRunOutcome outcome, string? error,
        int? creditsSpent, CreditUsage credits)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            UPDATE collector_runs
            SET finished_at = $now, outcome = $outcome, error = $error, credits_spent = $spent,
                credits_left_today = $left, requests_remaining = $remaining
            WHERE id = $id;
            """,
            ("$id", runId), ("$now", Iso.Format(now)), ("$outcome", outcome.ToString()), ("$error", error),
            ("$spent", creditsSpent), ("$left", credits.AvailableToday), ("$remaining", credits.ProviderRemaining));
        tx.Commit();
    }

    /// <summary>The latest runs, newest first.</summary>
    public IReadOnlyList<CollectorRunView> GetRuns(int limit)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, started_at, finished_at, outcome, error, credits_spent, credits_left_today, requests_remaining
            FROM collector_runs ORDER BY id DESC LIMIT $limit;
            """;
        Bind(cmd, ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var runs = new List<CollectorRunView>();
        while (reader.Read())
        {
            runs.Add(new CollectorRunView(
                reader.GetInt64(0),
                Iso.Parse(reader.GetString(1)),
                reader.IsDBNull(2) ? null : Iso.Parse(reader.GetString(2)),
                Enum.Parse<CollectorRunOutcome>(reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7)));
        }
        return runs;
    }

    public long LastGapId()
    {
        using var connection = Open();
        return Convert.ToInt64(Scalar(connection, null, "SELECT COALESCE(MAX(id), 0) FROM collection_gaps;"));
    }

    /// <summary>Gaps with an id above <paramref name="afterId"/>, oldest first.</summary>
    public IReadOnlyList<CollectionGapView> GetCollectionGaps(long afterId = 0)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, kind, detected_at, window_start, sport_key, event_id, detail
            FROM collection_gaps WHERE id > $after ORDER BY id;
            """;
        Bind(cmd, ("$after", afterId));
        using var reader = cmd.ExecuteReader();
        var gaps = new List<CollectionGapView>();
        while (reader.Read())
        {
            gaps.Add(new CollectionGapView(
                reader.GetInt64(0),
                Enum.Parse<CollectionGapKind>(reader.GetString(1)),
                Iso.Parse(reader.GetString(2)),
                reader.IsDBNull(3) ? null : Iso.Parse(reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }
        return gaps;
    }

    private static void RecordGap(SqliteConnection connection, SqliteTransaction tx, CollectionGapKind kind,
        DateTimeOffset now, DateTimeOffset? windowStart, string? sportKey, string? eventId, string? detail) =>
        Execute(connection, tx, """
            INSERT INTO collection_gaps (kind, detected_at, window_start, sport_key, event_id, detail)
            VALUES ($kind, $now, $w, $sport, $event, $detail);
            """,
            ("$kind", kind.ToString()), ("$now", Iso.Format(now)),
            ("$w", windowStart is { } w ? Iso.Format(w) : null), ("$sport", sportKey), ("$event", eventId),
            ("$detail", detail));

    private static string FormatDelay(TimeSpan delay) =>
        delay.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)delay.TotalHours} h {delay.Minutes:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{delay.Minutes} min");
}
