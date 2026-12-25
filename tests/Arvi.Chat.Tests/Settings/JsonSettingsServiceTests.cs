using System.Text.Json;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Infrastructure.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Settings;

[TestClass]
public sealed class JsonSettingsServiceTests
{
    [TestMethod]
    public async Task FirstLaunchCreatesReadableDefaultsAndLoadsThemAgain()
    {
        using var paths = new TempPaths();
        using var service = paths.Create();
        Assert.IsFalse(Directory.Exists(paths.Configuration));
        await service.InitializeAsync();

        Assert.AreEqual(new AppSettings(), service.Current.Settings);
        Assert.AreEqual(SettingsStorageStatus.Ready, service.Current.Status);
        var persisted = await File.ReadAllTextAsync(paths.File);
        StringAssert.Contains(persisted, "\n  \"SchemaVersion\": 1");
        StringAssert.Contains(persisted, "\"Theme\": \"Dark\"");
        using var restarted = paths.Create();
        await restarted.InitializeAsync();
        Assert.AreEqual(service.Current, restarted.Current);
    }

    [TestMethod]
    public async Task ValidSettingsWithOptionalPropertiesMissingUseDefaults()
    {
        using var paths = new TempPaths();
        await paths.WritePrimary("""{"SchemaVersion":1,"General":{},"Appearance":{"Theme":"Light"},"Chat":{"ShowTimestamps":true}}""");
        using var service = paths.Create();
        await service.InitializeAsync();

        Assert.AreEqual(AppTheme.Light, service.Current.Settings.Appearance.Theme);
        Assert.AreEqual(new ChatSettings(true, true, true), service.Current.Settings.Chat);
        Assert.AreEqual(SettingsStorageStatus.Ready, service.Current.Status);
        Assert.IsEmpty(Directory.GetFiles(paths.Configuration, "*.corrupt.*"));
    }

