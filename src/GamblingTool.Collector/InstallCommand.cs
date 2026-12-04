using System.Runtime.Versioning;
using System.Security.Principal;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Logging;
using GamblingTool.Core.Scheduling;

/// <summary>"install" and "uninstall": the collector's task in the Windows Task Scheduler.</summary>
internal static class InstallCommand
{
    public static int Run(bool install, AppPaths paths, IAppLog log)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Fail(log, 4, "install et uninstall ne fonctionnent que sous Windows (Planificateur de tâches).");
        }
        if (!IsAdministrator())
        {
            return Fail(log, 6, "Droits administrateur requis : une tâche qui démarre avec Windows, même sans " +
                "session ouverte, ne peut être créée ou retirée que depuis un terminal ouvert en tant " +
                "qu'administrateur (clic droit sur Terminal > Exécuter en tant qu'administrateur).");
        }

        var installer = new CollectorTaskInstaller(new Schtasks(), Path.GetTempPath());
        InstallResult result;
        if (install)
        {
            var collector = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin du collecteur inconnu.");
            var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
            Directory.CreateDirectory(paths.DataDirectory);
            result = installer.Install(collector, Path.GetFullPath(paths.DataDirectory), user, DateTimeOffset.Now);
        }
        else
        {
            result = installer.Uninstall();
        }

        if (!result.Succeeded)
        {
            return Fail(log, 1, result.Message);
        }
        Console.WriteLine(result.Message);
        log.Info(result.Message);
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int Fail(IAppLog log, int code, string message)
    {
        Console.Error.WriteLine(message);
        log.Error($"{message} (code de sortie {code})");
        return code;
    }
}
