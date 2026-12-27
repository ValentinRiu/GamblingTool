using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Export;
using GamblingTool.Core.Logging;
using GamblingTool.Core.Odds;

// GamblingTool collector. Commands:
//   (none) or "run": one pass (morning odds, scores, settlement, closings, strategies) within the day's credit
//     budget. It works from the recorded state: run it at any time, as often as wanted; it only does what is left.
//   "export bets|odds <file> [--from yyyy-mm-dd] [--to yyyy-mm-dd] [--format standard|excel]": a CSV export (days
//     in Paris time, both included).
//   "install" / "uninstall": creates (or replaces) / removes the Windows Task Scheduler task that runs passes at
//     start-up, every morning and every 30 minutes. Needs an administrator terminal.
//   "--home <folder>", with any command: the data folder (default %AppData%/GamblingTool); the task passes it.
// Everything it prints also goes to %AppData%/GamblingTool/logs/collector-<day>.log (one file per day, 30 days
// kept), with each API call; the API key is masked.
// Exit codes: 0 success, 1 provider error, 2 missing API key, 3 another pass already running, 4 bad command line,
// 5 unexpected error (details in the log), 6 administrator rights needed.

var paths = AppPaths.Default();
var home = Array.IndexOf(args, "--home");
if (home >= 0)
{
    if (home + 1 >= args.Length || string.IsNullOrWhiteSpace(args[home + 1]))
    {
        Console.Error.WriteLine("--home attend un dossier.");
        return 4;
    }
    paths = new AppPaths(args[home + 1]);
    args = [.. args[..home], .. args[(home + 2)..]];
}
if (args is ["run", ..])
{
    if (args.Length > 1)
    {
        Console.Error.WriteLine($"run ne prend pas d'argument (reçu « {args[1]} »).");
        return 4;
    }
    args = [];
}
AppSettings settings;
var fileLog = new FileLog(paths.LogsDirectory, "collector");
try
{
    settings = AppSettings.Load(paths.SettingsPath);
}
catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
{
    fileLog.Error($"Lecture de {paths.SettingsPath} impossible", ex);
    Console.Error.WriteLine($"Impossible de lire {paths.SettingsPath} : {ex.Message}");
    return 5;
}
IAppLog log = new RedactingLog(fileLog, () => [settings.ApiKey]);

void Say(string message)
{
    Console.WriteLine(message);
    log.Info(message);
}

int Fail(int code, string message, LogLevel level = LogLevel.Error)
{
    Console.Error.WriteLine(message);
    log.Write(level, $"{message} (code de sortie {code})");
    return code;
}

log.Info(args.Length == 0 ? "Collecteur lancé." : $"Collecteur lancé : {string.Join(' ', args)}");

if (args is ["install"] or ["uninstall"])
{
    return InstallCommand.Run(args[0] == "install", paths, log);
}

if (args.Length > 0)
{
    if (args[0] != "export")
    {
        return Fail(4, $"Commande inconnue « {args[0]} ». Commandes : run (par défaut), install, uninstall, export. " +
            ExportCommand.Usage);
    }
    var exportCode = ExportCommand.Run(args[1..], paths, settings);
    log.Write(exportCode == 0 ? LogLevel.Info : LogLevel.Error, $"Export terminé (code de sortie {exportCode}).");
    return exportCode;
}

if (string.IsNullOrWhiteSpace(settings.ApiKey))
{
    return Fail(2, "Aucune clé The Odds API configurée : ouvrez GamblingTool pour la saisir, ou renseignez " +
        $"\"ApiKey\" dans {paths.SettingsPath}.");
}

