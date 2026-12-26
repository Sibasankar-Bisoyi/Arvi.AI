namespace Arvi.Application.Contracts.AI;

public enum LLMRole { System, User, Assistant }
public sealed record LLMMessage(LLMRole Role, string Content);
public sealed record LLMGenerationOptions(double Temperature = 0, int ContextLength = 2048,
    int MaxOutputTokens = 256, int Seed = 42, double? TopP = null, int? TopK = null,
    double? RepeatPenalty = null, int? KeepAliveSeconds = null, bool Reasoning = false, int? RequestTimeoutSeconds = null);
public sealed record LLMRequest(string Model, IReadOnlyList<LLMMessage> Messages, LLMGenerationOptions? Options = null);
public sealed record LLMResponse(string Content, LLMInferenceMetrics Metrics, string? FinishReason);
public sealed record LLMStreamChunk(string Content, string? Thinking, bool Done, LLMInferenceMetrics? Metrics, string? FinishReason);
public sealed record LLMInferenceMetrics(int? PromptTokens, int? GeneratedTokens, TimeSpan? Load,
    TimeSpan? Prompt, TimeSpan? Generation, TimeSpan? Total)
{
    public double? TokensPerSecond => Generation?.TotalSeconds > 0 ? GeneratedTokens / Generation.Value.TotalSeconds : null;
}
public sealed record LLMModelInfo(string Name, string? Family, string? Parameters, string? Quantization,
    long? Bytes, string? Digest, DateTimeOffset? ModifiedAt, bool? Loaded, IReadOnlyList<string>? Capabilities, int? ContextLength = null);
public sealed record LLMHealthStatus(bool Available, string? Version, LLMErrorCode? Error = null);
public enum LLMErrorCode
{
    RuntimeUnavailable, ModelNotFound, ModelLoadFailed, InsufficientResources, InvalidRequest,
    RequestTimeout, RequestCancelled, ConnectionFailed, InvalidResponse, StreamInterrupted, RuntimeError, UnknownError,
    QueueFull, QueueTimeout, SchedulerUnavailable, SchedulerShuttingDown, ContextLimitExceeded,
    InvalidModelConfiguration, InvalidPromptTemplate, ConfigurationPersistenceFailed, TemplateInUse
}
