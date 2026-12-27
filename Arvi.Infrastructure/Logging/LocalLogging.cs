using Arvi.Infrastructure.Configuration;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Parsing;
using Serilog.Sinks.File;

namespace Arvi.Infrastructure.Logging;

public sealed class LocalLogging : ILogEventSink, IDisposable
{
    private static readonly Regex LogName = new(@"\Aarvi-s(?<session>\d{1,10})-\d{8}(?:_\d{3,9})?\.log\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly MessageTemplate HiddenTemplate = new MessageTemplateParser().Parse("Component diagnostic event");
    private static readonly MessageTemplate SafeTemplate = new MessageTemplateParser().Parse("{Diagnostic}");
    private readonly Queue<LogEvent> _bootstrap = new();
    private readonly object _gate = new();
    private readonly LoggingLevelSwitch _level = new();
    private readonly string _session = Guid.NewGuid().ToString("N");
    private readonly string _prefix;
    private Logger? _file;
    private FileStream? _ownership;
    private bool _configured;
    private bool _disposed;
    private volatile bool _failed;
    private volatile bool _hasPersistedEvent;
    private volatile bool _disabled;
    private string? _activeFile;

    public LocalLogging(IApplicationPaths paths, int sessionNumber)
    {
        DirectoryPath = Path.IsPathFullyQualified(paths.DataDirectory) ? Path.Combine(paths.DataDirectory, "Logs") : "";
        _prefix = $"arvi-s{sessionNumber}-";
        Logger = new LoggerConfiguration().MinimumLevel.Verbose().Enrich.FromLogContext().WriteTo.Sink(this).CreateLogger();
    }

    public Logger Logger { get; }
    public string DirectoryPath { get; }
    public LoggingSettings? ActiveSettings { get; private set; }
    public string Status => _failed ? "Degraded" : !_configured ? "Initializing" : (_disabled || _file is null) ? "Disabled" : _hasPersistedEvent ? "Active" : "Waiting for a persisted event";

    // Each event ID maps to a fixed description. Unregistered events never persist their message or arguments.
    private static readonly IReadOnlyDictionary<int, string> Events = new Dictionary<int, string>
    {
        [100] = "Application startup initiated", [101] = "Launch mode determined", [102] = "Primary ownership acquired",
        [103] = "Generic Host initialized", [104] = "Configuration initialized", [105] = "Saved theme applied",
        [106] = "Global exception handlers registered", [107] = "Activation listener initialized",
        [108] = "Tray initialized", [109] = "Main window initialized", [110] = "Application startup completed",
        [111] = "Secondary activation completed", [112] = "Application startup failed", [113] = "Activation failed",
        [114] = "Launch argument rejected", [120] = "Shutdown requested", [121] = "Active chat cancelled",
        [122] = "Tray disposed", [123] = "Activation listener stopped", [124] = "Hosted services stopped",
        [125] = "Application resources disposed", [126] = "Shutdown cleanup completed", [127] = "Shutdown step failed",
        [128] = "Exception subscriptions released", [130] = "Unexpected dispatcher failure",
        [131] = "Unhandled process failure", [132] = "Unobserved task failure", [133] = "Settings operation failed",
        [134] = "Configuration persisted", [135] = "Logging settings committed", [136] = "Configuration recovery completed",
        [140] = "Chat response started", [141] = "Chat response completed",
        [142] = "Chat response cancelled", [143] = "Chat response failed", [144] = "Chat service initialized",
        [145] = "Local inference metrics", [146] = "Inference context budget",
        [150] = "Effective theme applied", [151] = "Theme service degraded", [152] = "Tray unavailable",
        [153] = "Window hidden to tray", [154] = "Lifecycle operation failed", [155] = "Window restored",
        [156] = "Startup registration preference committed", [157] = "Configuration unavailable",
        [160] = "Settings notification failed", [165] = "Host built", [168] = "Logging configured",
        [169] = "Log maintenance finished", [171] = "Database initialization completed",
        [172] = "Database initialization unavailable", [173] = "Database management operation failed",
        [158] = "Activation request rejected", [159] = "Activation connection failed",
        [180] = "Voice cancellation requested", [181] = "Voice session created", [182] = "Voice state changed",
        [183] = "Voice session recovered", [184] = "Voice parent cancelled", [185] = "Voice session failed",
        [186] = "Capture stopped for speech handoff", [187] = "Cancelled detector read drained",
        [188] = "Voice detection failed", [190] = "Microphone cancellation requested", [191] = "Microphone capture started",
        [192] = "Capture cancellation observed", [193] = "Microphone capture stopped and channels completed",
        [194] = "Audio read ended by capture cancellation", [195] = "Audio read cancelled by reader",
        [196] = "Endpoint check cancelled", [197] = "Endpoint check failed", [198] = "Windows audio endpoint notification"
    };

    public void Configure(LoggingSettings settings)
    {
        lock (_gate)
        {
            if (_configured || _disposed)
                return;

            ActiveSettings = settings;
            SetLevel(settings.MinimumLevel);
            _configured = true;
            if (settings.EnableFileLogging)
            {
                try
                {
                    EnsureDirectory();
                    _ownership = OpenGroupLock(_prefix);
                    SelfLog.Enable(_ =>
                    {
                        _failed = true;
                        Debug.WriteLine("Arvi.AI local logging reported a sink failure.");
                    });
                    _file = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.File(
                        Path.Combine(DirectoryPath, _prefix + ".log"),
                        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj} {Properties:j}{NewLine}",
                        rollingInterval: RollingInterval.Day, fileSizeLimitBytes: settings.MaxFileSizeBytes,
                        rollOnFileSizeLimit: true, retainedFileCountLimit: settings.MaxRetainedFiles,
                        retainedFileTimeLimit: TimeSpan.FromDays(settings.RetentionDays),
                        hooks: new ActiveFileHook(path => _activeFile = path)).CreateLogger();
                }
                catch (Exception ex) when (IsStorageError(ex))
                {
                    _failed = true;
                    Debug.WriteLine("Arvi.AI could not initialize local log storage.");
                    _ownership?.Dispose();
                    _ownership = null;
                }
            }

            foreach (var item in _bootstrap)
                Write(item);
            _bootstrap.Clear();
        }
    }

