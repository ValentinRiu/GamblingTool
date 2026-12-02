using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

public sealed partial class MainWindowViewModel(GamblingToolApp core) : ObservableObject
{
    private static readonly SportFilter AllSports = new(null, "Tous les sports");

    public string Bookmaker { get; } = Bookmakers.WinamaxFr;

    public ObservableCollection<SportFilter> Sports { get; } = [AllSports];

    public ObservableCollection<EventRowViewModel> Events { get; } = [];

    [ObservableProperty]
    private SportFilter? _selectedSport = AllSports;

    [ObservableProperty]
    private string _status = "";

    partial void OnSelectedSportChanged(SportFilter? value) => LoadEvents();

    [RelayCommand]
    public void Refresh()
    {
        var selectedKey = SelectedSport?.Key;
        Sports.Clear();
        Sports.Add(AllSports);
        foreach (var sport in core.GetSportsWithUpcomingEvents(Bookmaker))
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

    private void LoadEvents()
    {
        var events = core.GetUpcomingEvents(new UpcomingEventsQuery
        {
            Bookmaker = Bookmaker,
            SportKey = SelectedSport?.Key,
        });

        Events.Clear();
        foreach (var e in events)
        {
            Events.Add(new EventRowViewModel(e, DateTimeOffset.Now));
        }

        Status = events.Count == 0
            ? "Aucun événement à venir. Lancez le collecteur pour capturer les cotes du jour."
            : $"{events.Count} événement(s) à venir — cotes Winamax";
    }
}

public sealed record SportFilter(string? Key, string Label)
{
    public override string ToString() => Label;
}
