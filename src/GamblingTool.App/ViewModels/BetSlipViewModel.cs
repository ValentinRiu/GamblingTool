using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>The bet slip: one selection (accumulators come later), a whole-euro stake, and the place button.</summary>
public sealed partial class BetSlipViewModel(Func<PlaceBetRequest, PlaceBetResult> placeBet, Action onPlaced)
    : ObservableObject
{
    private EventRowViewModel? _event;
    private OddsCellViewModel? _cell;

    public long AccountId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(PlaceBetCommand), nameof(ClearCommand))]
    private bool _hasSelection;

    public bool IsEmpty => !HasSelection;

    [ObservableProperty]
    private string _match = "";

    [ObservableProperty]
    private string _outcome = "";

    [ObservableProperty]
    private string _price = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PotentialPayout))]
    private string _stakeText = "1";

    [ObservableProperty]
    private string _message = "";

    [ObservableProperty]
    private bool _messageIsError;

    public string PotentialPayout =>
        _cell is not null && TryParseStake(out var stake)
            ? Formats.Euros(decimal.Truncate(stake * _cell.Odds.Price * 100m) / 100m)
            : "—";

    public void Select(EventRowViewModel row, OddsCellViewModel cell)
    {
        if (_cell is not null)
        {
            _cell.IsSelected = false;
        }

        _event = row;
        _cell = cell;
        cell.IsSelected = true;
        Match = row.Match;
        Outcome = Formats.OutcomeDescription(cell.Odds.Kind, cell.Odds.Outcome);
        Price = Formats.Odds(cell.Odds.Price);
        Message = "";
        HasSelection = true;
        OnPropertyChanged(nameof(PotentialPayout));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Clear()
    {
        if (_cell is not null)
        {
            _cell.IsSelected = false;
        }

        _event = null;
        _cell = null;
        Match = Outcome = Price = "";
        HasSelection = false;
        OnPropertyChanged(nameof(PotentialPayout));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void PlaceBet()
    {
        if (_event is null || _cell is null)
        {
            return;
        }

        if (!TryParseStake(out var stake))
        {
            ShowError("Saisissez une mise en euros, par exemple 5.");
            return;
        }

        var result = placeBet(PlaceBetRequest.Single(AccountId, stake, _event.Event.EventId, _cell.Odds.Outcome));
        if (!result.Accepted)
        {
            ShowError(result.Message ?? "Pari refusé.");
            return;
        }

        var bet = result.Bet!;
        Clear();
        Message = $"Pari placé : {Formats.Euros(bet.Stake)} à {Formats.Odds(bet.TotalOdds)}.";
        MessageIsError = false;
        onPlaced();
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
