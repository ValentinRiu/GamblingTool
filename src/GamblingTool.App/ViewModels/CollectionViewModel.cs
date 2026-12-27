using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>The "Collecte" tab: which sports the collector spends credits on, and the day's budget.</summary>
public sealed partial class CollectionViewModel(GamblingToolApp core) : ObservableObject
{
    private SportCollectionMode _mode;

    public ObservableCollection<CollectionSportRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private string _summary = "";

    [ObservableProperty]
    private string _budget = "";

    public bool IsAll
    {
        get => _mode == SportCollectionMode.All;
        set => SetMode(value, SportCollectionMode.All);
    }

    public bool IsTwoWayOnly
    {
        get => _mode == SportCollectionMode.TwoWayOnly;
        set => SetMode(value, SportCollectionMode.TwoWayOnly);
    }

    public bool IsSelected
    {
        get => _mode == SportCollectionMode.Selected;
        set => SetMode(value, SportCollectionMode.Selected);
    }

    public bool HasNoSports => Rows.Count == 0;

    private void SetMode(bool chosen, SportCollectionMode mode)
    {
        if (!chosen || _mode == mode)
        {
            return;
        }
        core.SetSportCollectionMode(mode);
        Load();
    }

    /// <summary>Checks every sport without draw (and only them).</summary>
    [RelayCommand]
    private void SelectTwoWay()
    {
        var collection = core.GetSportCollection();
        core.SetSportsSelected(collection.Sports.Where(s => !s.IsTwoWay).Select(s => s.Key).ToList(), false);
        core.SetSportsSelected(collection.Sports.Where(s => s.IsTwoWay).Select(s => s.Key).ToList(), true);
        Load();
    }

    [RelayCommand]
    private void SelectNone()
    {
        core.SetSportsSelected(core.GetSportCollection().Sports.Select(s => s.Key).ToList(), false);
        Load();
    }

    public void Load()
    {
        var collection = core.GetSportCollection();
        _mode = collection.Mode;
        OnPropertyChanged(nameof(IsAll));
        OnPropertyChanged(nameof(IsTwoWayOnly));
        OnPropertyChanged(nameof(IsSelected));

        Rows.Clear();
        foreach (var sport in collection.Sports)
        {
            Rows.Add(new CollectionSportRowViewModel(sport, collection.IsCollected(sport), IsSelected, Select));
        }
        OnPropertyChanged(nameof(HasNoSports));

        var collected = collection.Sports.Where(s => s.Active && collection.IsCollected(s)).ToList();
        Summary = $"{collected.Count} sport(s) actif(s) collecté(s) sur {collection.Sports.Count(s => s.Active)}, " +
            $"{collected.Sum(s => s.UpcomingEvents)} match(s) à venir enregistré(s)." +
            (collection.Sports.Count(s => s.NoResults) is > 0 and var noResults
                ? $" {noResults} sport(s) exclu(s) faute de résultats dans l'API : jamais collectés, retentés une fois par semaine."
                : "");

        var usage = core.GetCreditUsage();
        Budget = usage.DayBudget is { } day
            ? $"Budget du jour : {day} crédit(s), dont {usage.UsedToday} dépensé(s). Les cotes du matin coûtent 1 crédit " +
              $"par sport et peuvent en prendre au plus {core.GetMorningOddsBudget()} ; le reste est gardé pour les " +
              "scores (2 crédits par sport, pour régler les paris) et les clôtures. Part réglable dans settings.json " +
              "(MorningOddsBudgetPercent). Un sport décoché ne coûte plus rien dès la passe suivante."
            : "Pas de plafond de crédits : tous les sports collectés sont capturés.";
    }

    private void Select(string sportKey, bool selected)
    {
        core.SetSportsSelected([sportKey], selected);
        Load();
    }
}

/// <summary>One sport of the "Collecte" tab.</summary>
public sealed class CollectionSportRowViewModel(CollectionSport sport, bool collected, bool canEdit,
    Action<string, bool> select)
{
    public string Title => sport.Title;

    public string Group => sport.Group;

    public string Outcomes => (sport.IsTwoWay ? "2 issues" : "3 issues (nul)") +
        (sport.OutcomesObserved ? "" : " · supposé");

    public bool IsTwoWay => sport.IsTwoWay;

    public int UpcomingEvents => sport.UpcomingEvents;

    public string State => sport.NoResults ? "exclu : pas de résultats"
        : !sport.Active ? "hors saison" : collected ? "collecté" : "ignoré";

    public bool IsCollected => collected && sport.Active;

    /// <summary>Checkboxes only change anything in the "Ma sélection" mode.</summary>
    public bool CanEdit => canEdit && !sport.NoResults;

    public bool Selected
    {
        get => sport.Selected;
        set
        {
            if (value != sport.Selected)
            {
                select(sport.Key, value);
            }
        }
    }
}
