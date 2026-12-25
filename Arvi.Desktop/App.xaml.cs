using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Arvi.AI.Services;
using Arvi.Application.Interfaces;
using Arvi.Application.Services;
using Arvi.Application.Validation;
using Arvi.Desktop.Services;
using Arvi.Desktop.ViewModels;
using Arvi.Infrastructure.Chat;
using Arvi.Infrastructure.Configuration;
using Arvi.Windows.Services;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop;

public partial class App : System.Windows.Application
{
    private readonly IApplicationPaths? _paths;
    private readonly string? _instanceId;
    private readonly CancellationTokenSource _stopping = new();
    private IHost? _host;
    private SingleInstanceService? _instance;
    private ApplicationLifecycleService? _lifecycle;
    private Task? _listener;
    private bool _cleaningUp;

    public App() : this(null) { }

    internal App(IApplicationPaths? applicationPaths, string? instanceId = null)
    {
        _paths = applicationPaths;
        _instanceId = instanceId;
    }

    private IHost BuildHost() =>
        Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<IConversationStore, InMemoryConversationStore>();
                services.AddSingleton<IChatResponseService, MockChatResponseService>();
                services.AddSingleton<DialogService>();
                services.AddSingleton<IChatDialogs>(provider => provider.GetRequiredService<DialogService>());
                services.AddSingleton<ISettingsDialogs>(provider => provider.GetRequiredService<DialogService>());
                services.AddSingleton<IChatClipboard, ClipboardService>();
                services.AddSingleton<IApplicationPaths>(_ => _paths ?? new ApplicationPathProvider());
                services.AddSingleton<SettingsValidator>();
                services.AddSingleton<AtomicFileWriter>();
                services.AddSingleton<ISettingsService, JsonSettingsService>();
                services.AddSingleton<ISystemThemePreference, WindowsThemeProvider>();
                services.AddSingleton<IThemeService>(provider => new ThemeService(
                    provider.GetRequiredService<ISystemThemePreference>(), Resources, Dispatcher,
                    provider.GetRequiredService<ILogger<ThemeService>>()));
                services.AddSingleton<IDataFolderService, DataFolderService>();

                // Register ViewModels
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<DashboardViewModel>();
                services.AddSingleton<ChatViewModel>();
                services.AddSingleton<AgentsViewModel>();
                services.AddSingleton<MemoryViewModel>();
                services.AddSingleton<DocumentsViewModel>();
                services.AddSingleton<SettingsViewModel>();

                services.AddSingleton<IStartupRegistry, StartupRegistry>();
                services.AddSingleton<IStartupService, WindowsStartupService>();
                services.AddSingleton<SettingsSaveCoordinator>();
                services.AddSingleton<SystemTrayService>();
                services.AddSingleton<ApplicationLifecycleService>();

                // Register Windows
                services.AddSingleton<MainWindow>();
            })
            .Build();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var startup = e.Args is ["--startup"];
        if (!startup && e.Args.Length != 0)
        {
            Shutdown(2);
            return;
        }

        try
        {
            _instance = _instanceId is null ? new SingleInstanceService() : new SingleInstanceService(_instanceId);
            if (!_instance.IsPrimary)
            {
                if (!startup && !await _instance.ActivatePrimaryAsync())
                    MessageBox.Show("Arvi.AI is already running but could not be opened.", "Arvi.AI");
                await FinishAsync();
                return;
            }

            _host = BuildHost();
            await _host.StartAsync(_stopping.Token);
            var settings = _host.Services.GetRequiredService<ISettingsService>();
            await settings.InitializeAsync(_stopping.Token);
            _host.Services.GetRequiredService<IThemeService>().TryApply(settings.Current.Settings.Appearance.Theme);

            MainWindow = _host.Services.GetRequiredService<MainWindow>();
            _lifecycle = _host.Services.GetRequiredService<ApplicationLifecycleService>();
            _lifecycle.Start(startup, FinishAsync);
            _listener = _instance.ListenAsync(token => Dispatcher.InvokeAsync(
                RestoreFromActivation, System.Windows.Threading.DispatcherPriority.Normal, token).Task, _stopping.Token);
        }
        catch (OperationCanceledException) when (_cleaningUp) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Arvi.AI startup failed: {0}", error.GetType().Name);
            if (!_cleaningUp)
                MessageBox.Show("Arvi.AI could not start. Check that the application is installed correctly and try again.", "Arvi.AI");
            await FinishAsync();
        }
    }

    private bool RestoreFromActivation()
    {
        try { return _lifecycle?.Restore() == true; }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Arvi.AI activation failed: {0}", error.GetType().Name);
            return false;
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel)
            _ = _lifecycle?.ExitAsync(true) ?? FinishAsync();
    }

    private async Task FinishAsync()
    {
        if (_cleaningUp)
            return;
        _cleaningUp = true;
        try
        {
            Cleanup(() => _stopping.Cancel());
            if (_host is { } host)
            {
                Cleanup(() => host.Services.GetService<ChatViewModel>()?.Dispose());
                Cleanup(() => host.Services.GetService<SystemTrayService>()?.Dispose());
                if (host.Services.GetService<IThemeService>() is IDisposable theme)
                    Cleanup(theme.Dispose);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    if (_listener is { } listener)
                        await ObserveShutdownAsync(listener, timeout.Token);
                    await ObserveShutdownAsync(host.StopAsync(timeout.Token), timeout.Token);
                }
                finally
                {
                    await ObserveShutdownAsync(Task.Run(host.Dispose), timeout.Token);
                    _host = null;
                }
            }
        }
        finally
        {
            Cleanup(() => _instance?.Dispose());
            _instance = null;
            Shutdown();
        }
    }

    private static async Task ObserveShutdownAsync(Task operation, CancellationToken timeout)
    {
        try { await operation.WaitAsync(timeout); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Arvi.AI shutdown operation: {0}", error.GetType().Name);
            if (!operation.IsCompleted)
                _ = operation.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private static void Cleanup(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Arvi.AI cleanup failed: {0}", error.GetType().Name);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup(() => _stopping.Cancel());
        Cleanup(() => _host?.Services.GetService<SystemTrayService>()?.Dispose());
        Cleanup(() => _instance?.Dispose());
        _stopping.Dispose();
        base.OnExit(e);
    }
}
