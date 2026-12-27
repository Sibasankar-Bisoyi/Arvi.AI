using System.Text.Json;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;

namespace Arvi.Application.Services.Voice;

public sealed class VoicePreferenceStore(IUserSettingsRepository settings)
{
    private const string Key = "audio.voice-detection";

    public async Task<VoiceDetectionPreferences> LoadAsync(CancellationToken token)
    {
        var value = await settings.GetAsync(Key, token).ConfigureAwait(false);
        if (value is null || value.Length > 4096) return new();
        try
        {
            var preferences = JsonSerializer.Deserialize<VoiceDetectionPreferences>(value);
            return preferences is { IsValid: true } ? preferences : new();
        }
        catch (JsonException) { return new(); }
    }

    public Task SaveAsync(VoiceDetectionPreferences preferences, CancellationToken token)
    {
        if (!preferences.IsValid) throw new ArgumentException("Invalid voice detection settings.", nameof(preferences));
        return settings.UpsertAsync(new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(preferences) }, token);
    }
}
