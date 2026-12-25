using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Services;
using Arvi.Application.Validation;
using Arvi.Chat.Tests.Settings;
using Arvi.Windows.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Lifecycle;

[TestClass]
public sealed class StartupTests
{
    [TestMethod]
    public async Task RegistrationIsQuotedAndFailedSettingsSaveRollsItBack()
    {
        using var deployment = new FakeDeployment();
        var registry = new RegistryDouble();
        var service = new WindowsStartupService(registry, () => deployment.Executable, _ => true);
        var store = new TestSettingsService { FailSave = true };
        var coordinator = new SettingsSaveCoordinator(store, new SettingsValidator(), service);
        var candidate = new AppSettings { General = new GeneralSettings(true, true, true) };

        await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() => coordinator.SaveAsync(candidate));
        Assert.IsNull(registry.Value);
        Assert.IsFalse(store.Current.Settings.General.CloseToTray);

        store.FailSave = false;
        await coordinator.SaveAsync(candidate);
        Assert.AreEqual($"\"{deployment.Executable}\" --startup", registry.Value);
        Assert.AreEqual(candidate, store.Current.Settings);

        await coordinator.SaveAsync(candidate with { General = candidate.General with { LaunchAtStartup = false } });
        Assert.IsNull(registry.Value);
    }

    [TestMethod]
    public void ForeignEntryIsPreservedAndDevelopmentPathRejected()
    {
        using var deployment = new FakeDeployment();
        var registry = new RegistryDouble { Value = "foreign" };
        var service = new WindowsStartupService(registry, () => deployment.Executable, _ => false);
        Assert.ThrowsException<SettingsPersistenceException>(() => service.Apply(false));
        Assert.AreEqual("foreign", registry.Value);
        registry.Value = null;
        Assert.ThrowsException<SettingsPersistenceException>(() => service.Apply(true));
        Assert.IsNull(registry.Value);
    }

    [TestMethod]
    public async Task RollbackFailureIsReportedExplicitly()
    {
        using var deployment = new FakeDeployment();
        var registry = new RegistryDouble { RefuseRemoval = true };
        var service = new WindowsStartupService(registry, () => deployment.Executable, _ => true);
        var store = new TestSettingsService { FailSave = true };
        var coordinator = new SettingsSaveCoordinator(store, new SettingsValidator(), service);

        var error = await Assert.ThrowsExceptionAsync<SettingsPersistenceException>(() =>
            coordinator.SaveAsync(new AppSettings { General = new GeneralSettings(true) }));
        StringAssert.Contains(error.Message, "could not be restored");
        Assert.IsNotNull(registry.Value);
        Assert.IsFalse(store.Current.Settings.General.LaunchAtStartup);
    }

    private sealed class RegistryDouble : IStartupRegistry
    {
        public string? Value { get; set; }
        public bool RefuseRemoval { get; init; }
        public string? Read() => Value;
        public void Write(string? value)
        {
            if (value is null && RefuseRemoval)
                throw new UnauthorizedAccessException();
            Value = value;
        }
    }

    private sealed class FakeDeployment : IDisposable
    {
        public FakeDeployment()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Executable)!);
            File.WriteAllText(Executable, "");
        }

        public string Executable { get; } = Path.Combine(Path.GetTempPath(), $"Arvi startup {Guid.NewGuid():N}", "Arvi.Desktop.exe");

        public void Dispose()
        {
            File.Delete(Executable);
            Directory.Delete(Path.GetDirectoryName(Executable)!);
        }
    }
}
