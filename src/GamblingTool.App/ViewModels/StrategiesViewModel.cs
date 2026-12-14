using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;
using GamblingTool.Core.Strategies;

namespace GamblingTool.App.ViewModels;

/// <summary>
/// The "Stratégies" tab: the list of strategies, an editor for one of them, and the grid that switches each
/// strategy on or off at each bookmaker.
/// </summary>
public sealed partial class StrategiesViewModel : ObservableObject
{
    private readonly GamblingToolApp _core;
    private readonly Action _changed;
    private IReadOnlyList<StrategyClassInfo> _classes = [];
    private bool _loading;

    public StrategiesViewModel(GamblingToolApp core, Action changed)
    {
        _core = core;
        _changed = changed;
    }

    public ObservableCollection<StrategyItemViewModel> Strategies { get; } = [];

    [ObservableProperty]
    private StrategyItemViewModel? _selectedStrategy;

    [ObservableProperty]
    private bool _showArchived;

    // ---- Editor ----

    /// <summary>The strategy being edited; null for a new one.</summary>
    private StrategyView? _editing;

    [ObservableProperty]
    private string _editorTitle = "Nouvelle stratégie";

    [ObservableProperty]
    private string _editorNote = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(ArchiveCommand), nameof(ReactivateCommand))]
    private bool _isArchived;

    public bool CanEdit => !IsArchived;

    [ObservableProperty]
    private string _name = "";

    public ObservableCollection<string> ClassNames { get; } = [];

    [ObservableProperty]
    private string? _selectedClass;

    [ObservableProperty]
    private string _classDescription = "";

    public ObservableCollection<ParameterFieldViewModel> Parameters { get; } = [];

    /// <summary>The filters every strategy can use, stored with its parameters.</summary>
    public ObservableCollection<ParameterFieldViewModel> Filters { get; } = [];

    [ObservableProperty]
    private bool _hasNoParameters;

    public IReadOnlyList<string> StakingModes { get; } = ["Montant fixe (€ par pari)", "Pourcentage du solde (%)"];

    [ObservableProperty]
    private int _stakingModeIndex;

    [ObservableProperty]
    private string _stakingValue = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    public bool HasMessage => Message.Length > 0;

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ArchiveCommand), nameof(ReactivateCommand), nameof(DuplicateCommand))]
    private bool _isSaved;

    [ObservableProperty]
    private bool _confirmingArchive;

    [ObservableProperty]
    private bool _confirmingReset;

    // ---- Assignment grid ----

    public ObservableCollection<string> Bookmakers { get; } = [];

    public ObservableCollection<AssignmentRowViewModel> Assignments { get; } = [];

    [ObservableProperty]
    private bool _hasNoAssignments;

    [ObservableProperty]
    private string _assignmentMessage = "";

    public void Load()
    {
        _classes = _core.GetStrategyClasses();
        if (ClassNames.Count != _classes.Count)
        {
            ClassNames.Clear();
            foreach (var c in _classes)
            {
                ClassNames.Add(c.Name);
            }
        }
        LoadList(_editing?.Id);
        LoadAssignments();
        if (_editing is null && SelectedClass is null)
        {
            New();
        }
    }

    partial void OnShowArchivedChanged(bool value) => LoadList(_editing?.Id);

    private void LoadList(long? selectId)
    {
        _loading = true;
        try
        {
            Strategies.Clear();
            foreach (var s in _core.GetStrategies(ShowArchived))
            {
                Strategies.Add(new StrategyItemViewModel(s));
            }
            SelectedStrategy = Strategies.FirstOrDefault(s => s.Id == selectId);
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnSelectedStrategyChanged(StrategyItemViewModel? value)
    {
        if (_loading || value is null)
        {
            return;
        }
        Edit(_core.GetStrategy(value.Id)!);
        Message = "";
    }

    private void Edit(StrategyView strategy)
    {
        _editing = strategy;
        IsSaved = true;
        IsArchived = strategy.IsArchived;
        ConfirmingArchive = false;
        EditorTitle = strategy.DisplayName;
        Name = strategy.Name;
        SelectedClass = ClassNames.FirstOrDefault(c => c == strategy.Strategy) ?? strategy.Strategy;
        BuildParameterFields(strategy.Parameters);
        BuildFilterFields(strategy.Parameters);
        StakingModeIndex = strategy.Staking.Mode == StakingMode.Fixed ? 0 : 1;
        StakingValue = strategy.Staking.Value.ToString("0.##", Formats.French);
        EditorNote = strategy.IsArchived
            ? $"Archivée le {Formats.ParisDateTime(strategy.ArchivedAt!.Value)} : elle ne parie plus, son historique reste dans ses comptes."
            : strategy.HasBets
                ? $"Elle a déjà des paris : changer son type, ses paramètres ou sa mise créera la version {strategy.Version + 1} " +
                  "(comptes neufs) et archivera celle-ci. Changer seulement le nom la garde telle quelle."
                : "Pas encore de pari : les changements s'appliquent directement.";
    }

    [RelayCommand]
    private void New()
    {
        _loading = true;
        SelectedStrategy = null;
        _loading = false;
        _editing = null;
        IsSaved = false;
        IsArchived = false;
        ConfirmingArchive = false;
        EditorTitle = "Nouvelle stratégie";
        EditorNote = "Une fois enregistrée, cochez les bookmakers sur lesquels elle parie : un compte de 100 € par bookmaker.";
        Name = "";
        SelectedClass = ClassNames.FirstOrDefault();
        BuildParameterFields(new StrategyParameters());
        BuildFilterFields(new StrategyParameters());
        StakingModeIndex = 0;
        StakingValue = "1";
        Message = "";
    }

    partial void OnSelectedClassChanged(string? value)
    {
        if (_loading)
        {
            return;
        }
        // Keep what was typed in fields the new class also has.
        var typed = Parameters.ToDictionary(p => p.Name, p => p.IsChoice ? p.SelectedValue ?? "" : p.Text, StringComparer.OrdinalIgnoreCase);
        BuildParameterFields(new StrategyParameters(), typed);
    }

    private void BuildParameterFields(StrategyParameters values, IReadOnlyDictionary<string, string>? typed = null)
    {
        var info = _classes.FirstOrDefault(c => c.Name == SelectedClass);
        ClassDescription = info?.Description ?? "";
        Parameters.Clear();
        foreach (var p in info?.Parameters ?? [])
        {
            Parameters.Add(Field(p, values, typed));
        }
        HasNoParameters = Parameters.Count == 0;
    }

    private void BuildFilterFields(StrategyParameters values)
    {
        Filters.Clear();
        foreach (var f in _core.GetStrategyFilters())
        {
            Filters.Add(Field(f, values, null));
        }
    }

    private static ParameterFieldViewModel Field(StrategyParameterInfo info, StrategyParameters values,
        IReadOnlyDictionary<string, string>? typed)
    {
        if (info.Kind == StrategyParameterKind.Boolean)
        {
            return new ParameterFieldViewModel(info, "") { IsChecked = values.Bool(info.Name) };
        }
        if (info.Kind == StrategyParameterKind.Choice)
        {
            var current = values.String(info.Name) ?? typed?.GetValueOrDefault(info.Name);
            var index = (info.Choices ?? []).ToList().FindIndex(c => c.Value == current);
            return new ParameterFieldViewModel(info, "") { ChoiceIndex = index < 0 && info.Required ? 0 : index };
        }
        var text = values.Values.TryGetValue(info.Name, out var v)
            ? v.ValueKind == JsonValueKind.Number
                ? v.GetDecimal().ToString("0.####", Formats.French)
                : v.ToString()
            : typed?.GetValueOrDefault(info.Name) ?? "";
        return new ParameterFieldViewModel(info, text);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Save()
    {
        if (!TryReadForm(out var definition, out var problem))
        {
            Show(problem, error: true);
            return;
        }
        var result = _core.SaveStrategy(_editing?.Id, definition);
        if (!result.Accepted)
        {
            Show(result.Message ?? "Enregistrement refusé.", error: true);
            return;
        }
        Edit(result.Strategy!);
        LoadList(result.Strategy!.Id);
        LoadAssignments();
        Show(result.Message ?? "", error: false);
        _changed();
    }

    private bool TryReadForm(out StrategyDefinition definition, out string problem)
    {
        definition = null!;
        if (!TryParseNumber(StakingValue, out var stake))
        {
            problem = "Mise : un nombre est attendu.";
            return false;
        }
        var values = new Dictionary<string, JsonElement>();
        foreach (var field in Parameters.Concat(Filters))
        {
            if (field.IsBoolean)
            {
                if (field.IsChecked)
                {
                    values[field.Name] = JsonSerializer.SerializeToElement(true);
                }
                continue;
            }
            if (field.IsChoice)
            {
                if (field.SelectedValue is { } choice)
                {
                    values[field.Name] = JsonSerializer.SerializeToElement(choice);
                }
                continue;
            }
            var text = field.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }
            if (field.Kind == StrategyParameterKind.Number)
            {
                if (!TryParseNumber(text, out var number))
                {
                    problem = $"Paramètre « {field.Label} » : un nombre est attendu.";
                    return false;
                }
                values[field.Name] = JsonSerializer.SerializeToElement(number);
            }
            else
            {
                values[field.Name] = JsonSerializer.SerializeToElement(text);
            }
        }
        var staking = StakingModeIndex == 0 ? Staking.FixedAmount(stake) : Staking.Percent(stake);
        definition = new StrategyDefinition(Name, SelectedClass ?? "", staking, new StrategyParameters(values));
        problem = "";
        return true;
    }

    /// <summary>Accepts "2,5" as well as "2.5".</summary>
    internal static bool TryParseNumber(string text, out decimal value) =>
        decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    private bool CanArchive => IsSaved && !IsArchived;

    [RelayCommand(CanExecute = nameof(CanArchive))]
    private void Archive()
    {
        if (!ConfirmingArchive)
        {
            ConfirmingArchive = true;
            return;
        }
        _core.ArchiveStrategy(_editing!.Id);
        var archived = _core.GetStrategy(_editing.Id)!;
        Edit(archived);
        LoadList(ShowArchived ? archived.Id : null);
        LoadAssignments();
        Show($"« {archived.DisplayName} » est archivée.", error: false);
        _changed();
    }

    [RelayCommand]
    private void CancelArchive() => ConfirmingArchive = false;

    private bool CanReactivate => IsSaved && IsArchived;

    /// <summary>Takes the archived strategy out of the archive, with its accounts and history.</summary>
    [RelayCommand(CanExecute = nameof(CanReactivate))]
    private void Reactivate()
    {
        if (_core.ReactivateStrategy(_editing!.Id) is { } refusal)
        {
            Show(refusal, error: true);
            return;
        }
        var strategy = _core.GetStrategy(_editing.Id)!;
        Edit(strategy);
        LoadList(strategy.Id);
        LoadAssignments();
        Show(strategy.Assignments.Any(a => a.Active)
            ? $"« {strategy.DisplayName} » est réactivée : elle parie de nouveau dès la prochaine capture du matin, sur ses comptes."
            : $"« {strategy.DisplayName} » est réactivée. Cochez les bookmakers sur lesquels elle doit parier.", error: false);
        _changed();
    }

    /// <summary>
    /// Starts a new strategy from the one shown: same type, parameters, filters and stake, named "… (copie)". Nothing
    /// is saved until "Enregistrer".
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsSaved))]
    private void Duplicate()
    {
        var source = _editing!;
        _loading = true;
        SelectedStrategy = null;
        _loading = false;
        _editing = null;
        IsSaved = false;
        IsArchived = false;
        ConfirmingArchive = false;
        EditorTitle = "Nouvelle stratégie";
        EditorNote = $"Copie de « {source.DisplayName} » : changez ce qui doit différer (un filtre, une borne…), puis " +
                     "enregistrez et cochez les bookmakers.";
        Name = $"{source.Name} (copie)";
        Show("", error: false);
    }

    /// <summary>Starts the simulation over with the starter strategies, after a confirmation click.</summary>
    [RelayCommand]
    private void ResetSimulation()
    {
        if (!ConfirmingReset)
        {
            ConfirmingReset = true;
            return;
        }
        ConfirmingReset = false;
        var result = _core.ResetSimulation();
        if (result.Done)
        {
            NewCommand.Execute(null);
            LoadList(null);
            LoadAssignments();
            _changed();
        }
        Show(result.Message, error: !result.Done);
    }

    [RelayCommand]
    private void CancelReset() => ConfirmingReset = false;

    private void Show(string message, bool error)
    {
        Message = message;
        MessageIsError = error;
    }

    private void LoadAssignments()
    {
        var accounts = _core.GetAccounts().ToDictionary(a => a.Id);
        Bookmakers.Clear();
        foreach (var b in _core.GetBookmakers())
        {
            Bookmakers.Add(b);
        }
        Assignments.Clear();
        foreach (var s in _core.GetStrategies())
        {
            Assignments.Add(new AssignmentRowViewModel(s.DisplayName, Bookmakers.Select(b =>
            {
                var assignment = s.Assignments.FirstOrDefault(a => a.Bookmaker == b);
                var balance = assignment is not null && accounts.TryGetValue(assignment.AccountId, out var account)
                    ? Formats.Euros(account.Balance)
                    : "";
                return new AssignmentCellViewModel(s.Id, b, assignment?.Active ?? false, balance, Toggle);
            }).ToList()));
        }
        HasNoAssignments = Assignments.Count == 0;
    }

    private void Toggle(AssignmentCellViewModel cell, bool active)
    {
        var problem = _core.SetStrategyBookmaker(cell.StrategyId, cell.Bookmaker, active);
        AssignmentMessage = problem ?? "";
        LoadAssignments();
        if (_editing is { } editing && editing.Id == cell.StrategyId)
        {
            Edit(_core.GetStrategy(editing.Id)!);
        }
        _changed();
    }
}

