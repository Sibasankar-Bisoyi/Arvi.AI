using Arvi.Domain.Entities;

namespace Arvi.Infrastructure.Persistence;

// Relational representation keeps the existing immutable application snapshot free of EF tracking.
internal sealed class ConversationRow
{
    public Guid Id { get; set; }
    public string Title { get; set; } = Conversation.DefaultTitle;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastMessageAt { get; set; }
    public bool IsArchived { get; set; }
    public bool IsTitleManuallySet { get; set; }
    public long NextSequence { get; set; } = 1;
    public List<ChatMessage> Messages { get; } = [];
}
