using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Repositories;

internal sealed class MessageRepository(DatabaseSession session) : IMessageRepository
{
    private static void ValidateContent(string content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 262144)
            throw new ArgumentException("Enter a message of up to 262,144 characters.", nameof(content));
    }

    public Task<ChatMessage?> AddAsync(ChatMessage message, CancellationToken token = default) =>
        AddCoreAsync(message, createConversation: false, token);

    public Task<ChatMessage?> AddFirstAsync(ChatMessage message, CancellationToken token = default)
    {
        if (message.Role != MessageRole.User) throw new ArgumentException("The first message must be from the user.");
        return AddCoreAsync(message, createConversation: true, token);
    }

    private Task<ChatMessage?> AddCoreAsync(ChatMessage message, bool createConversation, CancellationToken token)
    {
        ValidateContent(message.Content);
        if (message.Id == Guid.Empty || !Enum.IsDefined(message.Role) || !Enum.IsDefined(message.Status))
            throw new ArgumentException("The message identifier, role, or status is invalid.", nameof(message));

        return session.ExecuteTransactionAsync<ChatMessage?>(async (db, ct) =>
        {
            var messages = db.Messages;
            if (await messages.FindAsync([message.Id], ct) is { } existing)
            {
                if (existing.ConversationId != message.ConversationId || existing.Role != message.Role ||
                    existing.Content != message.Content)
                    throw new InvalidOperationException("The message identifier is already in use.");
                return existing;
            }

            var row = await db.Conversations.FindAsync([message.ConversationId], ct);
            if (row is null && createConversation)
            {
                var now = DateTimeOffset.UtcNow;
                row = new ConversationRow { Id = message.ConversationId, CreatedAt = now, UpdatedAt = now };
                db.Conversations.Add(row);
            }
            if (row is null || row.IsArchived)
                return null;

            if (!row.IsTitleManuallySet && message.Role == MessageRole.User &&
                !await messages.AnyAsync(item => item.ConversationId == row.Id && item.Role == MessageRole.User, ct))
                row.Title = Conversation.TitleFromMessage(message.Content);

            var stored = message with { SequenceNumber = row.NextSequence++, CreatedAt = message.CreatedAt.ToUniversalTime() };
            row.UpdatedAt = DateTimeOffset.UtcNow;
            row.LastMessageAt = stored.CreatedAt;
            db.Add(stored);
            await db.SaveChangesAsync(ct);
            return stored;
        }, token);
    }

    public Task<ChatMessage?> GetAsync(Guid id, CancellationToken token = default) =>
        session.ExecuteAsync((db, ct) => db.Messages.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct), token);

    public Task<IReadOnlyList<ChatMessage>> ListAsync(Guid conversationId, long? beforeSequence, int limit, CancellationToken token = default) =>
        session.ExecuteAsync<IReadOnlyList<ChatMessage>>(async (db, ct) =>
        {
            var query = db.Messages.AsNoTracking().Where(item => item.ConversationId == conversationId);
            if (beforeSequence is { } before)
                query = query.Where(item => item.SequenceNumber < before);

            var page = await query.OrderByDescending(item => item.SequenceNumber)
                .Take(Math.Clamp(limit, 1, 200)).ToListAsync(ct);
            page.Reverse();
            return page;
        }, token);

    public Task<int> CountAsync(Guid conversationId, CancellationToken token = default) =>
        session.ExecuteAsync((db, ct) => db.Messages.CountAsync(item => item.ConversationId == conversationId, ct), token);

    public Task<bool> ReplaceAssistantAsync(ChatMessage original, string content, CancellationToken token = default)
    {
        ValidateContent(content);
        return session.ExecuteAsync(async (db, ct) =>
            await db.Messages.Where(row => row.Id == original.Id && row.ConversationId == original.ConversationId &&
                    row.Role == MessageRole.Assistant && row.Content == original.Content && row.Status == original.Status &&
                    db.Conversations.Any(chat => chat.Id == row.ConversationId && !chat.IsArchived) &&
                    !db.Messages.Any(later => later.ConversationId == row.ConversationId &&
                        later.Role == MessageRole.Assistant && later.SequenceNumber > row.SequenceNumber))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, content)
                    .SetProperty(row => row.Status, MessageStatus.Completed), ct) == 1, token);
    }

    public Task<bool> UpdateStatusAsync(Guid id, MessageStatus status, CancellationToken token = default)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));
        return session.ExecuteAsync(async (db, ct) => await db.Messages.Where(item => item.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, status), ct) != 0, token);
    }

    public Task<bool> UpdateContentAsync(Guid id, string content, CancellationToken token = default)
    {
        ValidateContent(content);
        return session.ExecuteAsync(async (db, ct) => await db.Messages.Where(item => item.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.Content, content), ct) != 0, token);
    }
}
