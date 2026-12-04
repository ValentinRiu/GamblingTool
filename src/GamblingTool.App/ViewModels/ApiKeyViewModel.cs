using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GamblingTool.Core;

namespace GamblingTool.App.ViewModels;

/// <summary>
/// Asks for The Odds API key (at start-up when there is none, or on demand), checks it with a free call and saves
/// it in settings.json.
/// </summary>
public sealed partial class ApiKeyViewModel : ObservableObject
{
    private readonly GamblingToolApp _core;
    private readonly Action<string> _saveKey;
    private readonly Action<string?> _saved;

    /// <param name="core">The application: checks the key, then uses it.</param>
    /// <param name="saveKey">Writes the key into settings.json.</param>
    /// <param name="settingsPath">Shown to the user: where the key is kept.</param>
    /// <param name="saved">Called once the key is saved, with a notice for the user (or null).</param>
    public ApiKeyViewModel(GamblingToolApp core, Action<string> saveKey, string settingsPath, Action<string?> saved)
    {
        _core = core;
        _saveKey = saveKey;
        _saved = saved;
        SettingsPath = settingsPath;
    }

    public string SettingsPath { get; }

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _key = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty]
    private bool _messageIsError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isChecking;

    /// <summary>The key was refused once: saving again keeps it all the same (the API may be wrong).</summary>
    private string? _refusedKey;

    public bool HasMessage => Message.Length > 0;

    /// <summary>Whether the prompt was opened because no key is configured (rather than to change it).</summary>
    [ObservableProperty]
    private bool _isFirstRun;

    public void Open(bool firstRun)
    {
        IsFirstRun = firstRun;
        Key = "";
        Message = "";
        MessageIsError = false;
        _refusedKey = null;
        IsOpen = true;
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    private bool CanSave() => !IsChecking && !string.IsNullOrWhiteSpace(Key);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var key = Key.Trim();
        if (key != _refusedKey)
        {
            IsChecking = true;
            Message = "Vérification de la clé auprès de The Odds API (appel gratuit)…";
            MessageIsError = false;
            ApiKeyCheck check;
            try
            {
                check = await Task.Run(() => _core.CheckApiKeyAsync(key));
            }
            finally
            {
                IsChecking = false;
            }

            if (check.Status == ApiKeyCheckStatus.Rejected)
            {
                _refusedKey = key;
                Message = "The Odds API refuse cette clé. Vérifiez-la (copiée en entier ?), ou cliquez de nouveau " +
                    "sur Enregistrer pour la garder quand même.";
                MessageIsError = true;
                return;
            }

            Store(key, check.Status == ApiKeyCheckStatus.Valid
                ? "Clé The Odds API vérifiée et enregistrée."
                : $"Clé The Odds API enregistrée sans vérification ({check.Detail}).");
        }
        else
        {
            Store(key, "Clé The Odds API enregistrée, bien qu'elle ait été refusée à la vérification.");
        }
    }

    private void Store(string key, string notice)
    {
        try
        {
            _saveKey(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Message = $"Impossible d'écrire {SettingsPath} : {ex.Message}";
            MessageIsError = true;
            return;
        }
        _core.SetApiKey(key);
        Key = "";
        Message = "";
        IsOpen = false;
        _saved(notice);
    }
}
