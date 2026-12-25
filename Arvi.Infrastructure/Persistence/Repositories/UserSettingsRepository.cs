using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Repositories;

internal sealed class UserSettingsRepository(DatabaseSession session) : IUserSettingsRepository
{
    public Task<string?> GetAsync(string key, CancellationToken token = default) =>
        session.ExecuteAsync((db, ct) => db.UserSettings.AsNoTracking().Where(row => row.Key == key)
            .Select(row => row.Value).SingleOrDefaultAsync(ct), token);

    public Task<IReadOnlyDictionary<string, string>> ListAsync(CancellationToken token = default) =>
        session.ExecuteAsync<IReadOnlyDictionary<string, string>>(async (db, ct) =>
            await db.UserSettings.AsNoTracking().ToDictionaryAsync(row => row.Key, row => row.Value, ct), token);

    public Task UpsertAsync(IReadOnlyDictionary<string, string> values, CancellationToken token = default) =>
        WriteAsync(values, preserveExisting: false, token);

    internal Task ImportAsync(IReadOnlyDictionary<string, string> values, CancellationToken token) =>
        WriteAsync(values, preserveExisting: true, token);

    private Task WriteAsync(IReadOnlyDictionary<string, string> values, bool preserveExisting, CancellationToken token)
    {
        var batch = values.ToArray();
        foreach (var (key, value) in batch)
            if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || value is null || value.Length > 65536)
                throw new ArgumentException("A settings key or value exceeds its allowed bounds.", nameof(values));

        return session.ExecuteTransactionAsync(async (db, ct) =>
        {
            var settings = db.UserSettings;
            if (preserveExisting && await settings.FindAsync([Services.SettingsMigrationService.Marker], ct) is not null)
                return true;
            var keys = batch.Select(item => item.Key).ToArray();
            var existing = await settings.Where(row => keys.Contains(row.Key)).ToDictionaryAsync(row => row.Key, ct);
            var expected = new Dictionary<string, string>();
            foreach (var (key, value) in batch)
            {
                if (existing.TryGetValue(key, out var row))
                {
                    if (!preserveExisting)
                    {
                        row.Value = value;
                        row.UpdatedAtUtc = DateTime.UtcNow;
                    }
                    expected[key] = row.Value;
                }
                else
                {
                    db.Add(new UserSetting { Key = key, Value = value, UpdatedAtUtc = DateTime.UtcNow });
                    expected[key] = value;
                }
            }
            await db.SaveChangesAsync(ct);
            var verified = await settings.AsNoTracking().Where(row => keys.Contains(row.Key))
                .ToDictionaryAsync(row => row.Key, row => row.Value, ct);
            foreach (var (key, value) in expected)
            {
                if (!verified.TryGetValue(key, out var actual) || actual != value)
                    throw new InvalidDataException("The persisted preference did not match the requested value.");
            }
            return true;
        }, token);
    }

    public Task<bool> RemoveAsync(string key, CancellationToken token = default) =>
        session.ExecuteAsync(async (db, ct) =>
            await db.UserSettings.Where(row => row.Key == key).ExecuteDeleteAsync(ct) != 0, token);
}
