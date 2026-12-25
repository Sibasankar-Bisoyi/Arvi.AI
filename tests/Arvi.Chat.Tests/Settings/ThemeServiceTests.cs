using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Arvi.Application.Models.Settings;
using Arvi.Desktop.Services;
using Arvi.Windows.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Settings;

[TestClass]
public sealed class ThemeServiceTests
{
    [STATestMethod]
    public void SwitchingThemesPreservesSharedResourcesAndReleasesSystemSubscription()
    {
        var application = new System.Windows.Application();
        var styles = new ResourceDictionary { ["SharedStyle"] = "untouched" };
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(styles);
        var dispatcher = Dispatcher.CurrentDispatcher;
        var windows = new ThemePreferenceDouble();
        using var service = new ThemeService(windows, resources, dispatcher, NullLogger<ThemeService>.Instance);

        Assert.IsTrue(service.TryApply(AppTheme.Dark));
        Assert.AreEqual(Color.FromRgb(0x11, 0x15, 0x1d), Background(resources));
        var inputStyles = new ResourceDictionary
        {
            Source = new Uri("/Arvi.Desktop;component/Resources/Styles/InputStyles.xaml", UriKind.Relative)
        };
        Assert.IsInstanceOfType<Style>(inputStyles[typeof(System.Windows.Controls.ComboBox)]);
        Assert.IsInstanceOfType<Style>(inputStyles[typeof(System.Windows.Controls.ComboBoxItem)]);
        Assert.IsInstanceOfType<Style>(inputStyles[typeof(System.Windows.Controls.Primitives.ScrollBar)]);
        Assert.IsTrue(service.TryApply(AppTheme.Light));
        Assert.AreEqual(Color.FromRgb(0xf5, 0xf7, 0xfa), Background(resources));
        Assert.AreSame(styles, resources.MergedDictionaries[1]);

        var darkBrushKeys = resources.MergedDictionaries[0].Keys.Cast<object>().ToHashSet();
        Assert.IsTrue(service.TryApply(AppTheme.System));
        Assert.AreEqual(Color.FromRgb(0x11, 0x15, 0x1d), Background(resources));
        CollectionAssert.AreEquivalent(darkBrushKeys.ToArray(), resources.MergedDictionaries[0].Keys.Cast<object>().ToArray());
        Assert.AreEqual(1, windows.WatchCount);
        Assert.IsTrue(service.TryApply(AppTheme.System));
        Assert.AreEqual(1, windows.WatchCount);

        Task.Run(() => windows.Change(AppTheme.Light)).GetAwaiter().GetResult();
        dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.AreEqual(Color.FromRgb(0xf5, 0xf7, 0xfa), Background(resources));

        service.TryApply(AppTheme.Dark);
        Assert.AreEqual(0, windows.WatchCount);
        service.TryApply(AppTheme.System);
        Assert.AreEqual(1, windows.WatchCount);
        service.Dispose();
        Assert.AreEqual(0, windows.WatchCount);
        application.Shutdown();
    }

    private static Color Background(ResourceDictionary resources) =>
        ((SolidColorBrush)resources["WindowBackgroundBrush"]).Color;

    private sealed class ThemePreferenceDouble : ISystemThemePreference
    {
        private Action? _changed;
        private AppTheme? _theme;
        public int WatchCount { get; private set; }

        public AppTheme? Read() => _theme;

        public IDisposable Watch(Action changed)
        {
            _changed = changed;
            WatchCount++;
            return new Subscription(() =>
            {
                _changed = null;
                WatchCount--;
            });
        }

        public void Change(AppTheme theme)
        {
            _theme = theme;
            _changed?.Invoke();
        }

        private sealed class Subscription(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
