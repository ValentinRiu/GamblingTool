using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GamblingTool.Core.Odds;

/// <summary>
/// The Odds API v4 client. Odds are requested for region "fr", market "h2h", decimal format.
/// The API key travels as a query parameter and must never appear in messages or logs.
/// </summary>
internal sealed class TheOddsApiProvider(HttpClient http, string apiKey) : IOddsProvider
{
    public static readonly Uri DefaultBaseAddress = new("https://api.the-odds-api.com/v4/");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public ProviderQuota? LastQuota { get; private set; }

    public async Task<IReadOnlyList<ProviderSport>> GetSportsAsync(CancellationToken cancellationToken)
    {
        var sports = await GetAsync<List<SportDto>>("sports/", [], cancellationToken);
        return sports
            .Select(s => new ProviderSport(s.Key, s.Group ?? "", s.Title ?? s.Key, s.Active, s.HasOutrights))
            .ToList();
    }

    public async Task<IReadOnlyList<ProviderEvent>> GetEventsAsync(
        string sportKey, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var events = await GetAsync<List<EventDto>>(
            $"sports/{Uri.EscapeDataString(sportKey)}/events",
            [("commenceTimeFrom", FormatTime(from)), ("commenceTimeTo", FormatTime(to))],
            cancellationToken);
        return events.Select(ToProviderEvent).ToList();
    }

    public async Task<IReadOnlyList<ProviderEventOdds>> GetOddsAsync(
        string sportKey, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var events = await GetAsync<List<EventDto>>(
            $"sports/{Uri.EscapeDataString(sportKey)}/odds",
            [
                ("regions", "fr"),
                ("markets", "h2h"),
                ("oddsFormat", "decimal"),
                ("dateFormat", "iso"),
                ("commenceTimeFrom", FormatTime(from)),
                ("commenceTimeTo", FormatTime(to)),
            ],
            cancellationToken);

        return events
            .Select(e => new ProviderEventOdds(
                ToProviderEvent(e),
                (e.Bookmakers ?? [])
                    .SelectMany(b => (b.Markets ?? []).Select(m => new ProviderBookmakerOdds(
                        b.Key,
                        m.Key,
                        m.LastUpdate ?? b.LastUpdate,
                        (m.Outcomes ?? []).Select(o => new ProviderOutcomePrice(o.Name, o.Price)).ToList())))
                    .ToList()))
            .ToList();
    }

    public async Task<IReadOnlyList<ProviderScore>> GetScoresAsync(
        string sportKey, int daysFrom, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(daysFrom, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(daysFrom, 3);
        var games = await GetAsync<List<ScoreDto>>(
            $"sports/{Uri.EscapeDataString(sportKey)}/scores",
            [("daysFrom", daysFrom.ToString(CultureInfo.InvariantCulture)), ("dateFormat", "iso")],
            cancellationToken);
        return games
            .Select(g => new ProviderScore(g.Id, g.SportKey, g.CommenceTime.ToUniversalTime(), g.Completed, g.HomeTeam,
                g.AwayTeam, g.Scores?.Select(s => new ProviderTeamScore(s.Name, s.Score)).ToList(), g.LastUpdate))
            .ToList();
    }

    private static ProviderQuota? ReadQuota(HttpResponseMessage response)
    {
        int? Header(string name) =>
            response.Headers.TryGetValues(name, out var values) &&
            int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;

        var quota = new ProviderQuota(Header("x-requests-used"), Header("x-requests-remaining"), Header("x-requests-last"));
        return quota is { Used: null, Remaining: null, Last: null } ? null : quota;
    }

    private static ProviderEvent ToProviderEvent(EventDto e) =>
        new(e.Id, e.SportKey, e.CommenceTime.ToUniversalTime(), e.HomeTeam, e.AwayTeam);

    /// <summary>The API expects ISO 8601 without fractional seconds, e.g. 2026-12-02T07:00:00Z.</summary>
    private static string FormatTime(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private async Task<T> GetAsync<T>(
        string path, IEnumerable<(string Name, string Value)> query, CancellationToken cancellationToken)
    {
        var parameters = query.Prepend((Name: "apiKey", Value: apiKey))
            .Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value)}");
        var relative = $"{path}?{string.Join('&', parameters)}";

        LastQuota = null;
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(relative, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            // Rebuild the message: never let the request URL (which carries the key) leak.
            throw new OddsProviderException($"The Odds API is unreachable ({path}): {ex.HttpRequestError}.");
        }

        using (response)
        {
            LastQuota = ReadQuota(response);
            if (!response.IsSuccessStatusCode)
            {
                throw new OddsProviderException(
                    $"The Odds API answered {(int)response.StatusCode} {response.ReasonPhrase} on {path}.",
                    statusCode: (int)response.StatusCode);
            }

            try
            {
                return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken)
                    ?? throw new OddsProviderException($"The Odds API returned an empty body on {path}.");
            }
            catch (JsonException ex)
            {
                throw new OddsProviderException($"The Odds API returned unreadable JSON on {path}.", ex);
            }
        }
    }

    private sealed record SportDto(string Key, string? Group, string? Title, bool Active, bool HasOutrights);

    private sealed record EventDto(
        string Id,
        string SportKey,
        DateTimeOffset CommenceTime,
        string? HomeTeam,
        string? AwayTeam,
        List<BookmakerDto>? Bookmakers);

    private sealed record BookmakerDto(string Key, DateTimeOffset? LastUpdate, List<MarketDto>? Markets);

    private sealed record MarketDto(string Key, DateTimeOffset? LastUpdate, List<OutcomeDto>? Outcomes);

    private sealed record ScoreDto(
        string Id,
        string SportKey,
        DateTimeOffset CommenceTime,
        bool Completed,
        string? HomeTeam,
        string? AwayTeam,
        List<TeamScoreDto>? Scores,
        DateTimeOffset? LastUpdate);

    private sealed record TeamScoreDto(string Name, string Score);

    private sealed record OutcomeDto(string Name, decimal Price);
}
