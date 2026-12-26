using Arvi.Application.Contracts.Inference;

namespace Arvi.Application.Abstractions.AI;

public interface IInferenceScheduler
{
    InferenceHandle Submit(InferenceRequest request, CancellationToken token = default);
    Task ChangeResidencyAsync(string model, bool load, CancellationToken token);
    InferenceSchedulerStatus Snapshot { get; }
    void SetCapacity(int capacity);
    Task StopAsync();
}
