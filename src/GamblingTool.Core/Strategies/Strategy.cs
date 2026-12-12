using System.Globalization;
using System.Text.Json;

namespace GamblingTool.Core.Strategies;

/// <summary>
/// An automatic betting strategy. It is called once per morning capture, right after it, and proposes the bets to
/// place, singles or accumulators. It only reads what it is given; the proposals go through the same validation as
/// manual bets. Implementations need a public parameterless constructor and must not keep state between calls.
/// </summary>
public interface IStrategy
{
    IReadOnlyList<BetProposal> Decide(StrategyContext context);
}

/// <summary>
/// A strategy that describes itself and its parameters, so the interface can show a form for them. Optional: a
/// strategy without it can still be used, with no parameter fields.
/// </summary>
public interface IDescribedStrategy : IStrategy
{
    /// <summary>What the strategy does, in a sentence or two (shown in the strategy editor).</summary>
    string Description { get; }

    IReadOnlyList<StrategyParameterInfo> ParameterInfos { get; }

    /// <summary>
    /// Checks the parameters together (e.g. a minimum below its maximum), once each one has the right kind. Returns
    /// the refusal message, or null when they are valid.
    /// </summary>
    string? Validate(StrategyParameters parameters) => null;
}

public enum StrategyParameterKind
{
    Number,
    Text,

    /// <summary>Yes or no (true / false in the parameters).</summary>
    Boolean,

    /// <summary>One value among <see cref="StrategyParameterInfo.Choices"/> (stored as its text value).</summary>
    Choice,
}

/// <summary>One possible value of a <see cref="StrategyParameterKind.Choice"/> parameter and its label.</summary>
public sealed record StrategyChoice(string Value, string Label);

/// <summary>One parameter a strategy reads: its key in the parameters, a label and whether it is required.</summary>
public sealed record StrategyParameterInfo(
    string Name,
    string Label,
    StrategyParameterKind Kind,
    bool Required,
    string? Help = null,
    IReadOnlyList<StrategyChoice>? Choices = null);

/// <summary>A strategy class of the catalog, as the editor shows it.</summary>
public sealed record StrategyClassInfo(string Name, string Description, IReadOnlyList<StrategyParameterInfo> Parameters);

/// <summary>
/// What a strategy decides on: the upcoming events with the odds of every bookmaker from the latest capture, its
/// instance parameters and the state of its account.
/// </summary>
public sealed record StrategyContext(
    DateTimeOffset Now,
    IReadOnlyList<MarketEvent> Events,
    StrategyParameters Parameters,
    StrategyAccountState Account);

/// <summary>An upcoming event with the odds of every bookmaker in its latest capture.</summary>
public sealed record MarketEvent(
    string EventId,
    string SportKey,
    string SportTitle,
    string? HomeTeam,
    string? AwayTeam,
    DateTimeOffset CommenceTime,
    IReadOnlyDictionary<string, IReadOnlyList<OutcomeOdds>> OddsByBookmaker)
{
    /// <summary>The h2h odds of one bookmaker (home, draw, away order), empty if it does not price the event.</summary>
    public IReadOnlyList<OutcomeOdds> OddsAt(string bookmaker) =>
        OddsByBookmaker.TryGetValue(bookmaker, out var odds) ? odds : [];

    /// <summary>
    /// The bookmaker's margin on the match: sum of 1/odds − 1 (0.06 for 6 %). Null if it does not price at least two
    /// outcomes.
    /// </summary>
    public decimal? Margin(string bookmaker)
    {
        var odds = OddsAt(bookmaker);
        return odds.Count < 2 || odds.Any(o => o.Price <= 0) ? null : odds.Sum(o => 1m / o.Price) - 1m;
    }

    /// <summary>Average odds of an outcome over the bookmakers pricing it, optionally leaving one out; null if none.</summary>
    public decimal? AveragePrice(string outcome, string? excludingBookmaker = null)
    {
        var prices = PricesOf(outcome, excludingBookmaker).ToList();
        return prices.Count == 0 ? null : prices.Average();
    }

    /// <summary>Highest odds of an outcome over the bookmakers, optionally leaving one out; null if none.</summary>
    public decimal? BestPrice(string outcome, string? excludingBookmaker = null)
    {
        var prices = PricesOf(outcome, excludingBookmaker).ToList();
        return prices.Count == 0 ? null : prices.Max();
    }

    private IEnumerable<decimal> PricesOf(string outcome, string? excludingBookmaker) =>
        OddsByBookmaker.Where(b => b.Key != excludingBookmaker)
            .SelectMany(b => b.Value.Where(o => o.Outcome == outcome).Select(o => o.Price));
}

/// <summary>The strategy's account: where it bets, what it has, and the stake its staking mode gives now.</summary>
public sealed record StrategyAccountState(
    long AccountId,
    string Name,
    string Bookmaker,
    int CycleNumber,
    decimal Balance,
    int OpenBetCount,
    decimal StakePerBet);

/// <summary>
/// A bet a strategy wants to place: one selection makes a single, several an accumulator. The stake defaults to
/// the instance's staking mode.
/// </summary>
public sealed record BetProposal(IReadOnlyList<SelectionRequest> Selections, decimal? Stake = null)
{
    public static BetProposal Single(string eventId, string outcome, decimal? stake = null) =>
        new([new SelectionRequest(eventId, outcome)], stake);
}

