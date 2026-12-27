using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>Result coverage per sport and automatic exclusion from betting.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>
    /// Every sport with at least one stored event. Finished events are Completed, Cancelled or Unsettleable;
    /// settled ones are those with a result (Completed or Cancelled). A sport is excluded when its
    /// <paramref name="exclusionThreshold"/> most recent finished events are all unsettleable (0 disables it).
    /// An unsettleable event only counts if its sport's scores were asked for while the feed should have had its
    /// result (from <see cref="GamblingToolApp.ResultCheckDelay"/> to <see cref="GamblingToolApp.ScoresDaysFrom"/>
    /// days after kick-off): one lost because the collector did not run (computer off) says nothing about the API.
    /// </summary>
    public IReadOnlyList<SportCoverage> GetSportCoverage(int exclusionThreshold)
    {
        using var connection = Open();
        return ReadSportCoverage(connection, null, exclusionThreshold);
    }

    private static List<SportCoverage> ReadSportCoverage(SqliteConnection connection, SqliteTransaction? tx,
        int exclusionThreshold)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            WITH finished AS (
                SELECT sport_key, status,
                       ROW_NUMBER() OVER (PARTITION BY sport_key ORDER BY commence_time DESC, id DESC) AS rn
                FROM events e
                WHERE status IN ('Completed', 'Cancelled')
                   OR (status = 'Unsettleable' AND EXISTS (
                        SELECT 1 FROM api_calls c
                        WHERE c.kind = 'Scores' AND c.sport_key = e.sport_key
                          AND julianday(c.at) >= julianday(e.commence_time) + $checkDelay
                          AND julianday(c.at) <= julianday(e.commence_time) + $feedDays)))
            SELECT s.key, s.title,
                   COUNT(f.status),
                   COALESCE(SUM(f.status <> 'Unsettleable'), 0),
                   COALESCE(SUM(f.rn <= $n), 0),
                   COALESCE(SUM(f.rn <= $n AND f.status <> 'Unsettleable'), 0)
            FROM sports s
            LEFT JOIN finished f ON f.sport_key = s.key
            WHERE EXISTS (SELECT 1 FROM events e WHERE e.sport_key = s.key)
            GROUP BY s.key, s.title
            ORDER BY s.title;
            """;
        Bind(cmd, ("$n", exclusionThreshold), ("$checkDelay", GamblingToolApp.ResultCheckDelay.TotalDays),
            ("$feedDays", (double)GamblingToolApp.ScoresDaysFrom));
        using var reader = cmd.ExecuteReader();
        var result = new List<SportCoverage>();
        while (reader.Read())
        {
            var recent = reader.GetInt32(4);
            var recentSettled = reader.GetInt32(5);
            result.Add(new SportCoverage(reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetInt32(3), exclusionThreshold > 0 && recent == exclusionThreshold && recentSettled == 0));
        }
        return result;
    }
}
