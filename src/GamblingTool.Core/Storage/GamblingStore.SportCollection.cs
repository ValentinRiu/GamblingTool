namespace GamblingTool.Core.Storage;

/// <summary>Which sports the collector spends credits on.</summary>
internal sealed partial class GamblingStore
{
    private const string CollectionModeSetting = "collection_mode";

    /// <summary>How long a sport without results stays out of the collection before it is tried again.</summary>
    public static readonly TimeSpan NoResultsRetry = TimeSpan.FromDays(7);

    /// <summary>
    /// The mode and every sport ever listed (outrights excluded), active ones first, by group and title. Sports
    /// excluded for lack of results (<paramref name="exclusionThreshold"/>, see <see cref="GetSportCoverage"/>) are
    /// marked <see cref="CollectionSport.NoResults"/>, unless their latest stored event is older than
    /// <see cref="NoResultsRetry"/>: then they are collected once more, to see whether results came back.
    /// </summary>
    public SportCollection GetSportCollection(DateTimeOffset now, int exclusionThreshold)
    {
        using var connection = Open();
        var noResults = new HashSet<string>();
        foreach (var excluded in ReadSportCoverage(connection, null, exclusionThreshold).Where(c => c.IsExcluded))
        {
            var latest = Scalar(connection, null, "SELECT MAX(commence_time) FROM events WHERE sport_key = $key;",
                ("$key", excluded.Key)) as string;
            if (latest is not null && Iso.Parse(latest) > now - NoResultsRetry)
            {
                noResults.Add(excluded.Key);
            }
        }
        var mode = Scalar(connection, null, "SELECT value FROM app_settings WHERE key = $key;",
            ("$key", CollectionModeSetting)) is string text && Enum.TryParse<SportCollectionMode>(text, out var parsed)
            ? parsed
            : SportCollectionMode.All;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.key, s.sport_group, s.title, s.active, s.has_draw, s.selected,
                   (SELECT COUNT(*) FROM events e
                    WHERE e.sport_key = s.key AND e.status = 'Upcoming' AND e.commence_time > $now)
            FROM sports s
            WHERE s.has_outrights = 0
            ORDER BY s.active DESC, s.sport_group, s.title;
            """;
        Bind(cmd, ("$now", Iso.Format(now)));
        using var r = cmd.ExecuteReader();
        var sports = new List<CollectionSport>();
        while (r.Read())
        {
            sports.Add(new CollectionSport(r.GetString(0), r.GetString(1), r.GetString(2), r.GetBoolean(3),
                r.IsDBNull(4) ? null : r.GetInt64(4) == 1, r.GetBoolean(5), r.GetInt32(6),
                noResults.Contains(r.GetString(0))));
        }
        return new SportCollection(mode, sports);
    }

    public void SetSportCollectionMode(SportCollectionMode mode)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            INSERT INTO app_settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """,
            ("$key", CollectionModeSetting), ("$value", mode.ToString()));
        tx.Commit();
    }

    /// <summary>Checks or unchecks sports; returns false if one of them is unknown.</summary>
    public bool SetSportsSelected(IReadOnlyCollection<string> sportKeys, bool selected)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        foreach (var key in sportKeys)
        {
            if (Execute(connection, tx, "UPDATE sports SET selected = $selected WHERE key = $key;",
                    ("$selected", selected), ("$key", key)) == 0)
            {
                return false;
            }
        }
        tx.Commit();
        return true;
    }

    /// <summary>Takes a sport out of a morning capture: it is no longer collected, so it is no gap either.</summary>
    public void DropMorningSport(DateTimeOffset windowStart, string sportKey)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        Execute(connection, tx, """
            DELETE FROM morning_capture_sports WHERE window_start = $w AND sport_key = $sport AND captured_at IS NULL;
            """,
            ("$w", Iso.Format(windowStart)), ("$sport", sportKey));
        tx.Commit();
    }

    /// <summary>Credits spent today (UTC day, as the budget) on morning odds.</summary>
    public int GetMorningOddsCreditsToday(DateTimeOffset now)
    {
        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        using var connection = Open();
        return Convert.ToInt32(Scalar(connection, null,
            "SELECT COALESCE(SUM(cost), 0) FROM api_calls WHERE at >= $from AND kind = $kind;",
            ("$from", Iso.Format(dayStart)), ("$kind", ApiCallKind.MorningOdds.ToString())));
    }
}
