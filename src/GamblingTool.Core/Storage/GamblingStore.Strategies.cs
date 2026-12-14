using System.Globalization;
using GamblingTool.Core.Strategies;
using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>Strategies, their accounts per bookmaker, decisions and journal.</summary>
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

    private const string StrategySql = """
        SELECT s.id, s.name, s.version, s.strategy, s.staking_mode, s.staking_value, s.parameters_json, s.created_at,
               s.archived_at, s.previous_id,
               EXISTS (SELECT 1 FROM bets b JOIN strategy_assignments sa ON sa.account_id = b.account_id
                       WHERE sa.strategy_id = s.id)
        FROM strategies s
        """;

    /// <summary>The strategies, current ones first then archived ones, by name and version.</summary>
    public IReadOnlyList<StrategyView> GetStrategies(bool includeArchived)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = StrategySql + """
             WHERE $all = 1 OR s.archived_at IS NULL
            ORDER BY s.archived_at IS NOT NULL, s.name COLLATE NOCASE, s.version;
            """;
        Bind(cmd, ("$all", includeArchived));
        return ReadStrategies(connection, cmd);
    }

    public StrategyView? GetStrategy(long id)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = StrategySql + " WHERE s.id = $id;";
        Bind(cmd, ("$id", id));
        return ReadStrategies(connection, cmd).SingleOrDefault();
    }

    private static List<StrategyView> ReadStrategies(SqliteConnection connection, SqliteCommand cmd)
    {
        var rows = new List<StrategyView>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(new StrategyView(
                    reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3),
                    new Staking(Enum.Parse<StakingMode>(reader.GetString(4)),
                        decimal.Parse(reader.GetString(5), CultureInfo.InvariantCulture)),
                    StrategyParameters.FromJson(reader.GetString(6)), Iso.Parse(reader.GetString(7)),
                    reader.IsDBNull(8) ? null : Iso.Parse(reader.GetString(8)),
                    reader.IsDBNull(9) ? null : reader.GetInt64(9), reader.GetInt64(10) == 1, []));
            }
        }

        using var assignments = connection.CreateCommand();
        assignments.CommandText = "SELECT strategy_id, bookmaker, account_id, active FROM strategy_assignments ORDER BY bookmaker;";
        var byStrategy = new Dictionary<long, List<StrategyAssignmentView>>();
        using (var reader = assignments.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (!byStrategy.TryGetValue(id, out var list))
                {
                    byStrategy[id] = list = [];
                }
                list.Add(new StrategyAssignmentView(reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3) == 1));
            }
        }
        return rows.Select(r => r with { Assignments = byStrategy.GetValueOrDefault(r.Id) ?? [] }).ToList();
    }

    /// <summary>Whether a current (not archived) strategy other than <paramref name="exceptId"/> has this name.</summary>
    public bool StrategyNameTaken(string name, long? exceptId)
    {
        using var connection = Open();
        return Scalar(connection, null, """
            SELECT 1 FROM strategies
            WHERE name = $name COLLATE NOCASE AND archived_at IS NULL AND ($except IS NULL OR id <> $except);
            """,
            ("$name", name), ("$except", exceptId)) is not null;
    }

    /// <summary>Saves a new strategy (a new version when <paramref name="previousId"/> is given). Returns its id.</summary>
    public long InsertStrategy(StrategyDefinition definition, long? previousId, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var id = (long)Scalar(connection, tx, """
            INSERT INTO strategies (name, version, strategy, staking_mode, staking_value, parameters_json, created_at,
                                    previous_id)
            VALUES ($name, $version, $strategy, $mode, $value, $parameters, $now, $previous)
            RETURNING id;
            """,
            ("$name", definition.Name), ("$version", NextVersion(connection, tx, definition.Name, null)),
            ("$strategy", definition.Strategy), ("$mode", definition.Staking.Mode.ToString()),
            ("$value", definition.Staking.Value.ToString(CultureInfo.InvariantCulture)),
            ("$parameters", definition.Parameters.ToJson()), ("$now", Iso.Format(now)), ("$previous", previousId))!;
        tx.Commit();
        return id;
    }

    /// <summary>Changes a strategy in place (it has no bets, or only its name changes); its accounts follow.</summary>
    public void UpdateStrategy(long id, StrategyDefinition definition)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var current = (string)Scalar(connection, tx, "SELECT name FROM strategies WHERE id = $id;", ("$id", id))!;
        if (!string.Equals(current, definition.Name, StringComparison.Ordinal))
        {
            Execute(connection, tx, "UPDATE strategies SET name = $name, version = $version WHERE id = $id;",
                ("$id", id), ("$name", definition.Name), ("$version", NextVersion(connection, tx, definition.Name, id)));
        }
        Execute(connection, tx, """
            UPDATE strategies SET strategy = $strategy, staking_mode = $mode, staking_value = $value,
                                  parameters_json = $parameters
            WHERE id = $id;
            """,
            ("$id", id), ("$strategy", definition.Strategy), ("$mode", definition.Staking.Mode.ToString()),
            ("$value", definition.Staking.Value.ToString(CultureInfo.InvariantCulture)),
            ("$parameters", definition.Parameters.ToJson()));
        SyncAccounts(connection, tx, id);
        tx.Commit();
    }

    /// <summary>Archives a strategy: it stops betting everywhere; its accounts and bets stay.</summary>
    public void ArchiveStrategy(long id, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, "UPDATE strategies SET archived_at = $now WHERE id = $id AND archived_at IS NULL;",
            ("$id", id), ("$now", Iso.Format(now)));
        Execute(connection, tx, "UPDATE strategy_assignments SET active = 0 WHERE strategy_id = $id;", ("$id", id));
        tx.Commit();
    }

    /// <summary>Takes a strategy out of the archive: it bets again at every bookmaker where it has an account.</summary>
    public void ReactivateStrategy(long id)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, "UPDATE strategies SET archived_at = NULL WHERE id = $id;", ("$id", id));
        Execute(connection, tx, "UPDATE strategy_assignments SET active = 1 WHERE strategy_id = $id;", ("$id", id));
        tx.Commit();
    }

    /// <summary>
    /// Switches a strategy on or off at a bookmaker. The first time, its account there is created with a first
    /// 100 € cycle; switched off and on again, it keeps the same account.
    /// </summary>
    public void SetAssignment(long strategyId, string bookmaker, bool active, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var existing = Scalar(connection, tx,
            "SELECT account_id FROM strategy_assignments WHERE strategy_id = $id AND bookmaker = $bookmaker;",
            ("$id", strategyId), ("$bookmaker", bookmaker));
        if (existing is not null)
        {
            Execute(connection, tx, """
                UPDATE strategy_assignments SET active = $active WHERE strategy_id = $id AND bookmaker = $bookmaker;
                """,
                ("$id", strategyId), ("$bookmaker", bookmaker), ("$active", active));
        }
        else if (active)
        {
            var accountId = (long)Scalar(connection, tx, """
                INSERT INTO accounts (name, kind, bookmaker, created_at)
                VALUES ($name, 'Strategy', $bookmaker, $now)
                RETURNING id;
                """,
                ("$name", $"{Guid.NewGuid():N}"), ("$bookmaker", bookmaker), ("$now", Iso.Format(now)))!;
            OpenCycle(connection, tx, accountId, 1, now);
            Execute(connection, tx, """
                INSERT INTO strategy_assignments (strategy_id, bookmaker, account_id, active)
                VALUES ($id, $bookmaker, $account, 1);
                """,
                ("$id", strategyId), ("$bookmaker", bookmaker), ("$account", accountId));
            SyncAccounts(connection, tx, strategyId);
        }
        tx.Commit();
    }

    /// <summary>The accounts that bet now: active assignments of current strategies.</summary>
    public IReadOnlyList<(StrategyView Strategy, string Bookmaker, long AccountId)> GetActiveAssignments() =>
        GetStrategies(includeArchived: false)
            .SelectMany(s => s.Assignments.Where(a => a.Active).Select(a => (s, a.Bookmaker, a.AccountId)))
            .ToList();

    /// <summary>Bookmakers priced in the last two weeks of captures, used by an account, and Winamax.</summary>
    public IReadOnlyList<string> GetKnownBookmakers(DateTimeOffset now)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT p.bookmaker FROM odds_prices p
            JOIN odds_snapshots os ON os.id = p.snapshot_id AND os.captured_at >= $since
            UNION SELECT bookmaker FROM accounts
            UNION SELECT $winamax
            ORDER BY 1;
            """;
        Bind(cmd, ("$winamax", Bookmakers.WinamaxFr), ("$since", Iso.Format(now.AddDays(-14))));
        using var reader = cmd.ExecuteReader();
        var bookmakers = new List<string>();
        while (reader.Read())
        {
            bookmakers.Add(reader.GetString(0));
        }
        return bookmakers;
    }

    private static int NextVersion(SqliteConnection connection, SqliteTransaction tx, string name, long? exceptId) =>
        (int)(long)Scalar(connection, tx, """
            SELECT COALESCE(MAX(version), 0) + 1 FROM strategies
            WHERE name = $name COLLATE NOCASE AND ($except IS NULL OR id <> $except);
            """,
            ("$name", name), ("$except", exceptId))!;

    /// <summary>Account names ("Outsiders v2 · betclic_fr") and recorded settings follow the strategy.</summary>
    private static void SyncAccounts(SqliteConnection connection, SqliteTransaction tx, long strategyId)
    {
        Execute(connection, tx, """
            UPDATE accounts SET
                name = (SELECT s.name || CASE WHEN s.version > 1 THEN ' v' || s.version ELSE '' END || ' · ' || sa.bookmaker
                        FROM strategy_assignments sa JOIN strategies s ON s.id = sa.strategy_id
                        WHERE sa.account_id = accounts.id),
                strategy = (SELECT s.strategy FROM strategy_assignments sa JOIN strategies s ON s.id = sa.strategy_id
                            WHERE sa.account_id = accounts.id),
                settings_json = (SELECT json_object('Staking', json_object('Mode', s.staking_mode, 'Value', s.staking_value),
                                                    'Parameters', json(s.parameters_json))
                                 FROM strategy_assignments sa JOIN strategies s ON s.id = sa.strategy_id
                                 WHERE sa.account_id = accounts.id)
            WHERE id IN (SELECT account_id FROM strategy_assignments WHERE strategy_id = $id);
            """,
            ("$id", strategyId));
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
        int placed, int refused, int failed, int filtered)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            INSERT INTO strategy_decisions (window_start, account_id, decided_at, proposals, placed, refused, failed, filtered)
            VALUES ($w, $account, $now, $proposals, $placed, $refused, $failed, $filtered);
            """,
            ("$w", Iso.Format(windowStart)), ("$account", accountId), ("$now", Iso.Format(now)),
            ("$proposals", proposals), ("$placed", placed), ("$refused", refused), ("$failed", failed), ("$filtered", filtered));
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
