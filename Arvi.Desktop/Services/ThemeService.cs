using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Arvi.Application.Models.Settings;
using Arvi.Windows.Services;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop.Services;

public interface IThemeService
{
    bool TryApply(AppTheme theme);
}

public sealed class ThemeService(ISystemThemePreference system, ResourceDictionary resources, Dispatcher dispatcher,
                                 ILogger<ThemeService> logger) : IThemeService, IDisposable
{
    private IDisposable? _systemSubscription;
    private AppTheme _requested;
    private bool _disposed;

    public bool TryApply(AppTheme theme)
    {
        dispatcher.VerifyAccess();
        _requested = theme;

        if (theme == AppTheme.System)
            SubscribeToSystemTheme();
        else
            StopWatching();

        return ApplyEffectiveTheme(theme == AppTheme.System ? ReadSystemTheme() : theme);
    }

    private void SubscribeToSystemTheme()
    {
        if (_systemSubscription is not null)
            return;

        try
        {
            _systemSubscription = system.Watch(OnSystemThemeChanged);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            logger.LogWarning(151, exception, "Windows theme notifications are unavailable");
        }
    }

    private AppTheme ReadSystemTheme()
    {
        try
        {
            return system.Read() == AppTheme.Light ? AppTheme.Light : AppTheme.Dark;
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            logger.LogWarning(151, exception, "Windows theme preference could not be read");
            return AppTheme.Dark;
        }
    }

    private bool ApplyEffectiveTheme(AppTheme theme)
    {
        var dictionaries = resources.MergedDictionaries;
        var current = dictionaries.FirstOrDefault(dictionary =>
            IsTheme(dictionary, AppTheme.Dark) || IsTheme(dictionary, AppTheme.Light));

        if (current is not null && IsTheme(current, theme))
            return true;

        try
        {
            var replacement = new ResourceDictionary
            {
                Source = new Uri($"/Arvi.Desktop;component/Resources/Themes/{theme}Theme.xaml", UriKind.Relative)
            };
            if (current is null)
                dictionaries.Insert(0, replacement);
            else
                dictionaries[dictionaries.IndexOf(current)] = replacement;

            logger.LogInformation(150, "Effective theme applied {StateCode}", (int)theme);

            return true;
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            logger.LogWarning(151, exception, "Theme resources could not be applied");
            return false;
        }
    }

    private static bool IsTheme(ResourceDictionary resource, AppTheme theme) =>
        resource.Source?.OriginalString.EndsWith($"/Themes/{theme}Theme.xaml", StringComparison.OrdinalIgnoreCase) == true;

    private void OnSystemThemeChanged()
    {
        if (dispatcher.HasShutdownStarted)
            return;

        dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && _requested == AppTheme.System)
                ApplyEffectiveTheme(ReadSystemTheme());
        });
    }

    private static bool IsRecoverable(Exception exception) => exception is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ExternalException or System.Windows.Markup.XamlParseException
        or InvalidOperationException or ArgumentException or UriFormatException or NotSupportedException;

    private void StopWatching()
    {
        _systemSubscription?.Dispose();
        _systemSubscription = null;
    }

    public void Dispose()
    {
        _disposed = true;
        StopWatching();
    }
}
