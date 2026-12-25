using System.Security.AccessControl;
using System.Security.Principal;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using Arvi.Infrastructure;
using Arvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Persistence;

[TestClass]
public sealed class DatabaseManagementTests
{
    [TestMethod]
    public async Task VerifiedWalSnapshotRestoresActualRecordsAndSettingsAfterRestart()
    {
        using var profile = new Profile();
        Guid conversation;
        BackupMetadata backup;
        using (var services = profile.Build())
        {
            await Initialize(services);
            conversation = (await services.GetRequiredService<IConversationRepository>().CreateAsync()).Id;
            await services.GetRequiredService<IMessageRepository>().AddAsync(
                new ChatMessage(Guid.NewGuid(), conversation, MessageRole.User, "Unicode 🦊\nbacked up", DateTimeOffset.UtcNow));
            await services.GetRequiredService<IUserSettingsRepository>().UpsertAsync(new Dictionary<string, string> { ["test.value"] = "original" });
            var watch = Stopwatch.StartNew();
            backup = await services.GetRequiredService<IDatabaseBackupService>().CreateAsync(BackupKind.Manual);
            Console.WriteLine($"Backup of one conversation, one message and one setting: {watch.Elapsed.TotalMilliseconds:F1} ms");
            Assert.IsTrue(backup.Verified);
            var file = Path.Combine(services.GetRequiredService<IDatabaseBackupService>().BackupDirectory, backup.Filename);
            using (var stream = File.OpenRead(file)) Assert.AreEqual(backup.Sha256, Convert.ToHexString(SHA256.HashData(stream)));
            await services.GetRequiredService<IConversationRepository>().DeleteAsync(conversation);
            await services.GetRequiredService<IUserSettingsRepository>().UpsertAsync(new Dictionary<string, string> { ["test.value"] = "later" });
            var restore = await services.GetRequiredService<IDatabaseRestoreService>().StageAsync(backup.Id, null);
            Assert.IsTrue(restore.RestartRequired);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                services.GetRequiredService<IConversationRepository>().CreateAsync());
            Assert.IsTrue((await services.GetRequiredService<IDatabaseBackupService>().ListAsync()).Any(item => item.Kind == BackupKind.PreRestore));
        }
        using var restarted = profile.Build();
        await Initialize(restarted);
        Assert.IsNotNull(await restarted.GetRequiredService<IConversationRepository>().GetAsync(conversation));
        Assert.AreEqual("Unicode 🦊\nbacked up", (await restarted.GetRequiredService<IMessageRepository>().ListAsync(conversation, null, 50)).Single().Content);
        Assert.AreEqual("original", await restarted.GetRequiredService<IUserSettingsRepository>().GetAsync("test.value"));
        Assert.IsFalse(File.Exists(profile.File + ".restore.json"));
        Assert.IsTrue(Directory.GetFiles(profile.Data, "*.recovery-*").Length > 0);
    }

    [TestMethod]
    public async Task AutomaticSchedulePersistsAndRetentionPreservesManualBackups()
    {
        using var profile = new Profile();
        Guid manual;
        using (var services = profile.Build())
        {
            await Initialize(services);
            var backups = services.GetRequiredService<IDatabaseBackupService>();
            manual = (await backups.CreateAsync(BackupKind.Manual)).Id;
            var maintenance = services.GetRequiredService<IDatabaseMaintenanceService>();
            await maintenance.SetPolicyAsync(new(true, 1, 2));
            await maintenance.RunAutomaticAsync();
            await maintenance.RunAutomaticAsync();
            Assert.AreEqual(2, (await backups.ListAsync()).Count);
            // Age only synthetic catalog timestamps, leaving real clocks alone.
            foreach (var catalog in Directory.GetFiles(backups.BackupDirectory, "*.json"))
            {
                var item = JsonSerializer.Deserialize<BackupMetadata>(await File.ReadAllTextAsync(catalog))!;
                if (item.Kind == BackupKind.Automatic)
                    await File.WriteAllTextAsync(catalog, JsonSerializer.Serialize(item with { CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-3) }));
            }
            await maintenance.RunAutomaticAsync();
            foreach (var catalog in Directory.GetFiles(backups.BackupDirectory, "*.json"))
            {
                var item = JsonSerializer.Deserialize<BackupMetadata>(await File.ReadAllTextAsync(catalog))!;
                if (item.Kind == BackupKind.Automatic)
                    await File.WriteAllTextAsync(catalog, JsonSerializer.Serialize(item with { CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-2) }));
            }
            await maintenance.RunAutomaticAsync();
            Assert.AreEqual(2, (await backups.ListAsync()).Count(item => item.Kind == BackupKind.Automatic));
            Assert.IsTrue((await backups.ListAsync()).Any(item => item.Id == manual));
        }
        using var restarted = profile.Build();
        await Initialize(restarted);
        await restarted.GetRequiredService<IDatabaseMaintenanceService>().RunAutomaticAsync();
        Assert.AreEqual(3, (await restarted.GetRequiredService<IDatabaseBackupService>().ListAsync()).Count);
    }

    [TestMethod]
    public async Task FailedPublicationAndCancellationNeverPublishUsableBackup()
    {
        using var profile = new Profile();
        var faults = new Faults();
        using var services = profile.Build(faults);
        await Initialize(services);
        var backups = services.GetRequiredService<IDatabaseBackupService>();
        faults.Publish = () => throw new IOException("Injected disk exhaustion");
        await Assert.ThrowsExceptionAsync<IOException>(() => backups.CreateAsync(BackupKind.Manual));
        Assert.IsEmpty(await backups.ListAsync());
        Assert.IsEmpty(Directory.GetFiles(backups.BackupDirectory, "*.tmp"));
        faults.Publish = null;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => backups.CreateAsync(BackupKind.Manual, cancellation.Token));
        Assert.IsEmpty(await backups.ListAsync());
    }

    [TestMethod]
    public async Task TamperedExternalAndNewerSchemasAreRejected()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var backups = services.GetRequiredService<IDatabaseBackupService>();
        var item = await backups.CreateAsync(BackupKind.Manual);
        Console.WriteLine($"Synthetic backup filename: {item.Filename}");
        var file = Path.Combine(backups.BackupDirectory, item.Filename);
        await File.AppendAllTextAsync(file, "tamper");
        await Assert.ThrowsExceptionAsync<IOException>(() => services.GetRequiredService<IDatabaseRestoreService>().StageAsync(item.Id, null));
        Assert.IsFalse(File.Exists(profile.File + ".restore.json"));

        var external = Path.Combine(profile.Root, "external.db");
        await File.WriteAllTextAsync(external, "invalid SQLite");
        await Assert.ThrowsExceptionAsync<SqliteException>(() => services.GetRequiredService<IDatabaseRestoreService>().StageAsync(null, external));
        File.Delete(external);
        var valid = await backups.CreateAsync(BackupKind.Manual);
        File.Copy(Path.Combine(backups.BackupDirectory, valid.Filename), external);
        using (var db = new SqliteConnection($"Data Source={external};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO __EFMigrationsHistory VALUES ('99999999999999_Future', '99.0');";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => services.GetRequiredService<IDatabaseRestoreService>().StageAsync(null, external));
    }

    [TestMethod]
    public async Task RestoreWaitsForActiveConnectionAndResumesAfterInterruptedReplacement()
    {
        using var profile = new Profile();
        Guid id;
        var hooks = new Faults();
        using (var services = profile.Build(hooks))
        {
            await Initialize(services);
            id = (await services.GetRequiredService<IConversationRepository>().CreateAsync()).Id;
            var backup = await services.GetRequiredService<IDatabaseBackupService>().CreateAsync(BackupKind.Manual);
            await using var active = await services.GetRequiredService<IDbContextFactory<ArviDbContext>>().CreateDbContextAsync();
            await active.Database.OpenConnectionAsync();
            var restoring = services.GetRequiredService<IDatabaseRestoreService>().StageAsync(backup.Id, null);
            await Task.Delay(120);
            Assert.IsFalse(restoring.IsCompleted);
            await active.DisposeAsync();
            Assert.IsTrue((await restoring).RestartRequired);
        }
        hooks.AfterReplace = () => throw new IOException("Injected termination after atomic replacement");
        using (var interrupted = profile.Build(hooks))
        {
            Assert.AreEqual(DatabaseStatus.RecoveryRequired,
                (await interrupted.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        }
        hooks.AfterReplace = null;
        using var resumed = profile.Build(hooks);
        await Initialize(resumed);
        Assert.IsNotNull(await resumed.GetRequiredService<IConversationRepository>().GetAsync(id));
    }

    [TestMethod]
    public async Task PendingMigrationRequiresBackupAndFailureBlocksRepeatedAttempts()
    {
        using var profile = new Profile();
        using (var baseline = new ArviDbContextFactory().CreateDbContext(["--database", profile.File]))
            await baseline.GetService<IMigrator>().MigrateAsync("20261225134941_InitialDatabase");
        var hooks = new Faults { Migrate = () => throw new IOException("Injected migration failure") };
        using (var services = profile.Build(hooks))
        {
            var init = services.GetRequiredService<IDatabaseInitializer>();
            Assert.AreEqual(DatabaseStatus.RecoveryRequired, (await init.InitializeAsync()).Status);
            Assert.IsTrue(File.Exists(profile.File + ".migration.json"));
            var catalog = await services.GetRequiredService<IDatabaseBackupService>().ListAsync();
            Assert.AreEqual(BackupKind.PreMigration, catalog.Single().Kind);
            Assert.AreEqual(DatabaseStatus.RecoveryRequired, (await init.InitializeAsync()).Status);
            Assert.AreEqual(1, (await services.GetRequiredService<IDatabaseBackupService>().ListAsync()).Count);
            hooks.Migrate = null;
            await services.GetRequiredService<IDatabaseRestoreService>().StageAsync(catalog.Single().Id, null);
        }
        using var restarted = profile.Build(hooks);
        await Initialize(restarted);
        Assert.IsFalse(File.Exists(profile.File + ".migration.json"));
    }

    [TestMethod]
    public async Task BackupFailurePreventsMigrationAndHealthAndCatalogRemainAvailable()
    {
        using var profile = new Profile();
        using (var baseline = new ArviDbContextFactory().CreateDbContext(["--database", profile.File]))
            await baseline.GetService<IMigrator>().MigrateAsync("20261225134941_InitialDatabase");
        var hooks = new Faults { Publish = () => throw new IOException("Injected storage failure") };
        using var services = profile.Build(hooks);
        Assert.AreEqual(DatabaseStatus.Unavailable, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        Assert.IsEmpty(await services.GetRequiredService<IDatabaseBackupService>().ListAsync());
        using var raw = new SqliteConnection($"Data Source={profile.File};Pooling=False;Mode=ReadOnly");
        raw.Open();
        using var query = raw.CreateCommand();
        query.CommandText = "SELECT count(*) FROM __EFMigrationsHistory";
        Assert.AreEqual(1L, query.ExecuteScalar());
        var health = await services.GetRequiredService<IDatabaseHealthService>().CheckAsync();
        Assert.AreEqual(1, health.PendingMigrations.Length);
    }

    [TestMethod]
    public async Task ConcurrentReadersAndWritersProduceVerifiedSnapshot()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var conversations = services.GetRequiredService<IConversationRepository>();
        var messages = services.GetRequiredService<IMessageRepository>();
        var conversation = await conversations.CreateAsync();
        var work = Enumerable.Range(0, 12).Select(index => messages.AddAsync(
            new ChatMessage(Guid.NewGuid(), conversation.Id, MessageRole.User, $"Synthetic {index}", DateTimeOffset.UtcNow))).ToArray();
        var reads = Enumerable.Range(0, 8).Select(_ => conversations.ListAsync(0, 50)).ToArray();
        var backup = services.GetRequiredService<IDatabaseBackupService>().CreateAsync(BackupKind.Manual);
        await Task.WhenAll(work);
        await Task.WhenAll(reads);
        Assert.IsTrue((await backup).Verified);
        Assert.AreEqual(12, await messages.CountAsync(conversation.Id));
        Assert.AreEqual("ok", (await services.GetRequiredService<IDatabaseHealthService>().CheckAsync(true)).Integrity);
    }

    [TestMethod]
    public async Task RecoveryCatalogRemainsReadableAfterActiveDatabaseCorruption()
    {
        using var profile = new Profile();
        Guid id;
        BackupMetadata backup;
        using (var services = profile.Build())
        {
            await Initialize(services);
            id = (await services.GetRequiredService<IConversationRepository>().CreateAsync()).Id;
            backup = await services.GetRequiredService<IDatabaseBackupService>().CreateAsync(BackupKind.Manual);
        }
        SqliteConnection.ClearAllPools();
        await System.IO.File.WriteAllTextAsync(profile.File, "corrupted active database");
        using (var broken = profile.Build())
        {
            Assert.AreEqual(DatabaseStatus.InvalidDatabase,
                (await broken.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            Assert.AreEqual(1, (await broken.GetRequiredService<IDatabaseBackupService>().ListAsync()).Count);
            await broken.GetRequiredService<IDatabaseRestoreService>().StageAsync(backup.Id, null);
        }
        using var repaired = profile.Build();
        await Initialize(repaired);
        Assert.IsNotNull(await repaired.GetRequiredService<IConversationRepository>().GetAsync(id));
        Assert.IsTrue(Directory.GetFiles(profile.Data, "*.recovery-*").Length > 0);
    }

    [TestMethod]
    public async Task ReplacementValidationFailureRestoresOriginalAndPreservesFailedState()
    {
        using var profile = new Profile();
        var hooks = new Faults();
        Guid newer;
        using (var services = profile.Build())
        {
            await Initialize(services);
            var backup = await services.GetRequiredService<IDatabaseBackupService>().CreateAsync(BackupKind.Manual);
            newer = (await services.GetRequiredService<IConversationRepository>().CreateAsync()).Id;
            await services.GetRequiredService<IDatabaseRestoreService>().StageAsync(backup.Id, null);
        }
        hooks.AfterReplace = () => System.IO.File.WriteAllText(profile.File, "injected invalid replacement");
        using (var failed = profile.Build(hooks))
        {
            Assert.AreEqual(DatabaseStatus.RecoveryRequired,
                (await failed.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            Assert.IsTrue(Directory.GetFiles(profile.Data, "*.failed-*").Length > 0);
        }
        using var raw = new SqliteConnection($"Data Source={profile.File};Pooling=False;Mode=ReadOnly");
        raw.Open();
        using var command = raw.CreateCommand();
        command.CommandText = "SELECT count(*) FROM Conversations WHERE Id=$id";
        command.Parameters.AddWithValue("$id", newer);
        Assert.AreEqual(1L, command.ExecuteScalar());
    }

    [TestMethod]
    public async Task CatalogIgnoresIncompleteAndUntrustedEntries()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var backups = services.GetRequiredService<IDatabaseBackupService>();
        var item = await backups.CreateAsync(BackupKind.Manual);
        var catalog = Path.Combine(backups.BackupDirectory, item.Filename + ".json");
        await System.IO.File.WriteAllTextAsync(catalog, JsonSerializer.Serialize(item with { Filename = "../outside.db" }));
        await System.IO.File.WriteAllTextAsync(Path.Combine(backups.BackupDirectory, "arvi-invalid.db.json"), "{malformed");
        await System.IO.File.WriteAllTextAsync(Path.Combine(backups.BackupDirectory, "arvi-incomplete.db"), "unpublished");
        Assert.IsEmpty(await backups.ListAsync());
        Assert.IsTrue(System.IO.File.Exists(Path.Combine(backups.BackupDirectory, "arvi-incomplete.db")));
    }

    [TestMethod]
    public async Task MaintenanceCancellationReleasesWaitingWriterWithoutBlockingReaders()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var coordinator = services.GetRequiredService<IDatabaseOperationCoordinator>();
        using var reader = await coordinator.EnterAsync(false);
        using var anotherReader = await coordinator.EnterAsync(false);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        try
        {
            using var blocked = await coordinator.EnterAsync(true, cancellation.Token);
            Assert.Fail("Exclusive maintenance must wait for readers.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }
    [TestMethod]
    public async Task DeniedBackupDirectoryDoesNotPublishCatalog()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var backups = services.GetRequiredService<IDatabaseBackupService>();
        var directory = Directory.CreateDirectory(backups.BackupDirectory);
        var original = directory.GetAccessControl();
        var restricted = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles, AccessControlType.Deny));
        directory.SetAccessControl(restricted);
        try
        {
            try
            {
                await backups.CreateAsync(BackupKind.Manual);
                Assert.Fail("A denied backup directory must prevent publication.");
            }
            catch (SqliteException error) { Assert.AreEqual(14, error.SqliteErrorCode); }
            catch (UnauthorizedAccessException) { }
            Assert.IsEmpty(await backups.ListAsync());
        }
        finally { directory.SetAccessControl(original); }
    }

    [TestMethod]
    public async Task AnotherProcessCannotEnterExclusiveMaintenanceWhileAReaderIsActive()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var path = profile.File + ".maintenance";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        start.Environment["ARVI_MAINTENANCE_TEST"] = path;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("$f=[IO.File]::Open($env:ARVI_MAINTENANCE_TEST,'Open','Read','Read'); try { [Console]::WriteLine('ready'); [Console]::Out.Flush(); Start-Sleep -Seconds 2 } finally { $f.Dispose() }");
        using var child = Process.Start(start)!;
        try
        {
            Assert.AreEqual("ready", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            try
            {
                using var lease = await services.GetRequiredService<IDatabaseOperationCoordinator>().EnterAsync(true, timeout.Token);
                Assert.Fail("A maintenance writer bypassed another process's shared lock.");
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
            await child.WaitForExitAsync();
            using var acquired = await services.GetRequiredService<IDatabaseOperationCoordinator>().EnterAsync(true);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }
    [TestMethod]
    public async Task CompleteOrphanSnapshotCanRebuildItsCatalogAfterInterruptedPublication()
    {
        using var profile = new Profile();
        using var services = profile.Build();
        await Initialize(services);
        var backups = services.GetRequiredService<IDatabaseBackupService>();
        var item = await backups.CreateAsync(BackupKind.Manual);
        System.IO.File.Delete(Path.Combine(backups.BackupDirectory, item.Filename + ".json"));
        StringAssert.Matches(item.Filename, new System.Text.RegularExpressions.Regex(
            @"\Aarvi-(Manual|Automatic|PreMigration|PreRestore|Recovery)-\d{8}T\d{9}Z-([a-f0-9]{32})\.db\z"));
        var catalog = await backups.ListAsync();
        Assert.IsTrue(System.IO.File.Exists(Path.Combine(backups.BackupDirectory, item.Filename + ".json")),
            "The valid orphan should receive metadata.");
        var recovered = catalog.Single();
        Assert.AreEqual(item.Id, recovered.Id);
        Assert.AreEqual(item.Sha256, recovered.Sha256);
        Assert.IsTrue(recovered.Verified);
    }
    [TestMethod]
    public async Task MeasuresPopulatedManagementOperations()
    {
        using var profile = new Profile();
        var watch = Stopwatch.StartNew();
        using (var services = profile.Build())
        {
            await Initialize(services);
            Console.WriteLine($"Initialization: {watch.Elapsed.TotalMilliseconds:F1} ms");
            var conversations = services.GetRequiredService<IConversationRepository>();
            var messages = services.GetRequiredService<IMessageRepository>();
            for (var index = 0; index < 20; index++)
            {
                var conversation = await conversations.CreateAsync();
                for (var sequence = 0; sequence < 3; sequence++)
                    await messages.AddAsync(new ChatMessage(Guid.NewGuid(), conversation.Id, MessageRole.User,
                        "Synthetic performance sample", DateTimeOffset.UtcNow));
            }
            watch.Restart();
            var backup = await services.GetRequiredService<IDatabaseBackupService>().CreateAsync(BackupKind.Manual);
            Console.WriteLine($"Backup, 20 conversations / 60 messages: {watch.Elapsed.TotalMilliseconds:F1} ms; {backup.Size} bytes");
            watch.Restart();
            var health = await services.GetRequiredService<IDatabaseHealthService>().CheckAsync(true);
            Assert.AreEqual(60L, health.Messages);
            Console.WriteLine($"Full integrity and statistics: {watch.Elapsed.TotalMilliseconds:F1} ms");
            watch.Restart();
            await conversations.ListAsync(0, 50);
            Console.WriteLine($"Conversation page: {watch.Elapsed.TotalMilliseconds:F1} ms");
            watch.Restart();
            await services.GetRequiredService<IDatabaseRestoreService>().StageAsync(backup.Id, null);
            Console.WriteLine($"Restore staging and pre-restore backup: {watch.Elapsed.TotalMilliseconds:F1} ms");
        }
        watch.Restart();
        using var restarted = profile.Build();
        await Initialize(restarted);
        Console.WriteLine($"Replacement and reinitialization: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.AreEqual(20, (await restarted.GetRequiredService<IConversationRepository>().ListAsync(0, 50)).Count);
    }

    private static async Task Initialize(ServiceProvider services)
    {
        var result = await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
        Assert.AreEqual(DatabaseStatus.Ready, result.Status);
    }

    private sealed class Faults : DatabaseManagementHooks
    {
        public Action? Publish { get; set; }
        public Action? AfterReplace { get; set; }
        public Action? Migrate { get; set; }
        public override void BeforeBackupPublication() => Publish?.Invoke();
        public override void AfterRestoreReplacement() => AfterReplace?.Invoke();
        public override void BeforeMigration() => Migrate?.Invoke();
    }

    private sealed class Profile : IApplicationPaths, IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"Arvi-management-{Guid.NewGuid():N}");
        public string DataDirectory => Root;
        public string Data => Path.Combine(Root, "Data");
        public string File => Path.Combine(Data, "arvi.db");
        public ServiceProvider Build(DatabaseManagementHooks? hooks = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IApplicationPaths>(this);
            services.AddArviDatabase();
            if (hooks is not null) services.AddSingleton(hooks);
            return services.BuildServiceProvider(validateScopes: true);
        }
        public void Dispose()
        {
            using var key = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = File, Mode = SqliteOpenMode.ReadWriteCreate, ForeignKeys = true,
                Pooling = true, DefaultTimeout = 30, Cache = SqliteCacheMode.Default
            }.ToString());
            SqliteConnection.ClearPool(key);
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}
