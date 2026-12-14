using System.Globalization;

namespace GamblingTool.Core.Strategies;

/// <summary>
/// Filters every strategy can use, set in its parameters next to the strategy's own. They cost no API credit: they
/// work on the odds of the morning capture. The strategy only sees the events that pass the match filters, and each
/// proposal must pass every filter (match and pick) to be placed; one that does not is logged as filtered.
/// </summary>
public static class StrategyFilters
{
    public const string MaxMargin = "MaxMargin";
    public const string MinValue = "MinValue";
    public const string BestPrice = "BestPrice";
    public const string Outcomes = "Outcomes";
    public const string MinHours = "MinHours";
    public const string MaxHours = "MaxHours";
    public const string MinBookmakers = "MinBookmakers";
    public const string Days = "Days";
    public const string NoDraw = "NoDraw";
    public const string DrawOnly = "DrawOnly";

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private static readonly string[] DayNames = ["dim", "lun", "mar", "mer", "jeu", "ven", "sam"];

    public static IReadOnlyList<StrategyParameterInfo> ParameterInfos { get; } =
    [
        new(MaxMargin, "Marge max du bookmaker (%)", StrategyParameterKind.Number, Required: false,
            "Marge du bookmaker sur le match (somme des 1/cote − 1). Par ex. 6."),
        new(MinValue, "Écart min avec la moyenne (%)", StrategyParameterKind.Number, Required: false,
            "Cote du pari comparée à la moyenne des autres bookmakers sur la même issue. Par ex. 3 : au moins 3 % au-dessus."),
        new(BestPrice, "Meilleure cote du marché", StrategyParameterKind.Boolean, Required: false,
            "Ne joue que si aucun autre bookmaker ne paie plus cette issue."),
        new(Outcomes, "Issues", StrategyParameterKind.Text, Required: false,
            "Parmi 1 (domicile), N (nul) et 2 (extérieur), séparées par des virgules. Par ex. « 2 » ou « 1,2 »."),
        new(MinHours, "Délai min avant le match (h)", StrategyParameterKind.Number, Required: false,
            "Heures entre la décision et le coup d'envoi, au moins."),
        new(MaxHours, "Délai max avant le match (h)", StrategyParameterKind.Number, Required: false,
            "Heures entre la décision et le coup d'envoi, au plus."),
        new(MinBookmakers, "Bookmakers min sur le match", StrategyParameterKind.Number, Required: false,
            "Nombre de bookmakers qui cotent le match, au moins (peu de bookmakers : souvent une petite ligue)."),
        new(Days, "Jours du match", StrategyParameterKind.Text, Required: false,
            "lun, mar, mer, jeu, ven, sam, dim (heure de Paris), séparés par des virgules. Par ex. « sam,dim »."),
        new(NoDraw, "Matchs sans nul uniquement", StrategyParameterKind.Boolean, Required: false,
            "Ne joue que les matchs à deux issues (victoire ou défaite) : aucun bookmaker ne cote le nul."),
        new(DrawOnly, "Matchs avec nul uniquement", StrategyParameterKind.Boolean, Required: false,
            "Ne joue que les matchs à trois issues : au moins un bookmaker cote le nul."),
    ];

    /// <summary>Checks the values of the filters that are set; returns the problem, or null.</summary>
    public static string? Validate(StrategyParameters parameters)
    {
        foreach (var name in new[] { MaxMargin, MinHours, MaxHours, MinBookmakers })
        {
            if (parameters.Has(name) && parameters.Decimal(name) < 0)
            {
                return $"Filtre « {Label(name)} » : une valeur positive est attendue.";
            }
        }
        if (parameters.Bool(NoDraw) && parameters.Bool(DrawOnly))
        {
            return $"Filtres « {Label(NoDraw)} » et « {Label(DrawOnly)} » : cochez l'un ou l'autre, pas les deux.";
        }
        if (parameters.Has(MinBookmakers) && parameters.Decimal(MinBookmakers) != decimal.Truncate(parameters.Decimal(MinBookmakers)))
        {
            return $"Filtre « {Label(MinBookmakers)} » : un nombre entier est attendu.";
        }
        if (parameters.Has(MinHours) && parameters.Has(MaxHours) && parameters.Decimal(MinHours) > parameters.Decimal(MaxHours))
        {
            return "Filtres de délai : le délai min dépasse le délai max.";
        }
        if (parameters.String(Outcomes) is { } outcomes && ParseOutcomes(outcomes) is null)
        {
            return $"Filtre « {Label(Outcomes)} » : utilisez 1, N et 2, séparés par des virgules.";
        }
        if (parameters.String(Days) is { } days && ParseDays(days) is null)
        {
            return $"Filtre « {Label(Days)} » : utilisez lun, mar, mer, jeu, ven, sam, dim, séparés par des virgules.";
        }
        return null;
    }

    /// <summary>The events that pass the match filters, as the strategy sees them.</summary>
    public static IReadOnlyList<MarketEvent> FilterEvents(IReadOnlyList<MarketEvent> events, StrategyParameters parameters,
        string bookmaker, DateTimeOffset now) =>
        events.Where(e => EventRejection(e, parameters, bookmaker, now) is null).ToList();

