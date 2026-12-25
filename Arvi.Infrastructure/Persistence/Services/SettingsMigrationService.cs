using Arvi.Infrastructure.Configuration;
using Arvi.Infrastructure.Persistence.Repositories;

namespace Arvi.Infrastructure.Persistence.Services;

internal sealed class SettingsMigrationService(JsonSettingsService legacy, UserSettingsRepository repository)
{
    internal const string Preferences = "application.preferences.v1";
    internal const string Marker = "migration.legacy-json.v1";

    public async Task ImportAsync(CancellationToken token)
    {
        if (await repository.GetAsync(Marker, token) == "1")
            return;

        var values = new Dictionary<string, string> { [Marker] = "1" };
        if (await repository.GetAsync(Preferences, token) is null &&
            await legacy.ReadLegacyForImportAsync(token) is { } settings)
            values[Preferences] = JsonSettingsService.SerializeSnapshot(settings);

        await repository.ImportAsync(values, token);
    }
}
