using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>A settled bet: result, score and what it paid.</summary>
public sealed class SettledBetViewModel(BetView bet)
{
    private SelectionView Selection => bet.Selections[0];

    public string Match => Formats.Match(Selection.HomeTeam, Selection.AwayTeam, Selection.EventId);

    public string Outcome => Formats.OutcomeDescription(Selection.OutcomeKind, Selection.Outcome);

    public string Score => Selection.HomeScore is { } h && Selection.AwayScore is { } a ? $"{h} – {a}" : "";

    public string Stake => Formats.Euros(bet.Stake);

    public string Odds => Formats.Odds(bet.TotalOdds);

    public string Payout => Formats.Euros(bet.Payout ?? 0m);

    public string Result => bet.Status switch
    {
        BetStatus.Won => "Gagné",
        BetStatus.Lost => "Perdu",
        BetStatus.Refunded => "Remboursé" + (Selection.VoidReason is { } r ? $" ({VoidReasonLabel(r)})" : ""),
        _ => "En cours",
    };

    public bool IsWon => bet.Status == BetStatus.Won;

    public bool IsLost => bet.Status == BetStatus.Lost;

    public bool IsRefunded => bet.Status == BetStatus.Refunded;

    public string SettledAt => bet.SettledAt is { } at ? Formats.ParisDateTime(at) : "";

    private static string VoidReasonLabel(VoidReason reason) => reason switch
    {
        VoidReason.Cancelled => "match annulé",
        VoidReason.Postponed => "match reporté",
        VoidReason.Unsettleable => "pas de résultat",
        VoidReason.TieWithoutDraw => "égalité sans nul",
        _ => reason.ToString(),
    };
}
