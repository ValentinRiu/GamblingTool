using System.Globalization;
using System.Text.Json;
using GamblingTool.Core.Odds;
using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>Results (scores) and settlement of selections and bets.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>Sports that have events past <paramref name="startedBefore"/> still waiting for a result,
    /// but recent enough for the scores feed (kick-off after <paramref name="notBefore"/>).</summary>
    /// <summary>
    /// Sports with events kicked off in (notBefore, startedBefore] still waiting for a result, in the order their scores
    /// should be fetched: sports with open selections first (most open selections first), then the others (most
    /// awaiting events first). Sports whose scores were already asked for after <paramref name="checkedAfter"/> are
    /// left out, so that a pass run again right away pays nothing. A sport with an event still in play (kicked off in
    /// (startedBefore, now]) waits for it, so that one call settles the whole evening, unless one of its awaiting events
    /// kicked off before <paramref name="waitNoLongerThan"/>.
    /// </summary>
    public IReadOnlyList<string> GetSportsAwaitingResults(DateTimeOffset startedBefore, DateTimeOffset notBefore,
        DateTimeOffset checkedAfter, DateTimeOffset now, DateTimeOffset waitNoLongerThan)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.sport_key,
                   (SELECT COUNT(*) FROM selections s JOIN events se ON se.id = s.event_id
                    WHERE se.sport_key = e.sport_key AND s.status = 'Open') AS open_selections,
                   COUNT(*) AS awaiting
            FROM events e
            WHERE e.status = 'Upcoming' AND e.commence_time <= $before AND e.commence_time > $notBefore
              AND NOT EXISTS (SELECT 1 FROM api_calls c
                              WHERE c.kind = 'Scores' AND c.sport_key = e.sport_key AND c.at > $checkedAfter)
            GROUP BY e.sport_key
            HAVING MIN(e.commence_time) <= $waitLimit
                OR NOT EXISTS (SELECT 1 FROM events p
                               WHERE p.sport_key = e.sport_key AND p.status = 'Upcoming'
                                 AND p.commence_time > $before AND p.commence_time <= $now)
            ORDER BY open_selections > 0 DESC, open_selections DESC, awaiting DESC, e.sport_key;
            """;
        Bind(cmd, ("$before", Iso.Format(startedBefore)), ("$notBefore", Iso.Format(notBefore)),
            ("$checkedAfter", Iso.Format(checkedAfter)), ("$now", Iso.Format(now)),
            ("$waitLimit", Iso.Format(waitNoLongerThan)));
        using var reader = cmd.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }

    /// <summary>
    /// Records what the scores feed says about known events still waiting for a result. A completed game with
    /// numeric scores for both teams becomes Completed; a completed game without usable scores becomes Cancelled.
    /// Unknown ids are ignored. Kick-off changes (postponements) are recorded.
    /// </summary>
    public void SaveScores(IEnumerable<ProviderScore> games, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        foreach (var game in games)
        {
            Execute(connection, tx, """
                UPDATE events SET commence_time = $commence, last_seen_at = $now
                WHERE id = $id AND status = 'Upcoming';
                """,
                ("$id", game.Id), ("$commence", Iso.Format(game.CommenceTime)), ("$now", Iso.Format(now)));

            if (!game.Completed)
            {
                continue;
            }

            var home = ParseScore(game.Scores, game.HomeTeam);
            var away = ParseScore(game.Scores, game.AwayTeam);
            var status = home is not null && away is not null ? EventStatus.Completed : EventStatus.Cancelled;
            Execute(connection, tx, """
                UPDATE events
                SET status = $status, home_score = $home, away_score = $away, scores_json = $json, result_at = $now
                WHERE id = $id AND status = 'Upcoming';
                """,
                ("$id", game.Id), ("$status", status.ToString()), ("$home", home), ("$away", away),
                ("$json", game.Scores is null
                    ? null
                    : JsonSerializer.Serialize(game.Scores.Select(s => new TeamScore(s.Name, s.Score)))),
                ("$now", Iso.Format(now)));
        }
        tx.Commit();
    }

    private static int? ParseScore(IReadOnlyList<ProviderTeamScore>? scores, string? team)
    {
        var raw = scores?.FirstOrDefault(s => s.Name == team)?.Score;
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>
    /// Settles everything that can be settled at <paramref name="now"/>:
    /// <list type="number">
    /// <item>open selections on events postponed by more than <paramref name="postponementLimit"/> are voided;</item>
    /// <item>events without result <paramref name="resultDeadline"/> after kick-off become Unsettleable;</item>
    /// <item>open selections on events with a final status are won, lost or voided;</item>
    /// <item>open bets whose selections are all settled are paid out, lost or refunded.</item>
    /// </list>
    /// </summary>
    public SettlementResult Settle(DateTimeOffset now, TimeSpan postponementLimit, TimeSpan resultDeadline)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();

        var selectionsSettled = VoidPostponedSelections(connection, tx, now, postponementLimit);

        // Events still without result at the deadline: a collection gap, then unsettleable (treated as cancelled).
        Execute(connection, tx, """
            INSERT INTO collection_gaps (kind, detected_at, sport_key, event_id, detail)
            SELECT 'ScoresLost', $now, sport_key, id, 'Aucun résultat ' || $days || ' jours après le coup d''envoi.'
            FROM events WHERE status = 'Upcoming' AND commence_time <= $deadline;
            """,
            ("$now", Iso.Format(now)), ("$deadline", Iso.Format(now - resultDeadline)),
            ("$days", (int)resultDeadline.TotalDays));

        int unsettleable;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE events SET status = 'Unsettleable', result_at = $now
                WHERE status = 'Upcoming' AND commence_time <= $deadline;
                """;
            Bind(cmd, ("$now", Iso.Format(now)), ("$deadline", Iso.Format(now - resultDeadline)));
            unsettleable = cmd.ExecuteNonQuery();
        }

        selectionsSettled += SettleSelectionsOfFinishedEvents(connection, tx, now);
        var betsSettled = SettleBets(connection, tx, now);

        tx.Commit();
        return new SettlementResult(selectionsSettled, betsSettled, unsettleable);
    }

    private static int VoidPostponedSelections(SqliteConnection connection, SqliteTransaction tx, DateTimeOffset now,
        TimeSpan limit)
    {
        var postponed = new List<(string Id, string Commence)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT id, commence_time, original_commence_time FROM events
                WHERE status = 'Upcoming' AND commence_time <> original_commence_time;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (Iso.Parse(reader.GetString(1)) - Iso.Parse(reader.GetString(2)) > limit)
                {
                    postponed.Add((reader.GetString(0), reader.GetString(1)));
                }
            }
        }

        var voided = 0;
        foreach (var (id, commence) in postponed)
        {
            voided += VoidOpenSelections(connection, tx, id, VoidReason.Postponed, now);
            // The new date becomes the reference: bets placed from now on are on the rescheduled event.
            Execute(connection, tx, "UPDATE events SET original_commence_time = $commence WHERE id = $id;",
                ("$id", id), ("$commence", commence));
        }
        return voided;
    }

    private static int VoidOpenSelections(SqliteConnection connection, SqliteTransaction tx, string eventId,
        VoidReason reason, DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE selections SET status = 'Void', void_reason = $reason, settled_at = $now
            WHERE event_id = $event AND status = 'Open';
            """;
        Bind(cmd, ("$event", eventId), ("$reason", reason.ToString()), ("$now", Iso.Format(now)));
        return cmd.ExecuteNonQuery();
    }

    private static int SettleSelectionsOfFinishedEvents(SqliteConnection connection, SqliteTransaction tx,
        DateTimeOffset now)
    {
        var open = new List<(long Id, string EventId, string Outcome, EventStatus Status, string? Home, string? Away,
            int? HomeScore, int? AwayScore, bool HasDrawOutcome)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT s.id, s.event_id, s.outcome, e.status, e.home_team, e.away_team, e.home_score, e.away_score,
                       EXISTS (SELECT 1 FROM odds_snapshots os JOIN odds_prices p ON p.snapshot_id = os.id
                               WHERE os.event_id = e.id AND p.market = s.market AND p.outcome = $draw)
                FROM selections s
                JOIN events e ON e.id = s.event_id
                WHERE s.status = 'Open' AND e.status <> 'Upcoming';
                """;
            Bind(cmd, ("$draw", OutcomeOrdering.DrawOutcomeName));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                open.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    Enum.Parse<EventStatus>(reader.GetString(3)),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    reader.GetBoolean(8)));
            }
        }

        foreach (var s in open)
        {
            var (status, reason) = s.Status switch
            {
                EventStatus.Cancelled => (SelectionStatus.Void, VoidReason.Cancelled),
                EventStatus.Unsettleable => (SelectionStatus.Void, VoidReason.Unsettleable),
                _ => SettleHeadToHead(s.Outcome, s.Home, s.Away, s.HomeScore!.Value, s.AwayScore!.Value,
                    s.HasDrawOutcome),
            };
            Execute(connection, tx, """
                UPDATE selections SET status = $status, void_reason = $reason, settled_at = $now WHERE id = $id;
                """,
                ("$id", s.Id), ("$status", status.ToString()),
                ("$reason", status == SelectionStatus.Void ? reason?.ToString() : null), ("$now", Iso.Format(now)));
        }
        return open.Count;
    }

    /// <summary>
    /// h2h rules: the outcome naming the team with the higher score wins; on a tie "Draw" wins. If the market
    /// offered no draw (two-way market), a tie voids the selection.
    /// </summary>
    private static (SelectionStatus, VoidReason?) SettleHeadToHead(string outcome, string? home, string? away,
        int homeScore, int awayScore, bool hasDrawOutcome)
    {
        if (homeScore == awayScore)
        {
            if (outcome == OutcomeOrdering.DrawOutcomeName)
            {
                return (SelectionStatus.Won, null);
            }
            return hasDrawOutcome ? (SelectionStatus.Lost, null) : (SelectionStatus.Void, VoidReason.TieWithoutDraw);
        }

        var winner = homeScore > awayScore ? home : away;
        return (outcome == winner ? SelectionStatus.Won : SelectionStatus.Lost, null);
    }

    /// <summary>
    /// Settles open bets whose selections are all settled: any lost selection loses the bet; all voided refunds
    /// the stake; otherwise the bet pays stake × product of the won selections' odds (voided ones count 1.00).
    /// </summary>
    private static int SettleBets(SqliteConnection connection, SqliteTransaction tx, DateTimeOffset now)
    {
        var ready = new List<(long BetId, long AccountId, long CycleId, long StakeCents)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT b.id, b.account_id, b.cycle_id, b.stake_cents FROM bets b
                WHERE b.status = 'Open'
                  AND NOT EXISTS (SELECT 1 FROM selections s WHERE s.bet_id = b.id AND s.status = 'Open')
                ORDER BY b.id;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ready.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
            }
        }

        foreach (var bet in ready)
        {
            var selections = new List<(SelectionStatus Status, decimal Price)>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT status, price FROM selections WHERE bet_id = $bet;";
                Bind(cmd, ("$bet", bet.BetId));
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    selections.Add((Enum.Parse<SelectionStatus>(reader.GetString(0)), reader.GetDecimal(1)));
                }
            }

            BetStatus status;
            long payoutCents;
            if (selections.Any(s => s.Status == SelectionStatus.Lost))
            {
                (status, payoutCents) = (BetStatus.Lost, 0);
            }
            else if (selections.All(s => s.Status == SelectionStatus.Void))
            {
                (status, payoutCents) = (BetStatus.Refunded, bet.StakeCents);
            }
            else
            {
                var odds = selections.Where(s => s.Status == SelectionStatus.Won)
                    .Aggregate(1m, (acc, s) => acc * s.Price);
                (status, payoutCents) = (BetStatus.Won, Money.PayoutCents(bet.StakeCents, odds));
            }

            Execute(connection, tx, """
                UPDATE bets SET status = $status, payout_cents = $payout, settled_at = $now WHERE id = $id;
                """,
                ("$id", bet.BetId), ("$status", status.ToString()), ("$payout", payoutCents), ("$now", Iso.Format(now)));

            if (payoutCents > 0)
            {
                AddMovement(connection, tx, bet.AccountId, bet.CycleId, now,
                    status == BetStatus.Refunded ? BalanceMovementKind.Refund : BalanceMovementKind.Winnings,
                    payoutCents, bet.BetId);
            }
        }
        return ready.Count;
    }

    public EventView? GetEvent(string eventId)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, sport_key, home_team, away_team, commence_time, status, home_score, away_score, scores_json,
                   result_at
            FROM events WHERE id = $id;
            """;
        Bind(cmd, ("$id", eventId));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new EventView(
            reader.GetString(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
            Iso.Parse(reader.GetString(4)), Enum.Parse<EventStatus>(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
            reader.IsDBNull(8) ? [] : JsonSerializer.Deserialize<List<TeamScore>>(reader.GetString(8)) ?? [],
            reader.IsDBNull(9) ? null : Iso.Parse(reader.GetString(9)));
    }
}
