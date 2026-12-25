using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Arvi.Desktop.Controls;

public partial class ChatInputControl : UserControl
{
    private bool _isComposing;

    public ChatInputControl()
    {
        InitializeComponent();
        TextCompositionManager.AddPreviewTextInputStartHandler(Input, (_, _) => SetComposing(true));
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Input, (_, _) => SetComposing(true));
        TextCompositionManager.AddPreviewTextInputHandler(Input, (_, _) => SetComposing(false));
    }

    private void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || _isComposing)
            return;

        e.Handled = true;

        if (!e.IsRepeat && SendButton.Command is { } command && command.CanExecute(null))
            command.Execute(null);
    }

    private void InputLostFocus(object sender, KeyboardFocusChangedEventArgs e) => SetComposing(false);

    private void SetComposing(bool value)
    {
        _isComposing = value;
        SendButton.IsEnabled = !value;
    }

    private void SendClicked(object sender, RoutedEventArgs e) =>
        Dispatcher.InvokeAsync(() => Input.Focus(), DispatcherPriority.Input);
}
