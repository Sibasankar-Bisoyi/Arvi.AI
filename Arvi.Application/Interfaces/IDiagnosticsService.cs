using Arvi.Application.Models.Settings;

namespace Arvi.Application.Interfaces;

public sealed record DiagnosticSnapshot(string Health, string Runtime, string Storage, string Summary);
public sealed record LogCleanupResult(int Deleted, int Skipped);

public interface IDiagnosticsService
{
    string LogDirectory { get; }
    void EnsureLogDirectory();
    bool RequiresRestart(LoggingSettings committed);
    Task<DiagnosticSnapshot> RefreshAsync();
    Task<LogCleanupResult> ClearArchivedLogsAsync();
}
