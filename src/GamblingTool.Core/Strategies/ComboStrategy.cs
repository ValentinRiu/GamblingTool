namespace GamblingTool.Core.Strategies;

/// <summary>
/// Accumulators built from the picks of <see cref="OddsRangeStrategy"/> (same parameters). The picks that pass the
/// filters are sorted, the safest first (lowest odds) or the soonest first, then grouped by <c>Legs</c> on distinct
/// events: one accumulator per group, at most <c>Combos</c> a day (1 by default). An incomplete last group is dropped.
/// The total odds are the product of the legs' odds; one lost leg loses the whole bet.
/// </summary>
public sealed class ComboStrategy : IDescribedStrategy
{
    public const string Safest = "Safest";
    public const string Soonest = "Soonest";

    public string Description =>
        "Fait des combinés avec les issues que retiendrait « OddsRange » (mêmes réglages de cote et d'écart) : " +
        "les sélections qui passent les filtres sont classées, puis regroupées par le nombre de sélections choisi, " +
        "sur des matchs différents. Une seule sélection perdue fait perdre tout le combiné.";

    public IReadOnlyList<StrategyParameterInfo> ParameterInfos { get; } =
    [
        new("Legs", "Sélections par combiné", StrategyParameterKind.Number, Required: true,
            $"De 2 à {GamblingToolApp.MaxSelections}. Cote totale = produit des cotes."),
        new("Combos", "Combinés par jour", StrategyParameterKind.Number, Required: false,
            "Facultatif, 1 par défaut."),
        new("Order", "Sélections prises en premier", StrategyParameterKind.Choice, Required: true,
            "Comment choisir parmi les matchs possibles.",
            [new(Safest, "Les plus sûres (cotes les plus basses)"), new(Soonest, "Les matchs les plus proches")]),
        .. new OddsRangeStrategy().ParameterInfos,
    ];

    public string? Validate(StrategyParameters parameters)
    {
        var legs = parameters.Decimal("Legs");
        if (legs != decimal.Truncate(legs) || legs < 2 || legs > GamblingToolApp.MaxSelections)
        {
            return $"Paramètre « Sélections par combiné » : un nombre entier de 2 à {GamblingToolApp.MaxSelections}.";
        }
        if (parameters.Has("Combos") &&
            (parameters.Decimal("Combos") < 1 || parameters.Decimal("Combos") != decimal.Truncate(parameters.Decimal("Combos"))))
        {
            return "Paramètre « Combinés par jour » : un nombre entier, 1 au moins.";
        }
        return OddsRangeStrategy.ValidateBounds(parameters);
    }

    public IReadOnlyList<BetProposal> Decide(StrategyContext context)
    {
        var p = context.Parameters;
        var legs = (int)p.Decimal("Legs");
        var combos = (int)p.Decimal("Combos", 1);
        var picks = OddsRangeStrategy.Picks(context)
            .Where(x => StrategyFilters.SelectionRejection(x.Event, x.Pick.Outcome, p, context.Account.Bookmaker,
                context.Now) is null);
        picks = p.String("Order") == Soonest
            ? picks.OrderBy(x => x.Event.CommenceTime).ThenBy(x => x.Pick.Price)
            : picks.OrderBy(x => x.Pick.Price).ThenBy(x => x.Event.CommenceTime);

        return picks.Select(x => new SelectionRequest(x.Event.EventId, x.Pick.Outcome))
            .Chunk(legs)
            .Where(group => group.Length == legs)
            .Take(combos)
            .Select(group => new BetProposal(group))
            .ToList();
    }
}
