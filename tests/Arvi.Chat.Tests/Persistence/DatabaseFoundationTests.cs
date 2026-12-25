using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Arvi.Application.Interfaces;
using Arvi.Infrastructure;
using Arvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Persistence;

[TestClass]
public sealed class DatabaseFoundationTests
{
    [TestMethod]
    public async Task CreatesDirectoryAndDatabaseAndAppliesBaselineWithEffectivePragmas()
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        var initializer = services.GetRequiredService<IDatabaseInitializer>();
        Assert.AreEqual(DatabaseStatus.NotStarted, initializer.Current.Status);
        Assert.IsFalse(Directory.Exists(profile.DatabaseDirectory));

        var result = await initializer.InitializeAsync();
        Assert.AreEqual(DatabaseStatus.Ready, result.Status);
        Assert.IsTrue(File.Exists(profile.DatabaseFile));
        Assert.IsTrue(result.Duration > TimeSpan.Zero);

        var factory = services.GetRequiredService<IDbContextFactory<ArviDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await context.Database.OpenConnectionAsync();
        var connection = context.Database.GetDbConnection();
        Assert.AreEqual("wal", Scalar(connection, "PRAGMA journal_mode"));
        Assert.AreEqual(1L, Scalar(connection, "PRAGMA foreign_keys"));
        Assert.AreEqual(30000L, Scalar(connection, "PRAGMA busy_timeout"));
        Assert.AreEqual(2L, Scalar(connection, "PRAGMA synchronous"));
        var connectionOptions = new SqliteConnectionStringBuilder(connection.ConnectionString);
        Assert.IsTrue(connectionOptions.Pooling);
        Assert.AreEqual(SqliteOpenMode.ReadWriteCreate, connectionOptions.Mode);
        Assert.AreEqual(SqliteCacheMode.Default, connectionOptions.Cache);
        Assert.AreEqual(30, connectionOptions.DefaultTimeout);
        var baseline = (await context.Database.GetAppliedMigrationsAsync()).Single();
        StringAssert.EndsWith(baseline, "_InitialDatabase");
        Assert.AreEqual(1L, Scalar(connection, "SELECT count(*) FROM __EFMigrationsHistory"));
        Assert.AreEqual(0L, Scalar(connection,
            "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EF%'"));
        Console.WriteLine($"First creation and migration: {result.Duration.TotalMilliseconds:F1} ms");
    }

    [TestMethod]
    public async Task FactoryBlocksConnectionBeforeInitializationAndCreatesIndependentContexts()
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        var factory = services.GetRequiredService<IDbContextFactory<ArviDbContext>>();

        await using (var blocked = await factory.CreateDbContextAsync())
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => blocked.Database.OpenConnectionAsync());
        Assert.IsFalse(File.Exists(profile.DatabaseFile));

        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        await using var first = await factory.CreateDbContextAsync();
        await using var second = await factory.CreateDbContextAsync();
        Assert.AreNotSame(first, second);
        Assert.AreNotSame(first.Database.GetDbConnection(), second.Database.GetDbConnection());

        await first.Database.OpenConnectionAsync();
        var connection = first.Database.GetDbConnection();
        using (var change = connection.CreateCommand())
        {
            change.CommandText = "PRAGMA busy_timeout=1;";
            change.ExecuteNonQuery();
        }
        await first.DisposeAsync();
        Assert.AreEqual(System.Data.ConnectionState.Closed, connection.State);
        await second.Database.OpenConnectionAsync();
        Assert.AreEqual(30000L, Scalar(second.Database.GetDbConnection(), "PRAGMA busy_timeout"));
    }

    [TestMethod]
    public async Task ConcurrentInitializationIsIdempotentAndNewServiceProviderReusesDatabase()
    {
        using var profile = new DatabaseProfile();
        using (var services = profile.BuildServices())
        {
            var initializer = services.GetRequiredService<IDatabaseInitializer>();
            var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => initializer.InitializeAsync()));
            Assert.IsTrue(results.All(result => result.Status == DatabaseStatus.Ready));
            Assert.IsTrue(results.All(result => ReferenceEquals(results[0], result)));
        }

        using var restarted = profile.BuildServices();
        var init = await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
        Assert.AreEqual(DatabaseStatus.Ready, init.Status);
        await using var db = await restarted.GetRequiredService<IDbContextFactory<ArviDbContext>>().CreateDbContextAsync();
        Assert.AreEqual(1, (await db.Database.GetAppliedMigrationsAsync()).Count());
        Assert.IsEmpty(await db.Database.GetPendingMigrationsAsync());
        Console.WriteLine($"Existing database initialization: {init.Duration.TotalMilliseconds:F1} ms");
    }

    [TestMethod]
    public async Task InvalidAndRedirectedLocationsDoNotCreateDatabaseFiles()
    {
        using var profile = new DatabaseProfile();
        foreach (var invalidPath in new[] { "relative", Path.Combine(profile.DataDirectory, "..", "invalid") })
        {
            using var services = profile.BuildServices(dataDirectory: invalidPath);
            Assert.AreEqual(DatabaseStatus.Unavailable,
                (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        }

        Directory.CreateDirectory(profile.DatabaseFile);
        using var redirected = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Unavailable,
            (await redirected.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        Assert.IsTrue(Directory.Exists(profile.DatabaseFile));
    }

    [TestMethod]
    public async Task ReadOnlyDirectoryReturnsUnavailableWithoutCreatingDatabase()
    {
        using var profile = new DatabaseProfile();
        var directory = Directory.CreateDirectory(profile.DatabaseDirectory);
        var original = directory.GetAccessControl();
        var restricted = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles,
                                                          AccessControlType.Deny));
        directory.SetAccessControl(restricted);

        try
        {
            using var services = profile.BuildServices();
            Assert.AreEqual(DatabaseStatus.Unavailable,
                (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            Assert.IsFalse(File.Exists(profile.DatabaseFile));
        }
        finally
        {
            directory.SetAccessControl(original);
        }
    }

    [TestMethod]
    public async Task CorruptedDatabaseIsPreserved()
    {
        using var profile = new DatabaseProfile();
        Directory.CreateDirectory(profile.DatabaseDirectory);
        var content = "isolated file with invalid SQLite contents"u8.ToArray();
        await File.WriteAllBytesAsync(profile.DatabaseFile, content);

        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.InvalidDatabase,
            (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        await using var preserved = new FileStream(profile.DatabaseFile, FileMode.Open, FileAccess.Read,
                                                   FileShare.ReadWrite | FileShare.Delete);
        using var bytes = new MemoryStream();
        await preserved.CopyToAsync(bytes);
        CollectionAssert.AreEqual(content, bytes.ToArray());
    }

    [TestMethod]
    [Timeout(15000)]
    public async Task WriteLockReturnsBusyAndInitializationCanRetryAfterUnlock()
    {
        using var profile = new DatabaseProfile();
        Directory.CreateDirectory(profile.DatabaseDirectory);
        using var external = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = profile.DatabaseFile,
            Pooling = false
        }.ToString());
        external.Open();
        Assert.AreEqual("wal", Scalar(external, "PRAGMA journal_mode=WAL"));
        Scalar(external, "BEGIN IMMEDIATE");

        using var services = profile.BuildServices(new DatabaseOptions
        {
            CommandTimeoutSeconds = 1,
            InitializationTimeout = TimeSpan.FromSeconds(4)
        });
        var initializer = services.GetRequiredService<IDatabaseInitializer>();
        var watch = Stopwatch.StartNew();
        var blocked = await initializer.InitializeAsync();
        Assert.AreEqual(DatabaseStatus.Busy, blocked.Status);
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(10));

        Scalar(external, "ROLLBACK");
        Assert.AreEqual(DatabaseStatus.Ready, (await initializer.InitializeAsync()).Status);
    }

    [TestMethod]
    [Timeout(15000)]
    public async Task CancelledWaitForAbandonedMigrationLockDoesNotDeleteLockOrDatabase()
    {
        using var profile = new DatabaseProfile();
        Directory.CreateDirectory(profile.DatabaseDirectory);
        using (var setup = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = profile.DatabaseFile, Pooling = false }.ToString()))
        {
            setup.Open();
            Scalar(setup, """
                CREATE TABLE "__EFMigrationsLock" ("Id" INTEGER PRIMARY KEY, "Timestamp" TEXT NOT NULL);
                INSERT INTO "__EFMigrationsLock" VALUES (1, '2020-01-01 00:00:00');
                """);
        }

        using var services = profile.BuildServices();
        var initializer = services.GetRequiredService<IDatabaseInitializer>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        try
        {
            await initializer.InitializeAsync(cancellation.Token);
            Assert.Fail("Initialization should observe cancellation while waiting on the migration lock.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Assert.AreEqual(DatabaseStatus.Cancelled, initializer.Current.Status);
        }

        using var verify = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = profile.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        verify.Open();
        Assert.AreEqual(1L, Scalar(verify, "SELECT count(*) FROM __EFMigrationsLock"));
    }

    [TestMethod]
    public void DesignTimeFactoryRequiresExplicitTemporaryFile()
    {
        using var profile = new DatabaseProfile();
        var factory = new ArviDbContextFactory();
        Assert.ThrowsException<ArgumentException>(() => factory.CreateDbContext([]));
        Assert.ThrowsException<IOException>(() => factory.CreateDbContext(["--database", "relative.db"]));
        var outsideTemp = Path.Combine(Path.GetPathRoot(profile.DataDirectory)!, "outside-temp", "arvi.db");
        Assert.ThrowsException<IOException>(() => factory.CreateDbContext(["--database", outsideTemp]));

        using var context = factory.CreateDbContext(["--database", profile.DatabaseFile]);
        Assert.IsTrue(Directory.Exists(profile.DatabaseDirectory));
        Assert.IsFalse(File.Exists(profile.DatabaseFile));
        Assert.IsFalse(context.Database.HasPendingModelChanges());
    }

    private static object? Scalar(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class DatabaseProfile : IApplicationPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), $"Arvi-db-tests-{Guid.NewGuid():N}");
        public string DatabaseDirectory => Path.Combine(DataDirectory, "Data");
        public string DatabaseFile => Path.Combine(DatabaseDirectory, "arvi.db");

        public ServiceProvider BuildServices(DatabaseOptions? options = null, string? dataDirectory = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IApplicationPaths>(dataDirectory is null ? this : new OverridePaths(dataDirectory));
            services.AddArviDatabase(options);
            return services.BuildServiceProvider(validateScopes: true);
        }

        public void Dispose()
        {
            // Clear only this profile's pools so Windows releases the database and WAL/SHM handles.
            foreach (var timeout in new[] { 1, 30 })
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = DatabaseFile, Mode = SqliteOpenMode.ReadWriteCreate, ForeignKeys = true,
                    Pooling = true, DefaultTimeout = timeout, Cache = SqliteCacheMode.Default
                }.ToString());
                SqliteConnection.ClearPool(connection);
            }

            if (Directory.Exists(DataDirectory))
            {
                // Isolation root is an absolute, randomly named directory owned by this test profile.
                Directory.Delete(DataDirectory, recursive: true);
            }
        }

        private sealed record OverridePaths(string DataDirectory) : IApplicationPaths;
    }
}
