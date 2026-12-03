using GamblingTool.Core.Strategies;

namespace GamblingTool.Core.Storage;

/// <summary>Strategy accounts, decisions and journal.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>Sets the bookmaker of the manual account (bets already placed keep theirs).</summary>
    public void SetManualBookmaker(string bookmaker)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, "UPDATE accounts SET bookmaker = $bookmaker WHERE kind = 'Manual';",
            ("$bookmaker", bookmaker));
        tx.Commit();
    }

    /// <summary>
    /// Creates the account of a strategy instance (with its first 100 € cycle) or updates its bookmaker and
    /// settings. The instance name identifies the account. Returns its id.
    /// </summary>
    public long EnsureStrategyAccount(StrategyInstance instance, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var settings = System.Text.Json.JsonSerializer.Serialize(new
        {
            instance.Strategy,
            Staking = new { Mode = instance.Staking.Mode.ToString(), instance.Staking.Value },
            Parameters = instance.Parameters.Values,
        });
        var existing = Scalar(connection, tx, "SELECT id FROM accounts WHERE name = $name AND kind = 'Strategy';",
            ("$name", instance.Name));
        long accountId;
        if (existing is long id)
        {
            accountId = id;
            Execute(connection, tx, """
                UPDATE accounts SET bookmaker = $bookmaker, strategy = $strategy, settings_json = $settings
                WHERE id = $id;
                """,
                ("$id", id), ("$bookmaker", instance.Bookmaker), ("$strategy", instance.Strategy),
                ("$settings", settings));
        }
        else
        {
            accountId = (long)Scalar(connection, tx, """
                INSERT INTO accounts (name, kind, bookmaker, created_at, strategy, settings_json)
                VALUES ($name, 'Strategy', $bookmaker, $now, $strategy, $settings)
                RETURNING id;
                """,
                ("$name", instance.Name), ("$bookmaker", instance.Bookmaker), ("$now", Iso.Format(now)),
                ("$strategy", instance.Strategy), ("$settings", settings))!;
            OpenCycle(connection, tx, accountId, 1, now);
        }
        tx.Commit();
        return accountId;
    }

    /// <summary>How many sports the window's morning capture listed, and how many have their odds.</summary>
    public (int Listed, int Captured) GetMorningCaptureProgress(DateTimeOffset windowStart)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*), COUNT(captured_at) FROM morning_capture_sports WHERE window_start = $w;
            """;
        Bind(cmd, ("$w", Iso.Format(windowStart)));
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    public bool HasDecided(DateTimeOffset windowStart, long accountId)
    {
        using var connection = Open();
        return Scalar(connection, null,
            "SELECT 1 FROM strategy_decisions WHERE window_start = $w AND account_id = $account;",
            ("$w", Iso.Format(windowStart)), ("$account", accountId)) is not null;
    }

    public void RecordDecision(DateTimeOffset windowStart, long accountId, DateTimeOffset now, int proposals,
        int placed, int refused, int failed)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            INSERT INTO strategy_decisions (window_start, account_id, decided_at, proposals, placed, refused, failed)
            VALUES ($w, $account, $now, $proposals, $placed, $refused, $failed);
            """,
            ("$w", Iso.Format(windowStart)), ("$account", accountId), ("$now", Iso.Format(now)),
            ("$proposals", proposals), ("$placed", placed), ("$refused", refused), ("$failed", failed));
        tx.Commit();
    }

    public void LogStrategy(DateTimeOffset at, long accountId, DateTimeOffset? windowStart, StrategyLogKind kind,
        string message, long? betId = null)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            INSERT INTO strategy_log (at, account_id, window_start, kind, message, bet_id)
            VALUES ($at, $account, $w, $kind, $message, $bet);
            """,
            ("$at", Iso.Format(at)), ("$account", accountId), ("$w", windowStart is { } w ? Iso.Format(w) : null),
            ("$kind", kind.ToString()), ("$message", message), ("$bet", betId));
        tx.Commit();
    }

    /// <summary>The journal, newest first, for one account or all of them.</summary>
    public IReadOnlyList<StrategyLogEntry> GetStrategyLog(long? accountId, int limit)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT l.id, l.at, l.account_id, a.name, l.window_start, l.kind, l.message, l.bet_id
            FROM strategy_log l JOIN accounts a ON a.id = l.account_id
            WHERE $account IS NULL OR l.account_id = $account
            ORDER BY l.id DESC LIMIT $limit;
            """;
        Bind(cmd, ("$account", accountId), ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var entries = new List<StrategyLogEntry>();
        while (reader.Read())
        {
            entries.Add(new StrategyLogEntry(
                reader.GetInt64(0), Iso.Parse(reader.GetString(1)), reader.GetInt64(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : Iso.Parse(reader.GetString(4)),
                Enum.Parse<StrategyLogKind>(reader.GetString(5)), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetInt64(7)));
        }
        return entries;
    }

    /// <summary>
    /// Events not started yet with the h2h odds of every bookmaker in their latest capture, soonest first.
    /// </summary>
    public IReadOnlyList<MarketEvent> GetMarketEvents(DateTimeOffset now)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.id, e.sport_key, s.title, e.home_team, e.away_team, e.commence_time, p.bookmaker, p.outcome, p.price
            FROM events e
            JOIN sports s ON s.key = e.sport_key
            JOIN odds_snapshots os ON os.id = (SELECT x.id FROM odds_snapshots x WHERE x.event_id = e.id
                                               ORDER BY x.captured_at DESC, x.id DESC LIMIT 1)
            JOIN odds_prices p ON p.snapshot_id = os.id AND p.market = $market
            WHERE e.status = 'Upcoming' AND e.commence_time > $now
            ORDER BY e.commence_time, e.id, p.bookmaker;
            """;
        Bind(cmd, ("$now", Iso.Format(now)), ("$market", Markets.HeadToHead));
        using var reader = cmd.ExecuteReader();
        var rows = new List<(string Id, string Sport, string Title, string? Home, string? Away, DateTimeOffset At,
            string Bookmaker, string Outcome, decimal Price)>();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                Iso.Parse(reader.GetString(5)), reader.GetString(6), reader.GetString(7), reader.GetDecimal(8)));
        }

        return rows.GroupBy(r => r.Id).Select(g =>
        {
            var first = g.First();
            var odds = g.GroupBy(r => r.Bookmaker).ToDictionary(
                b => b.Key,
                b => OutcomeOrdering.Order(b.Select(r => (r.Outcome, r.Price)), first.Home, first.Away));
            return new MarketEvent(first.Id, first.Sport, first.Title, first.Home, first.Away, first.At,
                odds.ToDictionary(o => o.Key, o => o.Value));
        }).ToList();
    }
}
