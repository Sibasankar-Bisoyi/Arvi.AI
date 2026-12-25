using System.Windows;
using System.Windows.Controls;
using Arvi.Domain.Entities;

namespace Arvi.Desktop.Views;

public partial class RenameConversationDialog : Window
{
    public RenameConversationDialog(string title)
    {
        InitializeComponent();
        TitleBox.MaxLength = Conversation.ManualTitleLimit;
        TitleBox.Text = title;
        Loaded += (_, _) =>
        {
            TitleBox.Focus();
            TitleBox.SelectAll();
        };
    }

    public string TitleText => TitleBox.Text.Trim();

    private void TitleChanged(object sender, TextChangedEventArgs e)
    {
        if (SaveButton is not null)
            SaveButton.IsEnabled = Conversation.IsValidTitle(TitleText);
    }

    private void SaveTitle(object sender, RoutedEventArgs e) => DialogResult = true;
}
