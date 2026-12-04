using System.Text;
using System.Xml.Linq;
using GamblingTool.Core.Scheduling;

namespace GamblingTool.Tests;

/// <summary>The Windows Task Scheduler task created by "GamblingTool.Collector install".</summary>
public sealed class CollectorTaskTests : IDisposable
{
    private const string Collector = @"C:\GamblingTool\GamblingTool.Collector.exe";
    private const string Data = @"C:\Users\val\AppData\Roaming\GamblingTool\";
    private const string User = @"PC-VAL\val";

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "gamblingtool-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private static XElement Task() => XDocument.Parse(
        CollectorTask.BuildXml(Collector, Data, User, new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(1))))
        .Root!;

    private static string Value(XElement parent, params string[] path) =>
        path.Aggregate(parent, (e, name) => e.Element(Ns + name)!).Value;

    [Fact]
    public void The_task_runs_at_start_up_every_morning_and_every_30_minutes()
    {
        var triggers = Task().Element(Ns + "Triggers")!.Elements().ToList();

        Assert.Equal(["BootTrigger", "CalendarTrigger", "TimeTrigger"], triggers.Select(t => t.Name.LocalName));
        Assert.Equal("PT2M", Value(triggers[0], "Delay"));
        Assert.Equal("2026-01-01T08:01:00", Value(triggers[1], "StartBoundary"));
        Assert.Equal("1", Value(triggers[1], "ScheduleByDay", "DaysInterval"));
        Assert.Equal("PT30M", Value(triggers[2], "Repetition", "Interval"));
        Assert.Null(triggers[2].Element(Ns + "Repetition")!.Element(Ns + "Duration"));
        Assert.All(triggers, t => Assert.Equal("true", Value(t, "Enabled")));
    }

    [Fact]
    public void Missed_starts_run_as_soon_as_possible_the_computer_wakes_up_and_passes_never_overlap()
    {
        var task = Task();

        Assert.Equal("true", Value(task, "Settings", "StartWhenAvailable"));
        Assert.Equal("true", Value(task, "Settings", "WakeToRun"));
        Assert.Equal("IgnoreNew", Value(task, "Settings", "MultipleInstancesPolicy"));
        Assert.Equal("false", Value(task, "Settings", "DisallowStartIfOnBatteries"));
        Assert.Equal("PT30M", Value(task, "Settings", "ExecutionTimeLimit"));
    }

    [Fact]
    public void The_task_runs_a_pass_on_the_users_data_whether_logged_on_or_not_without_a_stored_password()
    {
        var task = Task();

        Assert.Equal(Collector, Value(task, "Actions", "Exec", "Command"));
        Assert.Equal(@"run --home ""C:\Users\val\AppData\Roaming\GamblingTool""", Value(task, "Actions", "Exec", "Arguments"));
        Assert.Equal(User, Value(task, "Principals", "Principal", "UserId"));
        Assert.Equal("S4U", Value(task, "Principals", "Principal", "LogonType"));
        Assert.Equal("LeastPrivilege", Value(task, "Principals", "Principal", "RunLevel"));
    }

    [Fact]
    public void Install_creates_or_replaces_the_task_from_a_utf16_xml_file_then_deletes_the_file()
    {
        var schtasks = new FakeSchtasks();
        var installer = new CollectorTaskInstaller(schtasks, _temp);

        var first = installer.Install(Collector, Data, User, DateTimeOffset.Now);
        var second = installer.Install(Collector, Data, User, DateTimeOffset.Now);

        Assert.True(first.Succeeded && second.Succeeded);
        Assert.Contains("chaque matin à 08:01", first.Message);
        // /F replaces an existing task: installing twice never makes a duplicate.
        Assert.All(schtasks.Calls, call =>
        {
            Assert.Equal(["/Create", "/TN", "GamblingTool Collecteur", "/XML"], call.Arguments[..4]);
            Assert.Equal("/F", call.Arguments[5]);
            Assert.Equal(0xFF, call.XmlBytes![0]);
            Assert.Equal(0xFE, call.XmlBytes[1]);
            Assert.Contains("<Command>C:\\GamblingTool\\GamblingTool.Collector.exe</Command>",
                Encoding.Unicode.GetString(call.XmlBytes[2..]));
        });
        Assert.Empty(Directory.GetFiles(_temp));
    }

    [Fact]
    public void Install_reports_schtasks_failures()
    {
        var installer = new CollectorTaskInstaller(new FakeSchtasks { CreateResult = (1, "ERREUR : Accès refusé.") }, _temp);

        var result = installer.Install(Collector, Data, User, DateTimeOffset.Now);

        Assert.False(result.Succeeded);
        Assert.Equal("schtasks a échoué (code 1) : ERREUR : Accès refusé.", result.Message);
    }

    [Fact]
    public void Uninstall_deletes_the_task_and_succeeds_when_there_is_none()
    {
        var schtasks = new FakeSchtasks { Exists = true };
        var installer = new CollectorTaskInstaller(schtasks, _temp);

        Assert.True(installer.Uninstall().Succeeded);
        Assert.Equal(["/Delete", "/TN", "GamblingTool Collecteur", "/F"], schtasks.Calls[^1].Arguments);

        schtasks.Exists = false;
        var again = installer.Uninstall();
        Assert.True(again.Succeeded);
        Assert.Equal("Aucune tâche « GamblingTool Collecteur » à retirer.", again.Message);
        Assert.Equal("/Query", schtasks.Calls[^1].Arguments[0]);
    }

    private sealed class FakeSchtasks : ISchtasks
    {
        public List<(string[] Arguments, byte[]? XmlBytes)> Calls { get; } = [];

        public bool Exists { get; set; }

        public (int, string) CreateResult { get; init; } = (0, "Opération réussie.");

        public (int ExitCode, string Output) Run(IReadOnlyList<string> arguments)
        {
            var args = arguments.ToArray();
            var xml = args[0] == "/Create" ? File.ReadAllBytes(args[4]) : null;
            Calls.Add((args, xml));
            return args[0] switch
            {
                "/Create" => CreateResult,
                "/Query" => Exists ? (0, "") : (1, "ERREUR : Le fichier spécifié est introuvable."),
                "/Delete" => (0, "Opération réussie."),
                _ => throw new InvalidOperationException(args[0]),
            };
        }
    }
}
