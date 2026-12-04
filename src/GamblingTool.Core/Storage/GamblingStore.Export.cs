using GamblingTool.Core.Export;

namespace GamblingTool.Core.Storage;

/// <summary>Row sources of the CSV exports.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>One selection of a bet placed in the period, with its bet, account, event and closing odds.</summary>
    internal sealed record BetExportRow(
        long BetId, string Account, string AccountKind, string? Strategy, string Bookmaker, int Cycle,
        DateTimeOffset PlacedAt, long StakeCents, string BetStatus, long? PayoutCents, DateTimeOffset? SettledAt,
        long SelectionId, string EventId, string SportKey, string SportTitle, string? HomeTeam, string? AwayTeam,
        DateTimeOffset CommenceTime, string Market, string Outcome, decimal Price, long SnapshotId,
        string SnapshotKind, DateTimeOffset SnapshotCapturedAt, decimal? ClosingPrice, string SelectionStatus,
        string? VoidReason, string EventStatus, int? HomeScore, int? AwayScore);

    /// <summary>One price of a capture made in the period, with its event's result.</summary>
    internal sealed record OddsExportRow(
        long SnapshotId, DateTimeOffset CapturedAt, string Kind, string EventId, string SportKey, string SportTitle,
        string? HomeTeam, string? AwayTeam, DateTimeOffset CommenceTime, string Bookmaker,
        DateTimeOffset? BookmakerUpdatedAt, string Market, string Outcome, decimal Price, string EventStatus,
        int? HomeScore, int? AwayScore);

    public IReadOnlyList<BetExportRow> GetBetExportRows(ExportPeriod period)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT b.id, a.name, a.kind, a.strategy, b.bookmaker, c.number, b.placed_at, b.stake_cents, b.status,
                   b.payout_cents, b.settled_at,
                   s.id, s.event_id, e.sport_key, sp.title, e.home_team, e.away_team, e.commence_time,
                   s.market, s.outcome, s.price, s.snapshot_id, os.kind, os.captured_at,
                   (SELECT p.price FROM odds_snapshots cs
                    JOIN odds_prices p ON p.snapshot_id = cs.id
                    WHERE cs.event_id = s.event_id AND cs.kind = 'Closing'
                      AND p.bookmaker = b.bookmaker AND p.market = s.market AND p.outcome = s.outcome
                    ORDER BY cs.captured_at DESC, cs.id DESC LIMIT 1),
                   s.status, s.void_reason, e.status, e.home_score, e.away_score
            FROM bets b
            JOIN accounts a ON a.id = b.account_id
            JOIN cycles c ON c.id = b.cycle_id
            JOIN selections s ON s.bet_id = b.id
            JOIN events e ON e.id = s.event_id
            JOIN sports sp ON sp.key = e.sport_key
            JOIN odds_snapshots os ON os.id = s.snapshot_id
            WHERE ($from IS NULL OR b.placed_at >= $from) AND ($to IS NULL OR b.placed_at < $to)
            ORDER BY b.placed_at, b.id, s.id;
            """;
        BindPeriod(cmd, period);
        using var r = cmd.ExecuteReader();
        var rows = new List<BetExportRow>();
        while (r.Read())
        {
            rows.Add(new BetExportRow(
                r.GetInt64(0), r.GetString(1), r.GetString(2), NullableString(r, 3), r.GetString(4), r.GetInt32(5),
                Iso.Parse(r.GetString(6)), r.GetInt64(7), r.GetString(8), r.IsDBNull(9) ? null : r.GetInt64(9),
                r.IsDBNull(10) ? null : Iso.Parse(r.GetString(10)),
                r.GetInt64(11), r.GetString(12), r.GetString(13), r.GetString(14), NullableString(r, 15),
                NullableString(r, 16), Iso.Parse(r.GetString(17)), r.GetString(18), r.GetString(19), r.GetDecimal(20),
                r.GetInt64(21), r.GetString(22), Iso.Parse(r.GetString(23)), r.IsDBNull(24) ? null : r.GetDecimal(24),
                r.GetString(25), NullableString(r, 26), r.GetString(27), r.IsDBNull(28) ? null : r.GetInt32(28),
                r.IsDBNull(29) ? null : r.GetInt32(29)));
        }
        return rows;
    }

    /// <summary>Streams the prices of the captures made in the period, oldest capture first.</summary>
    public void ReadOddsExportRows(ExportPeriod period, Action<OddsExportRow> row)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT os.id, os.captured_at, os.kind, e.id, e.sport_key, sp.title, e.home_team, e.away_team,
                   e.commence_time, p.bookmaker, p.bookmaker_updated_at, p.market, p.outcome, p.price,
                   e.status, e.home_score, e.away_score
            FROM odds_snapshots os
            JOIN odds_prices p ON p.snapshot_id = os.id
            JOIN events e ON e.id = os.event_id
            JOIN sports sp ON sp.key = e.sport_key
            WHERE ($from IS NULL OR os.captured_at >= $from) AND ($to IS NULL OR os.captured_at < $to)
            ORDER BY os.captured_at, os.id, p.bookmaker, p.market, p.outcome;
            """;
        BindPeriod(cmd, period);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            row(new OddsExportRow(
                r.GetInt64(0), Iso.Parse(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), NullableString(r, 6), NullableString(r, 7), Iso.Parse(r.GetString(8)), r.GetString(9),
                r.IsDBNull(10) ? null : Iso.Parse(r.GetString(10)), r.GetString(11), r.GetString(12), r.GetDecimal(13),
                r.GetString(14), r.IsDBNull(15) ? null : r.GetInt32(15), r.IsDBNull(16) ? null : r.GetInt32(16)));
        }
    }

    private static void BindPeriod(Microsoft.Data.Sqlite.SqliteCommand cmd, ExportPeriod period) =>
        Bind(cmd, ("$from", period.From is { } f ? Iso.Format(f) : null), ("$to", period.To is { } t ? Iso.Format(t) : null));

    private static string? NullableString(Microsoft.Data.Sqlite.SqliteDataReader r, int i) =>
        r.IsDBNull(i) ? null : r.GetString(i);
}
