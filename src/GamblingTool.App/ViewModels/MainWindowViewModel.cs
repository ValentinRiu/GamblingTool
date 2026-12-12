using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.App.Controls;
using GamblingTool.Core;
using GamblingTool.Core.Odds;

namespace GamblingTool.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private static readonly SportFilter AllSports = new(null, "Tous les sports");

    private readonly GamblingToolApp _core;
    private readonly TimeProvider _time;

    /// <param name="saveApiKey">Writes an API key entered by the user into settings.json.</param>
    /// <param name="settingsPath">Where settings.json is, shown to the user.</param>
    public MainWindowViewModel(GamblingToolApp core, TimeProvider? time = null, Action<string>? saveApiKey = null,
        string settingsPath = "settings.json")
    {
        _core = core;
        _time = time ?? TimeProvider.System;
        ApiKey = new ApiKeyViewModel(core, saveApiKey ?? (_ => { }), settingsPath, notice =>
        {
            CollectorMessage = notice ?? "";
            CollectorMessageIsError = false;
        });
        BetSlip = new BetSlipViewModel(core.PlaceBet, Refresh);
        Strategies = new StrategiesViewModel(core, LoadAccount);
        Comparison = new ComparisonViewModel(core);
        Exports = new ExportsViewModel(core);
        Collection = new CollectionViewModel(core);
    }

    /// <summary>The prompt for The Odds API key.</summary>
    public ApiKeyViewModel ApiKey { get; }

    /// <summary>Opens the API key prompt, to enter or change the key.</summary>
    [RelayCommand]
    private void ChangeApiKey() => ApiKey.Open(firstRun: !_core.HasApiKey);

    /// <summary>CSV exports, in the "Comparatif" tab.</summary>
    public ExportsViewModel Exports { get; }

    /// <summary>The "Collecte" tab.</summary>
    public CollectionViewModel Collection { get; }

    /// <summary>The "Comparatif" tab.</summary>
    public ComparisonViewModel Comparison { get; }

    public BetSlipViewModel BetSlip { get; }

    /// <summary>The "Stratégies" tab.</summary>
    public StrategiesViewModel Strategies { get; }

    public ObservableCollection<SportFilter> Sports { get; } = [AllSports];

    /// <summary>Every account: the manual one first, then one per strategy and bookmaker.</summary>
    public ObservableCollection<AccountOption> Accounts { get; } = [];

    [ObservableProperty]
    private AccountOption? _selectedAccount;

    /// <summary>Manual bets and refills are only for the manual account; strategies bet and refill on their own.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefillCommand))]
    private bool _isManualAccount = true;

    [ObservableProperty]
    private string _strategyNotice = "";

    private bool _loadingAccounts;

    partial void OnSelectedAccountChanged(AccountOption? value)
    {
        if (_loadingAccounts || value is null)
        {
            return;
        }
        BetSlip.ClearCommand.Execute(null);
        BetSlip.Message = "";
        Refresh();
    }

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

    private bool CanRefill => IsDry && IsManualAccount;

    [ObservableProperty]
    private string _refillMessage = "";

    [ObservableProperty]
    private IReadOnlyList<ChartPoint> _curve = [];

    private long _accountId;

    [ObservableProperty]
    private bool _hasNoSettledBets = true;

    [ObservableProperty]
    private string _collectorStatus = "";

    [ObservableProperty]
    private bool _collectorFailed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCollectorMessage))]
    private string _collectorMessage = "";

    public bool HasCollectorMessage => CollectorMessage.Length > 0;

    [ObservableProperty]
    private bool _collectorMessageIsError;

    partial void OnSelectedSportChanged(SportFilter? value) => LoadEvents();

    [RelayCommand]
    public void Refresh()
    {
        LoadAccount();
        LoadCollectorStatus();
        Strategies.Load();
        Comparison.Load();
        Collection.Load();

        var selectedKey = SelectedSport?.Key;
        Sports.Clear();
        Sports.Add(AllSports);
        foreach (var sport in _core.GetSportsWithUpcomingEvents(Bookmaker))
        {
            Sports.Add(new SportFilter(sport.Key, SportLabel(sport)));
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

    private void LoadAccounts()
    {
        _loadingAccounts = true;
        try
        {
            var selectedId = SelectedAccount?.Id;
            Accounts.Clear();
            foreach (var a in _core.GetAccounts())
            {
                Accounts.Add(new AccountOption(a.Id, a.Kind == AccountKind.Manual
                    ? $"{a.Name} · {a.Bookmaker}"
                    : a.Name + (a.IsActive ? "" : " (inactif)")));
            }
            SelectedAccount = Accounts.FirstOrDefault(a => a.Id == selectedId) ?? Accounts.FirstOrDefault();
        }
        finally
        {
            _loadingAccounts = false;
        }
    }

    private void LoadAccount()
    {
        LoadAccounts();
        var account = (SelectedAccount is { } selected ? _core.GetAccount(selected.Id) : null)
                      ?? _core.GetManualAccount();
        IsManualAccount = account.Kind == AccountKind.Manual;
        StrategyNotice = IsManualAccount
            ? ""
            : account.IsActive
                ? $"Compte de stratégie ({account.Strategy}) : ses paris sont placés automatiquement après la capture " +
                  "du matin, et il se recharge seul quand il est à sec. Réglages dans l'onglet Stratégies."
                : "Compte inactif : sa stratégie est archivée ou n'est plus cochée pour ce bookmaker. Il ne parie plus ; " +
                  "ses paris restent consultables.";
        _accountId = account.Id;
        BetSlip.AccountId = account.Id;
        TotalDeposited = Formats.Euros(account.TotalDeposited);
        NetResult = (account.NetResult > 0 ? "+" : "") + Formats.Euros(account.NetResult);
        NetIsPositive = account.NetResult > 0;
        NetIsNegative = account.NetResult < 0;
        Roi = account.Roi is { } roi ? "ROI " + (roi > 0 ? "+" : "") + roi.ToString("0.0 %", Formats.French) : "ROI —";
        IsDry = account.IsDry;
        RefillMessage = account.IsDry && IsManualAccount
            ? "Compte à sec : rechargez 100 € pour démarrer un nouveau cycle."
            : "";
        AccountName = account.Name;
        Bookmaker = account.Bookmaker;
        Balance = Formats.Euros(account.Balance);
        OpenStakes = Formats.Euros(account.OpenStakes);
        Cycle = $"Cycle n° {account.CycleNumber}";

        OpenBets.Clear();
        SettledBets.Clear();
        var bets = _core.GetBets(account.Id);
        Curve = ResultCurve(bets.Where(b => b.CycleNumber == account.CycleNumber));
        foreach (var bet in bets)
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

    [RelayCommand(CanExecute = nameof(CanRefill))]
    private void Refill()
    {
        var result = _core.Refill(_accountId);
        Refresh();
        if (!result.Accepted)
        {
            RefillMessage = result.Message ?? "Recharge refusée.";
        }
    }

    /// <summary>Runs a collector pass now, within the day's credit budget, off the UI thread.</summary>
    [RelayCommand]
    private async Task RunCollectorAsync()
    {
        CollectorMessage = "Passe du collecteur en cours…";
        CollectorMessageIsError = false;
        try
        {
            var result = await Task.Run(() => _core.RunCollectorPassAsync());
            CollectorMessage = DescribePass(result);
        }
        catch (MissingApiKeyException)
        {
            CollectorMessage = "Aucune clé The Odds API : saisissez-la pour lancer une passe.";
            CollectorMessageIsError = true;
            ApiKey.Open(firstRun: true);
        }
        catch (CollectorBusyException)
        {
            CollectorMessage = "Une passe est déjà en cours (collecteur planifié) : réessayez dans un instant.";
            CollectorMessageIsError = true;
        }
        catch (OddsProviderException ex)
        {
            CollectorMessage = $"Échec de la passe : {ex.Message}";
            CollectorMessageIsError = true;
        }
        Refresh();
    }

    internal static string DescribePass(CollectorPassResult result)
    {
        var parts = new List<string>
        {
            $"{result.SnapshotsCaptured} capture(s) de cotes",
            $"{result.Settlement.BetsSettled} pari(s) réglé(s)",
            $"{result.CreditsSpent} crédit(s) dépensé(s)",
        };
        if (result.ClosingSnapshots > 0)
        {
            parts.Insert(1, $"{result.ClosingSnapshots} clôture(s)");
        }
        if (result.OddsSkippedForBudget.Count + result.ScoresSkippedForBudget.Count +
            result.ClosingSkippedForBudget.Count > 0)
        {
            parts.Add("budget du jour atteint");
        }
        if (result.NewGaps.Count > 0)
        {
            parts.Add($"{result.NewGaps.Count} trou(s) de collecte");
        }
        return "Passe terminée : " + string.Join(", ", parts) + ".";
    }

    private void LoadCollectorStatus()
    {
        var run = _core.GetLastCollectorRun();
        CollectorFailed = run?.Outcome == CollectorRunOutcome.Failed;
        CollectorStatus = run is null ? "Le collecteur n'a encore jamais tourné." : DescribeRun(run);
    }

    internal static string DescribeRun(CollectorRunView run)
    {
        var text = $"Dernière passe : {Formats.ParisDateTime(run.StartedAt)} · " + run.Outcome switch
        {
            CollectorRunOutcome.Succeeded => "réussie",
            CollectorRunOutcome.Failed => "échec",
            _ => "en cours",
        };
        if (run.CreditsSpent is { } spent)
        {
            text += $" · {spent} crédit(s) dépensé(s)";
        }
        if (run.CreditsLeftToday is { } left)
        {
            text += $" · reste {left} aujourd'hui";
        }
        if (run.RequestsRemaining is { } remaining)
        {
            text += $" · {remaining} chez The Odds API";
        }
        if (run.Error is { } error)
        {
            text += $" · {error}";
        }
        return text;
    }

    /// <summary>
    /// The cycle's result after each movement: balance − the cycle's 100 € deposit, so the curve starts at 0 and
    /// goes negative on losses. Open stakes count as spent until settled.
    /// </summary>
    /// <summary>
    /// Gains and losses of a cycle: 0 at its start, then one point per settled bet (payout − stake), in settlement
    /// order. Stakes of bets still open do not move it.
    /// </summary>
    internal static IReadOnlyList<ChartPoint> ResultCurve(IEnumerable<BetView> cycleBets)
    {
        var points = new List<ChartPoint> { new(0, "0,00 € · début du cycle") };
        var total = 0m;
        foreach (var bet in cycleBets.Where(b => b.Status != BetStatus.Open && b.SettledAt is not null)
                     .OrderBy(b => b.SettledAt).ThenBy(b => b.Id))
        {
            var result = (bet.Payout ?? 0m) - bet.Stake;
            total += result;
            points.Add(new ChartPoint((double)total,
                $"{Signed(total)} · {BetTitles.Title(bet)} {Signed(result)} · {Formats.ParisDateTime(bet.SettledAt!.Value)}"));
        }
        return points;
    }

    internal static string Signed(decimal amount) => (amount > 0 ? "+" : "") + Formats.Euros(amount);

    internal static string SportLabel(SportSummary sport) =>
        $"{sport.Title} ({sport.UpcomingEventCount})"
        + (sport.Coverage is { } coverage ? $" · résultats {coverage.ToString("0 %", Formats.French)}" : "")
        + (sport.IsExcluded ? " · exclu des paris" : "");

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
            Events.Add(new EventRowViewModel(e, now, BetSlip.Select, IsManualAccount));
        }
        BetSlip.Rebind(Events);

        Status = events.Count == 0
            ? "Aucun match à venir. Lancez une passe du collecteur pour capturer les cotes du jour."
            : $"{events.Count} match(s) à venir — cotes {Bookmaker}";
    }
}

public sealed record AccountOption(long Id, string Label)
{
    public override string ToString() => Label;
}

public sealed record SportFilter(string? Key, string Label)
{
    public override string ToString() => Label;
}
