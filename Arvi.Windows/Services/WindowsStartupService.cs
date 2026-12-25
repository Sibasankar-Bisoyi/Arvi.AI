using System.Runtime.Versioning;
using Arvi.Application.Interfaces;
using Microsoft.Win32;

namespace Arvi.Windows.Services;

public interface IStartupRegistry
{
    string? Read();
    void Write(string? value);
}

[SupportedOSPlatform("windows")]
public sealed class StartupRegistry : IStartupRegistry
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Arvi.AI";

    public string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
        {
            null => null,
            string value when key.GetValueKind(Name) == RegistryValueKind.String => value,
            _ => ""
        };
    }

    public void Write(string? value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (value is null)
            key.DeleteValue(Name, false);
        else
            key.SetValue(Name, value, RegistryValueKind.String);
    }
}

public sealed class WindowsStartupService(IStartupRegistry registry, Func<string?> executable,
                                          Func<string, bool> isDeployment) : IStartupService
{
    public WindowsStartupService(IStartupRegistry registry) : this(registry, () => Environment.ProcessPath, IsDeployment) { }

    public string Status
    {
        get
        {
            try
            {
                return registry.Read() is { } entry
                    ? (Matches(entry, Command) ? "Registered for this installation. Windows Startup apps can control whether it runs."
                                               : "A startup entry points elsewhere or was changed externally.")
                    : "No Windows startup entry is registered.";
            }
            catch (Exception error) when (IsRegistryError(error))
            {
                return "The Windows startup entry could not be read.";
            }
        }
    }

    private string? Command => executable() is { } path && Path.IsPathFullyQualified(path) &&
        path.IndexOf('"') < 0 && File.Exists(path) && string.Equals(Path.GetFileName(path), "Arvi.Desktop.exe", StringComparison.OrdinalIgnoreCase)
        ? $"\"{path}\" --startup" : null;

    public Action Apply(bool enabled)
    {
        try
        {
            var original = registry.Read();
            var command = Command;
            if (original is not null && !Matches(original, command))
                throw new SettingsPersistenceException("The Arvi.AI startup entry points elsewhere. Review it in Windows before changing this preference.");
            if (enabled && (command is null || !isDeployment(executable()!)))
                throw new SettingsPersistenceException("Install Arvi.AI under Program Files or your local Programs folder before enabling Windows startup.");

            var candidate = enabled ? command : null;
            if (Matches(original, candidate))
                return () => { };

            registry.Write(candidate);
            return () =>
            {
                if (!Matches(registry.Read(), candidate))
                    throw new InvalidOperationException("Startup registration changed during the save.");
                registry.Write(original);
            };
        }
        catch (Exception error) when (IsRegistryError(error))
        {
            throw new SettingsPersistenceException("Windows startup registration could not be changed. Check your Windows permissions.", error);
        }
    }

    private static bool Matches(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool IsDeployment(string path)
    {
        var folder = Path.GetFullPath(path);
        var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") };
        return roots.Any(root => Path.IsPathFullyQualified(root) &&
            folder.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            && !folder.Split(Path.DirectorySeparatorChar).Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || part.Equals("obj", StringComparison.OrdinalIgnoreCase) || part.Equals("artifacts", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRegistryError(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
