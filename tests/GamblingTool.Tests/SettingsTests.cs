using GamblingTool.Core.Configuration;

namespace GamblingTool.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void Settings_round_trip_and_a_missing_file_gives_defaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "gamblingtool-tests", Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(directory);
        try
        {
            var defaults = AppSettings.Load(paths.SettingsPath);
            Assert.Null(defaults.ApiKey);
            Assert.Equal(500, defaults.MonthlyCreditCap);
            Assert.True(defaults.ClosingOddsEnabled);
            Assert.Equal(5, defaults.SportExclusionThreshold);

            new AppSettings { ApiKey = "abc", MonthlyCreditCap = 20_000 }.Save(paths.SettingsPath);

            var loaded = AppSettings.Load(paths.SettingsPath);
            Assert.Equal("abc", loaded.ApiKey);
            Assert.Equal(20_000, loaded.MonthlyCreditCap);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
