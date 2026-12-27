namespace GamblingTool.Core.Strategies;

/// <summary>
/// The strategies installed when the simulation starts over, each with a fixed 5 € stake so that they compare on
/// equal terms, on <see cref="Bookmakers"/>. The selection follows the first test session (16–26 December 2026):
/// short-priced favourites lost, odds between 1.75 and 3.00 did best, and home teams did worse than their odds said.
/// Two accumulators test whether combining favourites does better than betting them one by one.
/// </summary>
public static class StarterStrategies
{
    /// <summary>The bookmakers each starter strategy is switched on at: one account per strategy and bookmaker.</summary>
    public static IReadOnlyList<string> Bookmakers { get; } = [Core.Bookmakers.WinamaxFr, "unibet_fr"];

    public static IReadOnlyList<StrategyDefinition> All { get; } =
    [
        // Kept from the first session.
        Range("Favoris moyens (tous matchs)", OddsRangeStrategy.Lowest, 1.46m, 2.00m),
        Range("Outsiders légers (2 issues)", OddsRangeStrategy.Highest, 2.01m, 3.00m, (StrategyFilters.NoDraw, true)),
        Range("Outsiders légers (tous matchs)", OddsRangeStrategy.Highest, 2.01m, 3.00m),
        Range("Gros outsiders", OddsRangeStrategy.Highest, 3.01m, null),
        // New: the away team only, and close matches.
        Range("Favori extérieur", OddsRangeStrategy.Lowest, 1.50m, 2.00m, (StrategyFilters.Outcomes, "2")),
        Range("Outsider extérieur", OddsRangeStrategy.Highest, 2.01m, 3.00m, (StrategyFilters.Outcomes, "2")),
        Range("Favori serré", OddsRangeStrategy.Lowest, 1.75m, 2.00m),
        // Accumulators: two legs, up to three a day, safest picks first.
        Combo("Combiné 2 favoris", 1.30m, 1.60m),
        Combo("Combiné 2 favoris extérieurs", 1.50m, 2.00m, (StrategyFilters.Outcomes, "2")),
    ];

    private static StrategyDefinition Combo(string name, decimal min, decimal max,
        params (string Name, object Value)[] filters)
    {
        var range = Range(name, OddsRangeStrategy.Lowest, min, max, filters);
        var parameters = range.Parameters.Values.ToDictionary(v => v.Key, v => v.Value);
        parameters["Legs"] = System.Text.Json.JsonSerializer.SerializeToElement(2);
        parameters["Combos"] = System.Text.Json.JsonSerializer.SerializeToElement(3);
        parameters["Order"] = System.Text.Json.JsonSerializer.SerializeToElement(ComboStrategy.Safest);
        return range with { Strategy = "Combo", Parameters = new StrategyParameters(parameters) };
    }

    private static StrategyDefinition Range(string name, string target, decimal min, decimal? max,
        params (string Name, object Value)[] filters)
    {
        var parameters = new List<(string, object)> { ("Target", target), ("GapBetween", target), ("MinOdds", min) };
        if (max is { } m)
        {
            parameters.Add(("MaxOdds", m));
        }
        parameters.AddRange(filters);
        return new StrategyDefinition(name, "OddsRange", Staking.FixedAmount(5), StrategyParameters.Of([.. parameters]));
    }
}
