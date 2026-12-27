using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using GamblingTool.App.ViewModels;
using GamblingTool.App.Views;
using GamblingTool.Core;
using GamblingTool.Core.Configuration;
using GamblingTool.Core.Logging;

namespace GamblingTool.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = AppPaths.Default();
            var settings = AppSettings.Load(paths.SettingsPath);
            var core = GamblingToolApp.Create(new GamblingToolOptions
            {
                DatabasePath = paths.DatabasePath,
                ApiKey = settings.ApiKey,
                MonthlyCreditCap = settings.MonthlyCreditCap,
                MorningOddsBudgetPercent = settings.MorningOddsBudgetPercent,
                ClosingOddsEnabled = settings.ClosingOddsEnabled,
                ClosingOddsOnlyForBets = settings.ClosingOddsOnlyForBets,
                SportExclusionThreshold = settings.SportExclusionThreshold,
                ManualBookmaker = settings.ManualBookmaker,
                // Passes run from the interface are logged next to the collector's, in their own files.
                Log = new FileLog(paths.LogsDirectory, "app"),
            });

            var viewModel = new MainWindowViewModel(core, saveApiKey: key => AppSettings.SaveApiKey(paths.SettingsPath, key),
                settingsPath: paths.SettingsPath);
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
            desktop.Exit += (_, _) => core.Dispose();
            viewModel.Refresh();
            if (!core.HasApiKey)
            {
                viewModel.ApiKey.Open(firstRun: true);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
