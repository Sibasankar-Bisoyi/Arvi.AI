using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Application.Services;
using Arvi.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public enum SettingsCategory { General, Appearance, Chat, Runtime, Privacy, About }
public sealed record SettingsCategoryOption(SettingsCategory Category, string Label);

public sealed partial class SettingsViewModel : BaseViewModel
{
    private readonly ISettingsService _settings;
    private readonly SettingsValidator _validator;
    private readonly IThemeService _theme;
    private readonly ISettingsDialogs _dialogs;
    private readonly IDataFolderService _folder;
    private readonly SettingsSaveCoordinator? _saveCoordinator;
    private readonly IStartupService? _startup;
    private AppSettings _editorBase;
    private bool _loading;
    private bool _themeAvailable = true;
    private bool _confirmingLeave;

    public SettingsViewModel(ISettingsService settings, SettingsValidator validator, IThemeService theme,
                             ISettingsDialogs dialogs, IDataFolderService folder, IApplicationPaths paths,
                             SettingsSaveCoordinator? saveCoordinator = null, IStartupService? startup = null)
    {
        _settings = settings;
        _validator = validator;
        _theme = theme;
        _dialogs = dialogs;
        _folder = folder;
        _saveCoordinator = saveCoordinator;
        _startup = startup;
        _editorBase = settings.Current.Settings;
        DataPath = paths.DataDirectory;
        LoadEditor(_editorBase);
    }

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = Array.AsReadOnly(Enum.GetValues<AppTheme>());
    public IReadOnlyList<SettingsCategoryOption> Categories { get; } =
    [
        new(SettingsCategory.General, "General"),
        new(SettingsCategory.Appearance, "Appearance"),
        new(SettingsCategory.Chat, "Chat"),
        new(SettingsCategory.Runtime, "AI Runtime"),
        new(SettingsCategory.Privacy, "Privacy"),
        new(SettingsCategory.About, "About")
    ];
    public string DataPath { get; }
    public string ApplicationName => AppInfo.Name;
    public string ApplicationVersion => AppInfo.Version;
    public string ApplicationDescription => AppInfo.Description;
    public string DevelopmentStage => AppInfo.Stage;
    public string? StartupStatus => _startup?.Status;

    [ObservableProperty]
    private bool _launchAtStartup;

    [ObservableProperty]
    private bool _minimizeToTray;

    [ObservableProperty]
    private bool _closeToTray;

    [ObservableProperty]
    private SettingsCategory _selectedCategory;

    [ObservableProperty]
    private AppTheme _selectedTheme;

    [ObservableProperty]
    private bool _enterToSend;

    [ObservableProperty]
    private bool _showTimestamps;

    [ObservableProperty]
    private bool _autoScroll;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _isSaving;

    public bool CanEdit => !IsSaving;
    public bool HasUnsavedChanges => Candidate != _settings.Current.Settings;
    public bool PersistenceAvailable => _settings.Current.Status is SettingsStorageStatus.Ready or SettingsStorageStatus.Recovered;
    public string? PersistenceNotice => _settings.Current.Notice;
    public string? StorageNotice => PersistenceNotice == StatusMessage ? null : PersistenceNotice;
    public string? ValidationError => _validator.Validate(Candidate)
        ?? (_themeAvailable ? null : "This theme could not be loaded. Select another theme and retry.");

    private AppSettings Candidate => _editorBase with
    {
        General = new GeneralSettings(LaunchAtStartup, MinimizeToTray, CloseToTray),
        Appearance = new AppearanceSettings(SelectedTheme),
        Chat = new ChatSettings(EnterToSend, ShowTimestamps, AutoScroll)
    };

    partial void OnSelectedThemeChanged(AppTheme value)
    {
        if (_loading)
            return;

        _themeAvailable = Enum.IsDefined(value) && _theme.TryApply(value);
        EditorChanged();
    }

