using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Arvi.Infrastructure.Persistence;

internal sealed class SqliteConnectionInterceptor(string expectedPath, DatabaseOptions options,
                                                  DatabaseReadiness? readiness) : DbConnectionInterceptor
{
    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData,
                                                         InterceptionResult result)
    {
        VerifyTarget(connection);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
        ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        VerifyTarget(connection);
        return ValueTask.FromResult(result);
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
