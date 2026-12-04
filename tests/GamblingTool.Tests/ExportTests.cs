using System.Text;
using GamblingTool.Core.Export;
using GamblingTool.Core.Strategies;

namespace GamblingTool.Tests;

/// <summary>
/// CSV exports on the known data set of <see cref="AccountComparisonTests.KnownBetsAsync"/>: bets placed at 07:00Z on
/// 2 December, morning captures at 07:00Z, closing captures at 16:40Z (OM-Lille) and 19:20Z (PSG-Lyon), results
/// OM-Lille 1-1 and PSG-Lyon 2-1; Arsenal-Chelsea never gets a result.
/// </summary>
public sealed class ExportTests
{
    private static string[] Lines(StringWriter writer) =>
        writer.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public async Task The_bets_export_has_one_line_per_selection_with_bet_event_odds_and_result()
    {
        using var t = await AccountComparisonTests.KnownBetsAsync();
        var csv = new StringWriter();

        var count = t.App.ExportBets(csv, ExportPeriod.All);

        var lines = Lines(csv);
        Assert.Equal(5, count);
        Assert.Equal(6, lines.Length);
        Assert.Equal("bet_id,account,account_kind,strategy,bookmaker,cycle,placed_at,stake,selection_count,total_odds," +
            "bet_status,payout,net,settled_at,selection_id,event_id,sport_key,sport_title,home_team,away_team," +
            "commence_time,market,outcome,outcome_kind,price,snapshot_id,snapshot_kind,snapshot_captured_at," +
            "closing_price,closing_line_value,selection_status,void_reason,event_status,home_score,away_score", lines[0]);
        // The strategy's bet, then the accumulator: one line per selection, the bet columns repeated.
        Assert.Equal("1,Tapis · winamax_fr,Strategy,OddsGap,winamax_fr,1,2026-12-02T07:00:00Z,100,1,5.2,Lost,0,-100," +
            "2026-12-02T23:00:00Z,1,ev-l1-psg-lyon,soccer_france_ligue_one,Ligue 1 - France,Paris Saint Germain,Lyon," +
            "2026-12-02T19:45:00Z,h2h,Lyon,2,5.2,1,Morning,2026-12-02T07:00:00Z,5.6,-0.071429,Lost,,Completed,2,1", lines[1]);
        Assert.Equal("4,Manuel,Manual,,winamax_fr,1,2026-12-02T07:00:00Z,4,2,5.1925,Won,20.77,16.77," +
            "2026-12-02T23:00:00Z,4,ev-l1-psg-lyon,soccer_france_ligue_one,Ligue 1 - France,Paris Saint Germain,Lyon," +
            "2026-12-02T19:45:00Z,h2h,Paris Saint Germain,1,1.55,1,Morning,2026-12-02T07:00:00Z,1.5,0.033333,Won,," +
            "Completed,2,1", lines[4]);
        Assert.Equal("4,Manuel,Manual,,winamax_fr,1,2026-12-02T07:00:00Z,4,2,5.1925,Won,20.77,16.77," +
            "2026-12-02T23:00:00Z,5,ev-l1-om-losc,soccer_france_ligue_one,Ligue 1 - France,Marseille,Lille," +
            "2026-12-02T17:00:00Z,h2h,Draw,N,3.35,2,Morning,2026-12-02T07:00:00Z,3.4,-0.014706,Won,,Completed,1,1",
            lines[5]);
    }

