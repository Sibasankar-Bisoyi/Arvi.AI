using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Infrastructure.Chat;

public sealed class InMemoryConversationStore(TimeProvider? clock = null) : IConversationStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _conversations = new();
    private readonly HashSet<Guid> _messageIds = new();
    private long _revision;

    public IReadOnlyList<Conversation> GetConversations()
    {
        lock (_gate)
        {
            return _conversations.Values.OrderByDescending(entry => entry.Conversation.UpdatedAt)
                .ThenByDescending(entry => entry.Revision)
                .Select(entry => entry.Conversation)
                .ToArray();
        }
    }

    public Conversation? GetConversation(Guid id)
    {
        lock (_gate)
            return _conversations.GetValueOrDefault(id)?.Conversation;
    }

    public Conversation CreateConversation()
    {
        lock (_gate)
        {
            Guid id;
            do
            {
                id = Guid.NewGuid();
            } while (_conversations.ContainsKey(id));

            var now = _clock.GetUtcNow();
            var conversation = new Conversation(id, Conversation.DefaultTitle, now, now, false, []);
            return Save(conversation);
        }
    }

    public Conversation? RenameConversation(Guid id, string title)
    {
        if (!Conversation.IsValidTitle(title))
            throw new ArgumentException("Enter a title between 1 and 100 characters.", nameof(title));

        lock (_gate)
        {
            if (!_conversations.TryGetValue(id, out var entry))
                return null;

            return Save(entry.Conversation with
            {
                Title = title.Trim(),
                IsTitleManuallySet = true,
                UpdatedAt = _clock.GetUtcNow()
            });
        }
    }

    public Conversation? AddMessage(Guid conversationId, MessageRole role, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        lock (_gate)
        {
            if (!_conversations.TryGetValue(conversationId, out var entry))
                return null;

            var conversation = entry.Conversation;
            Guid id;
            do
            {
                id = Guid.NewGuid();
            } while (!_messageIds.Add(id));

            var now = _clock.GetUtcNow();
            var title = role == MessageRole.User && !conversation.IsTitleManuallySet &&
                        !conversation.Messages.Any(message => message.Role == MessageRole.User)
                ? Conversation.TitleFromMessage(content)
                : conversation.Title;

            return Save(conversation with
            {
                Title = title,
                UpdatedAt = now,
                Messages = conversation.Messages.Add(new ChatMessage(id, conversationId, role, content, now))
            });
        }
    }

    public bool DeleteConversation(Guid id)
    {
        lock (_gate)
        {
            if (!_conversations.Remove(id, out var entry))
                return false;

            foreach (var message in entry.Conversation.Messages)
                _messageIds.Remove(message.Id);

            return true;
        }
    }

    private Conversation Save(Conversation conversation)
    {
        _conversations[conversation.Id] = new Entry(conversation, ++_revision);
        return conversation;
    }

    private sealed record Entry(Conversation Conversation, long Revision);
}