GamblingToolApp app;
try
{
    app = GamblingToolApp.Create(new GamblingToolOptions
    {
        DatabasePath = paths.DatabasePath,
        ApiKey = settings.ApiKey,
        MonthlyCreditCap = settings.MonthlyCreditCap,
        MorningOddsBudgetPercent = settings.MorningOddsBudgetPercent,
        ClosingOddsEnabled = settings.ClosingOddsEnabled,
        ClosingOddsOnlyForBets = settings.ClosingOddsOnlyForBets,
        SportExclusionThreshold = settings.SportExclusionThreshold,
        ManualBookmaker = settings.ManualBookmaker,
        Log = fileLog,
    });
}
catch (Exception ex)
{
    log.Error($"Ouverture de la base {paths.DatabasePath} impossible", ex);
    return Fail(5, $"Ouverture de la base impossible : {ex.Message}. Détails dans {paths.LogsDirectory}.");
}
using var _ = app;

try
{
    var result = await app.RunCollectorPassAsync();
    Say(
        $"Passe terminée ({ParisTime.ToParis(result.StartedAt):dd/MM/yyyy HH:mm}) : " +
        $"{result.SportsListed} sports listés, {result.SportsWithEvents} avec des événements, " +
        $"{result.EventsSeen} événements, {result.SnapshotsCaptured} captures de cotes, " +
        $"{result.OddsCalls} appels de cotes, {result.ScoreCalls} appels de scores.");
    if (!result.MorningCaptureStarted)
    {
        Say("Capture du matin de cette fenêtre déjà faite : seules les cotes manquantes sont demandées.");
    }
    if (result.ClosingCalls + result.ClosingSkippedForBudget.Count > 0)
    {
        Say($"Clôtures : {result.ClosingSnapshots} captures ({result.ClosingCalls} appels).");
    }
    if (result.Strategies is { Decided: > 0 } or { AccountsRefilled: > 0 })
    {
        var s = result.Strategies;
        Say($"Stratégies : {s.Decided} décision(s), {s.Placed} pari(s) placé(s), {s.Refused} refusé(s), " +
            $"{s.Failed} échec(s), {s.Filtered} écarté(s) par les filtres, {s.AccountsRefilled} recharge(s) automatique(s).");
    }
    var credits = result.Credits;
    Say(
        $"Crédits : {result.CreditsSpent} dépensés, {credits.UsedToday}/{credits.DayBudget} aujourd'hui, " +
        $"{credits.UsedThisMonth}/{credits.MonthlyCap} ce mois-ci" +
        (credits.ProviderRemaining is { } remaining ? $", {remaining} restants chez The Odds API." : "."));
    foreach (var gap in result.NewGaps)
    {
        Say($"Trou de collecte ({gap.Kind}) : " +
            string.Join(" · ", new[] { gap.WindowStart is { } w ? $"fenêtre du {ParisTime.ToParis(w):dd/MM/yyyy HH:mm}" : null,
                gap.SportKey, gap.EventId, gap.Detail }.Where(p => p is not null)));
    }
    if (result.OddsSkippedForBudget.Count + result.ScoresSkippedForBudget.Count + result.ClosingSkippedForBudget.Count > 0)
    {
        Say(
            $"Budget du jour atteint : cotes non capturées pour {Describe(result.OddsSkippedForBudget)}, " +
            $"scores non demandés pour {Describe(result.ScoresSkippedForBudget)}, " +
            $"clôtures non capturées pour {Describe(result.ClosingSkippedForBudget)}.");
    }
    Say($"Base : {paths.DatabasePath}");
    return 0;
}
catch (CollectorBusyException ex)
{
    return Fail(3, ex.Message, LogLevel.Warning);
}
catch (OddsProviderException ex)
{
    return Fail(1, $"Erreur The Odds API : {ex.Message}");
}
catch (Exception ex)
{
    // The pass logged the details (stack trace included); the console only gets the message.
    return Fail(5, $"Erreur inattendue : {ex.Message}. Détails dans {paths.LogsDirectory}.");
}

static string Describe(IReadOnlyList<string> sports) => sports.Count == 0 ? "aucun sport" : string.Join(", ", sports);
