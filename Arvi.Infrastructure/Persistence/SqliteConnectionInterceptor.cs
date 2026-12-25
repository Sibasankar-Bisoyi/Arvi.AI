using System.Collections.Concurrent;
using Arvi.Application.Interfaces;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Arvi.Infrastructure.Persistence;

internal sealed class SqliteConnectionInterceptor(string expectedPath, DatabaseOptions options,
                                                  DatabaseReadiness? readiness, IDatabaseOperationCoordinator? coordinator) : DbConnectionInterceptor
{
    private readonly ConcurrentDictionary<DbConnection, IDisposable> _leases = new();
    private void Release(DbConnection connection)
    {
        if (_leases.TryRemove(connection, out var lease)) lease.Dispose();
    }
    public override void ConnectionDisposed(DbConnection connection, ConnectionEndEventData eventData) => Release(connection);
    public override Task ConnectionDisposedAsync(DbConnection connection, ConnectionEndEventData eventData)
    { Release(connection); return Task.CompletedTask; }
    public override void ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) => Release(connection);
    public override Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
    { Release(connection); return Task.CompletedTask; }
    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData) => Release(connection);
    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData eventData,
        CancellationToken cancellationToken = default) { Release(connection); return Task.CompletedTask; }
    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData,
                                                         InterceptionResult result)
    {
        if (coordinator is not null)
            _leases[connection] = coordinator.EnterAsync(false).AsTask().GetAwaiter().GetResult();
        try { VerifyTarget(connection); }
        catch { Release(connection); throw; }
        return result;
    }

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
        ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (coordinator is not null)
            _leases[connection] = await coordinator.EnterAsync(false, cancellationToken);
        try { VerifyTarget(connection); }
        catch { Release(connection); throw; }
        return result;
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        ConfigureConnection(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
                                               CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConfigureConnection(connection);
        return Task.CompletedTask;
    }

    private void VerifyTarget(DbConnection connection)
    {
        readiness?.RequireReady();
        if (readiness is not null && (File.Exists(expectedPath + ".restore.json") || File.Exists(expectedPath + ".migration.json")))
            throw new InvalidOperationException("Database recovery is pending. Restart Arvi.AI before accessing stored data.");
        var target = new SqliteConnectionStringBuilder(connection.ConnectionString);
        if (!string.Equals(expectedPath, target.DataSource,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("The SQLite connection target differs from the validated database path.");

        if (target.Mode == SqliteOpenMode.Memory)
            throw new IOException("The database policy requires a file-backed SQLite connection.");

        // EF uses read-only probes when inspecting a migration target.
        ((SqliteConnection)connection).DefaultTimeout = options.CommandTimeoutSeconds;
        DatabasePathProvider.CheckFiles(expectedPath);
    }

    private void ConfigureConnection(DbConnection connection)
    {
        Execute(connection, "PRAGMA foreign_keys=ON;");
        Execute(connection, "PRAGMA synchronous=FULL;");
        // Microsoft.Data.Sqlite initializes its native busy handling during open.
        var milliseconds = (options.CommandTimeoutSeconds * 1000).ToString(CultureInfo.InvariantCulture);
        Execute(connection, $"PRAGMA busy_timeout={milliseconds};");
    }

    private void Execute(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandTimeout = options.CommandTimeoutSeconds;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