/// <summary>A line of the strategy list.</summary>
public sealed class StrategyItemViewModel(StrategyView strategy)
{
    public long Id => strategy.Id;

    public string Name => strategy.DisplayName;

    public bool IsArchived => strategy.IsArchived;

    public string Summary =>
        $"{strategy.Strategy} · {strategy.Staking.Describe()} · " + (strategy.IsArchived
            ? "archivée"
            : strategy.Assignments.Count(a => a.Active) switch
            {
                0 => "aucun bookmaker",
                1 => strategy.Assignments.First(a => a.Active).Bookmaker,
                var n => $"{n} bookmakers",
            });
}

/// <summary>One parameter field of the editor.</summary>
public sealed partial class ParameterFieldViewModel(StrategyParameterInfo info, string text) : ObservableObject
{
    public string Name => info.Name;

    public StrategyParameterKind Kind => info.Kind;

    public string Label => info.Label;

    public string Help => info.Help ?? "";

    public string Watermark => info.Required ? "obligatoire" : "facultatif";

    public bool IsBoolean => info.Kind == StrategyParameterKind.Boolean;

    public bool IsChoice => info.Kind == StrategyParameterKind.Choice;

    public bool IsTextual => !IsBoolean && !IsChoice;

    /// <summary>The labels of a choice parameter, in the order of its values.</summary>
    public IReadOnlyList<string> ChoiceLabels { get; } = (info.Choices ?? []).Select(c => c.Label).ToList();

