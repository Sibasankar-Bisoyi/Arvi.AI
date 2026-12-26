using Arvi.Application.Contracts.AI;

namespace Arvi.AI.Ollama;

public sealed class OllamaOptions
{
    public string BaseAddress { get; set; } = "http://127.0.0.1:11434";
    public string DefaultModel { get; set; } = "qwen2.5:1.5b-instruct-q4_K_M";
    public int PollSeconds { get; set; } = 30;
    public int HealthSeconds { get; set; } = 3;
    public int DiscoverySeconds { get; set; } = 10;
    public int LoadSeconds { get; set; } = 120;
    public int UnloadSeconds { get; set; } = 30;
    public int FirstContentSeconds { get; set; } = 120;
    public int InactivitySeconds { get; set; } = 60;
    public int InferenceSeconds { get; set; } = 300;
    public int KeepAliveSeconds { get; set; } = 120;
    public int MaxRequestBytes { get; set; } = 65_536;
    public int MaxResponseBytes { get; set; } = 2_097_152;
    public int MaxRecordChars { get; set; } = 65_536;
    public double Temperature { get; set; }
    public int ContextLength { get; set; } = 2048;
    public int MaxOutputTokens { get; set; } = 256;

    public Uri ValidatedAddress()
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(BaseAddress,
                @"\Ahttp://(?:127\.0\.0\.1|\[::1\])(?::[0-9]{1,5})?/?\z") ||
            !Uri.TryCreate(BaseAddress, UriKind.Absolute, out var address) || address.Port <= 0)
            throw new InvalidOperationException("Ollama requires an HTTP loopback IP and valid port.");
        if (!OllamaClient.ValidModel(DefaultModel) || PollSeconds is < 5 or > 3600 ||
            new[] { HealthSeconds, DiscoverySeconds, LoadSeconds, UnloadSeconds, FirstContentSeconds,
                InactivitySeconds, InferenceSeconds }.Any(seconds => seconds is < 1 or > 900) ||
            KeepAliveSeconds is < 0 or > 3600 || MaxRequestBytes is < 1024 or > 262144 ||
            MaxResponseBytes is < 1024 or > 8388608 || MaxRecordChars is < 256 or > 262144 ||
            !ValidGeneration(Generation))
            throw new InvalidOperationException("Ollama configuration is outside the supported limits.");
        return address;
    }

    public LLMGenerationOptions Generation => new(Temperature, ContextLength, MaxOutputTokens);
    internal static bool ValidGeneration(LLMGenerationOptions options) =>
        options.Temperature is >= 0 and <= 2 && options.ContextLength is >= 512 and <= 32768 &&
        options.MaxOutputTokens is >= 1 and <= 4096 &&
        options.TopP is null or (> 0 and <= 1) && options.TopK is null or (>= 1 and <= 100) &&
        options.RepeatPenalty is null or (>= 0.5 and <= 2) && options.KeepAliveSeconds is null or (>= 0 and <= 3600) &&
        options.RequestTimeoutSeconds is null or (>= 1 and <= 600);
}
