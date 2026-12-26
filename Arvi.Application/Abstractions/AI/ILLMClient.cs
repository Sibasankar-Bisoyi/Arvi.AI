using Arvi.Application.Contracts.AI;

namespace Arvi.Application.Abstractions.AI;

public interface ILLMClient
{
    Task<LLMHealthStatus> CheckHealthAsync(CancellationToken token);
    Task<IReadOnlyList<LLMModelInfo>> GetInstalledModelsAsync(CancellationToken token);
    Task<IReadOnlyList<LLMModelInfo>> GetLoadedModelsAsync(CancellationToken token);
    Task<LLMModelInfo> GetModelAsync(string model, CancellationToken token);
    Task LoadAsync(string model, CancellationToken token);
    Task UnloadAsync(string model, CancellationToken token);
    Task<LLMResponse> ChatAsync(LLMRequest request, CancellationToken token);
    IAsyncEnumerable<LLMStreamChunk> StreamAsync(LLMRequest request, CancellationToken token);
}
