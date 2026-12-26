using System.Text.Json;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;

namespace Arvi.Application.Services;

public sealed class MicrophonePreferenceStore(IUserSettingsRepository settings)
{
    private const string Key = "audio.microphone";

    public async Task<MicrophonePreferences> LoadAsync(CancellationToken token = default)
    {
        var value = await settings.GetAsync(Key, token).ConfigureAwait(false);
        if (value is null || value.Length > 4096) return new();
        try
        {
            var preferences = JsonSerializer.Deserialize<MicrophonePreferences>(value);
            return preferences is { IsValid: true } ? preferences : new();
        }
        catch (JsonException) { return new(); }
    }

    public Task SaveAsync(MicrophonePreferences preferences, CancellationToken token = default)
    {
        if (!preferences.IsValid) throw new ArgumentException("Invalid microphone preference.", nameof(preferences));
        return settings.UpsertAsync(new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(preferences) }, token);
    }
}