    /// <summary>Why a match does not pass the match filters, or null.</summary>
    public static string? EventRejection(MarketEvent e, StrategyParameters parameters, string bookmaker, DateTimeOffset now)
    {
        if (parameters.Bool(NoDraw) && e.OddsByBookmaker.Values.Any(odds => odds.Any(o => o.Kind == OutcomeKind.Draw)))
        {
            return "match avec nul possible";
        }
        if (parameters.Bool(DrawOnly) && !e.OddsByBookmaker.Values.Any(odds => odds.Any(o => o.Kind == OutcomeKind.Draw)))
        {
            return "match sans nul";
        }
        var hours = (decimal)(e.CommenceTime - now).TotalHours;
        if (parameters.Has(MinHours) && hours < parameters.Decimal(MinHours))
        {
            return $"coup d'envoi dans {Number(hours)} h, moins de {Number(parameters.Decimal(MinHours))} h";
        }
        if (parameters.Has(MaxHours) && hours > parameters.Decimal(MaxHours))
        {
            return $"coup d'envoi dans {Number(hours)} h, plus de {Number(parameters.Decimal(MaxHours))} h";
        }
        if (parameters.String(Days) is { } days && ParseDays(days) is { } allowed)
        {
            var day = ParisTime.ToParis(e.CommenceTime).DayOfWeek;
            if (!allowed.Contains(day))
            {
                return $"match un {DayNames[(int)day]}";
            }
        }
        if (parameters.Has(MinBookmakers) && e.OddsByBookmaker.Count < parameters.Decimal(MinBookmakers))
        {
            return $"{e.OddsByBookmaker.Count} bookmaker(s) sur le match, moins de {Number(parameters.Decimal(MinBookmakers))}";
        }
        if (parameters.Has(MaxMargin))
        {
            var margin = e.Margin(bookmaker);
            if (margin is null)
            {
                return "marge inconnue (match non coté par le bookmaker)";
            }
            if (margin.Value * 100 > parameters.Decimal(MaxMargin))
            {
                return $"marge {Number(margin.Value * 100)} %, plus de {Number(parameters.Decimal(MaxMargin))} %";
            }
        }
        return null;
    }

    /// <summary>Why a pick does not pass the filters (its match's, then its own), or null.</summary>
    public static string? SelectionRejection(MarketEvent e, string outcome, StrategyParameters parameters, string bookmaker,
        DateTimeOffset now)
    {
        if (EventRejection(e, parameters, bookmaker, now) is { } eventReason)
        {
            return eventReason;
        }
        var odds = e.OddsAt(bookmaker).FirstOrDefault(o => o.Outcome == outcome);
        if (odds is null)
        {
            return null; // Not priced: the bet validation refuses it with its own reason.
        }
        if (parameters.String(Outcomes) is { } outcomes && ParseOutcomes(outcomes) is { } kinds && !kinds.Contains(odds.Kind))
        {
            return $"issue {KindLabel(odds.Kind)} non retenue";
        }
        if (parameters.Has(MinValue))
        {
            var average = e.AveragePrice(outcome, excludingBookmaker: bookmaker);
            if (average is null)
            {
                return "aucun autre bookmaker pour comparer la cote";
            }
            var value = (odds.Price / average.Value - 1) * 100;
            if (value < parameters.Decimal(MinValue))
            {
                return $"cote {Number(value)} % par rapport à la moyenne ({Number(average.Value)}), moins de " +
                       $"{Number(parameters.Decimal(MinValue))} %";
            }
        }
        if (parameters.Bool(BestPrice) && e.BestPrice(outcome, excludingBookmaker: bookmaker) is { } best && best > odds.Price)
        {
            return $"un autre bookmaker paie plus ({Number(best)})";
        }
        return null;
    }

    private static string Label(string name) => ParameterInfos.Single(p => p.Name == name).Label;

    private static string Number(decimal value) => decimal.Round(value, 2).ToString("0.##", French);

    private static string KindLabel(OutcomeKind kind) => kind switch
    {
        OutcomeKind.Home => "1",
        OutcomeKind.Draw => "N",
        OutcomeKind.Away => "2",
        _ => "autre",
    };

    private static HashSet<OutcomeKind>? ParseOutcomes(string text)
    {
        var kinds = new HashSet<OutcomeKind>();
        foreach (var part in Split(text))
        {
            switch (part.ToUpperInvariant())
            {
                case "1": kinds.Add(OutcomeKind.Home); break;
                case "N": kinds.Add(OutcomeKind.Draw); break;
                case "2": kinds.Add(OutcomeKind.Away); break;
                default: return null;
            }
        }
        return kinds.Count == 0 ? null : kinds;
    }

    private static HashSet<DayOfWeek>? ParseDays(string text)
    {
        var days = new HashSet<DayOfWeek>();
        foreach (var part in Split(text))
        {
            var index = Array.FindIndex(DayNames, d => part.StartsWith(d, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return null;
            }
            days.Add((DayOfWeek)index);
        }
        return days.Count == 0 ? null : days;
    }

    private static IEnumerable<string> Split(string text) =>
        text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
