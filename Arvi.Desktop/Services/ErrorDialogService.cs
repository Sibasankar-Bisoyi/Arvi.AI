using System.Windows;
using Arvi.Desktop.Views;

namespace Arvi.Desktop.Services;

public sealed class ErrorDialogService(IChatClipboard clipboard)
{
    private bool _displaying;

    public bool Show(string title, string description, Guid reference, bool fatal = false)
    {
        var application = System.Windows.Application.Current;
        if (application is null || application.Dispatcher.HasShutdownStarted)
            return false;
        if (!application.Dispatcher.CheckAccess())
            return application.Dispatcher.Invoke(() => Show(title, description, reference, fatal));
        if (_displaying)
            return false;

        _displaying = true;
        var code = $"ARVI-ERR-{reference.ToString("N")[..8].ToUpperInvariant()}";
        try
        {
            var dialog = new ErrorDialog(title, description, code, fatal, clipboard);
            if (application.MainWindow is { IsVisible: true } main)
                dialog.Owner = main;
            else
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return dialog.ShowDialog() == true && !fatal;
        }
        catch
        {
            try { MessageBox.Show($"{description}\n\nDiagnostic reference: {code}", "Arvi.AI", MessageBoxButton.OK, MessageBoxImage.Error); }
            catch { System.Diagnostics.Debug.WriteLine("Arvi.AI could not display an error dialog."); }
            return false;
        }
        finally { _displaying = false; }
    }
}
