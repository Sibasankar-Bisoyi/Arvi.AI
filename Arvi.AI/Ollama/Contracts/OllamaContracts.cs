namespace Arvi.AI.Ollama.Contracts;

internal sealed record WireMessage(string Role, string? Content, string? Thinking = null);
internal sealed record WireOptions(double Temperature, int NumCtx, int NumPredict, int Seed, double? TopP, int? TopK, double? RepeatPenalty);
internal sealed record ChatBody(string Model, WireMessage[] Messages, bool Stream, bool Think, int KeepAlive, WireOptions Options);
internal sealed record ModelBody(string Model);
internal sealed record LifecycleBody(string Model, bool Stream, int KeepAlive);
internal sealed record WireVersion(string? Version);
internal sealed record WireModels(WireModel[]? Models);
internal sealed record WireDetails(string? Format, string? Family, string? ParameterSize, string? QuantizationLevel, int? ContextLength);
internal sealed record WireModel(string? Name, long? Size, string? Digest, DateTimeOffset? ModifiedAt,
    WireDetails? Details, string[]? Capabilities, string? RemoteHost, string? RemoteModel, int? ContextLength,
    Dictionary<string, System.Text.Json.JsonElement>? ModelInfo);
internal sealed record WireResult(WireMessage? Message, bool Done, string? DoneReason, string? Error,
    int? PromptEvalCount, int? EvalCount, long? LoadDuration, long? PromptEvalDuration, long? EvalDuration, long? TotalDuration);
