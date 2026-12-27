using System.Text;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Desktop.Services;
using Arvi.Infrastructure.Configuration;
using Arvi.Infrastructure.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Serilog.Events;

namespace Arvi.Chat.Tests.Diagnostics;

[TestClass]
[DoNotParallelize]
public sealed class LoggingTests
{
    [TestMethod]
    public void BootstrapAndAllLogLevelsKeepOnlyApprovedContent()
    {
        using var paths = new TestPaths();
        using var log = new LocalLogging(paths, 1);
        log.Logger.ForContext("EventId", 100).Information("arbitrary startup text");
        log.Configure(new LoggingSettings(MinimumLevel: ApplicationLogLevel.Trace));

        const string secret = "token-bearer-example C:\\Private\\Alice\\journal.txt\r\nFORGED";
        var exception = new IOException(secret, new ArgumentException("private nested message"));
        exception.Data["password"] = "private password";
        log.Logger.ForContext("SourceContext", "Microsoft.Sensitive.Path")
            .ForContext("Prompt", "my private conversation")
            .ForContext("EventId", 143).ForContext("DurationMs", 42L)
            .ForContext("Operation", Guid.NewGuid())
            .Write(LogEventLevel.Verbose, exception, "private assistant response {Secret}", secret);
        log.Logger.Warning("unregistered {Text}", "no message payload");
        log.Logger.ForContext("EventId", 145).ForContext("GeneratedTokens", 27)
            .ForContext("Thinking", "private reasoning").Information("discard this message");
        log.Logger.ForContext("EventId", 186).ForContext("Origin", "SpeechHandoff")
            .ForContext("VoiceSession", Guid.NewGuid()).ForContext("Transcript", secret).Information("discard this message");
        log.Logger.ForContext("EventId", 190).ForContext("Origin", "private invalid reason")
            .ForContext("CaptureSession", Guid.NewGuid()).Information("discard this message");
        log.Dispose();

        var contents = File.ReadAllText(Directory.GetFiles(log.DirectoryPath, "*.log").Single());
        StringAssert.Contains(contents, "Application startup initiated");
        StringAssert.Contains(contents, "Chat response failed");
        StringAssert.Contains(contents, "Component diagnostic event");
        StringAssert.Contains(contents, "IOException");
        StringAssert.Contains(contents, "ArgumentException");
        StringAssert.Contains(contents, "\"GeneratedTokens\":27");
        StringAssert.Contains(contents, "\"DurationMs\":42");
        StringAssert.Contains(contents, "\"Session\":");
        StringAssert.Contains(contents, "\"Origin\":\"SpeechHandoff\"");
        StringAssert.Contains(contents, "\"VoiceSession\":");
        StringAssert.Contains(contents, "\"CaptureSession\":");
        foreach (var privateText in new[] { "arbitrary startup text", "FORGED", "Alice", "token-bearer", "private nested", "private password",
                                          "private invalid reason", "my private conversation", "private assistant response", "private reasoning", "no message payload", "Microsoft.Sensitive" })
            Assert.IsFalse(contents.Contains(privateText, StringComparison.Ordinal), privateText);
    }

