using Microsoft.Extensions.Logging;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Application.Services;
using Arvi.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public enum SettingsCategory { General, Appearance, Chat, Runtime, Privacy, Diagnostics, DataStorage, About, Microphone }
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
    private readonly ErrorDialogService? _errors;
    private readonly ILogger<SettingsViewModel>? _logger;
    private AppSettings _editorBase;
    private bool _loading;
    private bool _themeAvailable = true;
    private bool _confirmingLeave;

    public SettingsViewModel(ISettingsService settings, SettingsValidator validator, IThemeService theme,
                             ISettingsDialogs dialogs, IDataFolderService folder, IApplicationPaths paths,
                             SettingsSaveCoordinator? saveCoordinator = null, IStartupService? startup = null,
                             DiagnosticsViewModel? diagnostics = null, ErrorDialogService? errors = null,
                             ILogger<SettingsViewModel>? logger = null, DataStorageViewModel? dataStorage = null,
                             InferenceSettingsViewModel? inferenceSettings = null,
                             MicrophoneSettingsViewModel? microphoneSettings = null)
    {
        _settings = settings;
        _validator = validator;
        _theme = theme;
        _dialogs = dialogs;
        _folder = folder;
        _saveCoordinator = saveCoordinator;
        _startup = startup;
        Diagnostics = diagnostics;
        DataStorage = dataStorage;
        InferenceSettings = inferenceSettings;
        MicrophoneSettings = microphoneSettings;
        _errors = errors;
        _logger = logger;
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
        new(SettingsCategory.Runtime, "AI Models"),
        new(SettingsCategory.Microphone, "Microphone"),
        new(SettingsCategory.Privacy, "Privacy"),
        new(SettingsCategory.Diagnostics, "Diagnostics"),
        new(SettingsCategory.DataStorage, "Data & Storage"),
        new(SettingsCategory.About, "About")
    ];
    public InferenceSettingsViewModel? InferenceSettings { get; }
    public MicrophoneSettingsViewModel? MicrophoneSettings { get; }
    public DataStorageViewModel? DataStorage { get; }
    public DiagnosticsViewModel? Diagnostics { get; }
    public IReadOnlyList<ApplicationLogLevel> LoggingLevels { get; } = Enum.GetValues<ApplicationLogLevel>();
    public IEnumerable<int> RetentionChoices => new[] { 7, 14, 30, 60, 90, _editorBase.Logging.RetentionDays }.Distinct().Order();
    public bool RestartRequired => Diagnostics?.RequiresRestart(_settings.Current.Settings.Logging) == true;
    public bool DetailedLogging => LoggingLevel is ApplicationLogLevel.Trace or ApplicationLogLevel.Debug;

    [ObservableProperty] private bool _enableFileLogging;
    [ObservableProperty] private ApplicationLogLevel _loggingLevel;
    [ObservableProperty] private int _retentionDays;

    partial void OnEnableFileLoggingChanged(bool value) => EditorChanged();
    partial void OnLoggingLevelChanged(ApplicationLogLevel value)
    {
        OnPropertyChanged(nameof(DetailedLogging));
        EditorChanged();
    }
    partial void OnRetentionDaysChanged(int value) => EditorChanged();
    partial void OnSelectedCategoryChanged(SettingsCategory value)
    {
        InferenceSettings?.SetActive(value == SettingsCategory.Runtime);
        if (value == SettingsCategory.DataStorage && DataStorage?.RefreshCommand.CanExecute(null) == true)
            DataStorage.RefreshCommand.Execute(null);
        if (value == SettingsCategory.Diagnostics && Diagnostics?.RefreshDiagnosticsCommand.CanExecute(null) == true)
            Diagnostics.RefreshDiagnosticsCommand.Execute(null);
    }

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
        Chat = new ChatSettings(EnterToSend, ShowTimestamps, AutoScroll),
        Logging = _editorBase.Logging with { EnableFileLogging = EnableFileLogging, MinimumLevel = LoggingLevel, RetentionDays = RetentionDays }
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
        var startupChanged = _settings.Current.Settings.General.LaunchAtStartup != LaunchAtStartup;
        try
        {
            if (_saveCoordinator is { } coordinator)
                await coordinator.SaveAsync(Candidate);
            else
                await _settings.SaveAsync(Candidate);

            if (startupChanged)
                _logger?.LogInformation(156, "Startup preference committed {StateCode}", LaunchAtStartup ? 1 : 0);
            StatusMessage = RestartRequired ? "Settings saved. Restart Arvi.AI to apply file logging changes." : "Settings saved.";
            if (SelectedCategory == SettingsCategory.Diagnostics && Diagnostics is { } diagnostics)
                await diagnostics.RefreshDiagnosticsCommand.ExecuteAsync(null);
            return true;
        }
        catch (SettingsPersistenceException exception)
        {
            StatusMessage = exception.Message;
            var reference = Guid.NewGuid();
            _logger?.LogWarning(133, exception, "Settings operation failed {Reference}", reference);
            if (_errors?.Show("Unable to save settings", "Arvi.AI could not save your preferences. Review the settings status for details.", reference) == true)
                SelectedCategory = SettingsCategory.Diagnostics;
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
        EnableFileLogging = settings.Logging.EnableFileLogging;
        LoggingLevel = settings.Logging.MinimumLevel;
        RetentionDays = settings.Logging.RetentionDays;
        _loading = false;

        _themeAvailable = _theme.TryApply(SelectedTheme);
        OnPropertyChanged(nameof(RetentionChoices));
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
        OnPropertyChanged(nameof(RestartRequired));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        SaveSettingsCommand.NotifyCanExecuteChanged();
        CancelChangesCommand.NotifyCanExecuteChanged();
        ResetToDefaultsCommand.NotifyCanExecuteChanged();
    }
}
