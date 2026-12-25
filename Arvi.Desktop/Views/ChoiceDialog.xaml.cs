using System.Windows;

namespace Arvi.Desktop.Views;

public partial class ChoiceDialog : Window
{
    public ChoiceDialog(string title, string prompt, string primary, string cancel, string? secondary)
    {
        InitializeComponent();
        Title = title;
        Prompt.Text = prompt;
        PrimaryButton.Content = primary;
        CancelButton.Content = cancel;
        SecondaryButton.Content = secondary;
        SecondaryButton.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;
        Loaded += (_, _) => CancelButton.Focus();
    }

    public int Choice { get; private set; }

    private void ChoosePrimary(object sender, RoutedEventArgs e)
    {
        Choice = 1;
        DialogResult = true;
    }

    private void ChooseSecondary(object sender, RoutedEventArgs e)
    {
        Choice = 2;
        DialogResult = true;
    }
}
