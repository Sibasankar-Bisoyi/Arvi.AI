using System.Windows;
using Arvi.Desktop.Services;

namespace Arvi.Desktop.Views;

public partial class ErrorDialog : Window
{
    private readonly bool _fatal;
    private readonly IChatClipboard _clipboard;

    public ErrorDialog(string title, string description, string reference, bool fatal, IChatClipboard clipboard)
    {
        _fatal = fatal;
        _clipboard = clipboard;
        InitializeComponent();
        Heading.Text = title;
        Description.Text = description;
        Reference.Text = reference;
        Secondary.Content = fatal ? "Copy diagnostic reference" : "Open Diagnostics";
        Primary.Content = fatal ? "Exit Arvi.AI" : "Close";
        ActionHint.Text = fatal ? "Keep the diagnostic reference for troubleshooting." :
            "Check available storage and folder permissions, then try again.";
        Loaded += (_, _) => Primary.Focus();
    }

    private void SecondaryClick(object sender, RoutedEventArgs e)
    {
        if (!_fatal)
            DialogResult = true;
        else
            ActionHint.Text = _clipboard.TryCopy(Reference.Text) ? "Diagnostic reference copied." : "The clipboard is unavailable.";
    }
}