    [Fact]
    public async Task The_odds_export_has_one_line_per_capture_bookmaker_and_outcome_with_the_result()
    {
        using var t = await AccountComparisonTests.KnownBetsAsync();
        var csv = new StringWriter();

        var count = t.App.ExportOdds(csv, ExportPeriod.All);

        // Morning: PSG-Lyon at Winamax and Betclic, OM-Lille at Winamax, Arsenal-Chelsea at Betclic (12 prices);
        // closing: OM-Lille and PSG-Lyon at Winamax (6 prices).
        var lines = Lines(csv);
        Assert.Equal(18, count);
        Assert.Equal("snapshot_id,captured_at,snapshot_kind,event_id,sport_key,sport_title,home_team,away_team," +
            "commence_time,bookmaker,bookmaker_updated_at,market,outcome,outcome_kind,price,implied_probability," +
            "event_status,home_score,away_score,outcome_result", lines[0]);
        Assert.Contains("5,2026-12-02T19:20:00Z,Closing,ev-l1-psg-lyon,soccer_france_ligue_one,Ligue 1 - France," +
            "Paris Saint Germain,Lyon,2026-12-02T19:45:00Z,winamax_fr,2026-12-02T11:59:02Z,h2h,Paris Saint Germain,1,1.5," +
            "0.666667,Completed,2,1,won", lines);
        Assert.Contains("2,2026-12-02T07:00:00Z,Morning,ev-l1-om-losc,soccer_france_ligue_one,Ligue 1 - France," +
            "Marseille,Lille,2026-12-02T17:00:00Z,winamax_fr,2026-12-02T06:58:12Z,h2h,Draw,N,3.35,0.298507,Completed," +
            "1,1,won", lines);
        // No result yet: empty scores and result.
        Assert.All(lines.Where(l => l.Contains("ev-epl-ars-che")), l => Assert.EndsWith(",Upcoming,,,", l));
        Assert.Equal(["won", "lost", "lost"], lines.Skip(1).Where(l => l.StartsWith("4,"))
            .Select(l => l.Split(',')[^1]));
    }

    [Fact]
    public async Task Exports_are_filtered_by_period()
    {
        using var t = await AccountComparisonTests.KnownBetsAsync();
        var december2 = new DateOnly(2026, 12, 2);
        int Bets(ExportPeriod period) => t.App.ExportBets(new StringWriter(), period);
        int Odds(ExportPeriod period) => t.App.ExportOdds(new StringWriter(), period);

        Assert.Equal(5, Bets(ExportPeriod.ParisDays(december2, december2)));
        Assert.Equal(0, Bets(ExportPeriod.ParisDays(december2.AddDays(1), null)));
        Assert.Equal(0, Bets(ExportPeriod.ParisDays(null, december2.AddDays(-1))));
        // Captures from 16:00Z: the two closings only.
        Assert.Equal(6, Odds(new ExportPeriod(new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero))));
        Assert.Equal(12, Odds(new ExportPeriod(To: new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero))));
    }

    [Fact]
    public async Task The_excel_format_uses_semicolons_decimal_commas_paris_times_and_a_utf8_bom()
    {
        using var t = await AccountComparisonTests.KnownBetsAsync();
        // A comma in a name is quoted in the standard format, not in the Excel one.
        var strategy = t.App.GetStrategies().Single();
        Assert.True(t.App.SaveStrategy(strategy.Id, new StrategyDefinition("Tapis, tout", strategy.Strategy,
            strategy.Staking, strategy.Parameters)).Accepted);
        var path = Path.Combine(Path.GetDirectoryName(t.DatabasePath)!, "exports", "paris.csv");

        var count = t.App.ExportToFile(path, ExportKind.Bets, ExportPeriod.All, CsvFormat.Excel);

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(5, count);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("bet_id;account;account_kind;", lines[0]);
        Assert.Equal("1;Tapis, tout · winamax_fr;Strategy;OddsGap;winamax_fr;1;2026-12-02 08:00:00;100;1;5,2;Lost;0;-100;" +
            "2026-12-03 00:00:00;1;ev-l1-psg-lyon;soccer_france_ligue_one;Ligue 1 - France;Paris Saint Germain;Lyon;" +
            "2026-12-02 20:45:00;h2h;Lyon;2;5,2;1;Morning;2026-12-02 08:00:00;5,6;-0,071429;Lost;;Completed;2;1", lines[1]);

        var standard = new StringWriter();
        t.App.ExportBets(standard, ExportPeriod.All);
        Assert.StartsWith("1,\"Tapis, tout · winamax_fr\",Strategy,", Lines(standard)[1]);
    }
}
