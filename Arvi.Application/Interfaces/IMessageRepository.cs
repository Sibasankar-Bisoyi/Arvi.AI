using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Application.Interfaces;

public interface IMessageRepository
{
    Task<ChatMessage?> AddAsync(ChatMessage message, CancellationToken token = default);
    Task<ChatMessage?> AddFirstAsync(ChatMessage message, CancellationToken token = default);
    Task<ChatMessage?> GetAsync(Guid id, CancellationToken token = default);
    Task<IReadOnlyList<ChatMessage>> ListAsync(Guid conversationId, long? beforeSequence, int limit, CancellationToken token = default);
    Task<int> CountAsync(Guid conversationId, CancellationToken token = default);
    Task<bool> ReplaceAssistantAsync(ChatMessage original, string content, CancellationToken token = default);
    Task<bool> UpdateStatusAsync(Guid id, MessageStatus status, CancellationToken token = default);
    Task<bool> UpdateContentAsync(Guid id, string content, CancellationToken token = default);
}
