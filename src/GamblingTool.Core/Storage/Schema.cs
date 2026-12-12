using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>
/// Versioned schema, tracked with PRAGMA user_version. Append new migrations; never edit a shipped one.
/// </summary>
internal static class Schema
{
    private static readonly string[] Migrations =
    [
        // 1: sports, events, odds snapshots (never overwritten) and their prices.
        """
        CREATE TABLE sports (
            key           TEXT PRIMARY KEY,
            sport_group   TEXT NOT NULL,
            title         TEXT NOT NULL,
            active        INTEGER NOT NULL,
            has_outrights INTEGER NOT NULL
        );

        CREATE TABLE events (
            id            TEXT PRIMARY KEY,
            sport_key     TEXT NOT NULL REFERENCES sports(key),
            home_team     TEXT,
            away_team     TEXT,
            commence_time TEXT NOT NULL,
            status        TEXT NOT NULL,
            first_seen_at TEXT NOT NULL,
            last_seen_at  TEXT NOT NULL
        );
        CREATE INDEX ix_events_commence_time ON events(commence_time);

        CREATE TABLE odds_snapshots (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            event_id    TEXT NOT NULL REFERENCES events(id),
            kind        TEXT NOT NULL,
            captured_at TEXT NOT NULL
        );
        CREATE INDEX ix_odds_snapshots_event ON odds_snapshots(event_id, captured_at);

        CREATE TABLE odds_prices (
            snapshot_id          INTEGER NOT NULL REFERENCES odds_snapshots(id),
            bookmaker            TEXT NOT NULL,
            market               TEXT NOT NULL,
            outcome              TEXT NOT NULL,
            price                REAL NOT NULL,
            bookmaker_updated_at TEXT,
            PRIMARY KEY (snapshot_id, bookmaker, market, outcome)
        );
        CREATE INDEX ix_odds_prices_bookmaker ON odds_prices(bookmaker, market);
        """,

        // 2: fictitious accounts, their 100 € cycles, bets (1..n selections) and balance movements.
        // Money is stored in integer cents.
        """
        CREATE TABLE accounts (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            name       TEXT NOT NULL UNIQUE,
            kind       TEXT NOT NULL,
            bookmaker  TEXT NOT NULL,
            created_at TEXT NOT NULL
        );

        CREATE TABLE cycles (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id    INTEGER NOT NULL REFERENCES accounts(id),
            number        INTEGER NOT NULL,
            deposit_cents INTEGER NOT NULL,
            started_at    TEXT NOT NULL,
            ended_at      TEXT,
            UNIQUE (account_id, number)
        );

        CREATE TABLE bets (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id   INTEGER NOT NULL REFERENCES accounts(id),
            cycle_id     INTEGER NOT NULL REFERENCES cycles(id),
            placed_at    TEXT NOT NULL,
            stake_cents  INTEGER NOT NULL,
            bookmaker    TEXT NOT NULL,
            status       TEXT NOT NULL,
            payout_cents INTEGER,
            settled_at   TEXT
        );
        CREATE INDEX ix_bets_account_status ON bets(account_id, status);

        CREATE TABLE selections (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            bet_id      INTEGER NOT NULL REFERENCES bets(id),
            event_id    TEXT NOT NULL REFERENCES events(id),
            market      TEXT NOT NULL,
            outcome     TEXT NOT NULL,
            price       REAL NOT NULL,
            snapshot_id INTEGER NOT NULL REFERENCES odds_snapshots(id),
            status      TEXT NOT NULL
        );
        CREATE INDEX ix_selections_bet ON selections(bet_id);
        CREATE INDEX ix_selections_event ON selections(event_id);

        CREATE TABLE balance_movements (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id   INTEGER NOT NULL REFERENCES accounts(id),
            cycle_id     INTEGER NOT NULL REFERENCES cycles(id),
            at           TEXT NOT NULL,
            kind         TEXT NOT NULL,
            amount_cents INTEGER NOT NULL,
            bet_id       INTEGER REFERENCES bets(id)
        );
        CREATE INDEX ix_balance_movements_cycle ON balance_movements(cycle_id, at);
        """,

        // 3: results. Full score as received (JSON) plus parsed home/away scores; settlement details.
        """
        ALTER TABLE events ADD COLUMN original_commence_time TEXT;
        UPDATE events SET original_commence_time = commence_time;
        ALTER TABLE events ADD COLUMN scores_json TEXT;
        ALTER TABLE events ADD COLUMN home_score INTEGER;
        ALTER TABLE events ADD COLUMN away_score INTEGER;
        ALTER TABLE events ADD COLUMN result_at TEXT;
        CREATE INDEX ix_events_status ON events(status, commence_time);

        ALTER TABLE selections ADD COLUMN settled_at TEXT;
        ALTER TABLE selections ADD COLUMN void_reason TEXT;
        """,

        // 4: statistics frozen when a cycle closes (also computable from balance_movements).
        """
        ALTER TABLE cycles ADD COLUMN final_balance_cents INTEGER;
        ALTER TABLE cycles ADD COLUMN peak_balance_cents INTEGER;
        """,

        // 5: every API call with its estimated and actual cost and the quota reported by the provider.
        """
        CREATE TABLE api_calls (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            at                 TEXT NOT NULL,
            kind               TEXT NOT NULL,
            sport_key          TEXT,
            estimated_cost     INTEGER NOT NULL,
            cost               INTEGER NOT NULL,
            requests_used      INTEGER,
            requests_remaining INTEGER
        );
        CREATE INDEX ix_api_calls_at ON api_calls(at);
        """,

        // 6: collector state. One morning capture per window and its sports (captured or still to capture),
        // every run with its outcome, and the collection gaps.
        """
        CREATE TABLE morning_captures (
            window_start TEXT PRIMARY KEY,
            started_at   TEXT NOT NULL
        );

        CREATE TABLE morning_capture_sports (
            window_start TEXT NOT NULL REFERENCES morning_captures(window_start),
            sport_key    TEXT NOT NULL,
            event_count  INTEGER NOT NULL,
            captured_at  TEXT,
            PRIMARY KEY (window_start, sport_key)
        );

        CREATE TABLE collector_runs (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            started_at         TEXT NOT NULL,
            finished_at        TEXT,
            outcome            TEXT NOT NULL,
            error              TEXT,
            credits_spent      INTEGER,
            credits_left_today INTEGER,
            requests_remaining INTEGER
        );

        CREATE TABLE collection_gaps (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            kind         TEXT NOT NULL,
            detected_at  TEXT NOT NULL,
            window_start TEXT,
            sport_key    TEXT,
            event_id     TEXT,
            detail       TEXT
        );
        CREATE INDEX ix_collection_gaps_detected ON collection_gaps(detected_at);
        """,

        // 7: closing captures. One row per event whose closing odds were asked for (snapshot null when the
        // bookmakers no longer priced it) or recorded as missed, so that nothing is captured or recorded twice.
        """
        CREATE TABLE closing_captures (
            event_id    TEXT PRIMARY KEY REFERENCES events(id),
            attempted_at TEXT NOT NULL,
            snapshot_id INTEGER REFERENCES odds_snapshots(id),
            missed      INTEGER NOT NULL DEFAULT 0
        );
        ALTER TABLE collector_runs ADD COLUMN closing_enabled INTEGER NOT NULL DEFAULT 0;
        """,

        // 8: strategies. A strategy account remembers its class and settings; one decision per account and morning
        // window; a log of what each decision did (bets placed, proposals refused, failures).
        """
        ALTER TABLE accounts ADD COLUMN strategy TEXT;
        ALTER TABLE accounts ADD COLUMN settings_json TEXT;

        CREATE TABLE strategy_decisions (
            window_start TEXT NOT NULL,
            account_id   INTEGER NOT NULL REFERENCES accounts(id),
            decided_at   TEXT NOT NULL,
            proposals    INTEGER NOT NULL,
            placed       INTEGER NOT NULL,
            refused      INTEGER NOT NULL,
            failed       INTEGER NOT NULL,
            PRIMARY KEY (window_start, account_id)
        );

        CREATE TABLE strategy_log (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            at           TEXT NOT NULL,
            account_id   INTEGER NOT NULL REFERENCES accounts(id),
            window_start TEXT,
            kind         TEXT NOT NULL,
            message      TEXT NOT NULL,
            bet_id       INTEGER REFERENCES bets(id)
        );
        CREATE INDEX ix_strategy_log_account ON strategy_log(account_id, id);
        """,

        // 9: strategies defined in the application. A strategy is versioned: editing one that has bets archives it
        // and creates the next version. It is assigned to bookmakers, one account per bookmaker, each assignment
        // switched on or off. Decisions count the proposals the strategy's filters set aside.
        """
        CREATE TABLE strategies (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            name            TEXT NOT NULL,
            version         INTEGER NOT NULL,
            strategy        TEXT NOT NULL,
            staking_mode    TEXT NOT NULL,
            staking_value   TEXT NOT NULL,
            parameters_json TEXT NOT NULL,
            created_at      TEXT NOT NULL,
            archived_at     TEXT,
            previous_id     INTEGER REFERENCES strategies(id),
            UNIQUE (name, version)
        );

        CREATE TABLE strategy_assignments (
            strategy_id INTEGER NOT NULL REFERENCES strategies(id),
            bookmaker   TEXT NOT NULL,
            account_id  INTEGER NOT NULL UNIQUE REFERENCES accounts(id),
            active      INTEGER NOT NULL,
            PRIMARY KEY (strategy_id, bookmaker)
        );

        ALTER TABLE strategy_decisions ADD COLUMN filtered INTEGER NOT NULL DEFAULT 0;
        """,

        // 10: choice of the collected sports. has_draw: 1 once a captured h2h price is a draw, 0 when odds were
        // captured without one, NULL before any capture. selected: checked by the user. app_settings: key/value
        // settings changed from the interface (the collection mode).
        """
        ALTER TABLE sports ADD COLUMN has_draw INTEGER;
        ALTER TABLE sports ADD COLUMN selected INTEGER NOT NULL DEFAULT 0;

        UPDATE sports SET has_draw = (
            SELECT MAX(p.outcome = 'Draw')
            FROM odds_prices p
            JOIN odds_snapshots os ON os.id = p.snapshot_id
            JOIN events e ON e.id = os.event_id
            WHERE e.sport_key = sports.key AND p.market = 'h2h');

        CREATE TABLE app_settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """,
    ];

    public static void Migrate(SqliteConnection connection)
    {
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"));
        for (var i = version; i < Migrations.Length; i++)
        {
            using var tx = connection.BeginTransaction();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = Migrations[i] + $"\nPRAGMA user_version = {i + 1};";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
