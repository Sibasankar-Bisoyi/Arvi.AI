using Microsoft.Extensions.Logging;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;

namespace Arvi.Infrastructure.Configuration;

public sealed class JsonSettingsService(IApplicationPaths paths, SettingsValidator validator,
                                        AtomicFileWriter writer, ILogger<JsonSettingsService>? logger = null) : ISettingsService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        Converters = { new NamedEnumConverter<AppTheme>(), new NamedEnumConverter<ApplicationLogLevel>() }
    };

    private readonly SemaphoreSlim _gate = new(1);
    private volatile SettingsSnapshot _current = new(new AppSettings(), SettingsStorageStatus.Unavailable);
    private bool _initialized;

    public SettingsSnapshot Current => _current;
    public event EventHandler? SettingsChanged;

    public AppSettings CreateDefaultSettings() => new();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
                return;

            try
            {
                var file = GetSettingsPath();
                using var fileLock = AcquireFileLock(file);
                var primary = await ReadAsync(file, cancellationToken).ConfigureAwait(false);
                if (primary.Settings is { } settings)
                    _current = new(settings, SettingsStorageStatus.Ready);
                else if (primary.State == FileState.Newer)
                    SetUnsupported();
                else
                    await RecoverAsync(file, primary.State, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                logger?.LogWarning(157, exception, "Settings initialization failed");
                _current = new(CreateDefaultSettings(), SettingsStorageStatus.Unavailable,
                    "Local settings are unavailable. Default preferences are active. Check access to the data folder.");
            }

            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (validator.Validate(settings) is { } error)
                throw new SettingsPersistenceException(error);

            if (Current.Status == SettingsStorageStatus.UnsupportedVersion)
                throw new SettingsPersistenceException(Current.Notice!);

            var file = GetSettingsPath();
            using var fileLock = AcquireFileLock(file);
            var primary = await ReadAsync(file, cancellationToken).ConfigureAwait(false);
            if (primary.State == FileState.Newer)
            {
                _current = Current with { Status = SettingsStorageStatus.UnsupportedVersion, Notice = CompatibilityNotice };
                throw new SettingsPersistenceException(CompatibilityNotice);
            }

            var originalPath = primary.State switch
            {
                FileState.Valid => file + ".bak",
                FileState.Invalid => CreateArchivePath(file),
                _ => null
            };
            await WriteAsync(file, settings, primary.State != FileState.Missing, originalPath, cancellationToken)
                .ConfigureAwait(false);
            _current = new(settings, SettingsStorageStatus.Ready);
            _initialized = true;
            logger?.LogInformation(134, "Configuration persisted {SchemaVersion}", settings.SchemaVersion);
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            logger?.LogWarning(133, exception, "Settings save failed");
            const string message = "Settings couldn’t be saved. Check available disk space and access to the data folder, then retry.";
            _current = Current with { Status = SettingsStorageStatus.Unavailable, Notice = message };
            throw new SettingsPersistenceException(message, exception);
        }
        finally
        {
            _gate.Release();
        }

        NotifySettingsChanged();
    }

    private async Task RecoverAsync(string file, FileState primaryState, CancellationToken cancellationToken)
    {
        var backup = await ReadAsync(file + ".bak", cancellationToken).ConfigureAwait(false);
        if (backup.State == FileState.Newer)
        {
            SetUnsupported();
            return;
        }

        var settings = backup.Settings ?? CreateDefaultSettings();
        var corrupt = primaryState == FileState.Invalid;
        await WriteAsync(file, settings, corrupt, corrupt ? CreateArchivePath(file) : null, cancellationToken)
            .ConfigureAwait(false);

        var notice = (corrupt, backup.State) switch
        {
            (true, FileState.Valid) => "An invalid settings file was archived and settings were restored from the backup.",
            (true, _) => "An invalid settings file was archived and default settings were restored.",
            (false, FileState.Valid) => "The missing settings file was restored from the backup.",
            (false, FileState.Invalid) => "The settings backup was invalid. Default settings were restored.",
            _ => null
        };
        _current = new(settings, notice is null ? SettingsStorageStatus.Ready : SettingsStorageStatus.Recovered, notice);
    }

    internal static string SerializeSnapshot(AppSettings settings) => JsonSerializer.Serialize(settings, JsonOptions);
    internal static AppSettings? DeserializeSnapshot(string value) => JsonSerializer.Deserialize<AppSettings>(value, JsonOptions);

    internal async Task<AppSettings?> ReadLegacyForImportAsync(CancellationToken token)
    {
        var file = GetSettingsPath();
        var primary = await ReadAsync(file, token).ConfigureAwait(false);
        if (primary.Settings is not null)
            return primary.Settings;
        if (primary.State == FileState.Newer)
            throw new InvalidDataException("The legacy settings version is unsupported.");

        var backup = await ReadAsync(file + ".bak", token).ConfigureAwait(false);
        if (backup.Settings is not null)
            return backup.Settings;
        if (primary.State == FileState.Missing && backup.State == FileState.Missing)
            return null;
        throw new InvalidDataException("The legacy settings could not be validated.");
    }

    private async Task<(FileState State, AppSettings? Settings)> ReadAsync(string file, CancellationToken cancellationToken)
    {
        try
        {
            LocalStoragePath.RejectReparsePoints(file);
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                                                    4096, FileOptions.Asynchronous);
            if (stream.Length > 1024 * 1024)
                throw new IOException("The settings file exceeds the 1 MiB limit.");

            // Read the version before checking the current schema's required properties.
            using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 24 }, cancellationToken)
                .ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (FileState.Invalid, null);

            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals(nameof(AppSettings.SchemaVersion)) && property.Value.ValueKind == JsonValueKind.Number &&
                    (property.Value.TryGetInt32(out var version)
                        ? version > AppSettings.CurrentSchemaVersion
                        : property.Value.TryGetDouble(out var extended) && extended > int.MaxValue))
                {
                    return (FileState.Newer, null);
                }
            }

            var settings = root.Deserialize<AppSettings>(JsonOptions);
            return settings is not null && validator.Validate(settings) is null
                ? (FileState.Valid, settings)
                : (FileState.Invalid, null);
        }
        catch (DirectoryNotFoundException)
        {
            return (FileState.Missing, null);
        }
        catch (FileNotFoundException)
        {
            return (FileState.Missing, null);
        }
        catch (JsonException)
        {
            return (FileState.Invalid, null);
        }
    }

    private Task WriteAsync(string file, AppSettings settings, bool replace, string? originalPath, CancellationToken token)
    {
        if (validator.Validate(settings) is { } error)
            throw new SettingsPersistenceException(error);

        return writer.WriteAsync(file, JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions), replace, originalPath, token);
    }

    private string GetSettingsPath()
    {
        if (!Path.IsPathFullyQualified(paths.DataDirectory))
            throw new IOException("Local application data directory could not be resolved.");

        return Path.Combine(paths.DataDirectory, "Configuration", "settings.json");
    }

    private static FileStream AcquireFileLock(string file)
    {
        LocalStoragePath.RejectReparsePoints(file);
        LocalStoragePath.RejectReparsePoints(file + ".bak");
        LocalStoragePath.RejectReparsePoints(file + ".lock");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Separate instances coordinate through this handle. The lock file contains no settings.
        return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static string CreateArchivePath(string file) =>
        Path.Combine(Path.GetDirectoryName(file)!, $"settings.corrupt.{DateTimeOffset.UtcNow:yyyyMMdd'T'HHmmssfff'Z'}.{Guid.NewGuid():N}.json");

    private const string CompatibilityNotice =
        "These settings were created by a newer version of Arvi.AI. They were preserved. Use a compatible version to edit them.";

    private void SetUnsupported() =>
        _current = new(CreateDefaultSettings(), SettingsStorageStatus.UnsupportedVersion, CompatibilityNotice);

    private static bool IsStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or JsonException or NotSupportedException
        or ArgumentException;

    private void NotifySettingsChanged()
    {
        if (SettingsChanged is not { } handlers)
            return;

        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                logger?.LogWarning(160, exception, "Settings notification failed");
            }
        }
    }

    public void Dispose() => _gate.Dispose();

    private sealed class NamedEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.GetString() is { } text &&
            Enum.TryParse<T>(text, true, out var theme) &&
            string.Equals(theme.ToString(), text, StringComparison.OrdinalIgnoreCase) && Enum.IsDefined(theme)
                ? theme
                : throw new JsonException("Invalid settings enumeration value.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    private enum FileState { Missing, Valid, Invalid, Newer }
}
