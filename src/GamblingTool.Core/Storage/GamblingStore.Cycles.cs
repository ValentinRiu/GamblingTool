using Microsoft.Data.Sqlite;

namespace GamblingTool.Core.Storage;

/// <summary>Cycles: refills, statistics and the balance curve.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>
    /// Closes the open cycle of a dry account (freezing its final balance and peak) and opens the next one with
    /// exactly the cycle deposit. A leftover below the minimum stake stays with the closed cycle.
    /// </summary>
    public RefillResult Refill(long accountId, DateTimeOffset now)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();

        var account = ReadAccountForBet(connection, tx, accountId);
        if (account is null)
        {
            return RefillResult.Rejected(RefillRejectionReason.UnknownAccount, "Compte introuvable.");
        }

        var cycleId = account.Value.CycleId;
        var balance = (long)Scalar(connection, tx,
            "SELECT COALESCE(SUM(amount_cents), 0) FROM balance_movements WHERE cycle_id = $cycle;",
            ("$cycle", cycleId))!;
        var openBets = (long)Scalar(connection, tx,
            "SELECT COUNT(*) FROM bets WHERE cycle_id = $cycle AND status = 'Open';", ("$cycle", cycleId))!;
        if (balance >= Money.ToCents(Accounts.MinimumStake) || openBets > 0)
        {
            return RefillResult.Rejected(RefillRejectionReason.NotDry, openBets > 0
                ? "Recharge impossible : des paris sont encore en cours."
                : "Recharge impossible : le solde permet encore de miser.");
        }

        var points = ReadBalancePoints(connection, tx, cycleId);
        Execute(connection, tx, """
            UPDATE cycles SET ended_at = $now, final_balance_cents = $final, peak_balance_cents = $peak
            WHERE id = $cycle;
            """,
            ("$cycle", cycleId), ("$now", Iso.Format(now)), ("$final", balance),
            ("$peak", points.Max(p => p.BalanceCents)));

        var number = Convert.ToInt32(Scalar(connection, tx, "SELECT number FROM cycles WHERE id = $cycle;",
            ("$cycle", cycleId)));
        OpenCycle(connection, tx, accountId, number + 1, now);
        tx.Commit();

        return new RefillResult(ReadCycles(connection, accountId).Single(c => c.Number == number + 1), null, null);
    }

    public IReadOnlyList<CycleView> GetCycles(long accountId)
    {
        using var connection = Open();
        return ReadCycles(connection, accountId);
    }

    private static List<CycleView> ReadCycles(SqliteConnection connection, long accountId)
    {
        var rows = new List<(long Id, int Number, DateTimeOffset Start, DateTimeOffset? End, long Deposit, int Bets)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT c.id, c.number, c.started_at, c.ended_at, c.deposit_cents,
                       (SELECT COUNT(*) FROM bets b WHERE b.cycle_id = c.id)
                FROM cycles c WHERE c.account_id = $account ORDER BY c.number;
                """;
            Bind(cmd, ("$account", accountId));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), reader.GetInt32(1), Iso.Parse(reader.GetString(2)),
                    reader.IsDBNull(3) ? null : Iso.Parse(reader.GetString(3)), reader.GetInt64(4), reader.GetInt32(5)));
            }
        }

        return rows.Select(r =>
        {
            var points = ReadBalancePoints(connection, null, r.Id);
            return new CycleView(r.Number, r.Start, r.End, Money.FromCents(r.Deposit),
                Money.FromCents(points.Count == 0 ? 0 : points[^1].BalanceCents),
                Money.FromCents(points.Count == 0 ? 0 : points.Max(p => p.BalanceCents)), r.Bets);
        }).ToList();
    }

    /// <summary>The balance after each movement of a cycle; null cycle number means the open cycle.</summary>
    public IReadOnlyList<BalancePoint> GetBalanceHistory(long accountId, int? cycleNumber)
    {
        using var connection = Open();
        var cycleId = Scalar(connection, null, """
            SELECT id FROM cycles
            WHERE account_id = $account AND (($number IS NULL AND ended_at IS NULL) OR number = $number);
            """,
            ("$account", accountId), ("$number", cycleNumber));
        return cycleId is null
            ? []
            : ReadBalancePoints(connection, null, (long)cycleId)
                .Select(p => new BalancePoint(p.At, p.Kind, Money.FromCents(p.AmountCents), Money.FromCents(p.BalanceCents)))
                .ToList();
    }

    private static List<(DateTimeOffset At, BalanceMovementKind Kind, long AmountCents, long BalanceCents)>
        ReadBalancePoints(SqliteConnection connection, SqliteTransaction? tx, long cycleId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT at, kind, amount_cents FROM balance_movements WHERE cycle_id = $cycle ORDER BY at, id;
            """;
        Bind(cmd, ("$cycle", cycleId));
        using var reader = cmd.ExecuteReader();
        var points = new List<(DateTimeOffset, BalanceMovementKind, long, long)>();
        long balance = 0;
        while (reader.Read())
        {
            var amount = reader.GetInt64(2);
            balance += amount;
            points.Add((Iso.Parse(reader.GetString(0)), Enum.Parse<BalanceMovementKind>(reader.GetString(1)), amount,
                balance));
        }
        return points;
    }
}
