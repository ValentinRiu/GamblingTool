using GamblingTool.Core.Odds;
using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>SQLite persistence. One short-lived connection per operation.</summary>
internal sealed partial class GamblingStore
{
    private readonly string _connectionString;

    public GamblingStore(string databasePath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
        }.ToString();

        using var connection = Open();
        Schema.Migrate(connection);
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public void UpsertSports(IEnumerable<ProviderSport> sports)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        foreach (var sport in sports)
        {
            Execute(connection, tx, """
                INSERT INTO sports (key, sport_group, title, active, has_outrights)
                VALUES ($key, $group, $title, $active, $outrights)
                ON CONFLICT(key) DO UPDATE SET
                    sport_group = excluded.sport_group,
                    title = excluded.title,
                    active = excluded.active,
                    has_outrights = excluded.has_outrights;
                """,
                ("$key", sport.Key), ("$group", sport.Group), ("$title", sport.Title),
                ("$active", sport.Active), ("$outrights", sport.HasOutrights));
        }
        tx.Commit();
    }

    /// <summary>
    /// Stores the events of one sport and a snapshot per event that has odds, in one transaction.
    /// Returns the number of snapshots written.
    /// </summary>
    public int SaveEventsAndOdds(
        IEnumerable<ProviderEvent> events,
        IEnumerable<ProviderEventOdds> odds,
        SnapshotKind kind,
        DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();

        var oddsList = odds.ToList();
        foreach (var e in events.Concat(oddsList.Select(o => o.Event)))
        {
            UpsertEvent(connection, tx, e, now);
        }

        var snapshots = 0;
        foreach (var eventOdds in oddsList)
        {
            var prices = eventOdds.Bookmakers
                .SelectMany(b => b.Outcomes.Select(o => (Bookmaker: b, Outcome: o)))
                .ToList();
            if (prices.Count == 0)
            {
                continue;
            }

            var snapshotId = (long)Scalar(connection, tx, """
                INSERT INTO odds_snapshots (event_id, kind, captured_at)
                VALUES ($event, $kind, $at)
                RETURNING id;
                """,
                ("$event", eventOdds.Event.Id), ("$kind", kind.ToString()), ("$at", Iso.Format(now)))!;

            foreach (var (bookmaker, outcome) in prices)
            {
                Execute(connection, tx, """
                    INSERT OR REPLACE INTO odds_prices
                        (snapshot_id, bookmaker, market, outcome, price, bookmaker_updated_at)
                    VALUES ($snapshot, $bookmaker, $market, $outcome, $price, $updated);
                    """,
                    ("$snapshot", snapshotId), ("$bookmaker", bookmaker.BookmakerKey),
                    ("$market", bookmaker.Market), ("$outcome", outcome.Outcome), ("$price", outcome.Price),
                    ("$updated", bookmaker.LastUpdate is { } u ? Iso.Format(u) : null));
            }
            // What the sport's odds look like: a draw once seen marks it as three-way for good.
            var hasDraw = prices.Any(p => p.Bookmaker.Market == "h2h" && p.Outcome.Outcome == "Draw");
            Execute(connection, tx, "UPDATE sports SET has_draw = MAX(COALESCE(has_draw, 0), $draw) WHERE key = $sport;",
                ("$draw", hasDraw ? 1 : 0), ("$sport", eventOdds.Event.SportKey));
            snapshots++;
        }

        tx.Commit();
        return snapshots;
    }

    private static void UpsertEvent(SqliteConnection connection, SqliteTransaction tx, ProviderEvent e, DateTimeOffset now) =>
        Execute(connection, tx, """
            INSERT INTO events (id, sport_key, home_team, away_team, commence_time, original_commence_time, status,
                                first_seen_at, last_seen_at)
            VALUES ($id, $sport, $home, $away, $commence, $commence, $status, $now, $now)
            ON CONFLICT(id) DO UPDATE SET
                home_team = excluded.home_team,
                away_team = excluded.away_team,
                commence_time = excluded.commence_time,
                last_seen_at = excluded.last_seen_at;
            """,
            ("$id", e.Id), ("$sport", e.SportKey), ("$home", e.HomeTeam), ("$away", e.AwayTeam),
            ("$commence", Iso.Format(e.CommenceTime)), ("$status", EventStatus.Upcoming.ToString()),
            ("$now", Iso.Format(now)));

    public IReadOnlyList<UpcomingEvent> GetUpcomingEvents(UpcomingEventsQuery query, DateTimeOffset now)
    {
        using var connection = Open();
        var rows = new List<(string Id, string Sport, string SportTitle, string? Home, string? Away,
            DateTimeOffset Commence, long? SnapshotId, DateTimeOffset? CapturedAt)>();

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT e.id, e.sport_key, s.title, e.home_team, e.away_team, e.commence_time, snap.id, snap.captured_at
                FROM events e
                JOIN sports s ON s.key = e.sport_key
                LEFT JOIN odds_snapshots snap ON snap.id = (
                    SELECT os.id FROM odds_snapshots os
                    WHERE os.event_id = e.id
                      AND EXISTS (SELECT 1 FROM odds_prices p
                                  WHERE p.snapshot_id = os.id AND p.bookmaker = $bookmaker AND p.market = $market)
                    ORDER BY os.captured_at DESC, os.id DESC
                    LIMIT 1)
                WHERE e.commence_time > $now
                  AND e.status = 'Upcoming'
                  AND ($sport IS NULL OR e.sport_key = $sport)
                  AND ($includeWithout = 1 OR snap.id IS NOT NULL)
                ORDER BY e.commence_time, e.id;
                """;
            Bind(cmd, ("$bookmaker", query.Bookmaker), ("$market", Markets.HeadToHead), ("$now", Iso.Format(now)),
                ("$sport", query.SportKey), ("$includeWithout", query.IncludeEventsWithoutOdds));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    Iso.Parse(reader.GetString(5)),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    reader.IsDBNull(7) ? null : Iso.Parse(reader.GetString(7))));
            }
        }

        var prices = LoadPrices(connection, rows.Where(r => r.SnapshotId is not null).Select(r => r.SnapshotId!.Value),
            query.Bookmaker);

        return rows.Select(r => new UpcomingEvent(
                r.Id, r.Sport, r.SportTitle, r.Home, r.Away, r.Commence,
                r.SnapshotId is { } id && prices.TryGetValue(id, out var p)
                    ? OutcomeOrdering.Order(p, r.Home, r.Away)
                    : [],
                r.SnapshotId, r.CapturedAt))
            .ToList();
    }

    private static Dictionary<long, List<(string Outcome, decimal Price)>> LoadPrices(
        SqliteConnection connection, IEnumerable<long> snapshotIds, string bookmaker)
    {
        var result = new Dictionary<long, List<(string, decimal)>>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT snapshot_id, outcome, price FROM odds_prices
            WHERE snapshot_id = $snapshot AND bookmaker = $bookmaker AND market = $market;
            """;
        var snapshotParam = cmd.Parameters.Add("$snapshot", SqliteType.Integer);
        Bind(cmd, ("$bookmaker", bookmaker), ("$market", Markets.HeadToHead));
        foreach (var id in snapshotIds.Distinct())
        {
            snapshotParam.Value = id;
            using var reader = cmd.ExecuteReader();
            var list = new List<(string, decimal)>();
            while (reader.Read())
            {
                list.Add((reader.GetString(1), reader.GetDecimal(2)));
            }
            result[id] = list;
        }
        return result;
    }

    public IReadOnlyList<SportSummary> GetSportsWithUpcomingEvents(string bookmaker, DateTimeOffset now)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.key, s.title, COUNT(*)
            FROM events e
            JOIN sports s ON s.key = e.sport_key
            WHERE e.commence_time > $now
              AND EXISTS (SELECT 1 FROM odds_snapshots os
                          JOIN odds_prices p ON p.snapshot_id = os.id
                          WHERE os.event_id = e.id AND p.bookmaker = $bookmaker AND p.market = $market)
            GROUP BY s.key, s.title
            ORDER BY s.title;
            """;
        Bind(cmd, ("$now", Iso.Format(now)), ("$bookmaker", bookmaker), ("$market", Markets.HeadToHead));
        using var reader = cmd.ExecuteReader();
        var result = new List<SportSummary>();
        while (reader.Read())
        {
            result.Add(new SportSummary(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }
        return result;
    }

    public IReadOnlyList<OddsSnapshot> GetOddsHistory(string eventId)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT os.id, os.kind, os.captured_at, p.bookmaker, p.market, p.outcome, p.price
            FROM odds_snapshots os
            JOIN odds_prices p ON p.snapshot_id = os.id
            WHERE os.event_id = $event
            ORDER BY os.captured_at, os.id, p.bookmaker, p.market, p.outcome;
            """;
        Bind(cmd, ("$event", eventId));
        using var reader = cmd.ExecuteReader();
        var snapshots = new List<OddsSnapshot>();
        OddsSnapshot? current = null;
        List<BookmakerPrice>? prices = null;
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            if (current?.Id != id)
            {
                prices = [];
                current = new OddsSnapshot(id, eventId, Enum.Parse<SnapshotKind>(reader.GetString(1)),
                    Iso.Parse(reader.GetString(2)), prices);
                snapshots.Add(current);
            }
            prices!.Add(new BookmakerPrice(reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetDecimal(6)));
        }
        return snapshots;
    }

    /// <summary>Runs a statement; returns the number of rows it changed.</summary>
    private static int Execute(SqliteConnection connection, SqliteTransaction tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        Bind(cmd, parameters);
        return cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, SqliteTransaction? tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        Bind(cmd, parameters);
        return cmd.ExecuteScalar();
    }

    private static void Bind(SqliteCommand cmd, params (string Name, object? Value)[] parameters)
    {
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                bool b => b ? 1 : 0,
                _ => value,
            });
        }
    }
}
