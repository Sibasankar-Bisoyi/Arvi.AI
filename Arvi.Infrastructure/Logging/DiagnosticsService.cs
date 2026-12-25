using System.Diagnostics;
using System.Runtime.InteropServices;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;

namespace Arvi.Infrastructure.Logging;

public sealed class DiagnosticRuntime(string version)
{
    private readonly long _started = Stopwatch.GetTimestamp();
    public string Version { get; } = version;
    public TimeSpan Uptime => Stopwatch.GetElapsedTime(_started);
    public TimeSpan? StartupDuration { get; private set; }
    public bool? Primary { get; set; }
    public bool? TrayAvailable { get; set; }
    public volatile bool IpcListening;
    public void CompleteStartup() => StartupDuration = Uptime;
}

public sealed class DiagnosticsService(LocalLogging logging, DiagnosticRuntime runtime, ISettingsService settings, IDatabaseInitializer? database = null)
    : IDiagnosticsService
{
    public string LogDirectory => logging.DirectoryPath;
    public void EnsureLogDirectory() => logging.EnsureDirectory();
    public bool RequiresRestart(LoggingSettings committed) =>
        logging.ActiveSettings is { } active && (active with { MinimumLevel = committed.MinimumLevel }) != committed;
    public Task<DiagnosticSnapshot> RefreshAsync() => Task.Run(Collect);
    public Task<LogCleanupResult> ClearArchivedLogsAsync() => Task.Run(() => logging.ClearArchived());

    private DiagnosticSnapshot Collect()
    {
        string statistics;
        var storageUnavailable = false;
        try
        {
            var files = logging.ListFiles();
            var latest = files.Count == 0 ? "None" : files.Max(file => file.LastWriteTime).ToString("dd MMM yyyy, HH:mm:ss");
            statistics = $"Log files: {files.Count}    Total size: {DiagnosticFormatting.Bytes(files.Sum(file => file.Length))}\nMost recent log activity: {latest}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            statistics = "Log statistics are unavailable. Check local folder access.";
            storageUnavailable = true;
        }

        var configuration = settings.Current.Status switch
        {
            SettingsStorageStatus.Ready => "Loaded",
            SettingsStorageStatus.Recovered => "Recovered",
            SettingsStorageStatus.UnsupportedVersion => "Unsupported version",
            _ => "Unavailable"
        };
        var tray = runtime.TrayAvailable switch { true => "Available", false => "Unavailable", _ => "Unknown" };
        var ipc = runtime.IpcListening ? "Running" : "Unavailable";
        var loggingStatus = storageUnavailable ? "Degraded" : logging.Status;
        var databaseResult = database?.Current;
        var databaseUnavailable = databaseResult?.Status is DatabaseStatus.Busy or DatabaseStatus.InvalidDatabase
            or DatabaseStatus.Unavailable or DatabaseStatus.Cancelled or DatabaseStatus.RecoveryRequired or DatabaseStatus.MigrationFailed;
        var application = runtime.StartupDuration is null ? "Starting"
            : (loggingStatus == "Degraded" || configuration is "Unavailable" or "Unsupported version"
               || runtime.TrayAvailable == false || !runtime.IpcListening || databaseUnavailable) ? "Degraded" : "Running";
        var primary = runtime.Primary == true ? "Primary instance" : "Unknown";
        var active = logging.ActiveSettings ?? new LoggingSettings();
        var health = $"Application status: {application}\nLogging status: {loggingStatus}\nConfiguration: {configuration}\nSystem tray: {tray}\nSingle instance: {primary}\nIPC listener: {ipc}\nAI Runtime: Not configured\nConversation storage: {(database is null ? "In-memory" : "Local SQLite")}";
        if (databaseResult is { } result)
            health += $"\nDatabase: {result.Status} ({DiagnosticFormatting.Duration(result.Duration)})";

        using var process = Process.GetCurrentProcess();
        var technical = $"Application version: {runtime.Version}\n.NET runtime: {RuntimeInformation.FrameworkDescription}\nWindows version: {Environment.OSVersion.Version}\nProcess architecture: {RuntimeInformation.ProcessArchitecture}\nApplication uptime: {DiagnosticFormatting.Elapsed(runtime.Uptime)}\nStartup duration: {DiagnosticFormatting.Duration(runtime.StartupDuration)}\nWorking set: {DiagnosticFormatting.Bytes(process.WorkingSet64)}";
        var storage = $"Current level: {settings.Current.Settings.Logging.MinimumLevel}    Retention: {active.RetentionDays} days    File limit: {active.MaxRetainedFiles}\n{statistics}";
        return new(health, technical, storage, $"Arvi.AI Diagnostic Summary\n\n{health}\n\n{technical}\n\n{storage}");
    }
}
