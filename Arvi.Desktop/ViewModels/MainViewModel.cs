using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public partial class MainViewModel : BaseViewModel
{
    private readonly SettingsViewModel _settings;

    [ObservableProperty]
    private string _title = AppInfo.Name;

    [ObservableProperty]
    private NavigationItem _selectedNavigationItem;

    [ObservableProperty]
    private string? _startupSettingsNotice;

    public IReadOnlyList<NavigationItem> NavigationItems { get; }

    public MainViewModel(DashboardViewModel dashboard, ChatViewModel chat, AgentsViewModel agents,
                         MemoryViewModel memory, DocumentsViewModel documents, SettingsViewModel settings)
    {
        _settings = settings;
        _startupSettingsNotice = settings.PersistenceNotice;
        settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.PersistenceNotice) && StartupSettingsNotice is not null)
                StartupSettingsNotice = settings.PersistenceNotice;
        };
        NavigationItems =
        [
            new("Dashboard", "\uE80F", dashboard),
            new("Chat", "\uE8BD", chat),
            new("Agents", "\uE716", agents),
            new("Memory", "\uE950", memory),
            new("Documents", "\uE8A5", documents),
            new("Settings", "\uE713", settings)
        ];

        _selectedNavigationItem = NavigationItems[0];
        _selectedNavigationItem.IsSelected = true;
    }

    [RelayCommand]
    private async Task NavigateAsync(NavigationItem? item)
    {
        if (item is null || ReferenceEquals(item, SelectedNavigationItem))
            return;

        if (!ReferenceEquals(SelectedNavigationItem.Page, _settings) || await _settings.TryLeaveAsync())
            SelectedNavigationItem = item;
    }

    public bool HasPendingSettings => _settings.HasUnsavedChanges || _settings.IsSaving || _settings.InferenceSettings is { HasDrafts: true } or { Busy: true };
    public Task<bool> ConfirmCloseAsync() => _settings.TryLeaveAsync();

    [RelayCommand]
    private void DismissSettingsNotice() => StartupSettingsNotice = null;

    partial void OnSelectedNavigationItemChanged(NavigationItem? oldValue, NavigationItem newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;

        newValue.IsSelected = true;
    }
}

public sealed partial class NavigationItem(string label, string icon, BaseViewModel page) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public string Label { get; } = label;
    public string Icon { get; } = icon;
    public BaseViewModel Page { get; } = page;
}
