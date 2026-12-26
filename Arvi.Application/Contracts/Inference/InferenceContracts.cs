using Arvi.Application.Contracts.AI;

namespace Arvi.Application.Contracts.Inference;

public sealed record InferenceRequest(LLMRequest Request, int ExecutionSeconds = 300, Guid? ConversationId = null);
public enum InferenceRequestStatus { Waiting, Running, Completed, Cancelled, TimedOut, Failed, ShuttingDown }
public sealed record InferenceResult(InferenceRequestStatus Status, LLMErrorCode? Error,
    LLMInferenceMetrics? Metrics, TimeSpan QueueTime, TimeSpan ExecutionTime);
public sealed record InferenceSchedulerStatus(int Capacity, int Active, int Waiting, bool Stopping,
    long Completed, long Failed, long Cancelled, long Rejected);

public sealed class InferenceSchedulerOptions
{
    public int Capacity { get; set; } = 10;
    public int QueueSeconds { get; set; } = 120;
    public int BackpressureSeconds { get; set; } = 10;
}

public sealed class InferenceHandle(Guid id, Func<InferenceRequestStatus> status, Func<CancellationToken, IAsyncEnumerable<LLMStreamChunk>> read,
    Task<bool> started, Task<InferenceResult> completion, Func<Task> cancel)
{
    public Guid Id { get; } = id;
    public InferenceRequestStatus Status => status();
    public Task<bool> Started { get; } = started;
    public Task<InferenceResult> Completion { get; } = completion;
    public IAsyncEnumerable<LLMStreamChunk> ReadAsync(CancellationToken token = default) => read(token);
    public Task CancelAsync() => cancel();
}
