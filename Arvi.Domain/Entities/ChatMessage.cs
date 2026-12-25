using Arvi.Domain.Enums;

namespace Arvi.Domain.Entities;

public sealed record ChatMessage(Guid Id, Guid ConversationId, MessageRole Role, string Content,
                                 DateTimeOffset CreatedAt);
