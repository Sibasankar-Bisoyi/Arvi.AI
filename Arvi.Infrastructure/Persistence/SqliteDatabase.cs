using Arvi.Application.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence;

internal static class SqliteDatabase
{
    public static string ConnectionString(string path, DatabaseOptions options) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            ForeignKeys = true,
            Pooling = true,
            DefaultTimeout = options.CommandTimeoutSeconds
        }.ToString();

    public static void Configure(DbContextOptionsBuilder builder, string path, DatabaseOptions options,
                                 DatabaseReadiness? readiness = null, Arvi.Application.Interfaces.IDatabaseOperationCoordinator? coordinator = null)
    {
        builder.UseSqlite(ConnectionString(path, options), sqlite =>
        {
            sqlite.MigrationsAssembly(typeof(ArviDbContext).Assembly.GetName().Name!);
            sqlite.CommandTimeout(options.CommandTimeoutSeconds);
        });
        builder.AddInterceptors(new SqliteConnectionInterceptor(path, options, readiness, coordinator));
    }
}

internal sealed class DatabaseReadiness
{
    private volatile DatabaseInitializationResult _current = new(DatabaseStatus.NotStarted, TimeSpan.Zero);

    public DatabaseInitializationResult Current
    {
        get => _current;
        set => _current = value;
    }

    public void RequireReady()
    {
        if (Current.Status != DatabaseStatus.Ready)
            throw new InvalidOperationException("Database operations require successful initialization.");
    }
}
