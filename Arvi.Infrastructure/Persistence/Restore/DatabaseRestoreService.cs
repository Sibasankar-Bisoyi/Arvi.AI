using Arvi.Application.Interfaces;
using Arvi.Infrastructure.Persistence.Backup;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Restore;

internal sealed record RestoreJournal(string Phase, string StagedHash, Guid Id);

internal sealed class DatabaseRestoreService(DatabasePathProvider paths, DatabaseOptions options, DatabaseReadiness readiness,
    IDatabaseOperationCoordinator coordinator, DatabaseBackupService backups, DatabaseManagementHooks hooks) : IDatabaseRestoreService
{
    private string Journal => paths.Resolve() + ".restore.json";
    private string Stage => paths.Resolve() + ".restore-stage";
    private string Original => paths.Resolve() + ".restore-original";

    public Task<RestoreResult> StageAsync(Guid? managedBackup, string? externalFile, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            using var lease = await coordinator.EnterAsync(true, token);
            DatabaseFiles.Validate(Journal);
            if (File.Exists(Journal))
            {
                var prior = DatabaseFiles.ReadJson<RestoreJournal>(Journal);
                if (prior?.Phase != "RolledBack")
                    throw new IOException("A restoration is already pending. Restart Arvi.AI.");
                File.Move(Journal, Journal + $".failed-{Guid.NewGuid():N}");
            }
            var source = managedBackup is { } id ? backups.Verify(backups.Resolve(id))
                : externalFile ?? throw new ArgumentException("Select a backup file.");
            DatabaseFiles.Validate(source);
            DatabaseFiles.Inspect(source, backups.KnownMigrations);
            var required = new FileInfo(source).Length * 3;
            if (new DriveInfo(Path.GetPathRoot(paths.Resolve())!).AvailableFreeSpace < required)
                throw new IOException("Additional free space is required to restore this backup.");
            DatabaseFiles.Validate(Stage);
            File.Delete(Stage);
            try
            {
                DatabaseFiles.Snapshot(source, Stage);
                using (var staged = DatabaseFiles.Open(Stage, false))
                    if (DatabaseFiles.Scalar(staged, "SELECT count(*) FROM sqlite_master WHERE name='__EFMigrationsLock'") is 1L)
                        DatabaseFiles.Scalar(staged, "DELETE FROM __EFMigrationsLock;");
                var builder = new DbContextOptionsBuilder<ArviDbContext>();
                SqliteDatabase.Configure(builder, Stage, options);
                await using (var db = new ArviDbContext(builder.Options))
                {
                    await db.Database.MigrateAsync(token);
                }
                using (var pool = new SqliteConnection(SqliteDatabase.ConnectionString(Stage, options)))
                    SqliteConnection.ClearPool(pool);
                using (var connection = DatabaseFiles.Open(Stage, false))
                {
                    DatabaseFiles.Scalar(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
                    DatabaseFiles.Scalar(connection, "PRAGMA journal_mode=DELETE;");
                }
                DatabaseFiles.Inspect(Stage, backups.KnownMigrations);
                token.ThrowIfCancellationRequested();
                if (File.Exists(paths.Resolve()))
                {
                    try { backups.CreateCore(BackupKind.PreRestore, token); }
                    catch (SqliteException error) when (error.SqliteErrorCode is 11 or 26)
                    { /* The unreadable original and sidecars are retained during startup replacement. */ }
                    catch (InvalidDataException) { }
                }
                DatabaseFiles.AtomicJson(Journal, new RestoreJournal("Prepared", DatabaseFiles.Hash(Stage), Guid.NewGuid()));
                readiness.Current = new(DatabaseStatus.RecoveryRequired, TimeSpan.Zero);
                return new RestoreResult(true, "Restore is prepared. Exit Arvi.AI and reopen it to load the restored data.");
            }
            catch
            {
                using (var pool = new SqliteConnection(SqliteDatabase.ConnectionString(Stage, options)))
                    SqliteConnection.ClearPool(pool);
                if (!File.Exists(Journal))
                {
                    DatabaseFiles.Validate(Stage);
                    foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                        File.Delete(Stage + suffix);
                }
                throw;
            }
        }, token);

    internal void ApplyPending()
    {
        if (!File.Exists(Journal)) return;
        var state = DatabaseFiles.ReadJson<RestoreJournal>(Journal) ?? throw new InvalidDataException("Invalid restore journal.");
        if (state.Id == Guid.Empty || state.StagedHash is null || state.StagedHash.Length != 64)
            throw new InvalidDataException("Invalid restore metadata.");
        foreach (var file in new[] { Stage, Original, paths.Resolve() }) DatabaseFiles.Validate(file);

        if (state.Phase == "Prepared" && !File.Exists(Stage) && File.Exists(paths.Resolve()) &&
            DatabaseFiles.Hash(paths.Resolve()) == state.StagedHash)
            state = state with { Phase = "Replaced" };

        if (state.Phase == "Prepared")
        {
            if (!File.Exists(Stage) || DatabaseFiles.Hash(Stage) != state.StagedHash)
                throw new InvalidDataException("The staged restore could not be verified.");
            DatabaseFiles.Inspect(Stage, backups.KnownMigrations);
            // No operation or connection can be active while exclusive ownership is held.
            using (var key = new SqliteConnection(SqliteDatabase.ConnectionString(paths.Resolve(), options)))
                SqliteConnection.ClearPool(key);
            hooks.BeforeRestoreReplacement();
            if (File.Exists(Original)) throw new IOException("A previous restore original requires review.");
            if (File.Exists(paths.Resolve()))
            {
                // Refuse replacement while an external tool or another session retains a native file handle.
                using (var exclusiveFile = new FileStream(paths.Resolve(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    exclusiveFile.Flush();
                // Archive WAL/SHM alongside the original before changing the main database.
                foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                    if (File.Exists(paths.Resolve() + suffix))
                    {
                        if (File.Exists(Original + suffix)) throw new IOException("Original SQLite sidecars require recovery review.");
                        File.Move(paths.Resolve() + suffix, Original + suffix);
                    }
                File.Replace(Stage, paths.Resolve(), Original);
            }
            else File.Move(Stage, paths.Resolve());
            hooks.AfterRestoreReplacement();
            DatabaseFiles.AtomicJson(Journal, state with { Phase = "Replaced" });
        }
        else if (state.Phase != "Replaced")
            throw new InvalidDataException("The restore journal requires manual recovery.");

        try { DatabaseFiles.Inspect(paths.Resolve(), backups.KnownMigrations); }
        catch
        {
            if (File.Exists(Original))
            {
                var failed = paths.Resolve() + $".failed-{state.Id:N}";
                DatabaseFiles.Validate(failed);
                File.Replace(Original, paths.Resolve(), failed);
                foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                    if (File.Exists(Original + suffix))
                        File.Move(Original + suffix, paths.Resolve() + suffix);
                DatabaseFiles.AtomicJson(Journal, state with { Phase = "RolledBack" });
            }
            throw;
        }
        var archive = paths.Resolve() + $".recovery-{state.Id:N}";
        DatabaseFiles.Validate(archive);
        Arvi.Infrastructure.Configuration.LocalStoragePath.RejectReparsePoints(paths.Resolve() + ".migration.json");
        if (File.Exists(Original)) File.Move(Original, archive);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (File.Exists(Original + suffix)) File.Move(Original + suffix, archive + suffix);
        File.Delete(Journal);
        File.Delete(paths.Resolve() + ".migration.json");
    }
}
