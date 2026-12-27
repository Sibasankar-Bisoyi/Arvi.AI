using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Arvi.Application.Services.Voice;
using Arvi.Desktop.ViewModels;

namespace Arvi.Desktop;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel, VoiceAssistantService? voiceAssistant = null)
    {
        InitializeComponent();
        DataContext = viewModel;
        StateChanged += (_, _) =>
        {
            UpdateChromeInsets();
            if (WindowState == WindowState.Minimized) voiceAssistant?.RequestStop("WindowMinimized");
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) voiceAssistant?.RequestStop("WindowHidden");
        };
        SizeChanged += (_, _) => UpdateChromeInsets();
        LocationChanged += (_, _) => UpdateChromeInsets();
        DpiChanged += (_, _) => UpdateChromeInsets();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleWindowState(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void UpdateChromeInsets()
    {
        if (WindowState != WindowState.Maximized)
        {
            Shell.Margin = default;
            return;
        }

        // WindowChrome extends the client area into the native resize border.
        // That border can sit outside the monitor work area when maximized.
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var origin = new NativePoint();

        if (!GetMonitorInfo(monitor, ref info) ||
            !GetClientRect(hwnd, out var client) ||
            !ClientToScreen(hwnd, ref origin))
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        Shell.Margin = new Thickness(
            Math.Max(0, info.WorkArea.Left - origin.X) / dpi.DpiScaleX,
            Math.Max(0, info.WorkArea.Top - origin.Y) / dpi.DpiScaleY,
            Math.Max(0, origin.X + client.Right - info.WorkArea.Right) / dpi.DpiScaleX,
            Math.Max(0, origin.Y + client.Bottom - info.WorkArea.Bottom) / dpi.DpiScaleY);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
}
