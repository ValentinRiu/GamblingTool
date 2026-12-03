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

    public string? String(string name, string? fallback = null) =>
        _values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : fallback;

    public string ToJson() => JsonSerializer.Serialize(_values);
}

/// <summary>A strategy instance is badly configured (missing parameter, unknown class…).</summary>
public sealed class StrategyConfigurationException(string message) : Exception(message);

/// <summary>One configured instance: a strategy class, its parameters, its bookmaker and staking. One account each.</summary>
public sealed record StrategyInstance(
    string Name,
    string Strategy,
    string Bookmaker,
    Staking Staking,
    StrategyParameters Parameters);

/// <summary>
/// The strategy classes instances can use, by name. The default catalog holds every public <see cref="IStrategy"/>
/// of this assembly, registered under its class name with and without the "Strategy" suffix.
/// </summary>
public sealed class StrategyCatalog
{
    private readonly Dictionary<string, Func<IStrategy>> _factories = new(StringComparer.OrdinalIgnoreCase);

    public static StrategyCatalog CreateDefault()
    {
        var catalog = new StrategyCatalog();
        foreach (var type in typeof(IStrategy).Assembly.GetTypes()
                     .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } &&
                                 typeof(IStrategy).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null))
        {
            catalog.Register(type.Name, () => (IStrategy)Activator.CreateInstance(type)!);
            if (type.Name.EndsWith("Strategy", StringComparison.Ordinal) && type.Name.Length > "Strategy".Length)
            {
                catalog.Register(type.Name[..^"Strategy".Length], () => (IStrategy)Activator.CreateInstance(type)!);
            }
        }
        return catalog;
    }

    public StrategyCatalog Register(string name, Func<IStrategy> factory)
    {
        _factories[name] = factory;
        return this;
    }

    public IReadOnlyCollection<string> Names => _factories.Keys;

    public IStrategy Create(string name) =>
        _factories.TryGetValue(name, out var factory)
            ? factory()
            : throw new StrategyConfigurationException(
                $"Stratégie inconnue « {name} ». Disponibles : {string.Join(", ", _factories.Keys.Order())}.");
}
