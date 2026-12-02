using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Odds;

// GamblingTool collector: runs one pass (morning capture of the next 24 hours for now).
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
});

try
{
    var result = await app.RunCollectorPassAsync();
    Console.WriteLine(
        $"Passe terminée ({ParisTime.ToParis(result.StartedAt):dd/MM/yyyy HH:mm}) : " +
        $"{result.SportsListed} sports listés, {result.SportsWithEvents} avec des événements, " +
        $"{result.EventsSeen} événements, {result.SnapshotsCaptured} captures de cotes, " +
        $"{result.OddsCalls} appels de cotes.");
    Console.WriteLine($"Base : {paths.DatabasePath}");
    return 0;
}
catch (OddsProviderException ex)
{
    Console.Error.WriteLine($"Erreur The Odds API : {ex.Message}");
    return 1;
}
