namespace Arvi.Application.Interfaces;

public interface IUserSettingsRepository
{
    Task<string?> GetAsync(string key, CancellationToken token = default);
    Task<IReadOnlyDictionary<string, string>> ListAsync(CancellationToken token = default);
    Task UpsertAsync(IReadOnlyDictionary<string, string> values, CancellationToken token = default);
    Task<bool> RemoveAsync(string key, CancellationToken token = default);
}
