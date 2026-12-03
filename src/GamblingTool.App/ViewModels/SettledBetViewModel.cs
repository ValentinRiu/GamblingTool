using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>A settled bet: result, scores and what it paid.</summary>
public sealed class SettledBetViewModel(BetView bet)
{
    public string Title => BetTitles.Title(bet);

    public IReadOnlyList<SelectionLineViewModel> Selections { get; } =
        bet.Selections.Select(s => new SelectionLineViewModel(s, bet.Selections.Count > 1)).ToList();

    public string StakeAndOdds => $"{Formats.Euros(bet.Stake)} à {Formats.Odds(bet.TotalOdds)}";

    public string Payout => Formats.Euros(bet.Payout ?? 0m);

    public string Result => bet.Status switch
    {
        BetStatus.Won => "Gagné",
        BetStatus.Lost => "Perdu",
        BetStatus.Refunded => "Remboursé" + (RefundReason is { } r ? $" ({r})" : ""),
        _ => "En cours",
    };

    private string? RefundReason =>
        bet.Selections.Select(s => s.VoidReason).Distinct().ToList() is [{ } single] ? VoidReasonLabel(single) : null;

    public bool IsWon => bet.Status == BetStatus.Won;

    public bool IsLost => bet.Status == BetStatus.Lost;

    public bool IsRefunded => bet.Status == BetStatus.Refunded;

    private static string VoidReasonLabel(VoidReason reason) => reason switch
    {
        VoidReason.Cancelled => "match annulé",
        VoidReason.Postponed => "match reporté",
        VoidReason.Unsettleable => "pas de résultat",
        VoidReason.TieWithoutDraw => "égalité sans nul",
        _ => reason.ToString(),
    };
}
