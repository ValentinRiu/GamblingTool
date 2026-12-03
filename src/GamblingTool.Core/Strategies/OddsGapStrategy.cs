namespace GamblingTool.Core.Strategies;

/// <summary>
/// Example strategy. On each event priced by the account's bookmaker, take the outcome with the highest odds; bet on it
/// when those odds are above <c>MinOdds</c> (X) and at least <c>MinGap</c> (Y) above the second-highest odds.
/// Optional: <c>MaxOdds</c> (upper bound) and <c>Sport</c> (sport key prefix, e.g. "soccer").
/// <code>
/// { "Name": "Outsider 3+ écart 1", "Strategy": "OddsGap", "Staking": { "Mode": "Fixed", "Value": 2 },
///   "Parameters": { "MinOdds": 3.0, "MinGap": 1.0 } }
/// </code>
/// </summary>
public sealed class OddsGapStrategy : IStrategy
{
    public IReadOnlyList<BetProposal> Decide(StrategyContext context)
    {
        var minOdds = context.Parameters.Decimal("MinOdds");
        var minGap = context.Parameters.Decimal("MinGap");
        var maxOdds = context.Parameters.Decimal("MaxOdds", decimal.MaxValue);
        var sport = context.Parameters.String("Sport");

        var proposals = new List<BetProposal>();
        foreach (var e in context.Events)
        {
            if (sport is not null && !e.SportKey.StartsWith(sport, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var odds = e.OddsAt(context.Account.Bookmaker).OrderByDescending(o => o.Price).ToList();
            if (odds.Count < 2)
            {
                continue;
            }

            var (best, second) = (odds[0], odds[1]);
            if (best.Price > minOdds && best.Price <= maxOdds && best.Price - second.Price >= minGap)
            {
                proposals.Add(BetProposal.Single(e.EventId, best.Outcome));
            }
        }
        return proposals;
    }
}