    /// <summary>The value of the selected choice, or null when none is selected.</summary>
    public string? SelectedValue =>
        info.Choices is { } choices && ChoiceIndex >= 0 && ChoiceIndex < choices.Count ? choices[ChoiceIndex].Value : null;

    [ObservableProperty]
    private string _text = text;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private int _choiceIndex = -1;
}

/// <summary>A strategy's line of the assignment grid: one check box per bookmaker.</summary>
public sealed class AssignmentRowViewModel(string name, IReadOnlyList<AssignmentCellViewModel> cells)
{
    public string Name => name;

    public IReadOnlyList<AssignmentCellViewModel> Cells => cells;
}

/// <summary>A strategy at a bookmaker: checked when it bets there, with its account's balance once it has one.</summary>
public sealed partial class AssignmentCellViewModel : ObservableObject
{
    private readonly Action<AssignmentCellViewModel, bool> _toggle;
    private readonly bool _initial;

    public AssignmentCellViewModel(long strategyId, string bookmaker, bool active, string balance,
        Action<AssignmentCellViewModel, bool> toggle)
    {
        StrategyId = strategyId;
        Bookmaker = bookmaker;
        Balance = balance;
        _initial = active;
        _isActive = active;
        _toggle = toggle;
    }

    public long StrategyId { get; }

    public string Bookmaker { get; }

    public string Balance { get; }

    [ObservableProperty]
    private bool _isActive;

    partial void OnIsActiveChanged(bool value)
    {
        if (value != _initial)
        {
            _toggle(this, value);
        }
    }
}
