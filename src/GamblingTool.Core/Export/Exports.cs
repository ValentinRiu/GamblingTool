using GamblingTool.Core.Storage;

namespace GamblingTool.Core.Export;

/// <summary>The CSV exports: columns and derived values. See docs/schema.md for the meaning of each column.</summary>
internal static class Exports
{
    public static readonly string[] BetColumns =
    [
        "bet_id", "account", "account_kind", "strategy", "bookmaker", "cycle", "placed_at", "stake", "selection_count",
        "total_odds", "bet_status", "payout", "net", "settled_at",
        "selection_id", "event_id", "sport_key", "sport_title", "home_team", "away_team", "commence_time",
        "market", "outcome", "outcome_kind", "price", "snapshot_id", "snapshot_kind", "snapshot_captured_at",
        "closing_price", "closing_line_value", "selection_status", "void_reason", "event_status", "home_score",
        "away_score",
    ];

    public static readonly string[] OddsColumns =
    [
        "snapshot_id", "captured_at", "snapshot_kind", "event_id", "sport_key", "sport_title", "home_team", "away_team",
        "commence_time", "bookmaker", "bookmaker_updated_at", "market", "outcome", "outcome_kind", "price",
        "implied_probability", "event_status", "home_score", "away_score", "outcome_result",
    ];

    public static int WriteBets(GamblingStore store, TextWriter writer, ExportPeriod period, CsvFormat format)
    {
        var csv = new CsvWriter(writer, format);
        csv.Row(BetColumns);
        var rows = store.GetBetExportRows(period);
        var byBet = rows.GroupBy(r => r.BetId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var r in rows)
        {
            var bet = byBet[r.BetId];
            var totalOdds = bet.Aggregate(1m, (p, s) => p * s.Price);
            decimal? payout = r.PayoutCents is { } cents ? Money.FromCents(cents) : null;
            var stake = Money.FromCents(r.StakeCents);
            csv.Row(
            [
                r.BetId, r.Account, r.AccountKind, r.Strategy, r.Bookmaker, r.Cycle, r.PlacedAt, stake, bet.Count,
                totalOdds, r.BetStatus, payout, payout is { } p ? p - stake : null, r.SettledAt,
                r.SelectionId, r.EventId, r.SportKey, r.SportTitle, r.HomeTeam, r.AwayTeam, r.CommenceTime,
                r.Market, r.Outcome, KindCode(r.Outcome, r.HomeTeam, r.AwayTeam), r.Price, r.SnapshotId, r.SnapshotKind,
                r.SnapshotCapturedAt, r.ClosingPrice,
                r.ClosingPrice is > 0 ? decimal.Round(r.Price / r.ClosingPrice.Value - 1m, 6) : null,
                r.SelectionStatus, r.VoidReason, r.EventStatus, r.HomeScore, r.AwayScore,
            ]);
        }
        return rows.Count;
    }

    public static int WriteOdds(GamblingStore store, TextWriter writer, ExportPeriod period, CsvFormat format)
    {
        var csv = new CsvWriter(writer, format);
        csv.Row(OddsColumns);
        var count = 0;
        store.ReadOddsExportRows(period, r =>
        {
            count++;
            csv.Row(
            [
                r.SnapshotId, r.CapturedAt, r.Kind, r.EventId, r.SportKey, r.SportTitle, r.HomeTeam, r.AwayTeam,
                r.CommenceTime, r.Bookmaker, r.BookmakerUpdatedAt, r.Market, r.Outcome,
                KindCode(r.Outcome, r.HomeTeam, r.AwayTeam), r.Price,
                r.Price > 0 ? decimal.Round(1m / r.Price, 6) : null, r.EventStatus, r.HomeScore, r.AwayScore,
                OutcomeResult(r),
            ]);
        });
        return count;
    }

    /// <summary>"1", "N", "2" for home, draw, away; empty otherwise.</summary>
    private static string KindCode(string outcome, string? home, string? away) =>
        OutcomeOrdering.KindOf(outcome, home, away) switch
        {
            OutcomeKind.Home => "1",
            OutcomeKind.Draw => "N",
            OutcomeKind.Away => "2",
            _ => "",
        };

    /// <summary>
    /// What the outcome did: "won" or "lost" once the event is completed with a score, "void" if it was cancelled or
    /// never got a result, empty while it waits for one.
    /// </summary>
    private static string OutcomeResult(GamblingStore.OddsExportRow r)
    {
        if (r.EventStatus is nameof(EventStatus.Cancelled) or nameof(EventStatus.Unsettleable))
        {
            return "void";
        }
        if (r.EventStatus != nameof(EventStatus.Completed) || r.HomeScore is not { } home || r.AwayScore is not { } away)
        {
            return "";
        }
        var winner = home > away ? OutcomeKind.Home : home < away ? OutcomeKind.Away : OutcomeKind.Draw;
        return OutcomeOrdering.KindOf(r.Outcome, r.HomeTeam, r.AwayTeam) == winner ? "won" : "lost";
    }
}
