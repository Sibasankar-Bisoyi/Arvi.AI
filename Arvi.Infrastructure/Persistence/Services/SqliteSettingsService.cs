using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;
using Arvi.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Arvi.Infrastructure.Persistence.Services;

internal sealed class SqliteSettingsService(IDatabaseInitializer initializer, IUserSettingsRepository repository,
    SettingsMigrationService migration, SettingsValidator validator, ILogger<SqliteSettingsService> logger) : ISettingsService
{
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
            if ((await initializer.InitializeAsync(cancellationToken).ConfigureAwait(false)).Status != DatabaseStatus.Ready)
                throw new InvalidOperationException("The database is unavailable.");

            await migration.ImportAsync(cancellationToken).ConfigureAwait(false);
            var raw = await repository.GetAsync(SettingsMigrationService.Preferences, cancellationToken).ConfigureAwait(false);
            var snapshot = raw is null ? new AppSettings() : JsonSettingsService.DeserializeSnapshot(raw);
            if (snapshot is null || validator.Validate(snapshot) is not null)
                throw new InvalidDataException("Stored settings could not be validated.");

            _current = new(snapshot, SettingsStorageStatus.Ready);
            _initialized = true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(157, error, "Database settings unavailable");
            _current = new(new AppSettings(), SettingsStorageStatus.Unavailable,
                "Saved preferences are unavailable. Defaults are active for this session. Resolve the storage issue and restart before saving.");
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (validator.Validate(settings) is { } problem)
            throw new SettingsPersistenceException(problem);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized)
                throw new SettingsPersistenceException(Current.Notice ?? "Settings storage is unavailable.");

            await repository.UpsertAsync(new Dictionary<string, string>
            {
                [SettingsMigrationService.Preferences] = JsonSettingsService.SerializeSnapshot(settings)
            }, cancellationToken).ConfigureAwait(false);

            _current = new(settings, SettingsStorageStatus.Ready);
        }
        catch (Exception error) when (error is not OperationCanceledException and not SettingsPersistenceException)
        {
            throw new SettingsPersistenceException("Could not save settings to the local database.", error);
        }
        finally { _gate.Release(); }

        if (SettingsChanged is { } handlers)
            foreach (EventHandler handler in handlers.GetInvocationList())
                try { handler(this, EventArgs.Empty); }
                catch (Exception error) { logger.LogWarning(160, error, "Settings notification failed"); }
    }
}
