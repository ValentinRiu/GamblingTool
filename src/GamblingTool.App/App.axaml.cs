using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using GamblingTool.App.ViewModels;
using GamblingTool.App.Views;
using GamblingTool.Core;
using GamblingTool.Core.Configuration;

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
                ClosingOddsEnabled = settings.ClosingOddsEnabled,
                SportExclusionThreshold = settings.SportExclusionThreshold,
                ManualBookmaker = settings.ManualBookmaker,
                Strategies = settings.ToStrategyInstances(),
            });

            var viewModel = new MainWindowViewModel(core);
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
            desktop.Exit += (_, _) => core.Dispose();
            viewModel.Refresh();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
