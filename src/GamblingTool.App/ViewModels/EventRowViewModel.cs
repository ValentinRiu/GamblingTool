using System.Globalization;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>One line of the upcoming events list, formatted for display (Paris time, French labels).</summary>
public sealed class EventRowViewModel
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public EventRowViewModel(UpcomingEvent e, DateTimeOffset now)
    {
        var kickOff = ParisTime.ToParis(e.CommenceTime);
        KickOff = kickOff.ToString("ddd dd/MM HH:mm", French);
        Sport = e.SportTitle;
        Match = e.HomeTeam is not null && e.AwayTeam is not null ? $"{e.HomeTeam} – {e.AwayTeam}" : e.EventId;
        Odds = e.Odds.Select(o => new OddsCellViewModel(LabelOf(o), o.Price.ToString("0.00", French))).ToList();
        OddsAge = e.OddsCapturedAt is { } captured ? FormatAge(ParisTime.ToParis(captured), ParisTime.ToParis(now)) : "";
    }

    public string KickOff { get; }

    public string Sport { get; }

    public string Match { get; }

    public IReadOnlyList<OddsCellViewModel> Odds { get; }

    public string OddsAge { get; }

    private static string LabelOf(OutcomeOdds o) => o.Kind switch
    {
        OutcomeKind.Home => "1",
        OutcomeKind.Draw => "N",
        OutcomeKind.Away => "2",
        _ => o.Outcome,
    };

    private static string FormatAge(DateTimeOffset captured, DateTimeOffset now) =>
        captured.Date == now.Date
            ? $"cote de {captured:HH:mm}"
            : $"cote du {captured.ToString("dd/MM HH:mm", French)}";
}

public sealed record OddsCellViewModel(string Label, string Price);
