using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>One line of the upcoming events list, formatted for display (Paris time, French labels).</summary>
public sealed class EventRowViewModel
{
    public EventRowViewModel(UpcomingEvent e, DateTimeOffset now, Action<EventRowViewModel, OddsCellViewModel> onSelect,
        bool accountCanBet = true)
    {
        Event = e;
        KickOff = ParisTime.ToParis(e.CommenceTime).ToString("ddd dd/MM HH:mm", Formats.French);
        Sport = e.SportExcluded ? $"{e.SportTitle} · exclu des paris (résultats non fournis)" : e.SportTitle;
        IsSportExcluded = e.SportExcluded;
        Match = Formats.Match(e.HomeTeam, e.AwayTeam, e.EventId);
        Odds = e.Odds.Select(o => new OddsCellViewModel(o, cell => onSelect(this, cell), accountCanBet && !e.SportExcluded)).ToList();
        OddsAge = e.OddsCapturedAt is { } captured ? Formats.OddsAge(captured, now) : "";
    }

    public UpcomingEvent Event { get; }

    public string KickOff { get; }

    public string Sport { get; }

    public bool IsSportExcluded { get; }

    public string Match { get; }

    public IReadOnlyList<OddsCellViewModel> Odds { get; }

    public string OddsAge { get; }
}

/// <summary>A clickable odds button; clicking it puts the outcome in the bet slip.</summary>
public sealed partial class OddsCellViewModel : ObservableObject
{
    private readonly Action<OddsCellViewModel> _onSelect;

    public OddsCellViewModel(OutcomeOdds odds, Action<OddsCellViewModel> onSelect, bool canBet = true)
    {
        CanBet = canBet;
        Odds = odds;
        _onSelect = onSelect;
        Label = Formats.OutcomeLabel(odds.Kind, odds.Outcome);
        Price = Formats.Odds(odds.Price);
    }

    public OutcomeOdds Odds { get; }

    public string Label { get; }

    public string Price { get; }

    /// <summary>False on an excluded sport: the odds are shown but cannot be picked.</summary>
    public bool CanBet { get; }

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand(CanExecute = nameof(CanBet))]
    private void Select() => _onSelect(this);
}

/// <summary>French display helpers shared by the view models.</summary>
public static class Formats
{
    public static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public static string Euros(decimal amount) => amount.ToString("#,##0.00", French) + " €";

    public static string Odds(decimal price) => price.ToString("0.00", French);

    public static string Match(string? home, string? away, string fallback) =>
        home is not null && away is not null ? $"{home} – {away}" : fallback;

    public static string OutcomeLabel(OutcomeKind kind, string outcome) => kind switch
    {
        OutcomeKind.Home => "1",
        OutcomeKind.Draw => "N",
        OutcomeKind.Away => "2",
        _ => outcome,
    };

    /// <summary>Readable outcome: "1 · PSG", "N · Match nul", "2 · Lyon".</summary>
    public static string OutcomeDescription(OutcomeKind kind, string outcome) => kind switch
    {
        OutcomeKind.Draw => "N · Match nul",
        OutcomeKind.Other => outcome,
        _ => $"{OutcomeLabel(kind, outcome)} · {outcome}",
    };

    public static string ParisDateTime(DateTimeOffset time) =>
        ParisTime.ToParis(time).ToString("ddd dd/MM HH:mm", French);

    public static string OddsAge(DateTimeOffset captured, DateTimeOffset now)
    {
        var c = ParisTime.ToParis(captured);
        return c.Date == ParisTime.ToParis(now).Date
            ? $"cote de {c:HH:mm}"
            : $"cote du {c.ToString("dd/MM HH:mm", French)}";
    }
}
