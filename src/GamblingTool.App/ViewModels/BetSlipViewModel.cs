using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>
/// The bet slip. One pick makes a single, several picks (on different events) an accumulator.
/// Clicking an odds button adds the outcome; clicking it again removes it; another outcome of the same event
/// replaces the previous one.
/// </summary>
public sealed partial class BetSlipViewModel : ObservableObject
{
    private readonly Func<PlaceBetRequest, PlaceBetResult> _placeBet;
    private readonly Action _onPlaced;

    public BetSlipViewModel(Func<PlaceBetRequest, PlaceBetResult> placeBet, Action onPlaced)
    {
        _placeBet = placeBet;
        _onPlaced = onPlaced;
        Picks.CollectionChanged += (_, _) => PicksChanged();
    }

    public long AccountId { get; set; }

    public ObservableCollection<SlipPickViewModel> Picks { get; } = [];

    public bool HasSelection => Picks.Count > 0;

    public bool IsEmpty => Picks.Count == 0;

    public string Kind => Picks.Count switch
    {
        0 => "",
        1 => "Simple",
        _ => $"Combiné · {Picks.Count} sélections",
    };

    public decimal TotalOddsValue => Picks.Aggregate(1m, (acc, p) => acc * p.Cell.Odds.Price);

    public string TotalOdds => Formats.Odds(TotalOddsValue);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PotentialPayout))]
    private string _stakeText = "1";

    [ObservableProperty]
    private string _message = "";

    [ObservableProperty]
    private bool _messageIsError;

    public string PotentialPayout =>
        HasSelection && TryParseStake(out var stake)
            ? Formats.Euros(decimal.Truncate(stake * TotalOddsValue * 100m) / 100m)
            : "—";

    public void Select(EventRowViewModel row, OddsCellViewModel cell)
    {
        Message = "";
        var existing = Picks.FirstOrDefault(p => p.Row.Event.EventId == row.Event.EventId);
        if (existing is not null)
        {
            Remove(existing);
            if (existing.Cell.Odds.Outcome == cell.Odds.Outcome)
            {
                return; // Second click on the same odds: deselect.
            }
        }

        if (Picks.Count >= GamblingToolApp.MaxSelections)
        {
            ShowError($"Un combiné compte au maximum {GamblingToolApp.MaxSelections} sélections.");
            return;
        }

        cell.IsSelected = true;
        Picks.Add(new SlipPickViewModel(row, cell, Remove));
    }

    /// <summary>
    /// Re-attaches the picks to freshly loaded rows (refresh, sport filter) so their odds buttons show as selected.
    /// Picks whose event is not listed (other sport) stay in the slip unchanged.
    /// </summary>
    public void Rebind(IEnumerable<EventRowViewModel> rows)
    {
        var byEvent = rows.ToDictionary(r => r.Event.EventId);
        for (var i = 0; i < Picks.Count; i++)
        {
            var pick = Picks[i];
            if (byEvent.TryGetValue(pick.Row.Event.EventId, out var row) &&
                row.Odds.FirstOrDefault(c => c.Odds.Outcome == pick.Cell.Odds.Outcome) is { } cell)
            {
                cell.IsSelected = true;
                Picks[i] = new SlipPickViewModel(row, cell, Remove);
            }
        }
    }

    private void Remove(SlipPickViewModel pick)
    {
        pick.Cell.IsSelected = false;
        Picks.Remove(pick);
    }

    private void PicksChanged()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(TotalOdds));
        OnPropertyChanged(nameof(PotentialPayout));
        PlaceBetCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Clear()
    {
        foreach (var pick in Picks.ToList())
        {
            Remove(pick);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void PlaceBet()
    {
        if (!TryParseStake(out var stake))
        {
            ShowError("Saisissez une mise en euros, par exemple 5.");
            return;
        }

        var request = new PlaceBetRequest(AccountId, stake,
            Picks.Select(p => new SelectionRequest(p.Row.Event.EventId, p.Cell.Odds.Outcome)).ToList());
        var result = _placeBet(request);
        if (!result.Accepted)
        {
            ShowError(result.Message ?? "Pari refusé.");
            return;
        }

        var bet = result.Bet!;
        Clear();
        _onPlaced();
        Message = $"Pari placé : {Formats.Euros(bet.Stake)} à {Formats.Odds(bet.TotalOdds)}.";
        MessageIsError = false;
    }

    private void ShowError(string message)
    {
        Message = message;
        MessageIsError = true;
    }

    private bool TryParseStake(out decimal stake) =>
        decimal.TryParse(StakeText.Replace('.', ','), System.Globalization.NumberStyles.Number, Formats.French,
            out stake);
}

/// <summary>One line of the bet slip.</summary>
public sealed partial class SlipPickViewModel(
    EventRowViewModel row, OddsCellViewModel cell, Action<SlipPickViewModel> remove)
{
    public EventRowViewModel Row { get; } = row;

    public OddsCellViewModel Cell { get; } = cell;

    public string Match => Row.Match;

    public string Outcome => Formats.OutcomeDescription(Cell.Odds.Kind, Cell.Odds.Outcome);

    public string Price => Cell.Price;

    [RelayCommand]
    private void Remove() => remove(this);
}
