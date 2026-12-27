namespace GamblingTool.Core;

/// <summary>Which sports the collector spends credits on (morning odds and closings).</summary>
public enum SportCollectionMode
{
    /// <summary>Every active sport with events.</summary>
    All,

    /// <summary>Only the sports without draw: a match ends in a win or a loss (two odds).</summary>
    TwoWayOnly,

    /// <summary>Only the sports the user checked.</summary>
    Selected,
}

/// <summary>A sport as the collection settings see it.</summary>
/// <param name="HasDraw">
/// Whether the captured odds of this sport include a draw: true as soon as one does, false when odds were captured
/// and none had a draw, null when no odds were ever captured (then <see cref="IsTwoWay"/> is a guess).
/// </param>
/// <param name="Selected">Checked by the user, for <see cref="SportCollectionMode.Selected"/>.</param>
/// <param name="UpcomingEvents">Events of the sport that have not kicked off, among those stored.</param>
/// <param name="NoResults">
/// The Odds API gives no results for it: its latest finished events all went without a score (see
/// <see cref="SportCoverage.IsExcluded"/>). Its bets could never be settled, so it is not collected; it is tried again
/// once its latest event is a week old.
/// </param>
public sealed record CollectionSport(
    string Key,
    string Group,
    string Title,
    bool Active,
    bool? HasDraw,
    bool Selected,
    int UpcomingEvents,
    bool NoResults = false)
{
    /// <summary>A match of this sport ends in a win or a loss: no draw odds.</summary>
    public bool IsTwoWay => HasDraw is { } hasDraw ? !hasDraw : SportCollection.GuessTwoWay(Group, Key);

    /// <summary>Whether <see cref="IsTwoWay"/> comes from captured odds rather than from the sport's group.</summary>
    public bool OutcomesObserved => HasDraw is not null;
}

/// <summary>The collection settings: the mode and every known sport.</summary>
public sealed record SportCollection(SportCollectionMode Mode, IReadOnlyList<CollectionSport> Sports)
{
    /// <summary>
    /// Groups of The Odds API whose head-to-head market has no draw (overtime, tie-breaks…). Ice hockey only in the
    /// NHL: European leagues are priced in three ways.
    /// </summary>
    private static readonly HashSet<string> TwoWayGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        "Basketball", "Tennis", "American Football", "Baseball", "Mixed Martial Arts",
    };

    /// <summary>Whether the collector spends credits on this sport.</summary>
    public bool IsCollected(CollectionSport sport) => IsCollected(Mode, sport);

    public static bool IsCollected(SportCollectionMode mode, CollectionSport sport) => !sport.NoResults && mode switch
    {
        SportCollectionMode.TwoWayOnly => sport.IsTwoWay,
        SportCollectionMode.Selected => sport.Selected,
        _ => true,
    };

    /// <summary>The keys of the sports the collector spends credits on.</summary>
    public IReadOnlySet<string> CollectedKeys => Sports.Where(IsCollected).Select(s => s.Key).ToHashSet();

    /// <summary>Before any odds are captured: whether a sport is known to have no draw, from its group.</summary>
    public static bool GuessTwoWay(string group, string key) =>
        TwoWayGroups.Contains(group) || key == "icehockey_nhl";
}