    public void SetLevel(ApplicationLogLevel level)
    {
        _disabled = level == ApplicationLogLevel.None;
        _level.MinimumLevel = level switch
        {
            ApplicationLogLevel.Trace => LogEventLevel.Verbose,
            ApplicationLogLevel.Debug => LogEventLevel.Debug,
            ApplicationLogLevel.Warning => LogEventLevel.Warning,
            ApplicationLogLevel.Error => LogEventLevel.Error,
            ApplicationLogLevel.Critical => LogEventLevel.Fatal,
            ApplicationLogLevel.None => LogEventLevel.Fatal,
            _ => LogEventLevel.Information
        };

    }

    public void Emit(LogEvent entry)
    {
        var safe = Sanitize(entry);
        lock (_gate)
        {
            if (_disposed)
                return;
            if (!_configured)
            {
                if (_bootstrap.Count == 100)
                    _bootstrap.Dequeue();
                _bootstrap.Enqueue(safe);
                Debug.WriteLine(safe.RenderMessage());
                return;
            }

            Write(safe);
        }
    }

    private void Write(LogEvent item)
    {
        if (_disabled || item.Level < _level.MinimumLevel)
            return;
        if (_file is not null && !_failed)
        {
            _file.Write(item);
            if (!_failed && !_hasPersistedEvent && _activeFile is { } path)
            {
                try { _hasPersistedEvent = new FileInfo(path).Length > 0; }
                catch (Exception error) when (IsStorageError(error)) { _failed = true; }
            }
        }
        else
            Debug.WriteLine(item.RenderMessage());
    }

