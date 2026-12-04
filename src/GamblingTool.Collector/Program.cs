using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Export;
using GamblingTool.Core.Odds;

// GamblingTool collector: runs one pass (morning odds, scores, settlement) within the day's credit budget.
// It works from the recorded state: run it at any time, as often as wanted; it only does what is left to do.
// "export bets|odds <file> [--from yyyy-mm-dd] [--to yyyy-mm-dd] [--format standard|excel]" writes a CSV export
// instead (days in Paris time, both included).
// Exit codes: 0 success, 1 provider error, 2 missing API key, 3 another pass already running, 4 bad command line.

var paths = AppPaths.Default();
var settings = AppSettings.Load(paths.SettingsPath);

if (args.Length > 0)
{
    if (args[0] != "export")
    {
        Console.Error.WriteLine($"Commande inconnue « {args[0]} ». {ExportCommand.Usage}");
        return 4;
    }
    return ExportCommand.Run(args[1..], paths, settings);
}

if (string.IsNullOrWhiteSpace(settings.ApiKey))
{
    Console.Error.WriteLine($"Aucune clé The Odds API configurée. Renseignez \"ApiKey\" dans {paths.SettingsPath}.");
    return 2;
}

using var app = GamblingToolApp.Create(new GamblingToolOptions
{
    DatabasePath = paths.DatabasePath,
    ApiKey = settings.ApiKey,
    MonthlyCreditCap = settings.MonthlyCreditCap,
    ClosingOddsEnabled = settings.ClosingOddsEnabled,
    SportExclusionThreshold = settings.SportExclusionThreshold,
    ManualBookmaker = settings.ManualBookmaker,
});

try
{
    var result = await app.RunCollectorPassAsync();
    Console.WriteLine(
        $"Passe terminée ({ParisTime.ToParis(result.StartedAt):dd/MM/yyyy HH:mm}) : " +
        $"{result.SportsListed} sports listés, {result.SportsWithEvents} avec des événements, " +
        $"{result.EventsSeen} événements, {result.SnapshotsCaptured} captures de cotes, " +
        $"{result.OddsCalls} appels de cotes, {result.ScoreCalls} appels de scores.");
    if (!result.MorningCaptureStarted)
    {
        Console.WriteLine("Capture du matin de cette fenêtre déjà faite : seules les cotes manquantes sont demandées.");
    }
    if (result.ClosingCalls + result.ClosingSkippedForBudget.Count > 0)
    {
        Console.WriteLine($"Clôtures : {result.ClosingSnapshots} captures ({result.ClosingCalls} appels).");
    }
    if (result.Strategies is { Decided: > 0 } or { AccountsRefilled: > 0 })
    {
        var s = result.Strategies;
        Console.WriteLine($"Stratégies : {s.Decided} décision(s), {s.Placed} pari(s) placé(s), {s.Refused} refusé(s), " +
            $"{s.Failed} échec(s), {s.Filtered} écarté(s) par les filtres, {s.AccountsRefilled} recharge(s) automatique(s).");
    }
    var credits = result.Credits;
    Console.WriteLine(
        $"Crédits : {result.CreditsSpent} dépensés, {credits.UsedToday}/{credits.DayBudget} aujourd'hui, " +
        $"{credits.UsedThisMonth}/{credits.MonthlyCap} ce mois-ci" +
        (credits.ProviderRemaining is { } remaining ? $", {remaining} restants chez The Odds API." : "."));
    foreach (var gap in result.NewGaps)
    {
        Console.WriteLine($"Trou de collecte ({gap.Kind}) : " +
            string.Join(" · ", new[] { gap.WindowStart is { } w ? $"fenêtre du {ParisTime.ToParis(w):dd/MM/yyyy HH:mm}" : null,
                gap.SportKey, gap.EventId, gap.Detail }.Where(p => p is not null)));
    }
    if (result.OddsSkippedForBudget.Count + result.ScoresSkippedForBudget.Count + result.ClosingSkippedForBudget.Count > 0)
    {
        Console.WriteLine(
            $"Budget du jour atteint : cotes non capturées pour {Describe(result.OddsSkippedForBudget)}, " +
            $"scores non demandés pour {Describe(result.ScoresSkippedForBudget)}, " +
            $"clôtures non capturées pour {Describe(result.ClosingSkippedForBudget)}.");
    }
    Console.WriteLine($"Base : {paths.DatabasePath}");
    return 0;
}
catch (CollectorBusyException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 3;
}
catch (OddsProviderException ex)
{
    Console.Error.WriteLine($"Erreur The Odds API : {ex.Message}");
    return 1;
}

static string Describe(IReadOnlyList<string> sports) => sports.Count == 0 ? "aucun sport" : string.Join(", ", sports);
