using Arvi.Chat.Tests.Settings;
using Arvi.Desktop.Services;
using Arvi.Desktop.Controls;
using Arvi.Desktop.ViewModels;
using Arvi.Infrastructure.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using Arvi.Application.Abstractions.Persistence;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Services.Prompts;
using Arvi.Application.Services.Context;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
        var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
        var baseline = applied[0];
        StringAssert.EndsWith(applied[1], "_AddInitialDatabaseModules");
        StringAssert.EndsWith(baseline, "_InitialDatabase");
        StringAssert.EndsWith(applied[2], "_InferenceSettings");
        Assert.AreEqual(3L, Scalar(connection, "SELECT count(*) FROM __EFMigrationsHistory"));
        Assert.AreEqual(5L, Scalar(connection,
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
        Assert.AreEqual(3, (await db.Database.GetAppliedMigrationsAsync()).Count());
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

    [TestMethod]
    public async Task RepositoriesPreserveOrderingIdempotencyArchivesAndCascadeAcrossProviders()
    {
        using var profile = new DatabaseProfile();
        Guid id;
        using (var services = profile.BuildServices())
        {
            Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            var conversations = services.GetRequiredService<IConversationRepository>();
            var messages = services.GetRequiredService<IMessageRepository>();
            id = (await conversations.CreateAsync()).Id;
            await conversations.CreateAsync();
            Assert.AreEqual(1, (await conversations.ListAsync(1, 1)).Count);
            var first = new ChatMessage(Guid.NewGuid(), id, MessageRole.User, "Unicode 🦊\nsecond line", DateTimeOffset.UtcNow);
            var attempts = await Task.WhenAll(messages.AddAsync(first), messages.AddAsync(first));
            Assert.AreEqual(attempts[0], attempts[1]);
            Assert.AreEqual("Unicode 🦊 second line", (await conversations.GetAsync(id))!.Title);
            var stopwatch = Stopwatch.StartNew();
            var added = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
                messages.AddAsync(new ChatMessage(Guid.NewGuid(), id, MessageRole.Assistant, $"Reply {index}", DateTimeOffset.UtcNow))));
            Console.WriteLine($"Eight concurrent message writes: {stopwatch.Elapsed.TotalMilliseconds:F1} ms");
            Assert.AreEqual(8, added.Select(item => item!.SequenceNumber).Distinct().Count());
            await conversations.RenameAsync(id, "Manual title");
            Assert.IsTrue(await conversations.SetArchivedAsync(id, true));
            Assert.AreEqual(id, (await conversations.ListAsync(0, 50, archived: true)).Single().Id);
            Assert.AreEqual(9, await messages.CountAsync(id));
            Assert.IsTrue(await conversations.SetArchivedAsync(id, false));
        }

        using var restarted = profile.BuildServices();
        await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
        var history = restarted.GetRequiredService<IConversationRepository>();
        var persisted = restarted.GetRequiredService<IMessageRepository>();
        Assert.AreEqual("Manual title", (await history.GetAsync(id))!.Title);
        var page = await persisted.ListAsync(id, null, 3);
        CollectionAssert.AreEqual(new long[] { 7, 8, 9 }, page.Select(message => message.SequenceNumber).ToArray());
        var older = await persisted.ListAsync(id, page[0].SequenceNumber, 50);
        Assert.AreEqual("Unicode 🦊\nsecond line", older[0].Content);
        Assert.IsTrue(await persisted.UpdateStatusAsync(older[0].Id, MessageStatus.Cancelled));
        Assert.AreEqual(MessageStatus.Cancelled, (await persisted.GetAsync(older[0].Id))!.Status);
        await history.DeleteAsync(id);
        Assert.AreEqual(0, await persisted.CountAsync(id));
        Assert.IsNull(await persisted.AddAsync(new ChatMessage(Guid.NewGuid(), id, MessageRole.User, "Removed", DateTimeOffset.UtcNow)));
    }

    [TestMethod]
    public async Task UpgradesBaselineAndImportsLegacySettingsOnlyOnce()
    {
        using var profile = new DatabaseProfile();
        using (var baseline = new ArviDbContextFactory().CreateDbContext(["--database", profile.DatabaseFile]))
            await baseline.GetService<IMigrator>().MigrateAsync("20261225134941_InitialDatabase");

        var directory = Path.Combine(profile.DataDirectory, "Configuration");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "settings.json");
        var original = """{"SchemaVersion":1,"General":{"MinimizeToTray":true},"Appearance":{"Theme":"Light"},"Chat":{"EnterToSend":false}}""";
        await File.WriteAllTextAsync(file, original);

        using (var services = profile.BuildServices())
        {
            var settings = services.GetRequiredService<ISettingsService>();
            await settings.InitializeAsync();
            Assert.AreEqual(SettingsStorageStatus.Ready, settings.Current.Status);
            Assert.AreEqual(AppTheme.Light, settings.Current.Settings.Appearance.Theme);
            Assert.IsTrue(settings.Current.Settings.General.MinimizeToTray);
            Assert.IsFalse(settings.Current.Settings.Chat.EnterToSend);
            await settings.SaveAsync(settings.Current.Settings with { Appearance = new AppearanceSettings(AppTheme.System) });
        }

        using var restarted = profile.BuildServices();
        var reloaded = restarted.GetRequiredService<ISettingsService>();
        await reloaded.InitializeAsync();
        Assert.AreEqual(AppTheme.System, reloaded.Current.Settings.Appearance.Theme);
        Assert.AreEqual(original, await File.ReadAllTextAsync(file));
        Assert.AreEqual("1", await restarted.GetRequiredService<IUserSettingsRepository>().GetAsync("migration.legacy-json.v1"));
    }

    [TestMethod]
    public async Task SettingsBatchRollsBackWhenAWriteFails()
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
        var factory = services.GetRequiredService<IDbContextFactory<ArviDbContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER RejectSetting BEFORE INSERT ON UserSettings
            WHEN NEW.Key = 'reject' BEGIN SELECT RAISE(ABORT, 'test rollback'); END;
            """);
        var settings = services.GetRequiredService<IUserSettingsRepository>();
        await Assert.ThrowsExceptionAsync<DbUpdateException>(() =>
            settings.UpsertAsync(new Dictionary<string, string> { ["first"] = "ok", ["reject"] = "no" }));
        Assert.IsNull(await settings.GetAsync("first"));
    }
    [TestMethod]
    public async Task InterruptedImportDoesNotMarkCompletionAndCanResume()
    {
        using var profile = new DatabaseProfile();
        var directory = Directory.CreateDirectory(Path.Combine(profile.DataDirectory, "Configuration"));
        var file = Path.Combine(directory.FullName, "settings.json");
        const string json = """{"SchemaVersion":1,"General":{},"Appearance":{"Theme":"Light"},"Chat":{}}""";
        await File.WriteAllTextAsync(file, json);

        using (var services = profile.BuildServices())
        {
            await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            var factory = services.GetRequiredService<IDbContextFactory<ArviDbContext>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER InterruptImport BEFORE INSERT ON UserSettings
                WHEN NEW.Key = 'application.preferences.v1'
                BEGIN SELECT RAISE(ABORT, 'simulated interrupted import'); END;
                """);
            var settings = services.GetRequiredService<ISettingsService>();
            await settings.InitializeAsync();
            Assert.AreEqual(SettingsStorageStatus.Unavailable, settings.Current.Status);
            Assert.IsNull(await services.GetRequiredService<IUserSettingsRepository>().GetAsync("migration.legacy-json.v1"));
            Assert.AreEqual(json, await File.ReadAllTextAsync(file));
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER InterruptImport;");
        }

        using var resumed = profile.BuildServices();
        var retry = resumed.GetRequiredService<ISettingsService>();
        await retry.InitializeAsync();
        Assert.AreEqual(SettingsStorageStatus.Ready, retry.Current.Status);
        Assert.AreEqual(AppTheme.Light, retry.Current.Settings.Appearance.Theme);
        Assert.AreEqual(json, await File.ReadAllTextAsync(file));
    }

    private static object? Scalar(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [TestMethod]
    public async Task StageTwoDatabaseUpgradePreservesRowsAndCreatesVerifiedBackup()
    {
        using var profile = new DatabaseProfile();
        var conversation = Guid.NewGuid();
        var message = Guid.NewGuid();
        var stamp = DateTime.UtcNow.Ticks;
        await using (var old = new ArviDbContextFactory().CreateDbContext(["--database", profile.DatabaseFile]))
        {
            await old.GetService<IMigrator>().MigrateAsync("20261225155032_AddInitialDatabaseModules");
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Conversations VALUES ({conversation}, 'Legacy chat', {stamp}, {stamp}, {stamp}, 0, 1, 2)");
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Messages VALUES ({message}, {conversation}, 0, 'Legacy message', {stamp}, 1, 1)");
            await old.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO UserSettings VALUES ('legacy.setting', 'preserved', {stamp})");
        }

        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        Assert.AreEqual("Legacy chat", (await services.GetRequiredService<IConversationRepository>().GetAsync(conversation))!.Title);
        Assert.AreEqual("Legacy message", (await services.GetRequiredService<IMessageRepository>().GetAsync(message))!.Content);
        Assert.AreEqual("preserved", await services.GetRequiredService<IUserSettingsRepository>().GetAsync("legacy.setting"));
        var backup = (await services.GetRequiredService<IDatabaseBackupService>().ListAsync()).Single();
        Assert.AreEqual(BackupKind.PreMigration, backup.Kind);
        Assert.IsTrue(backup.Verified);
        Assert.AreEqual("ok", (await services.GetRequiredService<IDatabaseHealthService>().CheckAsync(true)).Integrity);
        Assert.AreEqual(5, (await services.GetRequiredService<IPromptTemplateRepository>().ListAsync()).Count);
    }

    [TestMethod]
    public async Task PromptAndModelEditsPersistAndReferencedTemplatesAreProtected()
    {
        using var profile = new DatabaseProfile();
        Guid custom;
        using (var services = profile.BuildServices())
        {
            Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            var prompts = services.GetRequiredService<IPromptTemplateRepository>();
            var models = services.GetRequiredService<IModelConfigurationRepository>();
            var builtIn = BuiltInPrompts.Default;
            await prompts.SaveAsync(builtIn with { Content = "My customized default prompt." });
            Assert.AreEqual(LLMErrorCode.TemplateInUse,
                (await Assert.ThrowsExceptionAsync<LLMException>(() => prompts.DeleteAsync(builtIn.Id))).Code);

            custom = (await prompts.SaveAsync(new(Guid.Empty, "Custom prompt", "Use plain text.", false))).Id;
            await prompts.SetDefaultAsync(custom);
            Assert.AreEqual(LLMErrorCode.TemplateInUse,
                (await Assert.ThrowsExceptionAsync<LLMException>(() => prompts.DeleteAsync(custom))).Code);
            await prompts.SetDefaultAsync(builtIn.Id);
            var first = new ModelConfiguration { Model = "first:1b", DisplayName = "First", IsDefault = true, TemplateId = custom };
            var second = new ModelConfiguration { Model = "second:1b", DisplayName = "Second", IsDefault = true };
            await Task.WhenAll(models.SaveAsync(first), models.SaveAsync(second));
            Assert.AreEqual(1, (await models.ListAsync()).Count(item => item.IsDefault));
            var saved = (await models.FindAsync(first.Model))!;
            var updated = await models.SaveAsync(saved with { Temperature = 0.4, IsDefault = true });
            Assert.AreEqual(saved.Id, updated.Id);
            Assert.AreEqual(saved.CreatedUtc, updated.CreatedUtc);
            Assert.AreEqual(2, (await models.ListAsync()).Count);
            Assert.AreEqual(LLMErrorCode.InvalidModelConfiguration,
                (await Assert.ThrowsExceptionAsync<LLMException>(() => models.SaveAsync(saved with { MaxOutputTokens = 3000 }))).Code);
            Assert.AreEqual(LLMErrorCode.TemplateInUse,
                (await Assert.ThrowsExceptionAsync<LLMException>(() => prompts.DeleteAsync(custom))).Code);
        }
        using var restarted = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var restoredPrompts = restarted.GetRequiredService<IPromptTemplateRepository>();
        var restoredModels = restarted.GetRequiredService<IModelConfigurationRepository>();
        Assert.AreEqual(6, (await restoredPrompts.ListAsync()).Count);
        Assert.AreEqual("My customized default prompt.", (await restoredPrompts.GetDefaultAsync())!.Content);
        var profileModel = (await restoredModels.GetDefaultAsync())!;
        Assert.AreEqual("first:1b", profileModel.Model);
        Assert.AreEqual(0.4, profileModel.Temperature);
        Assert.AreEqual(custom, profileModel.TemplateId);
        var factory = restarted.GetRequiredService<IDbContextFactory<ArviDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Add(profileModel with { Id = Guid.NewGuid(), IsDefault = false });
            await Assert.ThrowsExceptionAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Add(profileModel with { Id = Guid.NewGuid(), Model = "third:1b", IsDefault = true });
            await Assert.ThrowsExceptionAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        await restoredModels.SaveAsync(profileModel with { TemplateId = null });
        await restoredPrompts.DeleteAsync(custom);
        Assert.IsNull(await restoredPrompts.FindAsync(custom));
    }

    [DataTestMethod]
    [DataRow("success", MessageStatus.Completed, "part remainder")]
    [DataRow("cancel", MessageStatus.Cancelled, "part")]
    [DataRow("failure", MessageStatus.Failed, "part")]
    [DataRow("length", MessageStatus.Failed, "part remainder")]
    public async Task ChatTurnOwnsPersistenceAndRejectsDuplicateRequests(string outcome, MessageStatus status, string expected)
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var conversations = services.GetRequiredService<IConversationRepository>();
        var conversation = await conversations.CreateAsync();
        var service = services.GetRequiredService<Arvi.Application.Services.ChatPersistenceService>();
        var runtime = new LifecycleStream(outcome);
        using var cancel = new CancellationTokenSource();
        var request = Guid.NewGuid();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = service.RunTurnAsync(request, conversation.Id, "question", 48, runtime, "test",
            context => Assert.AreEqual(conversation.Id, context.Id), _ => entered.TrySetResult(), null, cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var duplicate = await service.RunTurnAsync(request, conversation.Id, "question", 48, runtime, "test", _ => { }, _ => { }, null, default);
        Assert.IsInstanceOfType<LLMException>(duplicate.Error);
        if (outcome == "cancel") cancel.Cancel();
        runtime.Release.TrySetResult();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(status, result.SavedReply?.Status);
        Assert.AreEqual(expected, result.SavedReply?.Content);
        Assert.AreEqual(1, runtime.Disposals);
        var replay = await service.RunTurnAsync(request, conversation.Id, "question", 48, runtime, "test", _ => { }, _ => { }, null, default);
        Assert.IsInstanceOfType<LLMException>(replay.Error);
        var messages = await services.GetRequiredService<IMessageRepository>().ListAsync(conversation.Id, null, 48);
        Assert.AreEqual(2, messages.Count);
        Assert.AreEqual(request, messages[0].Id);
        Assert.AreEqual(conversation.Id, messages[1].ConversationId);
        Assert.IsTrue(messages[0].SequenceNumber < messages[1].SequenceNumber);
    }

    [TestMethod]
    public async Task SendBuildsContextFromSelectedConversationAndIncludesAcceptedMessageOnce()
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var conversations = services.GetRequiredService<IConversationRepository>();
        var messages = services.GetRequiredService<IMessageRepository>();
        var selected = await conversations.CreateAsync();
        var other = await conversations.CreateAsync();
        var user = (await messages.AddAsync(new(Guid.NewGuid(), selected.Id, MessageRole.User, "Repeat", DateTimeOffset.UtcNow)))!;
        var reply = (await messages.AddAsync(new(Guid.NewGuid(), selected.Id, MessageRole.Assistant,
            new string('x', 300), DateTimeOffset.UtcNow)))!;
        await messages.AddAsync(new(Guid.NewGuid(), other.Id, MessageRole.User, "Private elsewhere", DateTimeOffset.UtcNow));

        var runtime = new LifecycleStream("success");
        runtime.Release.TrySetResult();
        var turn = services.GetRequiredService<Arvi.Application.Services.ChatPersistenceService>();
        var request = Guid.NewGuid();
        var result = await turn.RunTurnAsync(request, selected.Id, "Repeat", 48, runtime, "test",
            _ => { }, _ => { }, null, default);

        Assert.IsNotNull(result.SavedReply);
        CollectionAssert.AreEqual(new[] { user.Id, reply.Id, request }, runtime.Context!.Messages.Select(m => m.Id).ToArray());
        CollectionAssert.AreEqual(new[] { MessageRole.User, MessageRole.Assistant, MessageRole.User },
            runtime.Context.Messages.Select(m => m.Role).ToArray());
        Assert.AreEqual(1, await messages.CountAsync(other.Id));
        Assert.AreEqual(4, await messages.CountAsync(selected.Id));

        var retry = new LifecycleStream("success");
        retry.Release.TrySetResult();
        var regenerated = await turn.RunTurnAsync(Guid.NewGuid(), selected.Id, "", 48, retry, "test",
            _ => { }, _ => { }, null, default, replacement: result.SavedReply);
        Assert.IsNotNull(regenerated.SavedReply);
        var contextBuilder = new ContextManager(new Utf8TokenEstimator());
        var options = new LLMGenerationOptions(ContextLength: 512, MaxOutputTokens: 128);
        var sendBudget = contextBuilder.Build(runtime.Context, "system", options);
        var retryBudget = contextBuilder.Build(retry.Context!, "system", options);
        Assert.AreEqual(sendBudget.Budget, retryBudget.Budget);
        CollectionAssert.AreEqual(sendBudget.Messages.ToArray(), retryBudget.Messages.ToArray());
        CollectionAssert.AreEqual(new[] { "system", "Repeat" }, sendBudget.Messages.Select(message => message.Content).ToArray());
        Assert.AreEqual(reply, await messages.GetAsync(reply.Id));
        Assert.AreEqual(4, await messages.CountAsync(selected.Id));
    }

    [TestMethod]
    public async Task StartupMakesStaleAssistantPartialRetryableWithoutDeletingText()
    {
        using var profile = new DatabaseProfile();
        ChatMessage partial;
        using (var services = profile.BuildServices())
        {
            Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            var chat = await services.GetRequiredService<IConversationRepository>().CreateAsync();
            var messages = services.GetRequiredService<IMessageRepository>();
            await messages.AddAsync(new(Guid.NewGuid(), chat.Id, MessageRole.User, "Question", DateTimeOffset.UtcNow));
            partial = (await messages.AddAsync(new ChatMessage(Guid.NewGuid(), chat.Id, MessageRole.Assistant,
                "Interrupted text", DateTimeOffset.UtcNow) { Status = MessageStatus.Pending }))!;
        }

        using var restarted = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var restored = await restarted.GetRequiredService<IMessageRepository>().ListAsync(partial.ConversationId, null, 48);
        Assert.AreEqual(2, restored.Count);
        Assert.AreEqual("Question", restored[0].Content);
        Assert.AreEqual(partial with { Status = MessageStatus.Failed }, restored[1]);
    }

    [TestMethod]
    public async Task RestoredConversationContinuesWithOnlyItsPersistedContext()
    {
        using var profile = new DatabaseProfile();
        Guid selectedId;
        using (var first = profile.BuildServices())
        {
            Assert.AreEqual(DatabaseStatus.Ready, (await first.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            var history = first.GetRequiredService<IConversationRepository>();
            var other = await history.CreateAsync();
            var selected = await history.CreateAsync();
            selectedId = selected.Id;
            var messages = first.GetRequiredService<IMessageRepository>();
            await messages.AddAsync(new(Guid.NewGuid(), other.Id, MessageRole.User, "Other private fact", DateTimeOffset.UtcNow));
            var runtime = new LifecycleStream("success");
            runtime.Release.TrySetResult();
            var chat = first.GetRequiredService<Arvi.Application.Services.ChatPersistenceService>();
            Assert.IsNotNull((await chat.RunTurnAsync(Guid.NewGuid(), selectedId, "My fruit is a pear", 48,
                runtime, "test", _ => { }, _ => { }, null, default)).SavedReply);
            await first.GetRequiredService<IUserSettingsRepository>().UpsertAsync(
                new Dictionary<string, string> { ["chat.last-selection"] = selectedId.ToString("D") });
        }

        using var restarted = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var secondRuntime = new LifecycleStream("success");
        secondRuntime.Release.TrySetResult();
        var repository = restarted.GetRequiredService<IMessageRepository>();
        using var view = new ChatViewModel(new InMemoryConversationStore(), secondRuntime, new HistoryDialogs(),
            new ClipboardService(), NullLogger<ChatViewModel>.Instance, new TestSettingsService(),
            restarted.GetRequiredService<IConversationRepository>(), repository,
            restarted.GetRequiredService<IUserSettingsRepository>());
        await view.RefreshHistoryCommand.ExecuteAsync(null);
        Assert.AreEqual(selectedId, view.SelectedConversation?.Id);
        view.MessageInput = "Which fruit?";
        await view.SendMessageCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "My fruit is a pear", "part remainder", "Which fruit?" },
            secondRuntime.Context!.Messages.Select(message => message.Content).ToArray());
        var saved = await repository.ListAsync(selectedId, null, 48);
        CollectionAssert.AreEqual(new[] { MessageRole.User, MessageRole.Assistant, MessageRole.User, MessageRole.Assistant },
            saved.Select(message => message.Role).ToArray());
        Assert.AreEqual(4, saved.Select(message => message.SequenceNumber).Distinct().Count());
    }

    [TestMethod]
    public async Task PersistentChatCreatesOnFirstSendAndLocksNavigationThroughStop()
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var history = services.GetRequiredService<IConversationRepository>();
        var messages = services.GetRequiredService<IMessageRepository>();
        var other = await history.CreateAsync();
        await messages.AddAsync(new(Guid.NewGuid(), other.Id, MessageRole.User, "Other conversation", DateTimeOffset.UtcNow));
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new LifecycleStream("cancel") { Cleanup = cleanup.Task, RejectValidation = true };
        var reads = new SelectiveReadFailure(messages);
        using var view = new ChatViewModel(new InMemoryConversationStore(), runtime, new HistoryDialogs(), new ClipboardService(),
            NullLogger<ChatViewModel>.Instance, new TestSettingsService(), history, reads);
        await view.RefreshHistoryCommand.ExecuteAsync(null);
        var otherRow = view.Conversations.Single();
        await view.NewChatCommand.ExecuteAsync(null);
        await view.NewChatCommand.ExecuteAsync(null);
        Assert.IsNull(view.SelectedConversation);
        Assert.AreEqual(1, (await history.ListAsync(0, 10)).Count);

        view.MessageInput = "Title from first message";
        await view.SendMessageCommand.ExecuteAsync(null);
        Assert.AreEqual(1, (await history.ListAsync(0, 10)).Count);
        Assert.AreEqual("Title from first message", view.MessageInput);
        runtime.RejectValidation = false;

        var streamed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var orbStates = new System.Collections.Concurrent.ConcurrentQueue<AIOrbState>();
        view.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.OrbState)) orbStates.Enqueue(view.OrbState);
            if (args.PropertyName == nameof(ChatViewModel.StreamingPreview) && view.StreamingPreview is not null)
                streamed.TrySetResult();
        };
        view.MessageInput = "Title from first message";
        var send = view.SendMessageCommand.ExecuteAsync(null);
        await streamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new[] { AIOrbState.Thinking, AIOrbState.Generating }, orbStates.ToArray());
        var created = view.SelectedConversation!;
        Assert.AreEqual("Title from first message", created.Title);
        Assert.IsFalse(view.NewChatCommand.CanExecute(null));
        Assert.IsFalse(view.RenameConversationCommand.CanExecute(created));
        Assert.IsFalse(view.DeleteConversationCommand.CanExecute(created));
        await view.SendMessageCommand.ExecuteAsync(null);
        view.SelectedConversation = otherRow;
        Assert.AreSame(created, view.SelectedConversation);
        view.StopResponseCommand.Execute(null);
        try
        {
            await runtime.CleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(AIOrbState.Stopping, view.OrbState);
            Assert.IsFalse(view.NewChatCommand.CanExecute(null));
            view.SelectedConversation = otherRow;
            Assert.AreSame(created, view.SelectedConversation);
        }
        finally { cleanup.TrySetResult(); }
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, (await history.ListAsync(0, 10)).Count);
        Assert.AreEqual(2, await messages.CountAsync(created.Id));
        Assert.AreEqual(MessageStatus.Cancelled, view.Messages[^1].Status);
        Assert.AreEqual(AIOrbState.Idle, view.OrbState);
        Assert.IsTrue(view.NewChatCommand.CanExecute(null));

        reads.FailFor = other.Id;
        view.SelectedConversation = otherRow;
        Assert.AreSame(created, view.SelectedConversation);
        Assert.IsNotNull(view.HistoryStatus);
        reads.FailFor = null;
        var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.SelectedConversation) && ReferenceEquals(view.SelectedConversation, otherRow))
                selected.TrySetResult();
        };
        view.SelectedConversation = otherRow;
        await selected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("Other conversation", view.Messages.Single().Content);
    }

    [DataTestMethod]
    [DataRow("success")]
    [DataRow("cancel")]
    [DataRow("failure")]
    [DataRow("length")]
    [DataRow("write failure")]
    public async Task RegenerationKeepsOriginalUntilReplacementCommits(string outcome)
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var history = services.GetRequiredService<IConversationRepository>();
        var messages = services.GetRequiredService<IMessageRepository>();
        var conversation = await history.CreateAsync();
        var earlierUser = (await messages.AddAsync(new(Guid.NewGuid(), conversation.Id, MessageRole.User, "Earlier question", DateTimeOffset.UtcNow)))!;
        var earlierReply = (await messages.AddAsync(new(Guid.NewGuid(), conversation.Id, MessageRole.Assistant, "Earlier reply", DateTimeOffset.UtcNow)))!;
        var question = (await messages.AddAsync(new(Guid.NewGuid(), conversation.Id, MessageRole.User, "Follow-up", DateTimeOffset.UtcNow)))!;
        var original = (await messages.AddAsync(new ChatMessage(Guid.NewGuid(), conversation.Id, MessageRole.Assistant,
            "Original partial", DateTimeOffset.UtcNow) { Status = MessageStatus.Cancelled }))!;
        var subsequent = (await messages.AddAsync(new(Guid.NewGuid(), conversation.Id, MessageRole.User,
            "Later question", DateTimeOffset.UtcNow)))!;
        var runtime = new LifecycleStream(outcome);
        var reads = new SelectiveReadFailure(messages) { FailReplacement = outcome == "write failure" };
        using var view = new ChatViewModel(new InMemoryConversationStore(), runtime, new HistoryDialogs(), new ClipboardService(),
            NullLogger<ChatViewModel>.Instance, new TestSettingsService(), history, reads);
        await view.RefreshHistoryCommand.ExecuteAsync(null);
        view.SelectedConversation = view.Conversations.Single();
        using var selectionTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!view.CanNavigateConversations)
            await Task.Delay(10, selectionTimeout.Token);
        Assert.IsTrue(view.RegenerateCommand.CanExecute(original));
        Assert.IsFalse(view.RegenerateCommand.CanExecute(earlierReply));
        var placeholder = view.SelectedConversation!.PendingReply;
        Assert.IsFalse(view.CopyMessageCommand.CanExecute(placeholder));
        Assert.IsFalse(view.RegenerateCommand.CanExecute(placeholder));
        var streamed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var orbIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.StreamingPreview) && view.StreamingPreview == "part")
                streamed.TrySetResult();
            if (args.PropertyName == nameof(ChatViewModel.OrbState) && view.OrbState == AIOrbState.Idle)
                orbIdle.TrySetResult();
        };
        var run = view.RegenerateCommand.ExecuteAsync(original);
        await streamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(AIOrbState.Generating, view.OrbState);
        Assert.AreEqual(original, await messages.GetAsync(original.Id));
        CollectionAssert.AreEqual(new[] { earlierUser.Id, earlierReply.Id, question.Id },
            runtime.Context!.Messages.Select(message => message.Id).ToArray());
        Assert.IsFalse(view.RegenerateCommand.CanExecute(original));
        Assert.IsFalse(view.NewChatCommand.CanExecute(null));
        await view.RegenerateCommand.ExecuteAsync(original);
        if (outcome == "cancel")
            view.StopResponseCommand.Execute(null);
        runtime.Release.TrySetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        var expected = outcome == "success"
            ? original with { Content = "part remainder", Status = MessageStatus.Completed }
            : original;
        Assert.AreEqual(expected, view.Messages[^2]);
        Assert.IsFalse(view.IsGenerating);
        if (outcome is "failure" or "length" or "write failure")
            Assert.AreEqual(AIOrbState.Error, view.OrbState);
        await orbIdle.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(AIOrbState.Idle, view.OrbState);
        Assert.IsNull(view.StreamingPreview);
        Assert.IsTrue(view.NewChatCommand.CanExecute(null));
        Assert.AreEqual(1, runtime.Disposals);
        using var restarted = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var restored = await restarted.GetRequiredService<IMessageRepository>().ListAsync(conversation.Id, null, 48);
        CollectionAssert.AreEqual(new[] { earlierUser, earlierReply, question, expected, subsequent }, restored.ToArray());
    }

    [TestMethod]
    public async Task PreviousOrbErrorCannotResetANewGeneration()
    {
        using var profile = new DatabaseProfile();
        using var services = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var runtime = new LifecycleStream("failure");
        runtime.Release.TrySetResult();
        using var view = new ChatViewModel(new InMemoryConversationStore(), runtime, new HistoryDialogs(), new ClipboardService(),
            NullLogger<ChatViewModel>.Instance, new TestSettingsService(), services.GetRequiredService<IConversationRepository>(),
            services.GetRequiredService<IMessageRepository>());
        view.MessageInput = "First";
        await view.SendMessageCommand.ExecuteAsync(null);
        Assert.AreEqual(AIOrbState.Error, view.OrbState);

        runtime.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var generating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.OrbState) && view.OrbState == AIOrbState.Generating)
                generating.TrySetResult();
        };
        view.MessageInput = "Second";
        var next = view.SendMessageCommand.ExecuteAsync(null);
        try
        {
            await generating.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromSeconds(1.7));
            Assert.AreEqual(AIOrbState.Generating, view.OrbState);
        }
        finally
        {
            view.StopResponseCommand.Execute(null);
            runtime.Release.TrySetResult();
            await next.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.AreEqual(AIOrbState.Idle, view.OrbState);
    }

    [TestMethod]
    public async Task SpeechOutputPreferencesSurviveSqliteRestartAndRejectInvalidValues()
    {
        using var profile = new DatabaseProfile();
        var expected = new Arvi.Application.Services.Voice.SpeechOutputPreferences(true, 1.25f, .35f);
        using (var first = profile.BuildServices())
        {
            Assert.AreEqual(DatabaseStatus.Ready, (await first.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            var preferences = new Arvi.Application.Services.Voice.SpeechOutputPreferenceStore(first.GetRequiredService<IUserSettingsRepository>());
            Assert.IsFalse((await preferences.LoadAsync(default)).Enabled);
            await preferences.SaveAsync(expected, default);
        }
        using var restored = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await restored.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var repository = restored.GetRequiredService<IUserSettingsRepository>();
        var store = new Arvi.Application.Services.Voice.SpeechOutputPreferenceStore(repository);
        Assert.AreEqual(expected, await store.LoadAsync(default));
        await repository.UpsertAsync(new Dictionary<string, string> { ["audio.speech-output"] = """{"Enabled":true,"Speed":99,"Volume":0.8}""" });
        Assert.AreEqual(new Arvi.Application.Services.Voice.SpeechOutputPreferences(), await store.LoadAsync(default));
    }

    [TestMethod]
    public async Task MicrophoneAccessMuteAndEndpointSurviveSqliteRestart()
    {
        using var profile = new DatabaseProfile();
        var expected = new MicrophonePreferences(true, true, "saved-endpoint");
        using (var first = profile.BuildServices())
        {
            Assert.AreEqual(DatabaseStatus.Ready, (await first.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
            var preferenceStore = new Arvi.Application.Services.MicrophonePreferenceStore(first.GetRequiredService<IUserSettingsRepository>());
            Assert.AreEqual(new MicrophonePreferences(), await preferenceStore.LoadAsync());
            await preferenceStore.SaveAsync(expected);
        }
        using var restarted = profile.BuildServices();
        Assert.AreEqual(DatabaseStatus.Ready, (await restarted.GetRequiredService<IDatabaseInitializer>().InitializeAsync()).Status);
        var reloaded = new Arvi.Application.Services.MicrophonePreferenceStore(restarted.GetRequiredService<IUserSettingsRepository>());
        Assert.AreEqual(expected, await reloaded.LoadAsync());
    }

    private sealed class HistoryDialogs : IChatDialogs
    {
        public bool ConfirmDelete(string title) => throw new AssertFailedException("Delete dialog must not open.");
        public string? RequestTitle(string title) => throw new AssertFailedException("Rename dialog must not open.");
    }

    private sealed class SelectiveReadFailure(IMessageRepository inner) : IMessageRepository
    {
        public Guid? FailFor { get; set; }
        public bool FailReplacement { get; init; }
        public Task<ChatMessage?> AddAsync(ChatMessage message, CancellationToken token = default) => inner.AddAsync(message, token);
        public Task<ChatMessage?> AddFirstAsync(ChatMessage message, CancellationToken token = default) => inner.AddFirstAsync(message, token);
        public Task<ChatMessage?> GetAsync(Guid id, CancellationToken token = default) => inner.GetAsync(id, token);
        public Task<int> CountAsync(Guid id, CancellationToken token = default) => inner.CountAsync(id, token);
        public Task<bool> ReplaceAssistantAsync(ChatMessage original, string content, CancellationToken token = default) =>
            FailReplacement ? Task.FromException<bool>(new IOException("Injected replacement write failure")) :
                inner.ReplaceAssistantAsync(original, content, token);
        public Task<bool> UpdateStatusAsync(Guid id, MessageStatus status, CancellationToken token = default) => inner.UpdateStatusAsync(id, status, token);
        public Task<bool> UpdateContentAsync(Guid id, string content, CancellationToken token = default) => inner.UpdateContentAsync(id, content, token);
        public Task<IReadOnlyList<ChatMessage>> ListAsync(Guid id, long? before, int limit, CancellationToken token = default) =>
            id == FailFor ? Task.FromException<IReadOnlyList<ChatMessage>>(new IOException("Injected history read failure")) :
                inner.ListAsync(id, before, limit, token);
    }

    private sealed class LifecycleStream(string outcome) : IStreamingChatResponseService
    {
        public TaskCompletionSource Release { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Disposals { get; private set; }
        public Conversation? Context { get; private set; }
        public bool RejectValidation { get; set; }
        public Task? Cleanup { get; init; }
        public TaskCompletionSource CleanupEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task ValidateAsync(string model, CancellationToken token) => RejectValidation
            ? Task.FromException(new LLMException(LLMErrorCode.ModelNotFound)) : Task.CompletedTask;
        public Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken token) =>
            throw new NotSupportedException();
        public async IAsyncEnumerable<LLMStreamChunk> StreamAsync(Conversation conversation, string model,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            Context = conversation;
            try
            {
                yield return new("part", null, false, null, null);
                await Release.Task.WaitAsync(token);
                if (outcome == "failure") throw new InvalidOperationException("Test runtime failed.");
                yield return new(" remainder", null, true, null, outcome == "length" ? "length" : "stop");
            }
            finally
            {
                CleanupEntered.TrySetResult();
                if (Cleanup is not null) await Cleanup.WaitAsync(TimeSpan.FromSeconds(5));
                Disposals++;
            }
        }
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
            services.AddSingleton<SettingsValidator>();
            services.AddSingleton<AtomicFileWriter>();
            services.AddSqliteApplicationSettings();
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
