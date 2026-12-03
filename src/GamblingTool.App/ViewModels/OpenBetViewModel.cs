using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>A bet waiting for its result.</summary>
public sealed class OpenBetViewModel(BetView bet)
{
    private SelectionView Selection => bet.Selections[0];

    public string Match => Formats.Match(Selection.HomeTeam, Selection.AwayTeam, Selection.EventId);

    public string Outcome => Formats.OutcomeDescription(Selection.OutcomeKind, Selection.Outcome);

    public string KickOff => Formats.ParisDateTime(Selection.CommenceTime);

    public string Odds => Formats.Odds(bet.TotalOdds);

    public string Stake => Formats.Euros(bet.Stake);

    public string PotentialPayout => Formats.Euros(bet.PotentialPayout);
}
