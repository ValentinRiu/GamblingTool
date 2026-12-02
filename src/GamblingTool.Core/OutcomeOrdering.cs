namespace GamblingTool.Core;

/// <summary>Orders h2h outcomes as home / draw / away, then anything else alphabetically.</summary>
internal static class OutcomeOrdering
{
    public const string DrawOutcomeName = "Draw";

    public static IReadOnlyList<OutcomeOdds> Order(
        IEnumerable<(string Outcome, decimal Price)> prices, string? homeTeam, string? awayTeam) =>
        prices
            .Select(p => new OutcomeOdds(p.Outcome, KindOf(p.Outcome, homeTeam, awayTeam), p.Price))
            .OrderBy(o => o.Kind)
            .ThenBy(o => o.Outcome, StringComparer.Ordinal)
            .ToList();

    private static OutcomeKind KindOf(string outcome, string? homeTeam, string? awayTeam) =>
        outcome == homeTeam ? OutcomeKind.Home
        : outcome == awayTeam ? OutcomeKind.Away
        : string.Equals(outcome, DrawOutcomeName, StringComparison.OrdinalIgnoreCase) ? OutcomeKind.Draw
        : OutcomeKind.Other;
}
