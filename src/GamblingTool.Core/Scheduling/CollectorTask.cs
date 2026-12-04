using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace GamblingTool.Core.Scheduling;

/// <summary>
/// The Windows Task Scheduler task that runs the collector: one task, three triggers (at start-up, every morning,
/// every 30 minutes). One task rather than three so that the scheduler never starts a pass while another one runs
/// (a second start is ignored).
/// </summary>
public static class CollectorTask
{
    /// <summary>Name of the task in the Task Scheduler library (at its root).</summary>
    public const string Name = "GamblingTool Collecteur";

    /// <summary>Morning trigger, local time: just after the 08:00 window start (see <see cref="MorningWindows"/>).</summary>
    public static readonly TimeOnly MorningTime = new(8, 1);

    /// <summary>Interval of the repeating trigger: closing captures need a pass within 30 minutes of kick-off.</summary>
    public static readonly TimeSpan RepeatInterval = TimeSpan.FromMinutes(30);

    /// <summary>Start-up trigger delay, to let the network come up.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    /// <summary>A pass that runs longer than this is stopped.</summary>
    public static readonly TimeSpan ExecutionTimeLimit = TimeSpan.FromMinutes(30);

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>
    /// The task definition, in the Task Scheduler XML schema (version 1.2). It runs
    /// "<paramref name="collectorPath"/> run --home <paramref name="dataDirectory"/>" as <paramref name="userId"/>,
    /// whether the user is logged on or not, without storing a password (S4U logon); missed starts run as soon as
    /// possible and the triggers wake the computer.
    /// </summary>
    public static string BuildXml(string collectorPath, string dataDirectory, string userId, DateTimeOffset createdAt)
    {
        var date = new DateTime(2026, 1, 1);
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(Ns + "Task", new XAttribute("version", "1.2"),
                new XElement(Ns + "RegistrationInfo",
                    new XElement(Ns + "Date", createdAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)),
                    new XElement(Ns + "Author", userId),
                    new XElement(Ns + "Description",
                        "GamblingTool : collecte des cotes du matin, des clôtures et des résultats (The Odds API), " +
                        "règlement des paris et stratégies. Créée par « GamblingTool.Collector install ».")),
                new XElement(Ns + "Triggers",
                    new XElement(Ns + "BootTrigger",
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "Delay", Duration(StartupDelay))),
                    new XElement(Ns + "CalendarTrigger",
                        new XElement(Ns + "StartBoundary", LocalTime(date, MorningTime)),
                        new XElement(Ns + "Enabled", "true"),
                        new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", "1"))),
                    new XElement(Ns + "TimeTrigger",
                        new XElement(Ns + "Repetition",
                            new XElement(Ns + "Interval", Duration(RepeatInterval)),
                            new XElement(Ns + "StopAtDurationEnd", "false")),
                        new XElement(Ns + "StartBoundary", LocalTime(date, new TimeOnly(0, 15))),
                        new XElement(Ns + "Enabled", "true"))),
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                        new XElement(Ns + "UserId", userId),
                        new XElement(Ns + "LogonType", "S4U"),
                        new XElement(Ns + "RunLevel", "LeastPrivilege"))),
                new XElement(Ns + "Settings",
                    new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(Ns + "AllowHardTerminate", "true"),
                    new XElement(Ns + "StartWhenAvailable", "true"),
                    new XElement(Ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(Ns + "IdleSettings",
                        new XElement(Ns + "StopOnIdleEnd", "false"),
                        new XElement(Ns + "RestartOnIdle", "false")),
                    new XElement(Ns + "AllowStartOnDemand", "true"),
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "Hidden", "false"),
                    new XElement(Ns + "RunOnlyIfIdle", "false"),
                    new XElement(Ns + "WakeToRun", "true"),
                    new XElement(Ns + "ExecutionTimeLimit", Duration(ExecutionTimeLimit)),
                    new XElement(Ns + "Priority", "7")),
                new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                    new XElement(Ns + "Exec",
                        new XElement(Ns + "Command", collectorPath),
                        new XElement(Ns + "Arguments", $"run --home \"{dataDirectory.TrimEnd('\\', '/')}\""),
                        new XElement(Ns + "WorkingDirectory", Path.GetDirectoryName(collectorPath) ?? "")))));
        return doc.Declaration + Environment.NewLine + doc.Root;
    }

    private static string LocalTime(DateTime date, TimeOnly time) =>
        date.Add(time.ToTimeSpan()).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Duration(TimeSpan span) => span.TotalHours >= 1 && span.Minutes == 0
        ? $"PT{(int)span.TotalHours}H"
        : $"PT{(int)span.TotalMinutes}M";
}

/// <summary>Runs schtasks.exe with arguments; returns its exit code and output.</summary>
public interface ISchtasks
{
    (int ExitCode, string Output) Run(IReadOnlyList<string> arguments);
}

/// <summary>The real schtasks.exe (Windows only).</summary>
public sealed class Schtasks : ISchtasks
{
    public (int ExitCode, string Output) Run(IReadOnlyList<string> arguments)
    {
        // schtasks writes in the console's OEM code page (850 on a French Windows).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var start = new ProcessStartInfo("schtasks.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("schtasks.exe did not start.");
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, (output + errors.Result).Trim());
    }
}

public sealed record InstallResult(bool Succeeded, string Message);

/// <summary>Creates or removes <see cref="CollectorTask"/> with schtasks.</summary>
public sealed class CollectorTaskInstaller(ISchtasks schtasks, string temporaryDirectory)
{
    /// <summary>
    /// Creates the task, or replaces it if it exists (running install again never makes duplicates, and updates the
    /// collector path after a move).
    /// </summary>
    public InstallResult Install(string collectorPath, string dataDirectory, string userId, DateTimeOffset now)
    {
        Directory.CreateDirectory(temporaryDirectory);
        var xmlPath = Path.Combine(temporaryDirectory, $"gamblingtool-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(xmlPath, CollectorTask.BuildXml(collectorPath, dataDirectory, userId, now), Encoding.Unicode);
        try
        {
            var (code, output) = schtasks.Run(["/Create", "/TN", CollectorTask.Name, "/XML", xmlPath, "/F"]);
            return code == 0
                ? new InstallResult(true, $"Tâche « {CollectorTask.Name} » installée : au démarrage de Windows (après " +
                    $"{CollectorTask.StartupDelay.TotalMinutes:0} min), chaque matin à " +
                    $"{CollectorTask.MorningTime:HH\\:mm} et toutes les {CollectorTask.RepeatInterval.TotalMinutes:0} " +
                    $"minutes ; démarrage manqué rattrapé dès que possible, réveil de l'ordinateur. Elle lance " +
                    $"« {collectorPath} run » pour {userId}, sur les données de {dataDirectory}.")
                : new InstallResult(false, $"schtasks a échoué (code {code}) : {output}");
        }
        finally
        {
            File.Delete(xmlPath);
        }
    }

    /// <summary>Removes the task; succeeds as well when it is not installed.</summary>
    public InstallResult Uninstall()
    {
        if (schtasks.Run(["/Query", "/TN", CollectorTask.Name]).ExitCode != 0)
        {
            return new InstallResult(true, $"Aucune tâche « {CollectorTask.Name} » à retirer.");
        }
        var (code, output) = schtasks.Run(["/Delete", "/TN", CollectorTask.Name, "/F"]);
        return code == 0
            ? new InstallResult(true, $"Tâche « {CollectorTask.Name} » retirée du Planificateur de tâches.")
            : new InstallResult(false, $"schtasks a échoué (code {code}) : {output}");
    }
}
