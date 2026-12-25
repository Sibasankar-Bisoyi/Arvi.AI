using Arvi.Application.Models.Settings;

namespace Arvi.Application.Interfaces;

public enum SettingsStorageStatus
{
    Ready,
    Recovered,
    Unavailable,
    UnsupportedVersion
}

public sealed record SettingsSnapshot(AppSettings Settings, SettingsStorageStatus Status, string? Notice = null);

public sealed class SettingsPersistenceException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public interface ISettingsService
{
    SettingsSnapshot Current { get; }
    event EventHandler? SettingsChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
    AppSettings CreateDefaultSettings();
}

public interface IApplicationPaths
{
    string DataDirectory { get; }
}
