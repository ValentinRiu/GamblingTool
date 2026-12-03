namespace GamblingTool.Core.Odds;

/// <summary>
/// Source of sports, events, odds and (later) results. The Odds API is the v1 implementation;
/// the interface keeps the provider swappable.
/// </summary>
public interface IOddsProvider
{
    /// <summary>Quota reported by the last response (null before the first call or if the headers were missing).</summary>
    ProviderQuota? LastQuota { get; }

    /// <summary>Lists every sport known to the provider. Free call.</summary>
    Task<IReadOnlyList<ProviderSport>> GetSportsAsync(CancellationToken cancellationToken);

    /// <summary>Lists the events of a sport starting within [from, to]. Free call.</summary>
    Task<IReadOnlyList<ProviderEvent>> GetEventsAsync(
        string sportKey, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>Gets the h2h odds of the French bookmakers for the events of a sport starting within [from, to].</summary>
    Task<IReadOnlyList<ProviderEventOdds>> GetOddsAsync(
        string sportKey, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>Gets live, upcoming and completed games of a sport, going back <paramref name="daysFrom"/> days (1 to 3).</summary>
    Task<IReadOnlyList<ProviderScore>> GetScoresAsync(string sportKey, int daysFrom, CancellationToken cancellationToken);
}

/// <summary>A game's state in the scores feed. <see cref="Scores"/> is null until the game starts.</summary>
public sealed record ProviderScore(
    string Id,
    string SportKey,
    DateTimeOffset CommenceTime,
    bool Completed,
    string? HomeTeam,
    string? AwayTeam,
    IReadOnlyList<ProviderTeamScore>? Scores,
    DateTimeOffset? LastUpdate);

public sealed record ProviderTeamScore(string Name, string Score);

/// <summary>The x-requests-used, x-requests-remaining and x-requests-last headers of a response.</summary>
public sealed record ProviderQuota(int? Used, int? Remaining, int? Last);

public sealed record ProviderSport(string Key, string Group, string Title, bool Active, bool HasOutrights);

public sealed record ProviderEvent(
    string Id, string SportKey, DateTimeOffset CommenceTime, string? HomeTeam, string? AwayTeam);

public sealed record ProviderEventOdds(ProviderEvent Event, IReadOnlyList<ProviderBookmakerOdds> Bookmakers);

public sealed record ProviderBookmakerOdds(
    string BookmakerKey, string Market, DateTimeOffset? LastUpdate, IReadOnlyList<ProviderOutcomePrice> Outcomes);

public sealed record ProviderOutcomePrice(string Outcome, decimal Price);

/// <summary>The provider answered with an error or an unreadable response.</summary>
public sealed class OddsProviderException(string message, Exception? inner = null) : Exception(message, inner);
