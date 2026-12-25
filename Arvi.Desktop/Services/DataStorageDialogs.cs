using System.Diagnostics;
using System.IO;
using System.Windows;
using Arvi.Desktop.Views;
using Microsoft.Win32;

namespace Arvi.Desktop.Services;

public interface IDataStorageDialogs
{
    bool Confirm(string title, string message);
    string? SelectBackup();
    bool OpenFolder(string path);
}

public sealed class DataStorageDialogs : IDataStorageDialogs
{
    public bool Confirm(string title, string message)
    {
        var dialog = new ChoiceDialog(title, message, "Continue", "Cancel", null);
        if (System.Windows.Application.Current.MainWindow is { IsVisible: true } main) dialog.Owner = main;
        return dialog.ShowDialog() == true;
    }

    public string? SelectBackup()
    {
        var dialog = new OpenFileDialog { Title = "Select an Arvi.AI database backup", Filter = "SQLite backups (*.db)|*.db", CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public bool OpenFolder(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            Directory.CreateDirectory(path);
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return false; }
    }
}