    private LogEvent Sanitize(LogEvent entry)
    {
        var properties = new List<LogEventProperty> { new("Session", new ScalarValue(_session)) };
        void Add(string name, object value) => properties.Add(new(name, new ScalarValue(value)));

        if (entry.Properties.TryGetValue("SourceContext", out var source) && source is ScalarValue { Value: string context } && context.Length <= 200)
        {
            var component = context.Split('.', 3);
            Add("Component", component.Length >= 2 && component[0] == "Arvi" &&
                component[1] is "Desktop" or "Infrastructure" or "Windows" or "Application" or "AI"
                ? $"Arvi.{component[1]}" : "Framework");
        }
        else
            Add("Component", "Arvi");

        var template = HiddenTemplate;
        var id = entry.Properties.TryGetValue("EventId", out var eventId) && eventId is StructureValue structure
            ? structure.Properties.FirstOrDefault(p => p.Name == "Id")?.Value
            : eventId;
        if (id is ScalarValue { Value: int number } && Events.TryGetValue(number, out var description))
        {
            Add("Event", number);
            Add("Diagnostic", description);
            if (number == 120 && entry.Properties.TryGetValue("StateCode", out var shutdown) &&
                shutdown is ScalarValue { Value: int kind })
                Add("Reason", kind switch { 1 => "UserExit", 2 => "WindowsSessionEnding", 3 => "FatalError", 5 => "WindowClose", _ => "StartupFailure" });
            if (number == 100 && entry.Properties.TryGetValue("Version", out var version) &&
                version is ScalarValue { Value: string text } && text.Length <= 24 && Version.TryParse(text, out var parsed))
                Add("Version", parsed.ToString());
            template = SafeTemplate;
            foreach (var name in new[] { "DurationMs", "SchemaVersion", "StateCode", "DatabaseErrorCode" })
            {
                if (entry.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: int or long } scalar)
                    Add(name, scalar.Value!);
            }
            if (number is 145 or 146)
            {
                foreach (var name in new[] { "PromptTokens", "GeneratedTokens", "LoadMs", "PromptMs", "GenerationMs", "EstimatedPromptTokens", "ContextLength", "IncludedTurns" })
                {
                    if (entry.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: int or long } scalar)
                        Add(name, scalar.Value!);
                }
            }
            if (number is >= 180 and <= 198)
            {
                foreach (var name in new[] { "VoiceSession", "CaptureSession", "Interaction" })
                    if (entry.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: Guid guid })
                        Add(name, guid);
                foreach (var name in new[] { "Sequence", "State", "FailureCode" })
                    if (entry.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: int or long } scalar)
                        Add(name, scalar.Value!);
                if (entry.Properties.TryGetValue("Origin", out var origin) && origin is ScalarValue { Value: string reason } &&
                    reason is "ExplicitStop" or "CancelReadiness" or "CancelInteraction" or "SpeechHandoff" or
                        "PreferencesChanged" or "RestartCleanup" or "Shutdown" or "DeviceChanged" or
                        "ParentCancellation" or "CaptureCancellation" or "CaptureEnded" or "WindowMinimized" or "WindowHidden")
                    Add("Origin", reason);
                if (entry.Properties.TryGetValue("NotificationType", out var notification) &&
                    notification is ScalarValue { Value: string notificationKind } &&
                    notificationKind is "StateChanged" or "Added" or "Removed" or "DefaultCaptureChanged" or "PropertyChanged")
                    Add("NotificationType", notificationKind);
            }
            if (entry.Properties.TryGetValue("Operation", out var operation) && operation is ScalarValue { Value: Guid operationId })
                Add("Operation", operationId);
            if (entry.Properties.TryGetValue("Reference", out var reference) && reference is ScalarValue { Value: Guid referenceId })
                Add("Reference", $"ARVI-ERR-{referenceId.ToString("N")[..8].ToUpperInvariant()}");
        }
        for (var error = entry.Exception; error is not null && properties.Count < 20; error = error.InnerException)
        {
            var name = error.GetType().Name;
            var index = properties.Count;
            Add($"ExceptionType{index}", new string(name.Take(96).Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray()));
            Add($"ErrorCode{index}", error.HResult);
        }

        return new LogEvent(entry.Timestamp, entry.Level, null, template, properties);
    }

    public void EnsureDirectory()
    {
        if (!Path.IsPathFullyQualified(DirectoryPath))
            throw new IOException("The log directory is unavailable.");
        CheckAncestors();
        Directory.CreateDirectory(DirectoryPath);
        CheckAncestors();
    }

    private void CheckAncestors() => LocalStoragePath.RejectReparsePoints(DirectoryPath);

    public IReadOnlyList<FileInfo> ListFiles()
    {
        if (DirectoryPath.Length == 0)
            throw new IOException("The log directory is unavailable.");
        CheckAncestors();
        if (!Directory.Exists(DirectoryPath))
            return [];
        return new DirectoryInfo(DirectoryPath).EnumerateFiles("arvi-s*.log").Take(2000)
            .Where(file => LogName.IsMatch(file.Name) && (file.Attributes & FileAttributes.ReparsePoint) == 0).ToArray();
    }

    public LogCleanupResult ClearArchived(DateTimeOffset? olderThan = null, int? maxRetained = null)
    {
        var deleted = 0;
        var skipped = 0;
        var files = ListFiles().OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
        foreach (var group in files.Where((file, index) => (olderThan is null && maxRetained is null) ||
                     (olderThan is { } cutoff && file.LastWriteTimeUtc < cutoff.UtcDateTime) ||
                     (maxRetained is { } limit && index >= limit))
                     .GroupBy(file => LogName.Match(file.Name).Groups["session"].Value))
        {
            lock (_gate)
            {
                var prefix = $"arvi-s{group.Key}-";
                try
                {
                    using var groupLock = prefix == _prefix && _ownership is not null ? null : OpenGroupLock(prefix);
                    foreach (var file in group)
                    {
                        try
                        {
                            CheckAncestors();
                            if (string.Equals(file.FullName, _activeFile, StringComparison.OrdinalIgnoreCase) ||
                                (File.GetAttributes(file.FullName) & FileAttributes.ReparsePoint) != 0)
                            {
                                skipped++;
                                continue;
                            }
                            file.Delete();
                            deleted++;
                        }
                        catch (Exception error) when (IsStorageError(error)) { skipped++; }
                    }
                }
                catch (Exception error) when (IsStorageError(error)) { skipped += group.Count(); }
            }
        }
        return new(deleted, skipped);
    }

    private FileStream OpenGroupLock(string prefix)
    {
        var path = Path.Combine(DirectoryPath, prefix + ".active");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Invalid log lock.");
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            try { _file?.Dispose(); }
            finally
            {
                _ownership?.Dispose();
                SelfLog.Disable();
                _bootstrap.Clear();
            }
        }
    }

    private sealed class ActiveFileHook(Action<string> opened) : FileLifecycleHooks
    {
        public override Stream OnFileOpened(string path, Stream underlyingStream, System.Text.Encoding encoding)
        {
            opened(path);
            return underlyingStream;
        }
    }
}
