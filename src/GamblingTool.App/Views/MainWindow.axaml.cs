using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GamblingTool.App.ViewModels;

namespace GamblingTool.App.Views;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainWindowViewModel vm && vm.Exports.PickFile is null)
        {
            vm.Exports.PickFile = PickCsvFileAsync;
        }
    }

    private async Task<string?> PickCsvFileAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exporter en CSV",
            SuggestedFileName = suggestedName,
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
        });
        return file?.TryGetLocalPath();
    }
}
