using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Arvi.Desktop.Controls;

public partial class ChatMessageControl : UserControl
{
    public static readonly DependencyProperty CopyCommandProperty =
        DependencyProperty.Register(nameof(CopyCommand), typeof(ICommand), typeof(ChatMessageControl));

    public ICommand? CopyCommand
    {
        get => (ICommand?)GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    public ChatMessageControl() => InitializeComponent();
}
