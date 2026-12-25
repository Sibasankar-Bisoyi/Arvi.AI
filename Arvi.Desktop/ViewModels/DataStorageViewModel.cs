using System.Collections.ObjectModel;
using System.IO;
using Arvi.Application.Interfaces;
using Arvi.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop.ViewModels;

public sealed partial class DataStorageViewModel(IDatabaseBackupService backups, IDatabaseRestoreService restore,
    IDatabaseHealthService health, IDatabaseMaintenanceService maintenance, IDataStorageDialogs dialogs,
    ILogger<DataStorageViewModel> logger) : BaseViewModel, IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private Task? _operation;
    private bool _disposed;

    public Task StopAsync()
    {
        _stopping.Cancel();
        return _operation ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping.Cancel();
        // Keep the source alive while an uninterruptible native SQLite call finishes.
        if (_operation is not { IsCompleted: false }) _stopping.Dispose();
        else _ = _operation.ContinueWith(_ => _stopping.Dispose(), TaskScheduler.Default);
    }

    public ObservableCollection<BackupMetadata> Backups { get; } = [];
    [ObservableProperty] private BackupMetadata? _selectedBackup;
    [ObservableProperty] private DatabaseHealthStatus? _health;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _automaticEnabled;
    [ObservableProperty] private int _intervalHours = 24;
    [ObservableProperty] private int _retainCount = 7;
    public bool CanOperate => !IsBusy && !RestartRequired;
    [ObservableProperty] private bool _restartRequired;

    partial void OnIsBusyChanged(bool value) => UpdateCommands();
    partial void OnRestartRequiredChanged(bool value) => UpdateCommands();

    private void UpdateCommands()
    {
        OnPropertyChanged(nameof(CanOperate));
        RefreshCommand.NotifyCanExecuteChanged();
        CreateBackupCommand.NotifyCanExecuteChanged();
        RestoreBackupCommand.NotifyCanExecuteChanged();
        RestoreExternalCommand.NotifyCanExecuteChanged();
        DeleteBackupCommand.NotifyCanExecuteChanged();
        CheckIntegrityCommand.NotifyCanExecuteChanged();
        SaveAutomaticPolicyCommand.NotifyCanExecuteChanged();
    }

    private Task RunAsync(Func<Task> operation)
    {
        if (!CanOperate || _disposed) return Task.CompletedTask;
        return _operation = RunCoreAsync(operation);
    }

    private async Task RunCoreAsync(Func<Task> operation)
    {
        if (!CanOperate) return;
        IsBusy = true;
        Status = "Working…";
        try { await operation(); }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { Status = "Operation cancelled."; }
        catch (Exception error)
        {
            logger.LogWarning(173, error, "Database management operation failed");
            Status = "The operation could not be completed. Existing data and recovery files have been retained. Check folder access, free space, and Diagnostics.";
        }
        finally { IsBusy = false; }
    }

    private async Task ReloadAsync()
    {
        Health = await health.CheckAsync(token: _stopping.Token);
        var catalog = await backups.ListAsync(_stopping.Token);
        Backups.Clear();
        foreach (var item in catalog) Backups.Add(item);
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        await ReloadAsync();
        var policy = await maintenance.GetPolicyAsync(_stopping.Token);
        AutomaticEnabled = policy.Enabled;
        IntervalHours = policy.IntervalHours;
        RetainCount = policy.RetainCount;
        Status = Health?.State == "Healthy" ? "Storage information refreshed." : "Storage needs attention. Select a verified backup to recover.";
    });

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task CreateBackupAsync() => RunAsync(async () =>
    {
        var backup = await backups.CreateAsync(BackupKind.Manual, _stopping.Token);
        await ReloadAsync();
        Status = $"Backup verified in {backup.Duration.TotalSeconds:N2} seconds.";
    });

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task CheckIntegrityAsync() => RunAsync(async () =>
    {
        Health = await health.CheckAsync(fullIntegrity: true, _stopping.Token);
        Status = $"Integrity result: {Health.Integrity}";
    });

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task SaveAutomaticPolicyAsync() => RunAsync(async () =>
    {
        await maintenance.SetPolicyAsync(new(AutomaticEnabled, IntervalHours, RetainCount), _stopping.Token);
        Status = "Automatic backup policy saved.";
    });

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task RestoreBackupAsync()
    {
        if (SelectedBackup is null) { Status = "Select a backup from history."; return; }
        if (!dialogs.Confirm("Restore backup", "Restoring replaces current conversations and preferences. Exit and reopen Arvi.AI after restoration is prepared. Continue?")) return;
        await PrepareRestoreAsync(SelectedBackup.Id, null);
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task RestoreExternalAsync()
    {
        var file = dialogs.SelectBackup();
        if (file is null || !dialogs.Confirm("Restore external backup",
            "This file will replace current application data after validation. Its source must be trusted. Exit and reopen Arvi.AI to finish. Continue?")) return;
        await PrepareRestoreAsync(null, file);
    }

    private Task PrepareRestoreAsync(Guid? id, string? file) => RunAsync(async () =>
    {
        var result = await restore.StageAsync(id, file, _stopping.Token);
        RestartRequired = result.RestartRequired;
        Status = result.Message;
    });

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task DeleteBackupAsync()
    {
        if (SelectedBackup is not { } selected || !dialogs.Confirm("Delete backup", "Permanently delete this backup and its catalog entry?")) return;
        await RunAsync(async () =>
        {
            await backups.DeleteAsync(selected.Id, _stopping.Token);
            await ReloadAsync();
            Status = "Backup deleted.";
        });
    }

    [RelayCommand]
    private void OpenDatabaseFolder()
    {
        if (Health is not { } status || !dialogs.OpenFolder(Path.GetDirectoryName(status.DatabasePath)!))
            Status = "The database folder could not be opened.";
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        if (!dialogs.OpenFolder(backups.BackupDirectory)) Status = "The backup folder could not be opened.";
    }
}
