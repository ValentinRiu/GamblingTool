using GamblingTool.Core;
using GamblingTool.Core.Logging;
using GamblingTool.Core.Strategies;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace GamblingTool.Tests.Support;

/// <summary>
/// The application under test: real SQLite in a temporary folder, fake clock, fake The Odds API transport.
/// Tests only talk to <see cref="App"/>, the application API.
/// </summary>
internal sealed class TestApp : IDisposable
{
    public const string ApiKey = "test-secret-key";

    /// <summary>Default clock: 2026-12-02 08:00 in Paris.</summary>
    public static readonly DateTimeOffset Morning = new(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);

    private readonly string _directory;

    public TestApp(FakeOddsApi? api = null, DateTimeOffset? now = null, string? apiKey = ApiKey,
        int? monthlyCreditCap = null, bool closingOddsEnabled = false,
        int sportExclusionThreshold = GamblingToolApp.DefaultSportExclusionThreshold,
        IReadOnlyList<TestStrategy>? strategies = null, StrategyCatalog? catalog = null,
        string manualBookmaker = "winamax_fr", IAppLog? log = null, int morningOddsBudgetPercent = 100,
        bool closingOnlyForBets = false)
    {
        _closingOnlyForBets = closingOnlyForBets;
        _log = log;
        _morningOddsBudgetPercent = morningOddsBudgetPercent;
        _catalog = catalog;
        _manualBookmaker = manualBookmaker;
        _sportExclusionThreshold = sportExclusionThreshold;
        _monthlyCreditCap = monthlyCreditCap;
        _closingOddsEnabled = closingOddsEnabled;
        _directory = Path.Combine(Path.GetTempPath(), "gamblingtool-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        Api = api ?? FakeOddsApi.StandardMorning();
        Clock = new FakeTimeProvider(now ?? Morning);
        _apiKey = apiKey;
        App = OpenAnother();
        foreach (var strategy in strategies ?? [])
        {
            AddStrategy(strategy);
        }
    }

    /// <summary>Saves a strategy and switches it on at its bookmakers; returns its id.</summary>
    public long AddStrategy(TestStrategy strategy)
    {
        var saved = App.SaveStrategy(null, strategy.Definition);
        Assert.True(saved.Accepted, saved.Message);
        foreach (var bookmaker in strategy.Bookmakers)
        {
            Assert.Null(App.SetStrategyBookmaker(saved.Strategy!.Id, bookmaker, active: true));
        }
        return saved.Strategy!.Id;
    }

    private readonly string? _apiKey;
    private readonly IAppLog? _log;
    private readonly int _morningOddsBudgetPercent;

    public string DatabasePath => Path.Combine(_directory, "test.db");
    private readonly int? _monthlyCreditCap;
    private readonly bool _closingOddsEnabled;
    private readonly bool _closingOnlyForBets;
    private readonly int _sportExclusionThreshold;
    private readonly StrategyCatalog? _catalog;
    private readonly string _manualBookmaker;

    /// <summary>
    /// Opens a second application instance on the same database, as a restart would, optionally with another
    /// monthly credit cap (default: the one of <see cref="App"/>).
    /// </summary>
    public GamblingToolApp OpenAnother(int? monthlyCreditCap = null) => GamblingToolApp.Create(new GamblingToolOptions
    {
        DatabasePath = DatabasePath,
        ApiKey = _apiKey,
        TimeProvider = Clock,
        HttpHandler = Api,
        MonthlyCreditCap = monthlyCreditCap ?? _monthlyCreditCap,
        ClosingOddsEnabled = _closingOddsEnabled,
        ClosingOddsOnlyForBets = _closingOnlyForBets,
        SportExclusionThreshold = _sportExclusionThreshold,
        StrategyCatalog = _catalog,
        ManualBookmaker = _manualBookmaker,
        Log = _log,
        MorningOddsBudgetPercent = _morningOddsBudgetPercent,
    });

    /// <summary>The app after a morning pass of the standard scenario.</summary>
    public static async Task<TestApp> AfterMorningPassAsync()
    {
        var t = new TestApp();
        await t.App.RunCollectorPassAsync(TestContext.Current.CancellationToken);
        return t;
    }

    public FakeOddsApi Api { get; }

    public FakeTimeProvider Clock { get; }

    public GamblingToolApp App { get; }

    public void Dispose()
    {
        App.Dispose();
        Api.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a leftover temp folder is harmless.
        }
    }
}

/// <summary>A strategy to set up in a test, and the bookmakers it is switched on at.</summary>
internal sealed record TestStrategy(StrategyDefinition Definition, params string[] Bookmakers);
