namespace GamblingTool.Core.Strategies;

/// <summary>
/// Configurable strategy. On each event priced by the account's bookmaker, sort the outcomes by odds and bet on the
/// lowest (<c>Target</c> = Lowest) or the highest (<c>Target</c> = Highest) odds, when:
/// <list type="bullet">
/// <item>those odds are within <c>MinOdds</c> and <c>MaxOdds</c>, both inclusive and optional;</item>
/// <item>the gap between the two lowest odds (<c>GapBetween</c> = Lowest) or the two highest (Highest) is within
/// <c>MinGap</c> and <c>MaxGap</c>, both inclusive and optional. The gap is always positive: second lowest − lowest,
/// or highest − second highest.</item>
/// </list>
/// An event where the odds bet on are shared by two outcomes is skipped: there is no single outcome to take.
/// Optional: <c>Sport</c> (sport key prefix).
/// </summary>
public sealed class OddsRangeStrategy : IDescribedStrategy
{
    public const string Lowest = "Lowest";
    public const string Highest = "Highest";

    public string Description =>
        "Sur chaque match, joue la plus faible ou la plus forte cote, si elle est entre la cote minimale et la cote " +
        "maximale, et si l'écart choisi (entre les deux plus faibles cotes ou entre les deux plus fortes) est entre " +
        "l'écart minimal et l'écart maximal. Bornes comprises, toutes facultatives.";

    public IReadOnlyList<StrategyParameterInfo> ParameterInfos { get; } =
    [
        new("Target", "Cote jouée", StrategyParameterKind.Choice, Required: true,
            "L'issue sur laquelle parier.",
            [new(Lowest, "La plus faible (favori)"), new(Highest, "La plus forte (outsider)")]),
        new("MinOdds", "Cote minimale", StrategyParameterKind.Number, Required: false,
            "La cote jouée doit être au moins égale."),
        new("MaxOdds", "Cote maximale", StrategyParameterKind.Number, Required: false,
            "La cote jouée doit être au plus égale."),
        new("GapBetween", "Écart entre", StrategyParameterKind.Choice, Required: true,
            "Les deux cotes dont on mesure l'écart.",
            [
                new(Lowest, "Les deux plus faibles cotes"),
                new(Highest, "Les deux plus fortes cotes"),
            ]),
        new("MinGap", "Écart minimal", StrategyParameterKind.Number, Required: false,
            "L'écart doit être au moins égal."),
        new("MaxGap", "Écart maximal", StrategyParameterKind.Number, Required: false,
            "L'écart doit être au plus égal."),
        new("Sport", "Sport", StrategyParameterKind.Text, Required: false,
            "Facultatif : début de la clé du sport, par ex. soccer ou basketball_nba."),
    ];

    public string? Validate(StrategyParameters parameters)
    {
        foreach (var name in new[] { "MinOdds", "MaxOdds", "MinGap", "MaxGap" })
        {
            if (parameters.Has(name) && parameters.Decimal(name) < 0)
            {
                return $"Paramètre « {Label(name)} » : un nombre positif est attendu.";
            }
        }
        if (parameters.Has("MinOdds") && parameters.Has("MaxOdds") &&
            parameters.Decimal("MinOdds") > parameters.Decimal("MaxOdds"))
        {
            return "La cote minimale dépasse la cote maximale.";
        }
        if (parameters.Has("MinGap") && parameters.Has("MaxGap") &&
            parameters.Decimal("MinGap") > parameters.Decimal("MaxGap"))
        {
            return "L'écart minimal dépasse l'écart maximal.";
        }
        return null;
    }

    public IReadOnlyList<BetProposal> Decide(StrategyContext context) =>
        Picks(context).Select(p => BetProposal.Single(p.Event.EventId, p.Pick.Outcome)).ToList();

    /// <summary>The outcome picked on each event that meets the parameters, in the order of the events.</summary>
    internal static IEnumerable<(MarketEvent Event, OutcomeOdds Pick)> Picks(StrategyContext context)
    {
        var p = context.Parameters;
        var onHighest = p.String("Target") == Highest;
        var gapOnHighest = p.String("GapBetween") == Highest;
        var minOdds = p.Decimal("MinOdds", 0);
        var maxOdds = p.Decimal("MaxOdds", decimal.MaxValue);
        var minGap = p.Decimal("MinGap", 0);
        var maxGap = p.Decimal("MaxGap", decimal.MaxValue);
        var sport = p.String("Sport");

        foreach (var e in context.Events)
        {
            if (sport is not null && !e.SportKey.StartsWith(sport, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var odds = e.OddsAt(context.Account.Bookmaker).OrderBy(o => o.Price).ToList();
            if (odds.Count < 2)
            {
                continue;
            }

            var (lowest, secondLowest) = (odds[0], odds[1]);
            var (highest, secondHighest) = (odds[^1], odds[^2]);
            var pick = onHighest ? highest : lowest;
            var tied = onHighest ? highest.Price == secondHighest.Price : lowest.Price == secondLowest.Price;
            var gap = gapOnHighest ? highest.Price - secondHighest.Price : secondLowest.Price - lowest.Price;
            if (!tied && pick.Price >= minOdds && pick.Price <= maxOdds && gap >= minGap && gap <= maxGap)
            {
                yield return (e, pick);
            }
        }
    }

    private string Label(string name) => ParameterInfos.Single(i => i.Name == name).Label;

    /// <summary>Checks odds and gap bounds; shared with <see cref="ComboStrategy"/>.</summary>
    internal static string? ValidateBounds(StrategyParameters parameters) => new OddsRangeStrategy().Validate(parameters);
}
