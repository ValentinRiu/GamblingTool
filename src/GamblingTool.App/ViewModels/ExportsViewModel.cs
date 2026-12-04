using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;
using GamblingTool.Core.Export;

namespace GamblingTool.App.ViewModels;

/// <summary>CSV exports of bets and odds, over a period of Paris days, to a file the user picks.</summary>
public sealed partial class ExportsViewModel(GamblingToolApp core) : ObservableObject
{
    /// <summary>
    /// Asks where to save, given a suggested file name; returns the chosen path, or null if cancelled. Set by the
    /// window (save dialog).
    /// </summary>
    public Func<string, Task<string?>>? PickFile { get; set; }

    /// <summary>First day included (Paris time); empty: from the start.</summary>
    [ObservableProperty]
    private DateTime? _from;

    /// <summary>Last day included (Paris time); empty: up to now.</summary>
    [ObservableProperty]
    private DateTime? _to;

    public IReadOnlyList<string> Formats { get; } =
        ["Excel (point-virgule, virgule décimale, heure de Paris)", "Standard (virgule, point décimal, UTC) : Python, R…"];

    [ObservableProperty]
    private int _formatIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    public bool HasMessage => Message.Length > 0;

    [ObservableProperty]
    private bool _messageIsError;

    [RelayCommand]
    private Task ExportBetsAsync() => ExportAsync(ExportKind.Bets, "paris");

    [RelayCommand]
    private Task ExportOddsAsync() => ExportAsync(ExportKind.Odds, "cotes");

    private async Task ExportAsync(ExportKind kind, string prefix)
    {
        DateOnly? from = From is { } f ? DateOnly.FromDateTime(f) : null;
        DateOnly? to = To is { } t ? DateOnly.FromDateTime(t) : null;
        if (from > to)
        {
            Show("La date de début dépasse la date de fin.", error: true);
            return;
        }
        if (PickFile is null || await PickFile(SuggestedName(prefix, from, to)) is not { } path)
        {
            return;
        }
        try
        {
            var format = FormatIndex == 0 ? CsvFormat.Excel : CsvFormat.Standard;
            var lines = await Task.Run(() => core.ExportToFile(path, kind, ExportPeriod.ParisDays(from, to), format));
            Show($"{lines} ligne(s) exportée(s) dans {path}.", error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Show($"Export impossible : {ex.Message}", error: true);
        }
    }

    internal static string SuggestedName(string prefix, DateOnly? from, DateOnly? to) =>
        prefix + (from is { } f ? $"_du_{f:yyyy-MM-dd}" : "") + (to is { } t ? $"_au_{t:yyyy-MM-dd}" : "") + ".csv";

    private void Show(string message, bool error)
    {
        Message = message;
        MessageIsError = error;
    }
}
