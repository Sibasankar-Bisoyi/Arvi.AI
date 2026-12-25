using Arvi.Domain.Entities;

namespace Arvi.Application.Interfaces;

public interface IConversationRepository
{
    Task<IReadOnlyList<Conversation>> ListAsync(int offset, int limit, bool archived = false, CancellationToken token = default);
    Task<Conversation?> GetAsync(Guid id, CancellationToken token = default);
    Task<Conversation> CreateAsync(CancellationToken token = default);
    Task<Conversation?> RenameAsync(Guid id, string title, CancellationToken token = default);
    Task<bool> SetArchivedAsync(Guid id, bool archived, CancellationToken token = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken token = default);
}
