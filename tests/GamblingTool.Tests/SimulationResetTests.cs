using GamblingTool.Core;
using GamblingTool.Core.Strategies;
using GamblingTool.Tests.Support;

namespace GamblingTool.Tests;

/// <summary>
/// Starting the simulation over: strategies, accounts and bets go, the collected odds stay, and the starter
/// strategies (odds bands, with and without the value filter) are installed on the manual account's bookmaker.
/// </summary>
public sealed class SimulationResetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reset_clears_the_simulation_keeps_the_odds_and_installs_the_starter_strategies()
    {
        var old = new StrategyDefinition("Outsiders", "OddsGap", Staking.FixedAmount(5),
            StrategyParameters.Of(("MinOdds", 3), ("MinGap", 0.5m)));
        using var t = new TestApp(strategies: [new TestStrategy(old, "winamax_fr")]);
        await t.App.RunCollectorPassAsync(Ct);
        var manual = t.App.GetManualAccount();
        Assert.True(t.App.PlaceBet(PlaceBetRequest.Single(manual.Id, 10, "ev-l1-psg-lyon", "Paris Saint Germain")).Accepted);

        var result = t.App.ResetSimulation();

        Assert.True(result.Done);
        Assert.Equal(
            [
                "Favoris moyens (tous matchs)", "Outsiders légers (2 issues)", "Outsiders légers (tous matchs)",
                "Gros outsiders", "Favori extérieur", "Outsider extérieur", "Favori serré", "Combiné 2 favoris",
                "Combiné 2 favoris extérieurs",
            ],
            result.InstalledStrategies);
        Assert.Equal(result.InstalledStrategies.Order(), t.App.GetStrategies(includeArchived: true)
            .Select(s => s.DisplayName).Order());
        var accounts = t.App.GetAccounts();
        Assert.Equal(19, accounts.Count);
        Assert.All(accounts, a => Assert.Equal(100m, a.Balance));
        Assert.Equal(9, accounts.Count(a => a.Bookmaker == "unibet_fr"));
        Assert.All(accounts, a => Assert.Empty(t.App.GetBets(a.Id)));
        Assert.NotEmpty(t.App.GetUpcomingEvents());

        // The new strategies decide on the morning capture already there, without spending credits.
        t.Clock.Advance(TimeSpan.FromMinutes(30));
        var pass = await t.App.RunCollectorPassAsync(Ct);
        Assert.Equal(0, pass.CreditsSpent);
        string[] Picks(string name) => t.App.GetBets(accounts.Single(a => a.Name == $"{name} · winamax_fr").Id)
            .Select(b => b.Selections[0].Outcome).Order().ToArray();
        // Winamax: PSG-Lyon 1.55 / 4.30 / 5.20, OM-Lille 2.10 / 3.35 / 3.40.
        Assert.Equal(["Paris Saint Germain"], Picks("Favoris moyens (tous matchs)"));
        Assert.Equal(["Lille", "Lyon"], Picks("Gros outsiders"));
        Assert.Empty(Picks("Favori extérieur")); // PSG plays at home.
        Assert.Empty(Picks("Outsiders légers (2 issues)")); // Football has a draw.
    }

    [Fact]
    public void The_starter_strategies_are_valid()
    {
        using var t = new TestApp();
        foreach (var definition in StarterStrategies.All)
        {
            Assert.True(t.App.SaveStrategy(null, definition).Accepted, definition.Name);
        }
    }
}
