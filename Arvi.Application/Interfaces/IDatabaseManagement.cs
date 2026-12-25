namespace Arvi.Application.Interfaces;

public enum BackupKind { Manual, Automatic, PreMigration, PreRestore, Recovery }
public sealed record BackupMetadata(Guid Id, BackupKind Kind, string Filename, DateTimeOffset CreatedAtUtc,
    long Size, string Sha256, string ApplicationVersion, string[] Migrations, bool Verified, TimeSpan Duration);
public sealed record DatabaseHealthStatus(string State, string DatabasePath, long Size, long Conversations,
    long Messages, string JournalMode, bool ForeignKeys, string[] Migrations, string[] PendingMigrations,
    DateTimeOffset? LastBackupUtc, string Integrity);
public sealed record RestoreResult(bool RestartRequired, string Message);
public sealed record AutomaticBackupPolicy(bool Enabled = true, int IntervalHours = 24, int RetainCount = 7);

public interface IDatabaseBackupService
{
    string BackupDirectory { get; }
    Task<BackupMetadata> CreateAsync(BackupKind kind, CancellationToken token = default);
    Task<IReadOnlyList<BackupMetadata>> ListAsync(CancellationToken token = default);
    Task DeleteAsync(Guid id, CancellationToken token = default);
}
public interface IDatabaseRestoreService
{
    Task<RestoreResult> StageAsync(Guid? managedBackup, string? externalFile, CancellationToken token = default);
}
public interface IDatabaseHealthService
{
    Task<DatabaseHealthStatus> CheckAsync(bool fullIntegrity = false, CancellationToken token = default);
}
public interface IDatabaseMaintenanceService
{
    Task<AutomaticBackupPolicy> GetPolicyAsync(CancellationToken token = default);
    Task SetPolicyAsync(AutomaticBackupPolicy policy, CancellationToken token = default);
    Task RunAutomaticAsync(CancellationToken token = default);
}
public interface IDatabaseOperationCoordinator
{
    ValueTask<IDisposable> EnterAsync(bool exclusive, CancellationToken token = default);
}
