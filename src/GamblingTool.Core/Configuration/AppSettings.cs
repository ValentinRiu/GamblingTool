using System.Text.Json;
using System.Text.Json.Serialization;
using GamblingTool.Core.Strategies;

namespace GamblingTool.Core.Configuration;

/// <summary>Contents of settings.json. It lives outside the repository and holds the API key.</summary>
public sealed record AppSettings
{
    public string? ApiKey { get; init; }

    /// <summary>Monthly The Odds API credit cap the collector never exceeds (free plan: 500).</summary>
    public int MonthlyCreditCap { get; init; } = CreditCosts.FreePlanMonthlyCap;

    /// <summary>Closing captures (odds in the 30 minutes before kick-off), last in the credit budget.</summary>
    public bool ClosingOddsEnabled { get; init; } = true;

    /// <summary>
    /// A sport is excluded from betting when this many of its most recent finished events all got no result
    /// (0 disables the exclusion).
    /// </summary>
    public int SportExclusionThreshold { get; init; } = GamblingToolApp.DefaultSportExclusionThreshold;

    /// <summary>Bookmaker of the manual account.</summary>
    public string ManualBookmaker { get; init; } = Bookmakers.WinamaxFr;

    /// <summary>Strategy instances: one account each, named after the instance.</summary>
    public List<StrategySettings> Strategies { get; init; } = [];

    public IReadOnlyList<StrategyInstance> ToStrategyInstances() =>
        Strategies.Select(s => new StrategyInstance(
                s.Name, s.Strategy, string.IsNullOrWhiteSpace(s.Bookmaker) ? Bookmakers.WinamaxFr : s.Bookmaker,
                new Staking(s.Staking.Mode, s.Staking.Value), new StrategyParameters(s.Parameters)))
            .ToList();

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads the settings; a missing file gives default settings.</summary>
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<AppSettings>(stream, Json) ?? new AppSettings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}

/// <summary>One strategy instance in settings.json.</summary>
public sealed record StrategySettings
{
    /// <summary>Name of the instance, and of its account. Change it to start a fresh account.</summary>
    public string Name { get; init; } = "";

    /// <summary>Strategy class, e.g. "OddsGap".</summary>
    public string Strategy { get; init; } = "";

    public string Bookmaker { get; init; } = Bookmakers.WinamaxFr;

    public StakingSettings Staking { get; init; } = new();

    /// <summary>Parameters of the strategy class (numbers or strings).</summary>
    public Dictionary<string, JsonElement> Parameters { get; init; } = [];
}

/// <summary>"Fixed" with a whole amount in euros, or "PercentOfBalance" with a percentage.</summary>
public sealed record StakingSettings
{
    public StakingMode Mode { get; init; } = StakingMode.Fixed;

    public decimal Value { get; init; } = 1;
}
