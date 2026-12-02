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
