using Arvi.Domain.Entities;

namespace Arvi.Application.Abstractions.Persistence;

public interface IPromptTemplateRepository
{
    Task<IReadOnlyList<PromptTemplate>> ListAsync(CancellationToken token = default);
    Task<PromptTemplate?> FindAsync(Guid id, CancellationToken token = default);
    Task<PromptTemplate> SaveAsync(PromptTemplate value, CancellationToken token = default);
    Task<PromptTemplate?> GetDefaultAsync(CancellationToken token = default);
    Task SetDefaultAsync(Guid id, CancellationToken token = default);
    Task DeleteAsync(Guid id, CancellationToken token = default);
}
