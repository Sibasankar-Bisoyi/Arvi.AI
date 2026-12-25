using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Validation;

namespace Arvi.Application.Services;

public sealed class SettingsSaveCoordinator(ISettingsService settings, SettingsValidator validator, IStartupService startup)
{
    public async Task SaveAsync(AppSettings candidate)
    {
        if (validator.Validate(candidate) is { } issue)
            throw new SettingsPersistenceException(issue);
        if (settings.Current.Status == SettingsStorageStatus.UnsupportedVersion)
            throw new SettingsPersistenceException(settings.Current.Notice!);

        Action? rollback = null;
        if (settings.Current.Settings.General.LaunchAtStartup != candidate.General.LaunchAtStartup)
            rollback = startup.Apply(candidate.General.LaunchAtStartup);

        try
        {
            await settings.SaveAsync(candidate);
        }
        catch
        {
            try { rollback?.Invoke(); }
            catch (Exception exception)
            {
                throw new SettingsPersistenceException(
                    "Settings were not saved and the Windows startup entry could not be restored. Check Startup apps in Windows.", exception);
            }
            throw;
        }
    }
}
