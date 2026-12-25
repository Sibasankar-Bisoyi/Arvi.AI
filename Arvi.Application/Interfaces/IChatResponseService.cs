using Arvi.Domain.Entities;

namespace Arvi.Application.Interfaces;

public interface IChatResponseService
{
    Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken cancellationToken);
}
