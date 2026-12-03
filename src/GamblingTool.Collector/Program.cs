using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Odds;

// GamblingTool collector: runs one pass (morning odds, scores, settlement) within the day's credit budget.
// Exit codes: 0 success, 1 provider error, 2 missing API key.

var paths = AppPaths.Default();
var settings = AppSettings.Load(paths.SettingsPath);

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
});

try
{
    var result = await app.RunCollectorPassAsync();
    Console.WriteLine(
        $"Passe terminée ({ParisTime.ToParis(result.StartedAt):dd/MM/yyyy HH:mm}) : " +
        $"{result.SportsListed} sports listés, {result.SportsWithEvents} avec des événements, " +
        $"{result.EventsSeen} événements, {result.SnapshotsCaptured} captures de cotes, " +
        $"{result.OddsCalls} appels de cotes, {result.ScoreCalls} appels de scores.");
    var credits = result.Credits;
    Console.WriteLine(
        $"Crédits : {result.CreditsSpent} dépensés, {credits.UsedToday}/{credits.DayBudget} aujourd'hui, " +
        $"{credits.UsedThisMonth}/{credits.MonthlyCap} ce mois-ci" +
        (credits.ProviderRemaining is { } remaining ? $", {remaining} restants chez The Odds API." : "."));
    if (result.OddsSkippedForBudget.Count + result.ScoresSkippedForBudget.Count > 0)
    {
        Console.WriteLine(
            $"Budget du jour atteint : cotes non capturées pour {Describe(result.OddsSkippedForBudget)}, " +
            $"scores non demandés pour {Describe(result.ScoresSkippedForBudget)}.");
    }
    Console.WriteLine($"Base : {paths.DatabasePath}");
    return 0;
}
catch (OddsProviderException ex)
{
    Console.Error.WriteLine($"Erreur The Odds API : {ex.Message}");
    return 1;
}

static string Describe(IReadOnlyList<string> sports) => sports.Count == 0 ? "aucun sport" : string.Join(", ", sports);
