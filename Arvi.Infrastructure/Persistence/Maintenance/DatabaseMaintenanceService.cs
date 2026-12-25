using Arvi.Application.Interfaces;
using Arvi.Infrastructure.Persistence.Backup;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Maintenance;

internal sealed class DatabaseMaintenanceService(DatabasePathProvider paths, DatabaseBackupService backups,
    IDatabaseOperationCoordinator coordinator, DatabaseReadiness readiness) :
    IDatabaseMaintenanceService, IDatabaseHealthService
{
    private string PolicyFile => paths.Resolve() + ".backup-policy.json";

    public Task<AutomaticBackupPolicy> GetPolicyAsync(CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var policy = File.Exists(PolicyFile) ? DatabaseFiles.ReadJson<AutomaticBackupPolicy>(PolicyFile) : new();
        if (policy is null || policy.IntervalHours is < 1 or > 720 || policy.RetainCount is < 1 or > 30)
            throw new InvalidDataException("The automatic backup policy is invalid.");
        return policy;
    }, token);

    public Task SetPolicyAsync(AutomaticBackupPolicy policy, CancellationToken token = default) => Task.Run(async () =>
    {
        if (policy.IntervalHours is < 1 or > 720 || policy.RetainCount is < 1 or > 30)
            throw new ArgumentException("Use an interval of 1–720 hours and retain 1–30 automatic backups.");
        using var lease = await coordinator.EnterAsync(true, token);
        DatabaseFiles.AtomicJson(PolicyFile, policy);
    }, token);

    public async Task RunAutomaticAsync(CancellationToken token = default)
    {
        var policy = await GetPolicyAsync(token);
        if (!policy.Enabled || readiness.Current.Status != DatabaseStatus.Ready) return;
        await Task.Run(async () =>
        {
            using var lease = await coordinator.EnterAsync(true, token);
            if (readiness.Current.Status != DatabaseStatus.Ready) return;
            var automatic = backups.ListCore(token).Where(item => item.Kind == BackupKind.Automatic).ToArray();
            if (automatic.Length > 0 && DateTimeOffset.UtcNow - automatic[0].CreatedAtUtc < TimeSpan.FromHours(policy.IntervalHours)) return;
            backups.CreateCore(BackupKind.Automatic, token);
            foreach (var old in backups.ListCore(token).Where(item => item.Kind == BackupKind.Automatic).Skip(policy.RetainCount))
                backups.DeleteCore(old);
        }, token);
    }

    public Task<DatabaseHealthStatus> CheckAsync(bool fullIntegrity = false, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            using var lease = await coordinator.EnterAsync(false, token);
            var file = paths.Resolve();
            var catalog = backups.ListCore(token);
            try
            {
                var migrations = DatabaseFiles.Inspect(file, backups.KnownMigrations, fullIntegrity);
                using var db = DatabaseFiles.Open(file, true);
                var conversations = migrations.Length >= 2 ? Convert.ToInt64(DatabaseFiles.Scalar(db, "SELECT count(*) FROM Conversations")) : 0;
                var messages = migrations.Length >= 2 ? Convert.ToInt64(DatabaseFiles.Scalar(db, "SELECT count(*) FROM Messages")) : 0;
                var size = new[] { "", "-wal", "-shm" }.Sum(suffix => File.Exists(file + suffix) ? new FileInfo(file + suffix).Length : 0);
                return new DatabaseHealthStatus(readiness.Current.Status == DatabaseStatus.Ready ? "Healthy" : readiness.Current.Status.ToString(),
                    file, size, conversations, messages, DatabaseFiles.Scalar(db, "PRAGMA journal_mode;")?.ToString() ?? "Unknown",
                    DatabaseFiles.Scalar(db, "PRAGMA foreign_keys;") is 1L, migrations, backups.KnownMigrations.Except(migrations).ToArray(),
                    catalog.FirstOrDefault()?.CreatedAtUtc, "ok");
            }
            catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                return new DatabaseHealthStatus("RecoveryRequired", file, 0, 0, 0, "Unknown", false, [], [], catalog.FirstOrDefault()?.CreatedAtUtc,
                    "Integrity could not be established. Preserve the database and select a verified backup.");
            }
        }, token);
}
