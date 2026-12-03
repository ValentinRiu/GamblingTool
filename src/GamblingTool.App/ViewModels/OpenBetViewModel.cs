using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>A bet waiting for its result: a single or an accumulator with its selections.</summary>
public sealed class OpenBetViewModel(BetView bet)
{
    public string Title => BetTitles.Title(bet);

    public IReadOnlyList<SelectionLineViewModel> Selections { get; } =
        bet.Selections.Select(s => new SelectionLineViewModel(s, bet.Selections.Count > 1)).ToList();

    public string Odds => Formats.Odds(bet.TotalOdds);

    public string Stake => Formats.Euros(bet.Stake);

    public string PotentialPayout => Formats.Euros(bet.PotentialPayout);
}

/// <summary>One selection of a bet, as a detail line.</summary>
public sealed class SelectionLineViewModel(SelectionView s, bool showMatch)
{
    public string Text =>
        (showMatch
            ? Formats.Match(s.HomeTeam, s.AwayTeam, s.EventId) + " · " + Formats.OutcomeLabel(s.OutcomeKind, s.Outcome)
            : Formats.OutcomeDescription(s.OutcomeKind, s.Outcome))
        + " · " + Formats.Odds(s.Price)
        + (s.ClosingPrice is { } closing ? $" (clôture {Formats.Odds(closing)})" : "")
        + (s.HomeScore is { } h && s.AwayScore is { } a ? $" · {h} – {a}" : "")
        + (s.Status == SelectionStatus.Open && !showMatch ? " · " + Formats.ParisDateTime(s.CommenceTime) : "");

    public string Status => s.Status switch
    {
        SelectionStatus.Won => "✓",
        SelectionStatus.Lost => "✗",
        SelectionStatus.Void => "∅",
        _ => "·",
    };

    public bool IsWon => s.Status == SelectionStatus.Won;

    public bool IsLost => s.Status == SelectionStatus.Lost;

    public bool IsVoid => s.Status == SelectionStatus.Void;
}

internal static class BetTitles
{
    public static string Title(BetView bet) =>
        bet.Selections.Count == 1
            ? Formats.Match(bet.Selections[0].HomeTeam, bet.Selections[0].AwayTeam, bet.Selections[0].EventId)
            : $"Combiné · {bet.Selections.Count} sélections";
}
