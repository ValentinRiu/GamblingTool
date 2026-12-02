namespace GamblingTool.Core.Configuration;

/// <summary>
/// Where GamblingTool keeps its files: %AppData%/GamblingTool by default.
/// The GAMBLINGTOOL_HOME environment variable overrides it (handy for development).
/// </summary>
public sealed record AppPaths(string DataDirectory)
{
    public const string HomeVariable = "GAMBLINGTOOL_HOME";

    public string DatabasePath => Path.Combine(DataDirectory, "gamblingtool.db");

    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    public static AppPaths Default()
    {
        var overridden = Environment.GetEnvironmentVariable(HomeVariable);
        return new AppPaths(!string.IsNullOrWhiteSpace(overridden)
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GamblingTool"));
    }
}
