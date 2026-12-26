using Arvi.Infrastructure.Persistence.Backup;
using Arvi.Infrastructure.Persistence.Restore;
using System.Data.Common;
using System.Diagnostics;
using Arvi.Application.Interfaces;
using Arvi.Domain.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Arvi.Infrastructure.Persistence;

internal sealed class DatabaseInitializer(DatabasePathProvider paths, DatabaseOptions options,
                                          DatabaseReadiness readiness, ILogger<DatabaseInitializer> logger, IDatabaseOperationCoordinator coordinator,
    DatabaseBackupService backups, DatabaseRestoreService restore, DatabaseManagementHooks hooks)
    : IDatabaseInitializer
{
    private readonly SemaphoreSlim _initialization = new(1, 1);

    public DatabaseInitializationResult Current => readiness.Current;

    public async Task<DatabaseInitializationResult> InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Current.Status == DatabaseStatus.Ready)
                return Current;


            var started = Stopwatch.GetTimestamp();
            readiness.Current = new(DatabaseStatus.Initializing, TimeSpan.Zero);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(options.InitializationTimeout);
            DatabaseStatus status;
            int? errorCode = null;
            try
            {
                // SQLite executes ADO.NET I/O synchronously even through most async APIs.
                await Task.Run(async () =>
                {
                    using var maintenance = await coordinator.EnterAsync(true, deadline.Token).ConfigureAwait(false);
                    await InitializeCoreAsync(deadline.Token).ConfigureAwait(false);
                }).ConfigureAwait(false);
                status = DatabaseStatus.Ready;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    Publish(DatabaseStatus.Cancelled, started, null);
                    throw;
                }

                status = DatabaseStatus.Busy;
            }
            catch (SqliteException error)
            {
                errorCode = error.SqliteErrorCode;
                if (errorCode is 5 or 6)
                    ClearUnstartedInitialMigration();
                status = errorCode switch
                {
                    5 or 6 => DatabaseStatus.Busy,
                    11 or 26 => DatabaseStatus.InvalidDatabase,
                    _ => DatabaseStatus.Unavailable
                };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                              or System.Security.SecurityException or InvalidOperationException
                                              or ArgumentException or NotSupportedException or TypeInitializationException
                                              or DllNotFoundException or BadImageFormatException)
            {
                status = DatabaseStatus.Unavailable;
            }

            try
            {
                if (File.Exists(paths.Resolve() + ".migration.json") || File.Exists(paths.Resolve() + ".restore.json"))
                    status = DatabaseStatus.RecoveryRequired;
            }
            catch (IOException) { status = DatabaseStatus.Unavailable; }
            return Publish(status, started, errorCode);
        }
        finally
        {
            _initialization.Release();
        }
    }

    private void ClearUnstartedInitialMigration()
    {
        try
        {
            var path = paths.Resolve();
            var journal = path + ".migration.json";
            if (!File.Exists(journal))
                return;
            var state = DatabaseFiles.ReadJson<System.Text.Json.JsonElement>(journal);
            if (!state.TryGetProperty("State", out var phase) || phase.GetString() != "InitialMigration")
                return;
            using var db = DatabaseFiles.Open(path, true);
            var tables = Convert.ToInt64(DatabaseFiles.Scalar(db,
                "SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsLock'"));
            if (tables == 0)
                File.Delete(journal);
        }
        catch (Exception error) when (error is IOException or SqliteException or System.Text.Json.JsonException)
        {
            // Retain the journal whenever it is uncertain whether migration began.
        }
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = paths.Prepare();
        restore.ApplyPending();
        var migrationJournal = path + ".migration.json";
        if (File.Exists(migrationJournal))
            throw new InvalidOperationException("A previous migration was interrupted. Restore its pre-migration backup from Data & Storage.");
        var builder = new DbContextOptionsBuilder<ArviDbContext>();
        SqliteDatabase.Configure(builder, path, options);
        try
        {
            await using var db = new ArviDbContext(builder.Options);

            var known = db.Database.GetMigrations().ToArray();
            var existing = new FileInfo(path).Exists && new FileInfo(path).Length > 0;
            if (existing)
            {
                string[] applied;
                using (var probe = DatabaseFiles.Open(path, true))
                {
                    var hasHistory = DatabaseFiles.Scalar(probe, "SELECT count(*) FROM sqlite_master WHERE name='__EFMigrationsHistory'") is 1L;
                    var tables = Convert.ToInt64(DatabaseFiles.Scalar(probe,
                        "SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsLock'"));
                    applied = hasHistory ? DatabaseFiles.Inspect(path, known, full: false)
                        : tables == 0 ? [] : throw new InvalidDataException("The database identity is unsupported.");
                }
                if (applied.Length > 0 && known.Except(applied).Any())
                {
                    var snapshot = backups.CreateCore(BackupKind.PreMigration, cancellationToken);
                    DatabaseFiles.AtomicJson(migrationJournal, new { BackupId = snapshot.Id, State = "Applying" });
                }
            }
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var connection = db.Database.GetDbConnection();

            if (!string.Equals(Scalar(connection, "PRAGMA journal_mode=WAL;") as string, "wal", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SQLite WAL mode is unavailable.");

            if ((await db.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any() &&
                !File.Exists(migrationJournal))
                DatabaseFiles.AtomicJson(migrationJournal, new { State = "InitialMigration" });

            // EF's SQLite migration lock uses cancellable retries. Do not remove an abandoned lock automatically.
            hooks.BeforeMigration();
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(Scalar(connection, "PRAGMA journal_mode;") as string, "wal", StringComparison.OrdinalIgnoreCase) ||
                Scalar(connection, "PRAGMA foreign_keys;") is not 1L ||
                Scalar(connection, "PRAGMA synchronous;") is not 2L ||
                Scalar(connection, "PRAGMA busy_timeout;") is not long timeout || timeout != options.CommandTimeoutSeconds * 1000L)
                throw new InvalidOperationException("The effective SQLite settings do not match the database policy.");
            DatabaseFiles.Inspect(path, known);
            // No request survives application startup. Keep any legacy partial text retryable.
            await db.Messages.Where(message => message.Role == MessageRole.Assistant && message.Status == MessageStatus.Pending)
                .ExecuteUpdateAsync(update => update.SetProperty(message => message.Status, MessageStatus.Failed),
                    cancellationToken).ConfigureAwait(false);
            File.Delete(migrationJournal);
        }
        catch
        {
            // Context disposal returns handles to the pool. Release this database's pooled handles after a failed attempt.
            using var poolKey = new SqliteConnection(SqliteDatabase.ConnectionString(path, options));
            SqliteConnection.ClearPool(poolKey);
            throw;
        }
    }

    private object? Scalar(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = options.CommandTimeoutSeconds;
        return command.ExecuteScalar();
    }

    private DatabaseInitializationResult Publish(DatabaseStatus status, long started, int? errorCode)
    {
        var result = new DatabaseInitializationResult(status, Stopwatch.GetElapsedTime(started), errorCode);
        readiness.Current = result;

        if (status == DatabaseStatus.Ready)
            logger.LogInformation(171, "Database initialization finished in {DurationMs} ms", (long)result.Duration.TotalMilliseconds);
        else
            logger.LogWarning(172, "Database initialization ended with status {StateCode}, SQLite code {DatabaseErrorCode}, in {DurationMs} ms",
                (int)status, errorCode ?? 0, (long)result.Duration.TotalMilliseconds);

        return result;
    }
}