    partial void OnLaunchAtStartupChanged(bool value) => EditorChanged();
    partial void OnMinimizeToTrayChanged(bool value) => EditorChanged();
    partial void OnCloseToTrayChanged(bool value) => EditorChanged();
    partial void OnEnterToSendChanged(bool value) => EditorChanged();
    partial void OnShowTimestampsChanged(bool value) => EditorChanged();
    partial void OnAutoScrollChanged(bool value) => EditorChanged();
    partial void OnStatusMessageChanged(string? value) => OnPropertyChanged(nameof(StorageNotice));

    partial void OnIsSavingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEdit));
        UpdateCommands();
    }

    [RelayCommand]
    private void SelectCategory(SettingsCategory category) => SelectedCategory = category;

    private bool CanSave => HasUnsavedChanges && !IsSaving && ValidationError is null
        && _settings.Current.Status != SettingsStorageStatus.UnsupportedVersion;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveSettingsAsync() => await SaveCoreAsync();

    private async Task<bool> SaveCoreAsync()
    {
        if (!CanSave)
            return false;

        IsSaving = true;
        try
        {
            if (_saveCoordinator is { } coordinator)
                await coordinator.SaveAsync(Candidate);
            else
                await _settings.SaveAsync(Candidate);
            StatusMessage = "Settings saved.";
            return true;
        }
        catch (SettingsPersistenceException exception)
        {
            StatusMessage = exception.Message;
            return false;
        }
        finally
        {
            IsSaving = false;
            RefreshEditorState();
        }
    }

    private bool CanCancel => HasUnsavedChanges && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelChanges()
    {
        LoadEditor(_settings.Current.Settings);
        StatusMessage = null;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void ResetToDefaults()
    {
        if (!_dialogs.ConfirmReset())
            return;

        LoadEditor(_settings.CreateDefaultSettings());
        StatusMessage = HasUnsavedChanges ? "Defaults are ready to review. Save Changes to apply them." : "Defaults are already active.";
    }

    [RelayCommand]
    private void OpenDataFolder() =>
        StatusMessage = _folder.TryOpen() ? null : "The data folder couldn’t be opened. Check its location and permissions.";

    public async Task<bool> TryLeaveAsync()
    {
        if (IsSaving || _confirmingLeave)
            return false;

        if (!HasUnsavedChanges)
            return true;

        _confirmingLeave = true;
        try
        {
            switch (_dialogs.ConfirmLeave())
            {
                case LeaveSettingsChoice.Save:
                    if (!CanSave)
                    {
                        StatusMessage = PersistenceNotice ?? ValidationError ?? "Settings cannot be saved right now.";
                        return false;
                    }

                    return await SaveCoreAsync() && !HasUnsavedChanges;

                case LeaveSettingsChoice.Discard:
                    CancelChanges();
                    return true;

                default:
                    return false;
            }
        }
        finally
        {
            _confirmingLeave = false;
        }
    }

    private void LoadEditor(AppSettings settings)
    {
        _loading = true;
        _editorBase = settings;
        LaunchAtStartup = settings.General.LaunchAtStartup;
        MinimizeToTray = settings.General.MinimizeToTray;
        CloseToTray = settings.General.CloseToTray;
        SelectedTheme = settings.Appearance.Theme;
        EnterToSend = settings.Chat.EnterToSend;
        ShowTimestamps = settings.Chat.ShowTimestamps;
        AutoScroll = settings.Chat.AutoScroll;
        _loading = false;

        _themeAvailable = _theme.TryApply(SelectedTheme);
        OnPropertyChanged(nameof(LaunchAtStartup));
        OnPropertyChanged(nameof(MinimizeToTray));
        RefreshEditorState();
    }

    private void EditorChanged()
    {
        if (_loading)
            return;

        StatusMessage = null;
        RefreshEditorState();
    }

    private void RefreshEditorState()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(PersistenceAvailable));
        OnPropertyChanged(nameof(PersistenceNotice));
        OnPropertyChanged(nameof(StartupStatus));
        OnPropertyChanged(nameof(StorageNotice));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        SaveSettingsCommand.NotifyCanExecuteChanged();
        CancelChangesCommand.NotifyCanExecuteChanged();
        ResetToDefaultsCommand.NotifyCanExecuteChanged();
    }
}
