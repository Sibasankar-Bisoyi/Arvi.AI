using Arvi.Domain.Entities;

namespace Arvi.Application.Abstractions.Persistence;

public interface IModelConfigurationRepository
{
    Task<IReadOnlyList<ModelConfiguration>> ListAsync(CancellationToken token = default);
    Task<ModelConfiguration?> FindAsync(string model, CancellationToken token = default);
    Task<ModelConfiguration?> GetDefaultAsync(CancellationToken token = default);
    Task<ModelConfiguration> SaveAsync(ModelConfiguration value, CancellationToken token = default);
}
