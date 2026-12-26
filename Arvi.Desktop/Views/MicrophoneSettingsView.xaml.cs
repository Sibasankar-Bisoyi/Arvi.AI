using System.Windows.Controls;
using Arvi.Desktop.ViewModels;

namespace Arvi.Desktop.Views;

public partial class MicrophoneSettingsView : UserControl
{
    private MicrophoneSettingsViewModel? _active;

    public MicrophoneSettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateActiveView();
        Unloaded += (_, _) => UpdateActiveView();
        IsVisibleChanged += (_, _) => UpdateActiveView();
        DataContextChanged += (_, _) => UpdateActiveView();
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
