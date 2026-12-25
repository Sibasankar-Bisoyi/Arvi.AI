using System.Diagnostics;
using System.IO;
using System.Windows;
using Arvi.Application.Interfaces;
using Arvi.Desktop.Services;
using Arvi.Desktop.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class DiagnosticsViewModel(IDiagnosticsService diagnostics, IChatClipboard clipboard) : BaseViewModel
{
    [ObservableProperty] private DiagnosticSnapshot? _snapshot;
    [ObservableProperty] private string? _statusMessage;
    public string LogDirectory => diagnostics.LogDirectory;

    public bool RequiresRestart(Arvi.Application.Models.Settings.LoggingSettings committed) =>
        diagnostics.RequiresRestart(committed);

    [RelayCommand]
    private async Task RefreshDiagnosticsAsync()
    {
        try
        {
            Snapshot = await diagnostics.RefreshAsync();
            StatusMessage = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusMessage = "Diagnostics could not be refreshed.";
        }
    }

    [RelayCommand]
    private async Task CopyDiagnosticSummaryAsync()
    {
        await RefreshDiagnosticsAsync();
        if (Snapshot is { } snapshot && StatusMessage is null)
            StatusMessage = clipboard.TryCopy(snapshot.Summary) ? "Diagnostic summary copied." : "The clipboard is unavailable.";
    }

    [RelayCommand]
    private async Task OpenLogsFolderAsync()
    {
        try
        {
            await Task.Run(diagnostics.EnsureLogDirectory);
            using var process = Process.Start(new ProcessStartInfo(LogDirectory) { UseShellExecute = true });
            StatusMessage = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusMessage = "The local logs folder could not be opened.";
        }
    }

    [RelayCommand]
    private async Task ClearArchivedLogsAsync()
    {
        var dialog = new ChoiceDialog("Clear archived logs", "Delete archived Arvi.AI log files? Active logs are kept.",
                                      "Clear", "Cancel", null)
        {
            Owner = System.Windows.Application.Current.MainWindow
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var result = await diagnostics.ClearArchivedLogsAsync();
            await RefreshDiagnosticsAsync();
            StatusMessage = $"Deleted {result.Deleted} archived logs. Skipped {result.Skipped}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StatusMessage = "Archived logs could not be cleared. Check local folder access.";
        }
    }
}
