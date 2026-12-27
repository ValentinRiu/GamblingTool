using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace GamblingTool.Core.Configuration;

/// <summary>Contents of settings.json. It lives outside the repository and holds the API key.</summary>
public sealed record AppSettings
{
    public string? ApiKey { get; init; }

    /// <summary>Monthly The Odds API credit cap the collector never exceeds (free plan: 500).</summary>
    public int MonthlyCreditCap { get; init; } = CreditCosts.FreePlanMonthlyCap;

    /// <summary>
    /// Share of the day's credit budget the morning odds may use, in percent (60 by default); the rest is kept for
    /// scores, so that bets get settled, and closings.
    /// </summary>
    public int MorningOddsBudgetPercent { get; init; } = 60;

    /// <summary>Closing captures (odds in the 30 minutes before kick-off), last in the credit budget.</summary>
    public bool ClosingOddsEnabled { get; init; } = true;

    /// <summary>
    /// Closing captures only for the events with a bet (true by default): the closing line value is only measured
    /// on bets, and the credits go further.
    /// </summary>
    public bool ClosingOddsOnlyForBets { get; init; } = true;

    /// <summary>
    /// A sport is excluded from betting when this many of its most recent finished events all got no result
    /// (0 disables the exclusion).
    /// </summary>
    public int SportExclusionThreshold { get; init; } = GamblingToolApp.DefaultSportExclusionThreshold;

    /// <summary>Bookmaker of the manual account.</summary>
    public string ManualBookmaker { get; init; } = Bookmakers.WinamaxFr;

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

    /// <summary>
    /// Writes the API key into the settings file, creating it if needed and keeping every other setting as it is.
    /// </summary>
    public static void SaveApiKey(string path, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        var root = !string.IsNullOrWhiteSpace(existing)
            ? JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject ?? new JsonObject()
            : new JsonObject();
        root[nameof(ApiKey)] = apiKey.Trim();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, root.ToJsonString(Json));
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}
