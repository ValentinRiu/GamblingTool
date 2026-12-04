namespace GamblingTool.Core;

/// <summary>
/// One line of the account comparison: how an account has done over all its cycles.
/// <list type="bullet">
/// <item><see cref="Roi"/>: (payouts − stakes) / stakes of settled bets, refunds included (they return the stake).</item>
/// <item><see cref="WinRate"/>: won / (won + lost); refunded bets are left out. Null before any won or lost bet.</item>
/// <item><see cref="CycleCount"/>: 100 € cycles used, the current one included.</item>
/// <item><see cref="NetResult"/>: balance + open stakes − total deposited.</item>
/// <item><see cref="ClosingLineValue"/>: average over the bets that have closing odds of
/// (odds taken / closing odds − 1). For an accumulator, both are the product over its selections, and every
/// selection needs closing odds. Positive: the account takes better odds than the market's last word before
/// kick-off. <see cref="ClosingLineBetCount"/> says how many bets it is measured on.</item>
/// </list>
/// </summary>
public sealed record AccountComparison(
    long AccountId,
    string Name,
    AccountKind Kind,
    string Bookmaker,
    string? Strategy,
    bool IsActive,
    int BetCount,
    int OpenBetCount,
    int WonCount,
    int LostCount,
    int RefundedCount,
    decimal TotalStaked,
    decimal? Roi,
    decimal? WinRate,
    int CycleCount,
    decimal NetResult,
    decimal? ClosingLineValue,
    int ClosingLineBetCount)
{
    public int SettledBetCount => WonCount + LostCount + RefundedCount;

    /// <summary>The bet's odds against the closing odds (taken / closing − 1), or null without closing odds.</summary>
    public static decimal? BetClosingLineValue(BetView bet)
    {
        if (bet.Selections.Count == 0 || bet.Selections.Any(s => s.ClosingPrice is not > 0))
        {
            return null;
        }
        var taken = bet.Selections.Aggregate(1m, (p, s) => p * s.Price);
        var closing = bet.Selections.Aggregate(1m, (p, s) => p * s.ClosingPrice!.Value);
        return taken / closing - 1m;
    }

    internal static AccountComparison Of(AccountSummary account, IReadOnlyList<BetView> bets, int cycleCount)
    {
        int Count(BetStatus status) => bets.Count(b => b.Status == status);
        var won = Count(BetStatus.Won);
        var lost = Count(BetStatus.Lost);
        var clv = bets.Select(BetClosingLineValue).Where(v => v is not null).Select(v => v!.Value).ToList();
        return new AccountComparison(account.Id, account.Name, account.Kind, account.Bookmaker, account.Strategy,
            account.IsActive, bets.Count, Count(BetStatus.Open), won, lost, Count(BetStatus.Refunded),
            bets.Sum(b => b.Stake), account.Roi, won + lost == 0 ? null : (decimal)won / (won + lost), cycleCount,
            account.NetResult, clv.Count == 0 ? null : clv.Average(), clv.Count);
    }
}
