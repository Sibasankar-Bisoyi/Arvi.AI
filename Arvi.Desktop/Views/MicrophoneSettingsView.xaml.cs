using System.Windows;
using System.Windows.Controls;
using Arvi.Desktop.ViewModels;

namespace Arvi.Desktop.Views;

public partial class MicrophoneSettingsView : UserControl
{
    private MicrophoneSettingsViewModel? _active;
    private Window? _window;

    public MicrophoneSettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is not null) _window.StateChanged += WindowStateChanged;
            UpdateActiveView();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null) _window.StateChanged -= WindowStateChanged;
            _window = null;
            UpdateActiveView();
        };
        IsVisibleChanged += (_, _) => UpdateActiveView();
        DataContextChanged += (_, _) => UpdateActiveView();
    }

    private void WindowStateChanged(object? sender, EventArgs args)
    {
        if (_window?.WindowState == WindowState.Minimized && _active is { } active)
            _ = active.ClearAudioDiagnosticsAsync();
    }

    private void UpdateActiveView()
    {
        var next = IsLoaded && IsVisible ? DataContext as MicrophoneSettingsViewModel : null;
        if (ReferenceEquals(next, _active)) return;
        if (_active is { } previous) _ = previous.DeactivateAsync();
        _active = next;
        next?.Activate();
    }
}
