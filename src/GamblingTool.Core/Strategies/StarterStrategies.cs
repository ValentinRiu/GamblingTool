namespace GamblingTool.Core.Strategies;

/// <summary>
/// The strategies installed when the simulation starts over: one per odds band, each with a fixed 5 € stake so that
/// they compare on equal terms, then the same bands restricted to odds at least 3 % above the average of the other
/// bookmakers ("value"). Bands do not overlap (odds have two decimals).
/// </summary>
public static class StarterStrategies
{
    public static IReadOnlyList<StrategyDefinition> All { get; } = Build();

    private static List<StrategyDefinition> Build()
    {
        (string Name, string Target, decimal Min, decimal? Max)[] bands =
        [
            ("Favoris forts", OddsRangeStrategy.Lowest, 1.15m, 1.45m),
            ("Favoris moyens", OddsRangeStrategy.Lowest, 1.46m, 2.00m),
            ("Outsiders légers", OddsRangeStrategy.Highest, 2.01m, 3.00m),
            ("Gros outsiders", OddsRangeStrategy.Highest, 3.01m, null),
        ];
        var all = new List<StrategyDefinition>();
        foreach (var withValue in new[] { false, true })
        {
            foreach (var (name, target, min, max) in bands)
            {
                var parameters = new List<(string, object)>
                {
                    ("Target", target), ("GapBetween", target), ("MinOdds", min),
                };
                if (max is { } m)
                {
                    parameters.Add(("MaxOdds", m));
                }
                if (withValue)
                {
                    parameters.Add((StrategyFilters.MinValue, 3m));
                }
                all.Add(new StrategyDefinition(withValue ? $"{name} (value 3 %)" : name, "OddsRange",
                    Staking.FixedAmount(5), StrategyParameters.Of([.. parameters])));
            }
        }
        return all;
    }
}
