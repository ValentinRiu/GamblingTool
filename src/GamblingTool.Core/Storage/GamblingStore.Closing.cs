using GamblingTool.Core.Odds;

namespace GamblingTool.Core.Storage;

/// <summary>Closing captures: odds taken shortly before kick-off.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>
    /// Upcoming events kicking off in (now, until] whose closing odds were never asked for, grouped by sport, the
    /// sport with the earliest kick-off first.
    /// </summary>
    public IReadOnlyList<(string SportKey, IReadOnlyList<string> EventIds)> GetClosingDue(DateTimeOffset now,
        DateTimeOffset until, bool onlyWithBets = false)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.sport_key, e.id FROM events e
            WHERE e.status = 'Upcoming' AND e.commence_time > $now AND e.commence_time <= $until
              AND NOT EXISTS (SELECT 1 FROM closing_captures c WHERE c.event_id = e.id)
              AND ($onlyBets = 0 OR EXISTS (SELECT 1 FROM selections s WHERE s.event_id = e.id))
            ORDER BY e.commence_time, e.sport_key, e.id;
            """;
        Bind(cmd, ("$now", Iso.Format(now)), ("$until", Iso.Format(until)), ("$onlyBets", onlyWithBets));
        using var reader = cmd.ExecuteReader();
        var due = new List<(string SportKey, List<string> EventIds)>();
        while (reader.Read())
        {
            var sport = reader.GetString(0);
            var group = due.FindIndex(d => d.SportKey == sport);
            if (group < 0)
            {
                due.Add((sport, []));
                group = due.Count - 1;
            }
            due[group].EventIds.Add(reader.GetString(1));
        }
        return due.Select(d => (d.SportKey, (IReadOnlyList<string>)d.EventIds)).ToList();
    }

    /// <summary>
    /// Stores the closing snapshots of the requested events (other events in the answer are ignored) and marks
    /// every requested event as captured, priced or not, so that it is never asked for again. Returns the snapshots written.
    /// </summary>
    public int SaveClosing(IReadOnlyList<string> eventIds, IReadOnlyList<ProviderEventOdds> odds, DateTimeOffset now)
    {
        var wanted = odds.Where(o => eventIds.Contains(o.Event.Id)).ToList();
        var snapshots = SaveEventsAndOdds([], wanted, SnapshotKind.Closing, now);

        using var connection = Open();
        using var tx = connection.BeginTransaction();
        foreach (var eventId in eventIds)
        {
            Execute(connection, tx, """
                INSERT OR IGNORE INTO closing_captures (event_id, attempted_at, snapshot_id)
                VALUES ($event, $now,
                        (SELECT id FROM odds_snapshots
                         WHERE event_id = $event AND kind = 'Closing' AND captured_at = $now
                         ORDER BY id DESC LIMIT 1));
                """,
                ("$event", eventId), ("$now", Iso.Format(now)));
        }
        tx.Commit();
        return snapshots;
    }

    /// <summary>
    /// Records a ClosingMissed gap for each event that kicked off in (since, now] without closing capture, once.
    /// </summary>
    public void RecordMissedClosings(DateTimeOffset since, DateTimeOffset now, bool onlyWithBets = false)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var bounds = new (string, object?)[]
        {
            ("$since", Iso.Format(since)), ("$now", Iso.Format(now)), ("$onlyBets", onlyWithBets),
        };
        Execute(connection, tx, """
            INSERT INTO collection_gaps (kind, detected_at, sport_key, event_id, detail)
            SELECT 'ClosingMissed', $now, e.sport_key, e.id, 'Pas de capture de clôture avant le coup d''envoi.'
            FROM events e
            WHERE e.commence_time > $since AND e.commence_time <= $now
              AND NOT EXISTS (SELECT 1 FROM closing_captures c WHERE c.event_id = e.id)
              AND ($onlyBets = 0 OR EXISTS (SELECT 1 FROM selections s WHERE s.event_id = e.id));
            """, bounds);
        Execute(connection, tx, """
            INSERT INTO closing_captures (event_id, attempted_at, missed)
            SELECT e.id, $now, 1 FROM events e
            WHERE e.commence_time > $since AND e.commence_time <= $now
              AND NOT EXISTS (SELECT 1 FROM closing_captures c WHERE c.event_id = e.id)
              AND ($onlyBets = 0 OR EXISTS (SELECT 1 FROM selections s WHERE s.event_id = e.id));
            """, bounds);
        tx.Commit();
    }

    /// <summary>Start of the latest run before <paramref name="runId"/> made with closing captures enabled.</summary>
    public DateTimeOffset? PreviousClosingRunStart(long runId)
    {
        using var connection = Open();
        return Scalar(connection, null,
            "SELECT MAX(started_at) FROM collector_runs WHERE closing_enabled = 1 AND id < $id;",
            ("$id", runId)) is string at ? Iso.Parse(at) : null;
    }
}
