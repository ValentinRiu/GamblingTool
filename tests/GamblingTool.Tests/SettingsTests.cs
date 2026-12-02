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
            Assert.Null(AppSettings.Load(paths.SettingsPath).ApiKey);

            new AppSettings { ApiKey = "abc" }.Save(paths.SettingsPath);

            Assert.Equal("abc", AppSettings.Load(paths.SettingsPath).ApiKey);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
