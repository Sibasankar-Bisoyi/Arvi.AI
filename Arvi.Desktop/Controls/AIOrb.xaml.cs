using System.Windows;
using System.Windows.Controls;

namespace Arvi.Desktop.Controls;

public enum AIOrbState
{
    Idle,
    Listening,
    Thinking,
    Speaking,
    Error
}

public partial class AIOrb : UserControl
{
    public static readonly DependencyProperty StateProperty =
        DependencyProperty.Register(nameof(State), typeof(AIOrbState), typeof(AIOrb),
                                    new PropertyMetadata(AIOrbState.Idle));

    public AIOrbState State
    {
        get => (AIOrbState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public AIOrb() => InitializeComponent();
}