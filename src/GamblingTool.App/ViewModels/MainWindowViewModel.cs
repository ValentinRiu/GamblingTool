using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.App.Controls;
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
    private string _totalDeposited = "";

    [ObservableProperty]
    private string _netResult = "";

    [ObservableProperty]
    private string _roi = "";

    [ObservableProperty]
    private bool _netIsPositive;

    [ObservableProperty]
    private bool _netIsNegative;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefillCommand))]
    private bool _isDry;

    [ObservableProperty]
    private string _refillMessage = "";

    [ObservableProperty]
    private IReadOnlyList<ChartPoint> _curve = [];

    private long _accountId;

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
        _accountId = account.Id;
        BetSlip.AccountId = account.Id;
        TotalDeposited = Formats.Euros(account.TotalDeposited);
        NetResult = (account.NetResult > 0 ? "+" : "") + Formats.Euros(account.NetResult);
        NetIsPositive = account.NetResult > 0;
        NetIsNegative = account.NetResult < 0;
        Roi = account.Roi is { } roi ? "ROI " + (roi > 0 ? "+" : "") + roi.ToString("0.0 %", Formats.French) : "ROI —";
        IsDry = account.IsDry;
        RefillMessage = account.IsDry ? "Compte à sec : rechargez 100 € pour démarrer un nouveau cycle." : "";
        Curve = _core.GetBalanceHistory(account.Id)
            .Select(p => new ChartPoint((double)p.Balance,
                $"{Formats.Euros(p.Balance)} · {MovementLabel(p.Kind)} {(p.Amount > 0 ? "+" : "")}{Formats.Euros(p.Amount)} · {Formats.ParisDateTime(p.At)}"))
            .ToList();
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

    [RelayCommand(CanExecute = nameof(IsDry))]
    private void Refill()
    {
        var result = _core.Refill(_accountId);
        Refresh();
        if (!result.Accepted)
        {
            RefillMessage = result.Message ?? "Recharge refusée.";
        }
    }

    private static string MovementLabel(BalanceMovementKind kind) => kind switch
    {
        BalanceMovementKind.Deposit => "dépôt",
        BalanceMovementKind.Stake => "mise",
        BalanceMovementKind.Winnings => "gain",
        BalanceMovementKind.Refund => "remboursement",
        _ => kind.ToString(),
    };

    private void LoadEvents()
    {
        var events = _core.GetUpcomingEvents(new UpcomingEventsQuery
        {
            Bookmaker = Bookmaker,
            SportKey = SelectedSport?.Key,
        });

        Events.Clear();
        var now = _time.GetUtcNow();
        foreach (var e in events)
        {
            Events.Add(new EventRowViewModel(e, now, BetSlip.Select));
        }
        BetSlip.Rebind(Events);

        Status = events.Count == 0
            ? "Aucun match à venir. Lancez le collecteur pour capturer les cotes du jour."
            : $"{events.Count} match(s) à venir — cotes {Bookmaker}";
    }
}

public sealed record SportFilter(string? Key, string Label)
{
    public override string ToString() => Label;
}
