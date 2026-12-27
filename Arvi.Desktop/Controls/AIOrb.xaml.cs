using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Arvi.Desktop.Controls;

public enum AIOrbState
{
    Idle,
    Listening,
    Thinking,
    Speaking,
    Error,
    Generating,
    Stopping,
    Disabled,
    Waiting,
    Verifying,
    Transcribing
}

public partial class AIOrb : UserControl
{
    public static readonly DependencyProperty StateProperty =
        DependencyProperty.Register(nameof(State), typeof(AIOrbState), typeof(AIOrb),
                                    new PropertyMetadata(AIOrbState.Idle, (owner, _) => ((AIOrb)owner).UpdatePulse()));

    public AIOrbState State
    {
        get => (AIOrbState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private Window? _window;
    private Storyboard Pulse => (Storyboard)Resources["IdlePulse"];
    private bool _animating;

    public AIOrb()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is not null)
                _window.StateChanged += WindowStateChanged;
            UpdatePulse();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null)
                _window.StateChanged -= WindowStateChanged;
            _window = null;
            StopPulse();
        };
        IsVisibleChanged += (_, _) => UpdatePulse();
        IsEnabledChanged += (_, _) => UpdatePulse();
    }

    private void WindowStateChanged(object? sender, EventArgs e) => UpdatePulse();

    private void UpdatePulse()
    {
        if (IsLoaded && IsVisible && IsEnabled && State != AIOrbState.Disabled &&
            _window?.WindowState != WindowState.Minimized)
        {
            if (!_animating)
            {
                Pulse.Begin(this, isControllable: true);
                _animating = true;
            }
        }
        else
            StopPulse();
    }

    private void StopPulse()
    {
        if (!_animating)
            return;

        Pulse.Remove(this);
        _animating = false;
    }
}
