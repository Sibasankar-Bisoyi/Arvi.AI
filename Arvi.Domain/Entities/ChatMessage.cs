using Arvi.Domain.Enums;

namespace Arvi.Domain.Entities;

public sealed record ChatMessage(Guid Id, Guid ConversationId, MessageRole Role, string Content,
                                 DateTimeOffset CreatedAt)
{
    public long SequenceNumber { get; init; }
    public MessageStatus Status { get; init; } = MessageStatus.Completed;
}
