using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Application.Interfaces;

public interface IConversationStore
{
    IReadOnlyList<Conversation> GetConversations();
    Conversation? GetConversation(Guid id);
    Conversation CreateConversation();
    Conversation? RenameConversation(Guid id, string title);
    Conversation? AddMessage(Guid conversationId, MessageRole role, string content);
    bool DeleteConversation(Guid id);
}
