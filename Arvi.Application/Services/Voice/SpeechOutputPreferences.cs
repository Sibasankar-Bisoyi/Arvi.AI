using System.Text.Json;
using Arvi.Application.Interfaces;

namespace Arvi.Application.Services.Voice;

public sealed record SpeechOutputPreferences(bool Enabled = false, float Speed = 1, float Volume = 0.8f)
{
    public bool IsValid => Speed is >= 0.5f and <= 2f && Volume is >= 0 and <= 1;
}

public sealed class SpeechOutputPreferenceStore(IUserSettingsRepository settings)
{
    private const string Key = "audio.speech-output";

    public async Task<SpeechOutputPreferences> LoadAsync(CancellationToken token)
    {
        var value = await settings.GetAsync(Key, token).ConfigureAwait(false);
        if (value is null || value.Length > 4096) return new();
        try
        {
            var preferences = JsonSerializer.Deserialize<SpeechOutputPreferences>(value);
            return preferences is { IsValid: true } ? preferences : new();
        }
        catch (JsonException) { return new(); }
    }

    public Task SaveAsync(SpeechOutputPreferences preferences, CancellationToken token)
    {
        if (!preferences.IsValid) throw new ArgumentException("Invalid speech output preferences.", nameof(preferences));
        return settings.UpsertAsync(new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(preferences) }, token);
    }
}
