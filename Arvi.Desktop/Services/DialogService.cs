using System.Windows;
using Arvi.Desktop.Views;

namespace Arvi.Desktop.Services;

public interface IChatDialogs
{
    string? RequestTitle(string currentTitle);
    bool ConfirmDelete(string title);
}

public sealed class DialogService : IChatDialogs
{
    public string? RequestTitle(string currentTitle)
    {
        var dialog = new RenameConversationDialog(currentTitle)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        return dialog.ShowDialog() == true ? dialog.TitleText : null;
    }

    public bool ConfirmDelete(string title) =>
        MessageBox.Show(System.Windows.Application.Current.MainWindow,
                        $"Delete “{title}” and its messages?", "Delete conversation",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
        == MessageBoxResult.Yes;
}
