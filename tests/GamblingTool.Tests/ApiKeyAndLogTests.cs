using System.Net;
using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Logging;
using GamblingTool.Core.Odds;
using GamblingTool.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace GamblingTool.Tests;

/// <summary>The API key entered in the interface, and the collector's log, which never shows the key.</summary>
public sealed class ApiKeyAndLogTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "gamblingtool-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Saving_the_api_key_creates_settings_json_or_keeps_its_other_settings()
    {
        var path = new AppPaths(_directory).SettingsPath;

        AppSettings.SaveApiKey(path, "  first-key ");
        Assert.Equal("first-key", AppSettings.Load(path).ApiKey);

        File.WriteAllText(path, """
            {
              // Plus de crédits.
              "ApiKey": "first-key",
              "MonthlyCreditCap": 20000,
              "ClosingOddsEnabled": false,
              "SomethingNewer": [1, 2],
            }
            """);
        AppSettings.SaveApiKey(path, "second-key");

        var settings = AppSettings.Load(path);
        Assert.Equal(("second-key", 20_000, false), (settings.ApiKey, settings.MonthlyCreditCap, settings.ClosingOddsEnabled));
        Assert.Contains("SomethingNewer", File.ReadAllText(path));
    }

    [Fact]
    public async Task A_key_entered_after_start_up_lets_passes_run()
    {
        using var t = new TestApp(apiKey: null);
        Assert.False(t.App.HasApiKey);

        t.App.SetApiKey(" entered-key ");

        Assert.True(t.App.HasApiKey);
        await t.App.RunCollectorPassAsync(Ct);
        Assert.All(t.Api.Requests, r => Assert.Equal("entered-key", FakeOddsApi.Query(r, "apiKey")));
    }

    [Fact]
    public async Task Checking_a_key_calls_the_free_sports_list_and_tells_valid_rejected_or_unchecked()
    {
        var api = FakeOddsApi.StandardMorning();
        using var t = new TestApp(api, apiKey: null);

        Assert.Equal(ApiKeyCheckStatus.Valid, (await t.App.CheckApiKeyAsync("good-key", Ct)).Status);
        Assert.Equal("/v4/sports/", Assert.Single(api.Requests).AbsolutePath);
        // A check uses no credit and records nothing; it does not set the key either.
        Assert.Equal(0, t.App.GetCreditUsage().UsedThisMonth);
        Assert.False(t.App.HasApiKey);

        api.Answer("/v4/sports/", """{"message":"API key is not valid"}""", HttpStatusCode.Unauthorized);
        Assert.Equal(ApiKeyCheckStatus.Rejected, (await t.App.CheckApiKeyAsync("bad-key", Ct)).Status);

        api.Answer("/v4/sports/", "oops", HttpStatusCode.ServiceUnavailable);
        var check = await t.App.CheckApiKeyAsync("some-key", Ct);
        Assert.Equal(ApiKeyCheckStatus.Unchecked, check.Status);
        Assert.Contains("503", check.Detail);
    }

    [Fact]
    public async Task A_pass_logs_its_start_each_api_call_and_its_outcome_without_the_api_key()
    {
        var log = new MemoryLog();
        using var t = new TestApp(log: log);

        await t.App.RunCollectorPassAsync(Ct);

        var messages = log.Entries.Select(e => e.Message).ToList();
        Assert.StartsWith("Passe 1 démarrée", messages[0]);
        Assert.Contains(messages, m => m.StartsWith("GET sports/ : 200 OK", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith(
            "GET sports/soccer_epl/odds?regions=fr&markets=h2h&oddsFormat=decimal&dateFormat=iso&commenceTimeFrom=",
            StringComparison.Ordinal) && m.Contains(": 200 OK") && m.Contains("coût 1"));
        Assert.StartsWith("Passe 1 réussie", messages[^1]);
        Assert.DoesNotContain(TestApp.ApiKey, log.Text);
        Assert.DoesNotContain("apiKey", log.Text);
    }

    [Fact]
    public async Task Failures_are_logged_as_errors_with_details_but_without_the_api_key()
    {
        var log = new MemoryLog();
        var api = new FakeOddsApi().Answer("/v4/sports/", $$"""{"message":"Invalid key {{TestApp.ApiKey}}"}""",
            HttpStatusCode.Unauthorized);
        using var t = new TestApp(api, log: log);

        await Assert.ThrowsAsync<OddsProviderException>(() => t.App.RunCollectorPassAsync(Ct));

        Assert.Contains(log.Entries, e => e is { Level: LogLevel.Warning } && e.Message.StartsWith("GET sports/ : 401"));
        var error = Assert.Single(log.Entries, e => e.Level == LogLevel.Error).Message;
        Assert.StartsWith("Passe 1 en échec", error);
        Assert.Contains("OddsProviderException", error);
        Assert.Contains(" at ", error);
        Assert.DoesNotContain(TestApp.ApiKey, log.Text);
    }

    [Fact]
    public async Task A_pass_without_key_is_logged()
    {
        var log = new MemoryLog();
        using var t = new TestApp(apiKey: null, log: log);

        await Assert.ThrowsAsync<MissingApiKeyException>(() => t.App.RunCollectorPassAsync(Ct));

        Assert.Equal((LogLevel.Error, "Passe refusée : aucune clé The Odds API configurée."), Assert.Single(log.Entries));
    }

    [Fact]
    public void Secrets_and_api_key_parameters_are_masked()
    {
        Assert.Equal("GET sports/?apiKey=*** failed for *** (key ***)",
            LogRedaction.Redact("GET sports/?apiKey=abc123 failed for s3cr3t (key s3cr3t)", ["s3cr3t"]));
        Assert.Equal("https://api/v4/odds?regions=fr&APIKEY=***&markets=h2h",
            LogRedaction.Redact("https://api/v4/odds?regions=fr&APIKEY=zzz&markets=h2h", []));
    }

    [Fact]
    public void The_file_log_writes_one_file_per_paris_day_in_the_logs_directory()
    {
        // 23:30 UTC on 3 December is already 4 December in Paris.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 23, 30, 0, TimeSpan.Zero));
        var logs = new AppPaths(_directory).LogsDirectory;
        IAppLog log = new RedactingLog(new FileLog(logs, "collector", clock), () => ["the-key"]);

        log.Info("Collecteur lancé.");
        log.Error("Échec avec the-key", new InvalidOperationException("multi\nligne"));

        var file = Assert.Single(Directory.GetFiles(logs));
        Assert.Equal("collector-2026-12-04.log", Path.GetFileName(file));
        var lines = File.ReadAllLines(file);
        Assert.Equal("2026-12-04 00:30:00.000 +01:00 INFO  Collecteur lancé.", lines[0]);
        Assert.Equal("2026-12-04 00:30:00.000 +01:00 ERROR Échec avec ***", lines[1]);
        Assert.Equal("    System.InvalidOperationException: multi", lines[2]);
        Assert.Equal("    ligne", lines[3]);
        Assert.DoesNotContain("the-key", File.ReadAllText(file));
    }

    [Fact]
    public void Log_files_rotate_by_size_and_old_days_are_deleted()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        Directory.CreateDirectory(_directory);
        foreach (var name in new[] { "collector-2026-11-04.log", "collector-2026-11-05.log", "collector-2026-11-05.1.log",
                     "app-2026-10-01.log", "notes.txt" })
        {
            File.WriteAllText(Path.Combine(_directory, name), "old");
        }
        var log = new FileLog(_directory, "collector", clock, retainedDays: 30, maxFileBytes: 250);

        for (var i = 0; i < 6; i++)
        {
            log.Info($"Ligne {i} " + new string('x', 60));
        }

        // Kept: the 30 days up to today (5 November to 4 December); other prefixes and files are left alone.
        Assert.Equal(
            ["app-2026-10-01.log", "collector-2026-11-05.1.log", "collector-2026-11-05.log", "collector-2026-12-04.1.log",
             "collector-2026-12-04.log", "notes.txt"],
            Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(3, File.ReadAllLines(Path.Combine(_directory, "collector-2026-12-04.log")).Length);
        Assert.StartsWith("2026-12-04 11:00:00.000 +01:00 INFO  Ligne 3",
            File.ReadAllLines(Path.Combine(_directory, "collector-2026-12-04.1.log"))[0]);
    }
}