    [TestMethod]
    public void CommittedLevelChangesFilterImmediatelyAndDisabledFileLoggingLeavesStorageUntouched()
    {
        using var paths = new TestPaths();
        using var disabled = new LocalLogging(paths, 1);
        disabled.Configure(new LoggingSettings(EnableFileLogging: false));
        disabled.Logger.Fatal("no file");
        Assert.IsFalse(Directory.Exists(disabled.DirectoryPath));
        disabled.Dispose();

        using var log = new LocalLogging(paths, 1);
        log.Configure(new LoggingSettings());
        log.Logger.ForContext("EventId", 140).Debug("response start");
        log.SetLevel(ApplicationLogLevel.Debug);
        log.Logger.ForContext("EventId", 141).Debug("response complete");
        log.SetLevel(ApplicationLogLevel.None);
        log.Logger.ForContext("EventId", 112).Fatal("silent");
        log.Dispose();
        var contents = File.ReadAllText(Directory.GetFiles(log.DirectoryPath, "*.log").Single());
        Assert.IsFalse(contents.Contains("response started", StringComparison.Ordinal));
        StringAssert.Contains(contents, "Chat response completed");
        Assert.IsFalse(contents.Contains("startup failed", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SizeRollingAndCleanupPreserveActiveAndUnrelatedFiles()
    {
        using var paths = new TestPaths();
        using var log = new LocalLogging(paths, 1);
        log.Configure(new LoggingSettings(MaxFileSizeBytes: 900, MaxRetainedFiles: 3));
        for (var index = 0; index < 40; index++)
            log.Logger.ForContext("EventId", 110).Information("roll");
        var files = log.ListFiles();
        Assert.IsTrue(files.Count >= 2 && files.Count <= 3);
        var unrelated = Path.Combine(log.DirectoryPath, "other.log");
        File.WriteAllText(unrelated, "keep", Encoding.UTF8);
        var archived = Path.Combine(log.DirectoryPath, "arvi-s2-20000101.log");
        File.WriteAllText(archived, "archived");
        using var foreign = new FileStream(Path.Combine(log.DirectoryPath, "arvi-s2-.active"), FileMode.OpenOrCreate,
                                           FileAccess.ReadWrite, FileShare.None);

        var cleared = log.ClearArchived();
        Assert.IsTrue(cleared.Deleted > 0);
        Assert.IsTrue(cleared.Skipped >= 2);
        Assert.IsTrue(File.Exists(unrelated));
        Assert.IsTrue(File.Exists(archived));
        Assert.AreEqual(2, log.ListFiles().Count);
    }

    [TestMethod]
    public void DailyNamingAndAgeCleanupWorkWithoutChangingSystemClock()
    {
        using var paths = new TestPaths();
        using var log = new LocalLogging(paths, 1);
        log.EnsureDirectory();
        var expired = Path.Combine(log.DirectoryPath, "arvi-s1-20000101.log");
        File.WriteAllText(expired, "older log");
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-31));
        log.Configure(new LoggingSettings());
        log.Logger.ForContext("EventId", 110).Information("startup complete");
        Assert.IsTrue(log.ListFiles().Any(file => file.Name.Contains(DateTime.Now.ToString("yyyyMMdd",
            System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)));
        log.ClearArchived(DateTimeOffset.UtcNow.AddDays(-30));
        Assert.IsFalse(File.Exists(expired));
        Assert.AreEqual(1, log.ListFiles().Count);
    }

    [TestMethod]
    public async Task OlderConfigurationUsesDefaultsAndNewPreferencesRoundTrip()
    {
        using var paths = new TestPaths();
        var directory = Path.Combine(paths.DataDirectory, "Configuration");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "settings.json"),
            """{"SchemaVersion":1,"General":{},"Appearance":{},"Chat":{}}""");
        var validator = new SettingsValidator();
        using var service = new JsonSettingsService(paths, validator, new AtomicFileWriter());
        await service.InitializeAsync();
        Assert.AreEqual(new LoggingSettings(), service.Current.Settings.Logging);
        var changed = new LoggingSettings(false, ApplicationLogLevel.Warning, 14);
        await service.SaveAsync(service.Current.Settings with { Logging = changed });
        using var restarted = new JsonSettingsService(paths, validator, new AtomicFileWriter());
        await restarted.InitializeAsync();
        Assert.AreEqual(changed, restarted.Current.Settings.Logging);
        Assert.IsNotNull(validator.Validate(new AppSettings { Logging = new LoggingSettings(MaxRetainedFiles: 100) }));
        Assert.IsNotNull(validator.Validate(new AppSettings { Logging = new LoggingSettings(MinimumLevel: (ApplicationLogLevel)99) }));
        Assert.IsNotNull(validator.Validate(new AppSettings { Logging = new LoggingSettings(RetentionDays: 91) }));
    }

    [TestMethod]
    public async Task StorageFailureIsDegradedAndSummaryExcludesTheProfilePath()
    {
        using var paths = new TestPaths();
        Directory.CreateDirectory(paths.DataDirectory);
        File.WriteAllText(Path.Combine(paths.DataDirectory, "Logs"), "blocks creation");
        using var log = new LocalLogging(paths, 1);
        log.Configure(new LoggingSettings());
        using var settings = new JsonSettingsService(paths, new SettingsValidator(), new AtomicFileWriter());
        await settings.InitializeAsync();
        var runtime = new DiagnosticRuntime("0.1.0") { Primary = true, TrayAvailable = true };
        runtime.CompleteStartup();
        var snapshot = await new DiagnosticsService(log, runtime, settings).RefreshAsync();
        StringAssert.Contains(snapshot.Health, "Logging status: Degraded");
        StringAssert.Contains(snapshot.Runtime, "0.1.0");
        Assert.IsFalse(snapshot.Summary.Contains(paths.DataDirectory, StringComparison.Ordinal));
    }

    [TestMethod]
    public void UnclassifiedUiFailuresAreFatalAndOnlyExpectedCancellationIsIgnored()
    {
        Assert.AreEqual(FailureDisposition.Fatal, ExceptionPolicy.Classify(new IOException()));
        Assert.AreEqual(FailureDisposition.Fatal, ExceptionPolicy.Classify(new OperationCanceledException()));
        Assert.AreEqual(FailureDisposition.Cancellation, ExceptionPolicy.Classify(new OperationCanceledException(), cancellationRequested: true));
        Assert.AreEqual(FailureDisposition.Recoverable, ExceptionPolicy.Classify(new IOException(), FailureDisposition.Recoverable));
    }

    [TestMethod]
    public async Task OversizedConfigurationIsPreservedAndCannotBeOverwritten()
    {
        using var paths = new TestPaths();
        var directory = Path.Combine(paths.DataDirectory, "Configuration");
        Directory.CreateDirectory(directory);
        var primary = Path.Combine(directory, "settings.json");
        await File.WriteAllBytesAsync(primary, new byte[1024 * 1024 + 1]);
        using var settings = new JsonSettingsService(paths, new SettingsValidator(), new AtomicFileWriter());
        await settings.InitializeAsync();
        Assert.AreEqual(SettingsStorageStatus.Unavailable, settings.Current.Status);
        await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() => settings.SaveAsync(new AppSettings()));
        Assert.AreEqual(1024 * 1024 + 1, new FileInfo(primary).Length);
    }
    private sealed class TestPaths : IApplicationPaths, IDisposable
    {
        public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), $"Arvi-logging-tests-{Guid.NewGuid():N}");
        public void Dispose()
        {
            if (Directory.Exists(DataDirectory))
                Directory.Delete(DataDirectory, recursive: true);
        }
    }
}
