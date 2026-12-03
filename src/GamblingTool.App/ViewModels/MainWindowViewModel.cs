using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private static readonly SportFilter AllSports = new(null, "Tous les sports");

    private readonly GamblingToolApp _core;
    private readonly TimeProvider _time;

    public MainWindowViewModel(GamblingToolApp core, TimeProvider? time = null)
    {
        _core = core;
        _time = time ?? TimeProvider.System;
        BetSlip = new BetSlipViewModel(core.PlaceBet, Refresh);
    }

    public BetSlipViewModel BetSlip { get; }

    public ObservableCollection<SportFilter> Sports { get; } = [AllSports];

    public ObservableCollection<EventRowViewModel> Events { get; } = [];

    public ObservableCollection<OpenBetViewModel> OpenBets { get; } = [];

    public ObservableCollection<SettledBetViewModel> SettledBets { get; } = [];

    /// <summary>How many settled bets the history shows (newest first).</summary>
    public const int SettledBetsShown = 50;

    [ObservableProperty]
    private SportFilter? _selectedSport = AllSports;

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private string _accountName = "";

    [ObservableProperty]
    private string _bookmaker = Bookmakers.WinamaxFr;

    [ObservableProperty]
    private string _balance = "";

    [ObservableProperty]
    private string _openStakes = "";

    [ObservableProperty]
    private string _cycle = "";

    [ObservableProperty]
    private bool _hasNoOpenBets = true;

    [ObservableProperty]
    private bool _hasNoSettledBets = true;

    partial void OnSelectedSportChanged(SportFilter? value) => LoadEvents();

    [RelayCommand]
    public void Refresh()
    {
        LoadAccount();

        var selectedKey = SelectedSport?.Key;
        Sports.Clear();
        Sports.Add(AllSports);
        foreach (var sport in _core.GetSportsWithUpcomingEvents(Bookmaker))
        {
            Sports.Add(new SportFilter(sport.Key, $"{sport.Title} ({sport.UpcomingEventCount})"));
        }

        // Re-selecting triggers LoadEvents; fall back to all sports if the sport disappeared.
        var reselected = Sports.FirstOrDefault(s => s.Key == selectedKey) ?? AllSports;
        if (ReferenceEquals(reselected, SelectedSport))
        {
            LoadEvents();
        }
        else
        {
            SelectedSport = reselected;
        }
    }

    private void LoadAccount()
    {
        var account = _core.GetManualAccount();
        BetSlip.AccountId = account.Id;
        AccountName = account.Name;
        Bookmaker = account.Bookmaker;
        Balance = Formats.Euros(account.Balance);
        OpenStakes = Formats.Euros(account.OpenStakes);
        Cycle = $"Cycle n° {account.CycleNumber}";

        OpenBets.Clear();
        SettledBets.Clear();
        foreach (var bet in _core.GetBets(account.Id))
        {
            if (bet.Status == BetStatus.Open)
            {
                OpenBets.Add(new OpenBetViewModel(bet));
            }
            else if (SettledBets.Count < SettledBetsShown)
            {
                SettledBets.Add(new SettledBetViewModel(bet));
            }
        }
        HasNoOpenBets = OpenBets.Count == 0;
        HasNoSettledBets = SettledBets.Count == 0;
    }

    private void LoadEvents()
    {
        var events = _core.GetUpcomingEvents(new UpcomingEventsQuery
        {
            Bookmaker = Bookmaker,
            SportKey = SelectedSport?.Key,
        });

        BetSlip.ClearCommand.Execute(null);
        Events.Clear();
        var now = _time.GetUtcNow();
        foreach (var e in events)
        {
            Events.Add(new EventRowViewModel(e, now, BetSlip.Select));
        }

        Status = events.Count == 0
            ? "Aucun match à venir. Lancez le collecteur pour capturer les cotes du jour."
            : $"{events.Count} match(s) à venir — cotes {Bookmaker}";
    }
}

public sealed record SportFilter(string? Key, string Label)
{
    public override string ToString() => Label;
}