    [TestMethod]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":{"Theme":12},"Chat":{}}""")]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":{"Theme":"1"},"Chat":{}}""")]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":{"Theme":"Dark, Light"},"Chat":{}}""")]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":{"Theme":"Rainbow"},"Chat":{}}""")]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":{},"Chat":{"AutoScroll":"false"}}""")]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":null,"Chat":{}}""")]
    [DataRow("""{"SchemaVersion":1,"General":{},"Appearance":{}}""")]
    public async Task InvalidValuesAndStructureAreArchived(string content)
    {
        using var paths = new TempPaths();
        await paths.WritePrimary(content);
        using var service = paths.Create();

        await service.InitializeAsync();

        Assert.AreEqual(new AppSettings(), service.Current.Settings);
        Assert.AreEqual(SettingsStorageStatus.Recovered, service.Current.Status);
        Assert.AreEqual(content, await File.ReadAllTextAsync(Directory.GetFiles(paths.Configuration, "settings.corrupt.*").Single()));
    }

    [TestMethod]
    public async Task NewerSchemaIsPreservedAndBlocksSave()
    {
        using var paths = new TempPaths();
        const string future = """{"SchemaVersion":2,"Other":"future-format"}""";
        await paths.WritePrimary(future);
        using var service = paths.Create();

        await service.InitializeAsync();
        Assert.AreEqual(SettingsStorageStatus.UnsupportedVersion, service.Current.Status);
        Assert.AreEqual(new AppSettings(), service.Current.Settings);
        await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() => service.SaveAsync(Light));
        Assert.AreEqual(future, await File.ReadAllTextAsync(paths.File));
        Assert.IsEmpty(Directory.GetFiles(paths.Configuration, "settings.corrupt.*"));
    }

    [TestMethod]
    public async Task SaveReplacesFileKeepsBackupAndNotifiesAfterCommitEvenWithBadSubscriber()
    {
        using var paths = new TempPaths();
        using var service = paths.Create();
        await service.InitializeAsync();
        var before = await File.ReadAllTextAsync(paths.File);
        var seen = false;
        service.SettingsChanged += (_, _) => throw new InvalidOperationException("Subscriber failure");
        service.SettingsChanged += (_, _) =>
        {
            seen = service.Current.Settings == Light &&
                File.ReadAllText(paths.File).Contains("\"Light\"", StringComparison.Ordinal);
        };

        await service.SaveAsync(Light);

        Assert.IsTrue(seen);
        Assert.AreEqual(before, await File.ReadAllTextAsync(paths.Backup));
        using var restarted = paths.Create();
        await restarted.InitializeAsync();
        Assert.AreEqual(Light, restarted.Current.Settings);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ValidBackupRecoversMissingOrCorruptPrimaryAndRemainsIntact(bool corrupt)
    {
        using var paths = new TempPaths();
        Directory.CreateDirectory(paths.Configuration);
        const string backup = """{"SchemaVersion":1,"General":{},"Appearance":{"Theme":"Light"},"Chat":{}}""";
        await File.WriteAllTextAsync(paths.Backup, backup);
        if (corrupt)
            await paths.WritePrimary("malformed");

        using var service = paths.Create();
        await service.InitializeAsync();

        Assert.AreEqual(Light, service.Current.Settings);
        Assert.AreEqual(SettingsStorageStatus.Recovered, service.Current.Status);
        Assert.AreEqual(backup, await File.ReadAllTextAsync(paths.Backup));
        Assert.AreEqual(corrupt ? 1 : 0, Directory.GetFiles(paths.Configuration, "settings.corrupt.*").Length);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(paths.File));
        Assert.AreEqual("Light", document.RootElement.GetProperty("Appearance").GetProperty("Theme").GetString());
    }

    [TestMethod]
    public async Task InvalidBackupFallsBackToDefaultsAndPreservesBothOriginals()
    {
        using var paths = new TempPaths();
        await paths.WritePrimary("corrupt-primary");
        await File.WriteAllTextAsync(paths.Backup, "corrupt-backup");
        using var service = paths.Create();
        await service.InitializeAsync();

        Assert.AreEqual(new AppSettings(), service.Current.Settings);
        Assert.AreEqual("corrupt-backup", await File.ReadAllTextAsync(paths.Backup));
        Assert.AreEqual("corrupt-primary", await File.ReadAllTextAsync(
            Directory.GetFiles(paths.Configuration, "settings.corrupt.*").Single()));
    }

    [TestMethod]
    public async Task InjectedCommitFailurePreservesCommittedMemoryAndDiskAndCleansTemporaryFile()
    {
        using var paths = new TempPaths();
        var writer = new ControlledWriter();
        using var service = paths.Create(writer);
        await service.InitializeAsync();
        var before = await File.ReadAllTextAsync(paths.File);
        var events = 0;
        service.SettingsChanged += (_, _) => events++;
        writer.BeforeCommit = () => throw new IOException("Injected atomic replacement failure");

        await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() => service.SaveAsync(Light));

        Assert.AreEqual(before, await File.ReadAllTextAsync(paths.File));
        Assert.AreEqual(new AppSettings(), service.Current.Settings);
        Assert.AreEqual(SettingsStorageStatus.Unavailable, service.Current.Status);
        Assert.AreEqual(0, events);
        Assert.IsEmpty(Directory.GetFiles(paths.Configuration, "*.tmp"));
    }

    [TestMethod]
    public async Task CancellationBeforeReplacementDoesNotWriteOrNotify()
    {
        using var paths = new TempPaths();
        var writer = new ControlledWriter();
        using var service = paths.Create(writer);
        await service.InitializeAsync();
        var before = await File.ReadAllTextAsync(paths.File);
        var notified = false;
        service.SettingsChanged += (_, _) => notified = true;
        using var cancellation = new CancellationTokenSource();
        writer.BeforeCommit = cancellation.Cancel;

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => service.SaveAsync(Light, cancellation.Token));

        Assert.AreEqual(before, await File.ReadAllTextAsync(paths.File));
        Assert.AreEqual(new AppSettings(), service.Current.Settings);
        Assert.IsFalse(notified);
        Assert.IsEmpty(Directory.GetFiles(paths.Configuration, "*.tmp"));
    }

    [TestMethod]
    public async Task CancellationAfterReplacementStillCommitsAndNotifies()
    {
        using var paths = new TempPaths();
        var writer = new ControlledWriter();
        using var service = paths.Create(writer);
        await service.InitializeAsync();
        using var cancellation = new CancellationTokenSource();
        writer.AfterCommit = cancellation.Cancel;
        var notified = false;
        service.SettingsChanged += (_, _) => notified = true;

        await service.SaveAsync(Light, cancellation.Token);

        Assert.IsTrue(cancellation.IsCancellationRequested);
        Assert.AreEqual(Light, service.Current.Settings);
        Assert.IsTrue(notified);
    }

    [TestMethod]
    public async Task ConcurrentWritesLeaveValidPrimaryAndBackup()
    {
        using var paths = new TempPaths();
        using var service = paths.Create();
        var writes = Enumerable.Range(0, 12).Select(index =>
            service.SaveAsync(index % 2 == 0 ? Light : new AppSettings()));
        await Task.WhenAll(writes);

        var loaded = JsonDocument.Parse(await File.ReadAllTextAsync(paths.File));
        using (loaded)
            Assert.AreEqual(service.Current.Settings.Appearance.Theme.ToString(),
                            loaded.RootElement.GetProperty("Appearance").GetProperty("Theme").GetString());
        using var backup = JsonDocument.Parse(await File.ReadAllTextAsync(paths.Backup));
        Assert.AreEqual(1, backup.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.IsEmpty(Directory.GetFiles(paths.Configuration, "*.tmp"));
    }

    [TestMethod]
    public async Task InaccessibleStorageLeavesDefaultsAndConcurrentInstanceLockFailsCleanly()
    {
        using var paths = new TempPaths();
        Directory.CreateDirectory(paths.DataDirectory);
        await File.WriteAllTextAsync(paths.Configuration, "blocks-directory-creation");
        using var inaccessible = paths.Create();
        await inaccessible.InitializeAsync();
        Assert.AreEqual(SettingsStorageStatus.Unavailable, inaccessible.Current.Status);
        Assert.AreEqual(new AppSettings(), inaccessible.Current.Settings);

        using var unlockedPaths = new TempPaths();
        using var service = unlockedPaths.Create();
        await service.InitializeAsync();
        using var fileLock = new FileStream(unlockedPaths.File + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() => service.SaveAsync(Light));
        Assert.AreEqual(new AppSettings(), service.Current.Settings);
    }

    [TestMethod]
    public async Task InvalidInMemoryThemeCannotBeSaved()
    {
        using var paths = new TempPaths();
        using var service = paths.Create();
        await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() =>
            service.SaveAsync(new AppSettings { Appearance = new AppearanceSettings((AppTheme)99) }));
        Assert.IsFalse(File.Exists(paths.File));
    }

    private static AppSettings Light => new() { Appearance = new AppearanceSettings(AppTheme.Light) };

    private sealed class TempPaths : IApplicationPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), $"Arvi-settings-tests-{Guid.NewGuid():N}");
        public string Configuration => Path.Combine(DataDirectory, "Configuration");
        public string File => Path.Combine(Configuration, "settings.json");
        public string Backup => File + ".bak";

        public async Task WritePrimary(string json)
        {
            Directory.CreateDirectory(Configuration);
            await System.IO.File.WriteAllTextAsync(File, json);
        }

        public JsonSettingsService Create(AtomicFileWriter? writer = null) =>
            new(this, new SettingsValidator(), writer ?? new AtomicFileWriter());

        public void Dispose()
        {
            if (Directory.Exists(DataDirectory))
                Directory.Delete(DataDirectory, recursive: true);
        }
    }

    private sealed class ControlledWriter : AtomicFileWriter
    {
        public Action? BeforeCommit { get; set; }
        public Action? AfterCommit { get; set; }

        protected override void Commit(string temporary, string destination, bool replaceExisting,
                                       string? originalPath, CancellationToken cancellationToken)
        {
            BeforeCommit?.Invoke();
            base.Commit(temporary, destination, replaceExisting, originalPath, cancellationToken);
            AfterCommit?.Invoke();
        }
    }
}
