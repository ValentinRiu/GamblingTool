namespace GamblingTool.Core.Storage;

/// <summary>Starting the simulation over.</summary>
internal sealed partial class GamblingStore
{
    /// <summary>
    /// Deletes every strategy, account, cycle, bet and strategy journal, the manual account included. The collected
    /// data (sports, events, odds, scores, API calls, collector runs) and the settings stay.
    /// </summary>
    public void ResetSimulation()
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        foreach (var table in new[]
                 {
                     "strategy_log", "strategy_decisions", "strategy_assignments", "strategies", "balance_movements",
                     "selections", "bets", "cycles", "accounts",
                 })
        {
            Execute(connection, tx, $"DELETE FROM {table};");
        }
        tx.Commit();
    }
}
