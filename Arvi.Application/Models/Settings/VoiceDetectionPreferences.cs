using System.Text.Json.Serialization;

namespace Arvi.Application.Models.Settings;

public enum WakeSensitivity { Low, Medium, High }

public sealed record VoiceDetectionPreferences(bool Enabled = false, WakeSensitivity Sensitivity = WakeSensitivity.Medium,
    float VadThreshold = 0.5f, int InitialSpeechMs = 5000, int SilenceMs = 800, int MaximumSpeechMs = 30000, int CooldownMs = 1000)
{
    public const string Phrase = "Hey Arvi";
    public const string ModelId = "sherpa-zipformer-zh-en-2025-12-20";
    public string Model { get; init; } = ModelId;
    [JsonIgnore]
    public bool IsValid => Model == ModelId && Enum.IsDefined(Sensitivity) &&
        VadThreshold is >= 0.1f and <= 0.9f && InitialSpeechMs is >= 1000 and <= 15000 &&
        SilenceMs is >= 300 and <= 3000 && MaximumSpeechMs is >= 1000 and <= 30000 && CooldownMs is >= 0 and <= 5000;
}