public enum StakingMode
{
    /// <summary>The same amount, in whole euros, on every bet.</summary>
    Fixed,

    /// <summary>A percentage of the balance, rounded down to the euro, at least 1 €.</summary>
    PercentOfBalance,
}

/// <summary>How much a strategy stakes per bet.</summary>
public sealed record Staking(StakingMode Mode, decimal Value)
{
    public static Staking FixedAmount(decimal euros) => new(StakingMode.Fixed, euros);

    public static Staking Percent(decimal percent) => new(StakingMode.PercentOfBalance, percent);

    /// <summary>The stake for a bet placed with <paramref name="balance"/> available.</summary>
    public decimal StakeFor(decimal balance) => Mode switch
    {
        StakingMode.Fixed => Value,
        _ => Math.Max(Accounts.MinimumStake, decimal.Floor(balance * Value / 100m)),
    };

    public string Describe() => Mode switch
    {
        StakingMode.Fixed => $"{Value.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR"))} € par pari",
        _ => $"{Value.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR"))} % du solde par pari",
    };
}

/// <summary>An instance's parameters, as written in settings.json.</summary>
public sealed class StrategyParameters
{
    private readonly IReadOnlyDictionary<string, JsonElement> _values;

    public StrategyParameters(IReadOnlyDictionary<string, JsonElement>? values = null) =>
        _values = new Dictionary<string, JsonElement>(values ?? new Dictionary<string, JsonElement>(),
            StringComparer.OrdinalIgnoreCase);

    public static StrategyParameters Of(params (string Name, object Value)[] values) =>
        new(values.ToDictionary(v => v.Name, v => JsonSerializer.SerializeToElement(v.Value)));

    public IReadOnlyDictionary<string, JsonElement> Values => _values;

    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>A required number; throws <see cref="StrategyConfigurationException"/> if missing or not a number.</summary>
    public decimal Decimal(string name) =>
        _values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : throw new StrategyConfigurationException($"Paramètre numérique « {name} » manquant ou invalide.");

    public decimal Decimal(string name, decimal fallback) => Has(name) ? Decimal(name) : fallback;

    /// <summary>A yes/no parameter; false when missing.</summary>
    public bool Bool(string name) =>
        _values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.True;

    public string? String(string name, string? fallback = null) =>
        _values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : fallback;

    public string ToJson() =>
        JsonSerializer.Serialize(_values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(v => v.Key, v => v.Value));

    public static StrategyParameters FromJson(string json) =>
        new(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? []);
}

/// <summary>A strategy instance is badly configured (missing parameter, unknown class…).</summary>
public sealed class StrategyConfigurationException(string message) : Exception(message);

/// <summary>
/// A strategy as the user defines it: a name, a strategy class, its parameters and its staking. It bets on the
/// bookmakers it is assigned to, with one account per bookmaker.
/// </summary>
public sealed record StrategyDefinition(
    string Name,
    string Strategy,
    Staking Staking,
    StrategyParameters Parameters);

/// <summary>
/// The strategy classes strategies can use, by name. The default catalog holds every public <see cref="IStrategy"/>
/// of this assembly, named after its class without the "Strategy" suffix (the full class name works too).
/// </summary>
public sealed class StrategyCatalog
{
    private readonly Dictionary<string, Func<IStrategy>> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _canonical = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _names = [];

    public static StrategyCatalog CreateDefault()
    {
        var catalog = new StrategyCatalog();
        foreach (var type in typeof(IStrategy).Assembly.GetTypes()
                     .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } &&
                                 typeof(IStrategy).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
                     .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var name = type.Name.EndsWith("Strategy", StringComparison.Ordinal) && type.Name.Length > "Strategy".Length
                ? type.Name[..^"Strategy".Length]
                : type.Name;
            catalog.Register(name, () => (IStrategy)Activator.CreateInstance(type)!, type.Name);
        }
        return catalog;
    }

    /// <summary>Adds (or replaces) a strategy class under a name, with optional other names that resolve to it.</summary>
    public StrategyCatalog Register(string name, Func<IStrategy> factory, params string[] aliases)
    {
        if (!_canonical.ContainsKey(name))
        {
            _names.Add(name);
        }
        foreach (var key in aliases.Prepend(name))
        {
            _factories[key] = factory;
            _canonical[key] = name;
        }
        return this;
    }

    /// <summary>The names of the strategy classes, without aliases.</summary>
    public IReadOnlyList<string> Names => _names;

    public bool Contains(string name) => _factories.ContainsKey(name);

    /// <summary>The name a class is registered under, for any of its names.</summary>
    public string Resolve(string name) => _canonical.TryGetValue(name, out var canonical) ? canonical : name;

    public IStrategy Create(string name) =>
        _factories.TryGetValue(name, out var factory)
            ? factory()
            : throw new StrategyConfigurationException(
                $"Stratégie inconnue « {name} ». Disponibles : {string.Join(", ", _names.Order())}.");

    /// <summary>Every class with its description and parameters (empty for a class that does not describe itself).</summary>
    public IReadOnlyList<StrategyClassInfo> Describe() =>
        _names.Select(name => Create(name) is IDescribedStrategy described
                ? new StrategyClassInfo(name, described.Description, described.ParameterInfos)
                : new StrategyClassInfo(name, "", []))
            .ToList();
}
