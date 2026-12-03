namespace GamblingTool.Core.Strategies;

/// <summary>
/// Example strategy. On each event priced by the account's bookmaker, take the outcome with the highest odds; bet on it
/// when those odds are above <c>MinOdds</c> (X) and at least <c>MinGap</c> (Y) above the second-highest odds.
/// Optional: <c>MaxOdds</c> (upper bound) and <c>Sport</c> (sport key prefix, e.g. "soccer").
/// </summary>
public sealed class OddsGapStrategy : IDescribedStrategy
{
    public string Description =>
        "Sur chaque match, prend l'issue à la plus forte cote et la joue si cette cote dépasse la cote minimale " +
        "et devance la deuxième plus forte cote d'au moins l'écart minimal.";

    public IReadOnlyList<StrategyParameterInfo> ParameterInfos { get; } =
    [
        new("MinOdds", "Cote minimale (X)", StrategyParameterKind.Number, Required: true,
            "La plus forte cote doit être strictement supérieure."),
        new("MinGap", "Écart minimal (Y)", StrategyParameterKind.Number, Required: true,
            "Plus forte cote − deuxième plus forte cote."),
        new("MaxOdds", "Cote maximale", StrategyParameterKind.Number, Required: false,
            "Facultatif : ignore les cotes au-dessus."),
        new("Sport", "Sport", StrategyParameterKind.Text, Required: false,
            "Facultatif : début de la clé du sport, par ex. soccer ou soccer_france."),
    ];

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
