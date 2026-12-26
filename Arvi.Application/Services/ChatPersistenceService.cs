using System.Collections.Immutable;
using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;

namespace Arvi.Application.Services;

public sealed class ChatPersistenceService(IConversationRepository conversations, IMessageRepository messages)
{
    public Task<ChatMessage?> PersistAsync(ChatMessage message, CancellationToken token = default) =>
        messages.AddAsync(message, token);

    public Task<ChatMessage?> PersistInterruptedAsync(Guid conversationId, string content, bool cancelled,
        CancellationToken token = default) =>
        messages.AddAsync(new ChatMessage(Guid.NewGuid(), conversationId, Arvi.Domain.Enums.MessageRole.Assistant,
            content, DateTimeOffset.UtcNow)
        {
            Status = cancelled ? Arvi.Domain.Enums.MessageStatus.Cancelled : Arvi.Domain.Enums.MessageStatus.Failed
        }, token);

    public async Task<Conversation?> ReadResponseContextAsync(Guid conversationId, int pageSize, CancellationToken token = default)
    {
        var conversation = await conversations.GetAsync(conversationId, token).ConfigureAwait(false);
        if (conversation is null)
            return null;

        var page = await messages.ListAsync(conversationId, null, pageSize, token).ConfigureAwait(false);
        return conversation with { Messages = page.ToImmutableArray() };
    }
}
