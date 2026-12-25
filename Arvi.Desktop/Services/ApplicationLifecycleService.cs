using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Arvi.Application.Interfaces;
using Arvi.Desktop.ViewModels;
using Microsoft.Extensions.Logging;
using Forms = System.Windows.Forms;

namespace Arvi.Desktop.Services;

public sealed class ApplicationLifecycleService(MainWindow window, MainViewModel navigation, ChatViewModel chat,
    ISettingsService settings, SystemTrayService tray, ILogger<ApplicationLifecycleService> logger)
{
    private WindowState _restoreState;
    private bool _trayAvailable;
    private bool _exitRequested;
    private bool _shuttingDown;
    private Func<string, Task>? _shutdown;
    private bool _fatalPending;

    public bool TrayAvailable => _trayAvailable;

    public void Start(bool fromStartup, Func<string, Task> shutdown)
    {
        _shutdown = shutdown;
        _trayAvailable = tray.Start(() => Post(() => Restore()), () => Post(() => NavigateAsync(newChat: true)),
            () => Post(() => NavigateAsync(newChat: false)), () => Post(() => ExitAsync(false)));

        window.Closing += Closing;
        window.StateChanged += StateChanged;
        if (!_trayAvailable)
            navigation.StartupSettingsNotice = string.Join(" ", new[]
            {
                navigation.StartupSettingsNotice,
                "The notification area icon is unavailable. Arvi.AI will stay accessible from the taskbar."
            }.Where(message => !string.IsNullOrEmpty(message)));

        if (!fromStartup || !_trayAvailable)
            window.Show();
    }

    private void Post(Func<Task> operation) =>
        window.Dispatcher.InvokeAsync(async () =>
        {
            if (_shuttingDown || _fatalPending)
                return;
            try { await operation(); }
            catch (Exception error) { logger.LogWarning(154, error, "Desktop lifecycle action failed."); }
        });

    private void Post(Action operation) => Post(() =>
    {
        operation();
        return Task.CompletedTask;
    });

    private void StateChanged(object? sender, EventArgs args)
    {
        if (window.WindowState != WindowState.Minimized)
            _restoreState = window.WindowState;
        else if (_trayAvailable && settings.Current.Settings.General.MinimizeToTray && !_shuttingDown)
            Post(() => { if (window.WindowState == WindowState.Minimized) HideWindow(); });
    }

    private void Closing(object? sender, System.ComponentModel.CancelEventArgs args)
    {
        if (_shuttingDown)
            return;

        args.Cancel = true;
        if (_exitRequested)
            return;
        if (_trayAvailable && settings.Current.Settings.General.CloseToTray)
            Post(HideWindow);
        else
            Post(() => ExitAsync(false, "WindowClose"));
    }

    private void HideWindow()
    {
        window.Hide();
        logger.LogInformation(153, "Window hidden to tray");
    }

    public bool Restore()
    {
        if (_shuttingDown || _fatalPending)
            return false;

        var previousState = _restoreState;
        var wasMinimized = window.WindowState == WindowState.Minimized;
        if (!window.IsVisible)
            window.Show();
        if (wasMinimized)
            window.WindowState = previousState;

        var handle = new WindowInteropHelper(window).Handle;
        if (window.WindowState == WindowState.Normal && GetWindowRect(handle, out var rect) &&
            !Forms.Screen.AllScreens.Any(screen =>
            {
                var overlap = System.Drawing.Rectangle.Intersect(screen.WorkingArea,
                    System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
                return overlap.Width >= 80 && overlap.Height >= 40;
            }))
        {
            var work = SystemParameters.WorkArea;
            window.Left = work.Left + Math.Max(0, (work.Width - window.ActualWidth) / 2);
            window.Top = work.Top + Math.Max(0, (work.Height - window.ActualHeight) / 2);
        }

        if (!window.Activate())
            FlashWindow(handle, true);
        return true;
    }

    private async Task NavigateAsync(bool newChat)
    {
        if (!Restore())
            return;

        var destination = navigation.NavigationItems.First(item =>
            newChat ? item.Page is ChatViewModel : item.Page is SettingsViewModel);
        if (!navigation.NavigateCommand.CanExecute(destination))
            return;

        await navigation.NavigateCommand.ExecuteAsync(destination);
        if (newChat && !_shuttingDown && ReferenceEquals(navigation.SelectedNavigationItem, destination))
            chat.NewChatCommand.Execute(null);
    }

    public void BlockForFatalError() => _fatalPending = true;

    public async Task ExitAsync(bool sessionEnding, string reason = "UserExit")
    {
        if (_shuttingDown || (_exitRequested && !sessionEnding))
            return;

        _exitRequested = true;
        try
        {
            if (!sessionEnding)
            {
                if (navigation.HasPendingSettings)
                    Restore();
                if (!await navigation.ConfirmCloseAsync() || _shuttingDown)
                    return;
            }

            _shuttingDown = true;
            window.Closing -= Closing;
            window.StateChanged -= StateChanged;
            await _shutdown!(reason);
        }
        finally
        {
            _exitRequested = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool invert);
}

