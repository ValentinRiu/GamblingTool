using System.Globalization;
using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Export;

/// <summary>"export bets|odds &lt;file&gt; [--from yyyy-mm-dd] [--to yyyy-mm-dd] [--format standard|excel]".</summary>
internal static class ExportCommand
{
    public const string Usage =
        "Usage : GamblingTool.Collector export bets|odds <fichier.csv> [--from aaaa-mm-jj] [--to aaaa-mm-jj] " +
        "[--format standard|excel]";

    public static int Run(string[] args, AppPaths paths, AppSettings settings)
    {
        if (!TryParse(args, out var kind, out var file, out var period, out var format, out var problem))
        {
            Console.Error.WriteLine($"{problem} {Usage}");
            return 4;
        }

        using var app = GamblingToolApp.Create(new GamblingToolOptions
        {
            DatabasePath = paths.DatabasePath,
            ManualBookmaker = settings.ManualBookmaker,
        });
        var lines = app.ExportToFile(file, kind, period, format);
        Console.WriteLine($"{lines} ligne(s) exportée(s) dans {Path.GetFullPath(file)}.");
        return 0;
    }

    internal static bool TryParse(string[] args, out ExportKind kind, out string file, out ExportPeriod period,
        out CsvFormat format, out string problem)
    {
        kind = ExportKind.Bets;
        file = "";
        period = ExportPeriod.All;
        format = CsvFormat.Standard;
        problem = "";
        if (args.Length < 2)
        {
            problem = "Type d'export et fichier attendus.";
            return false;
        }
        switch (args[0])
        {
            case "bets": kind = ExportKind.Bets; break;
            case "odds": kind = ExportKind.Odds; break;
            default:
                problem = $"Type d'export inconnu « {args[0]} » (bets ou odds).";
                return false;
        }
        file = args[1];

        DateOnly? from = null, to = null;
        for (var i = 2; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--from" or "--to" when value is not null &&
                    DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day):
                    if (args[i] == "--from") from = day; else to = day;
                    i++;
                    break;
                case "--format" when value is "standard" or "excel":
                    format = value == "excel" ? CsvFormat.Excel : CsvFormat.Standard;
                    i++;
                    break;
                default:
                    problem = $"Option invalide « {args[i]}{(value is null ? "" : " " + value)} ».";
                    return false;
            }
        }
        if (from > to)
        {
            problem = "La date de début dépasse la date de fin.";
            return false;
        }
        period = ExportPeriod.ParisDays(from, to);
        return true;
    }
}
