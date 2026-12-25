using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Arvi.Application.Models.Settings;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Arvi.Windows.Services;

public interface ISystemThemePreference
{
    AppTheme? Read();
    IDisposable Watch(Action changed);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsThemeProvider : ISystemThemePreference
{
    private const string ThemesKey = @"Software\Microsoft\Windows\CurrentVersion\Themes";

    public AppTheme? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ThemesKey + @"\Personalize");
        return key?.GetValue("AppsUseLightTheme") switch
        {
            0 => AppTheme.Dark,
            1 => AppTheme.Light,
            _ => null
        };
    }

    public IDisposable Watch(Action changed)
    {
        var key = Registry.CurrentUser.OpenSubKey(ThemesKey)
            ?? throw new IOException("The Windows theme preferences key is unavailable.");
        var watch = new RegistryWatch(key, changed);
        try
        {
            watch.Start();
            return watch;
        }
        catch
        {
            watch.Dispose();
            throw;
        }
    }

    private sealed class RegistryWatch(RegistryKey key, Action changed) : IDisposable
    {
        private const uint ChangeName = 0x00000001;
        private const uint ChangeLastSet = 0x00000004;
        private const uint ThreadAgnostic = 0x10000000;

        private readonly AutoResetEvent _signal = new(false);
        private readonly object _gate = new();
        private RegisteredWaitHandle? _wait;
        private bool _disposed;

        public void Start()
        {
            lock (_gate)
            {
                var result = Arm();
                if (result != 0)
                    throw new Win32Exception(result);

                _wait = ThreadPool.RegisterWaitForSingleObject(_signal, OnChange, null, Timeout.Infinite, false);
            }
        }

        private int Arm() => RegNotifyChangeKeyValue(key.Handle, true, ChangeName | ChangeLastSet | ThreadAgnostic,
                                                     _signal.SafeWaitHandle, true);

        private void OnChange(object? state, bool timedOut)
        {
            lock (_gate)
            {
                if (_disposed)
                    return;

                // Windows signals once. Re-arm before the UI reads the preference.
                if (Arm() != 0)
                    Dispose();
            }

            changed();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _wait?.Unregister(null);
                key.Dispose();
                _signal.Dispose();
            }
        }
    }

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree, uint notifyFilter, SafeWaitHandle signal,
        [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
