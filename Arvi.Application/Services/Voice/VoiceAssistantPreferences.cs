using System.Text.Json;
using Arvi.Application.Interfaces;

namespace Arvi.Application.Services.Voice;

public sealed record VoiceAssistantPreferences(bool Enabled = false, bool SpokenResponses = false, int CooldownMs = 1000);

public sealed class VoiceAssistantPreferenceStore(IUserSettingsRepository settings)
{
    private const string Key = "audio.voice-assistant";

    public async Task<VoiceAssistantPreferences> LoadAsync(CancellationToken token)
    {
        var json = await settings.GetAsync(Key, token).ConfigureAwait(false);
        if (json is null || json.Length > 4096) return new();
        try
        {
            var value = JsonSerializer.Deserialize<VoiceAssistantPreferences>(json);
            return value is { CooldownMs: >= 300 and <= 5000 } ? value : new();
        }
        catch (JsonException) { return new(); }
    }

    public Task SaveAsync(VoiceAssistantPreferences value, CancellationToken token)
    {
        if (value.CooldownMs is < 300 or > 5000) throw new ArgumentOutOfRangeException(nameof(value));
        return settings.UpsertAsync(new Dictionary<string, string> { [Key] = JsonSerializer.Serialize(value) }, token);
    }
}
