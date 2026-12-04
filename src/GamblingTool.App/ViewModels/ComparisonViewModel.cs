using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>The "Comparatif" tab: every account side by side, sortable by any column.</summary>
public sealed partial class ComparisonViewModel(GamblingToolApp core) : ObservableObject
{
    public ObservableCollection<ComparisonRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private bool _hideInactive;

    partial void OnHideInactiveChanged(bool value) => Load();

    public void Load()
    {
        Rows.Clear();
        foreach (var row in core.GetAccountComparison().Where(r => !HideInactive || r.IsActive))
        {
            Rows.Add(new ComparisonRowViewModel(row));
        }
    }
}

/// <summary>
/// One account of the comparison. Text properties are what the grid shows; the numeric ones are what it sorts by.
/// </summary>
public sealed class ComparisonRowViewModel(AccountComparison row)
{
    public string Name => row.Name;

    public string Kind => row.Kind == AccountKind.Manual ? "Manuel" : row.Strategy ?? "Stratégie";

    public string State => row.IsActive ? "actif" : "inactif";

    public bool IsInactive => !row.IsActive;

    public int BetCount => row.BetCount;

    public int OpenBetCount => row.OpenBetCount;

    public int WonCount => row.WonCount;

    public string Record => $"{row.WonCount} / {row.LostCount} / {row.RefundedCount}";

    public decimal WinRateValue => row.WinRate ?? -1;

    public string WinRate => Percent(row.WinRate, signed: false);

    public decimal TotalStakedValue => row.TotalStaked;

    public string TotalStaked => Formats.Euros(row.TotalStaked);

    public decimal RoiValue => row.Roi ?? decimal.MinValue;

    public string Roi => Percent(row.Roi, signed: true);

    public bool RoiPositive => row.Roi > 0;

    public bool RoiNegative => row.Roi < 0;

    public decimal NetResultValue => row.NetResult;

    public string NetResult => MainWindowViewModel.Signed(row.NetResult);

    public bool NetPositive => row.NetResult > 0;

    public bool NetNegative => row.NetResult < 0;

    public int CycleCount => row.CycleCount;

    public decimal ClosingLineValueValue => row.ClosingLineValue ?? decimal.MinValue;

    public string ClosingLineValue => row.ClosingLineValue is null
        ? "—"
        : $"{Percent(row.ClosingLineValue, signed: true)} ({row.ClosingLineBetCount})";

    public bool ClvPositive => row.ClosingLineValue > 0;

    public bool ClvNegative => row.ClosingLineValue < 0;

    private static string Percent(decimal? value, bool signed) => value is not { } v
        ? "—"
        : (signed && v > 0 ? "+" : "") + v.ToString("0.0 %", Formats.French);
}
