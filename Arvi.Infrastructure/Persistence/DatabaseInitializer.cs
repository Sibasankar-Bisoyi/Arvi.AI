using System.Data.Common;
using System.Diagnostics;
using Arvi.Application.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Arvi.Infrastructure.Persistence;

internal sealed class DatabaseInitializer(DatabasePathProvider paths, DatabaseOptions options,
                                          DatabaseReadiness readiness, ILogger<DatabaseInitializer> logger)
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
                await Task.Run(() => InitializeCoreAsync(deadline.Token)).ConfigureAwait(false);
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

            return Publish(status, started, errorCode);
        }
        finally
        {
            _initialization.Release();
        }
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = paths.Prepare();
        var builder = new DbContextOptionsBuilder<ArviDbContext>();
        SqliteDatabase.Configure(builder, path, options);
        try
        {
            await using var db = new ArviDbContext(builder.Options);

            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var connection = db.Database.GetDbConnection();

            if (!string.Equals(Scalar(connection, "PRAGMA journal_mode=WAL;") as string, "wal", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SQLite WAL mode is unavailable.");

            // EF's SQLite migration lock uses cancellable retries. Do not remove an abandoned lock automatically.
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(Scalar(connection, "PRAGMA journal_mode;") as string, "wal", StringComparison.OrdinalIgnoreCase) ||
                Scalar(connection, "PRAGMA foreign_keys;") is not 1L ||
                Scalar(connection, "PRAGMA synchronous;") is not 2L ||
                Scalar(connection, "PRAGMA busy_timeout;") is not long timeout || timeout != options.CommandTimeoutSeconds * 1000L)
                throw new InvalidOperationException("The effective SQLite settings do not match the database policy.");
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
