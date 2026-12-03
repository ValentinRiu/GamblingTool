using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>Accounts, cycles, bets and balance movements.</summary>
internal sealed partial class GamblingStore
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Creates the "Manuel" account and its first 100 € cycle if they do not exist yet.</summary>
    public void EnsureManualAccount(DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var existing = Scalar(connection, tx, "SELECT id FROM accounts WHERE kind = $kind LIMIT 1;",
            ("$kind", AccountKind.Manual.ToString()));
        if (existing is null)
        {
            var accountId = (long)Scalar(connection, tx, """
                INSERT INTO accounts (name, kind, bookmaker, created_at)
                VALUES ($name, $kind, $bookmaker, $now)
                RETURNING id;
                """,
                ("$name", Accounts.ManualName), ("$kind", AccountKind.Manual.ToString()),
                ("$bookmaker", Bookmakers.WinamaxFr), ("$now", Iso.Format(now)))!;
            OpenCycle(connection, tx, accountId, 1, now);
        }
        tx.Commit();
    }

    private static void OpenCycle(SqliteConnection connection, SqliteTransaction tx, long accountId, int number,
        DateTimeOffset now)
    {
        var depositCents = Money.ToCents(Accounts.CycleDeposit);
        var cycleId = (long)Scalar(connection, tx, """
            INSERT INTO cycles (account_id, number, deposit_cents, started_at)
            VALUES ($account, $number, $deposit, $now)
            RETURNING id;
            """,
            ("$account", accountId), ("$number", number), ("$deposit", depositCents), ("$now", Iso.Format(now)))!;
        AddMovement(connection, tx, accountId, cycleId, now, BalanceMovementKind.Deposit, depositCents, null);
    }

    private static void AddMovement(SqliteConnection connection, SqliteTransaction tx, long accountId, long cycleId,
        DateTimeOffset at, BalanceMovementKind kind, long amountCents, long? betId) =>
        Execute(connection, tx, """
            INSERT INTO balance_movements (account_id, cycle_id, at, kind, amount_cents, bet_id)
            VALUES ($account, $cycle, $at, $kind, $amount, $bet);
            """,
            ("$account", accountId), ("$cycle", cycleId), ("$at", Iso.Format(at)), ("$kind", kind.ToString()),
            ("$amount", amountCents), ("$bet", betId));

    public IReadOnlyList<AccountSummary> GetAccounts()
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = AccountSummarySql + " ORDER BY a.kind <> 'Manual', a.name;";
        return ReadAccounts(cmd);
    }

    public AccountSummary? GetAccount(long accountId)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = AccountSummarySql + " WHERE a.id = $id;";
        Bind(cmd, ("$id", accountId));
        return ReadAccounts(cmd).SingleOrDefault();
    }

    private const string AccountSummarySql = """
        SELECT a.id, a.name, a.kind, a.bookmaker, c.number,
               (SELECT COALESCE(SUM(m.amount_cents), 0) FROM balance_movements m WHERE m.cycle_id = c.id),
               (SELECT COALESCE(SUM(b.stake_cents), 0) FROM bets b WHERE b.cycle_id = c.id AND b.status = 'Open'),
               (SELECT COUNT(*) FROM bets b WHERE b.cycle_id = c.id AND b.status = 'Open'),
               (SELECT COALESCE(SUM(x.deposit_cents), 0) FROM cycles x WHERE x.account_id = a.id),
               (SELECT COALESCE(SUM(b.stake_cents), 0) FROM bets b WHERE b.account_id = a.id AND b.status <> 'Open'),
               (SELECT COALESCE(SUM(b.payout_cents), 0) FROM bets b WHERE b.account_id = a.id AND b.status <> 'Open'),
               a.strategy,
               a.kind = 'Manual' OR EXISTS (SELECT 1 FROM strategy_assignments sa JOIN strategies s ON s.id = sa.strategy_id
                                            WHERE sa.account_id = a.id AND sa.active = 1 AND s.archived_at IS NULL)
        FROM accounts a
        JOIN cycles c ON c.account_id = a.id AND c.ended_at IS NULL
        """;

    private static List<AccountSummary> ReadAccounts(SqliteCommand cmd)
    {
        using var reader = cmd.ExecuteReader();
        var result = new List<AccountSummary>();
        while (reader.Read())
        {
            result.Add(new AccountSummary(
                reader.GetInt64(0), reader.GetString(1), Enum.Parse<AccountKind>(reader.GetString(2)),
                reader.GetString(3), reader.GetInt32(4), Money.FromCents(reader.GetInt64(5)),
                Money.FromCents(reader.GetInt64(6)), reader.GetInt32(7), Money.FromCents(reader.GetInt64(8)),
                Money.FromCents(reader.GetInt64(9)), Money.FromCents(reader.GetInt64(10)),
                reader.IsDBNull(11) ? null : reader.GetString(11), reader.GetInt64(12) == 1));
        }
        return result;
    }

    /// <summary>
    /// Validates and records a bet in one transaction: odds are taken from the bookmaker's latest snapshot
    /// and the stake is debited from the open cycle.
    /// </summary>
    public PlaceBetResult PlaceBet(PlaceBetRequest request, DateTimeOffset now, int exclusionThreshold)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();

        var account = ReadAccountForBet(connection, tx, request.AccountId);
        if (account is null)
        {
            return PlaceBetResult.Rejected(BetRejectionReason.UnknownAccount, "Compte introuvable.");
        }

        var excluded = ReadSportCoverage(connection, tx, exclusionThreshold).Where(c => c.IsExcluded)
            .ToDictionary(c => c.Key, c => c.Title);
        var picks = new List<(SelectionRequest Request, long SnapshotId, decimal Price)>();
        foreach (var selection in request.Selections)
        {
            var eventRow = ReadEventTiming(connection, tx, selection.EventId);
            if (eventRow is null)
            {
                return PlaceBetResult.Rejected(BetRejectionReason.UnknownEvent, "Match introuvable.");
            }
            if (eventRow.Value.CommenceTime <= now || eventRow.Value.Status != EventStatus.Upcoming)
            {
                return PlaceBetResult.Rejected(BetRejectionReason.EventStarted,
                    "Ce match a déjà commencé : les paris sont fermés.");
            }
            if (excluded.TryGetValue(eventRow.Value.SportKey, out var sportTitle))
            {
                return PlaceBetResult.Rejected(BetRejectionReason.SportExcluded,
                    $"{sportTitle} est exclu des paris : ses résultats ne sont pas fournis.");
            }

            var odds = LatestPrice(connection, tx, selection.EventId, account.Value.Bookmaker, selection.Outcome);
            if (odds is null)
            {
                return PlaceBetResult.Rejected(BetRejectionReason.NoOddsAtBookmaker,
                    $"Pas de cote chez {account.Value.Bookmaker} pour « {selection.Outcome} ».");
            }
            picks.Add((selection, odds.Value.SnapshotId, odds.Value.Price));
        }

        var stakeCents = Money.ToCents(request.Stake);
        var balanceCents = (long)Scalar(connection, tx,
            "SELECT COALESCE(SUM(amount_cents), 0) FROM balance_movements WHERE cycle_id = $cycle;",
            ("$cycle", account.Value.CycleId))!;
        if (stakeCents > balanceCents)
        {
            return PlaceBetResult.Rejected(BetRejectionReason.InsufficientBalance,
                $"Solde insuffisant : {Money.FromCents(balanceCents).ToString("0.00", French)} € disponibles.");
        }

        var betId = (long)Scalar(connection, tx, """
            INSERT INTO bets (account_id, cycle_id, placed_at, stake_cents, bookmaker, status)
            VALUES ($account, $cycle, $now, $stake, $bookmaker, $status)
            RETURNING id;
            """,
            ("$account", request.AccountId), ("$cycle", account.Value.CycleId), ("$now", Iso.Format(now)),
            ("$stake", stakeCents), ("$bookmaker", account.Value.Bookmaker), ("$status", BetStatus.Open.ToString()))!;

        foreach (var (selection, snapshotId, price) in picks)
        {
            Execute(connection, tx, """
                INSERT INTO selections (bet_id, event_id, market, outcome, price, snapshot_id, status)
                VALUES ($bet, $event, $market, $outcome, $price, $snapshot, $status);
                """,
                ("$bet", betId), ("$event", selection.EventId), ("$market", Markets.HeadToHead),
                ("$outcome", selection.Outcome), ("$price", price), ("$snapshot", snapshotId),
                ("$status", SelectionStatus.Open.ToString()));
        }

        AddMovement(connection, tx, request.AccountId, account.Value.CycleId, now, BalanceMovementKind.Stake,
            -stakeCents, betId);
        tx.Commit();

        return new PlaceBetResult(ReadBets(connection, "b.id = $id", ("$id", betId)).Single(), null, null);
    }

    private static (DateTimeOffset CommenceTime, EventStatus Status, string SportKey)? ReadEventTiming(SqliteConnection connection,
        SqliteTransaction tx, string eventId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT commence_time, status, sport_key FROM events WHERE id = $id;";
        Bind(cmd, ("$id", eventId));
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? (Iso.Parse(reader.GetString(0)), Enum.Parse<EventStatus>(reader.GetString(1)), reader.GetString(2))
            : null;
    }

    private static (long CycleId, string Bookmaker)? ReadAccountForBet(SqliteConnection connection,
        SqliteTransaction tx, long accountId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT c.id, a.bookmaker FROM accounts a
            JOIN cycles c ON c.account_id = a.id AND c.ended_at IS NULL
            WHERE a.id = $id;
            """;
        Bind(cmd, ("$id", accountId));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetString(1)) : null;
    }

    /// <summary>
    /// The price of an outcome in the bookmaker's latest snapshot of the event (the one the UI shows).
    /// Null when that snapshot does not price the outcome.
    /// </summary>
    private static (long SnapshotId, decimal Price)? LatestPrice(SqliteConnection connection, SqliteTransaction tx,
        string eventId, string bookmaker, string outcome)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT p.snapshot_id, p.price FROM odds_prices p
            WHERE p.snapshot_id = (
                    SELECT os.id FROM odds_snapshots os
                    WHERE os.event_id = $event
                      AND EXISTS (SELECT 1 FROM odds_prices x
                                  WHERE x.snapshot_id = os.id AND x.bookmaker = $bookmaker AND x.market = $market)
                    ORDER BY os.captured_at DESC, os.id DESC
                    LIMIT 1)
              AND p.bookmaker = $bookmaker AND p.market = $market AND p.outcome = $outcome;
            """;
        Bind(cmd, ("$event", eventId), ("$bookmaker", bookmaker), ("$market", Markets.HeadToHead),
            ("$outcome", outcome));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetDecimal(1)) : null;
    }

    public IReadOnlyList<BetView> GetBets(long accountId, BetStatus? status)
    {
        using var connection = Open();
        return ReadBets(connection, "b.account_id = $account AND ($status IS NULL OR b.status = $status)",
            ("$account", accountId), ("$status", status?.ToString()));
    }

    private static List<BetView> ReadBets(SqliteConnection connection, string where,
        params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT b.id, b.account_id, c.number, b.placed_at, b.stake_cents, b.bookmaker, b.status,
                   s.id, s.event_id, sp.title, e.home_team, e.away_team, e.commence_time,
                   s.market, s.outcome, s.price, s.snapshot_id, s.status,
                   b.payout_cents, b.settled_at, s.void_reason, e.home_score, e.away_score,
                   (SELECT p.price FROM odds_snapshots os
                    JOIN odds_prices p ON p.snapshot_id = os.id
                    WHERE os.event_id = s.event_id AND os.kind = 'Closing'
                      AND p.bookmaker = b.bookmaker AND p.market = s.market AND p.outcome = s.outcome
                    ORDER BY os.captured_at DESC, os.id DESC LIMIT 1) AS closing_price
            FROM bets b
            JOIN cycles c ON c.id = b.cycle_id
            JOIN selections s ON s.bet_id = b.id
            JOIN events e ON e.id = s.event_id
            JOIN sports sp ON sp.key = e.sport_key
            WHERE {where}
            ORDER BY COALESCE(b.settled_at, b.placed_at) DESC, b.id DESC, s.id;
            """;
        Bind(cmd, parameters);

        var bets = new List<(long Id, long Account, int Cycle, DateTimeOffset PlacedAt, long StakeCents,
            string Bookmaker, BetStatus Status, long? PayoutCents, DateTimeOffset? SettledAt,
            List<SelectionView> Selections)>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (bets.Count == 0 || bets[^1].Id != id)
                {
                    bets.Add((id, reader.GetInt64(1), reader.GetInt32(2), Iso.Parse(reader.GetString(3)),
                        reader.GetInt64(4), reader.GetString(5), Enum.Parse<BetStatus>(reader.GetString(6)),
                        reader.IsDBNull(18) ? null : reader.GetInt64(18),
                        reader.IsDBNull(19) ? null : Iso.Parse(reader.GetString(19)), []));
                }

                var home = reader.IsDBNull(10) ? null : reader.GetString(10);
                var away = reader.IsDBNull(11) ? null : reader.GetString(11);
                var outcome = reader.GetString(14);
                bets[^1].Selections.Add(new SelectionView(
                    reader.GetInt64(7), reader.GetString(8), reader.GetString(9), home, away,
                    Iso.Parse(reader.GetString(12)), reader.GetString(13), outcome,
                    OutcomeOrdering.KindOf(outcome, home, away), reader.GetDecimal(15), reader.GetInt64(16),
                    Enum.Parse<SelectionStatus>(reader.GetString(17)),
                    reader.IsDBNull(20) ? null : Enum.Parse<VoidReason>(reader.GetString(20)),
                    reader.IsDBNull(21) ? null : reader.GetInt32(21),
                    reader.IsDBNull(22) ? null : reader.GetInt32(22),
                    reader.IsDBNull(23) ? null : reader.GetDecimal(23)));
            }
        }

        return bets.Select(b =>
        {
            var totalOdds = b.Selections.Aggregate(1m, (acc, s) => acc * s.Price);
            return new BetView(b.Id, b.Account, b.Cycle, b.PlacedAt, Money.FromCents(b.StakeCents), b.Bookmaker,
                b.Status, totalOdds, Money.FromCents(Money.PayoutCents(b.StakeCents, totalOdds)),
                b.PayoutCents is { } p ? Money.FromCents(p) : null, b.SettledAt, b.Selections);
        }).ToList();
    }
}
