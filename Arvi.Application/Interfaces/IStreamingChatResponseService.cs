using Arvi.Application.Contracts.AI;
using Arvi.Domain.Entities;

namespace Arvi.Application.Interfaces;

public interface IStreamingChatResponseService : IChatResponseService
{
    Task ValidateAsync(string model, CancellationToken token);
    IAsyncEnumerable<LLMStreamChunk> StreamAsync(Conversation conversation, string model, CancellationToken token);
}
