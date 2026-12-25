using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;

namespace Arvi.Chat.Tests.Settings;

internal sealed class TestSettingsService : ISettingsService
{
    public SettingsSnapshot Current { get; private set; } = new(new AppSettings(), SettingsStorageStatus.Ready);
    public event EventHandler? SettingsChanged;
    public bool FailSave { get; set; }
    public int Saves { get; private set; }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public AppSettings CreateDefaultSettings() => new();

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (FailSave)
            throw new SettingsPersistenceException("Try saving again.");

        Saves++;
        Current = new(settings, SettingsStorageStatus.Ready);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}
