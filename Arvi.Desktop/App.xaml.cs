using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.Inference;
using System.Diagnostics;
using Arvi.Infrastructure.Logging;
using Serilog;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Arvi.Application.Abstractions.Audio;
using Arvi.Windows.Audio;
using Arvi.AI.Voice;
using Arvi.Application.Services.Voice;
using Arvi.AI;
using Arvi.AI.Health;
using Arvi.AI.Ollama;
using Microsoft.Extensions.Configuration;
using Arvi.Application.Interfaces;
using Arvi.Application.Services;
using Arvi.Application.Validation;
using Arvi.Desktop.Services;
using Arvi.Desktop.ViewModels;
using Arvi.Infrastructure;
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
    private Task? _automaticBackups;
    private Task? _logMaintenance;
    private Task? _initializeDatabase;
    private bool _cleaningUp;
    private LocalLogging? _logging;
    private GlobalExceptionHandler? _exceptions;
    private readonly DiagnosticRuntime _runtime = new(AppInfo.Version);
    private string _shutdownReason = "StartupFailure";
    private ISettingsService? _settings;

    public App() : this(null) { }

    internal App(IApplicationPaths? applicationPaths, string? instanceId = null)
    {
        _paths = applicationPaths;
        _instanceId = instanceId;
    }

    private IHost BuildHost() =>
        Host.CreateDefaultBuilder()
            .ConfigureLogging(logging => logging.ClearProviders())
            .UseSerilog(_logging!.Logger, dispose: false)
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<IConversationStore, InMemoryConversationStore>();
                services.AddLocalInference(context.Configuration.GetSection("Ollama").Get<OllamaOptions>() ?? new(),
                    context.Configuration.GetSection("InferenceScheduler").Get<InferenceSchedulerOptions>());
                services.AddSingleton<DialogService>();
                services.AddSingleton<IChatDialogs>(provider => provider.GetRequiredService<DialogService>());
                services.AddSingleton<ISettingsDialogs>(provider => provider.GetRequiredService<DialogService>());
                services.AddSingleton<IChatClipboard, ClipboardService>();
                services.AddSingleton<IApplicationPaths>(_ => _paths ?? new ApplicationPathProvider());
                services.AddSingleton(_logging!);
                services.AddSingleton(_runtime);
                services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
                services.AddSingleton<DiagnosticsViewModel>();
                services.AddSingleton<InferenceSettingsViewModel>();
                services.AddSingleton<NAudioDeviceService>();
                services.AddSingleton<IAudioDeviceService>(provider => provider.GetRequiredService<NAudioDeviceService>());
                services.AddSingleton<IMicrophoneCaptureService, MicrophoneCaptureService>();
                services.AddSingleton<MicrophonePreferenceStore>();
                services.AddSingleton<MicrophoneSettingsViewModel>();
                services.AddSingleton<IVoiceDetectionModels, SherpaVoiceDetectionModels>();
                services.AddSingleton<VoiceDetectionSession>();
                services.AddSingleton<ISpeechToTextService, SherpaSpeechToTextService>();
                services.AddSingleton<ITextToSpeechService, SherpaTextToSpeechService>();
                services.AddSingleton<IAudioPlaybackService, NAudioSpeechPlayback>();
                services.AddSingleton<SpeechOutputPreferenceStore>();
                services.AddSingleton<ISpeakerEmbeddingExtractor, SherpaSpeakerEmbeddingExtractor>();
                services.AddSingleton<IVoiceProfileStore, DpapiVoiceProfileStore>();
                services.AddSingleton<ISpeakerVerificationService, SpeakerVerificationService>();
                services.AddSingleton<VoicePreferenceStore>();
                services.AddSingleton<VoiceModelDiagnostics>();
                services.AddSingleton<VoiceAssistantService>();
                services.AddSingleton<VoiceAssistantPreferenceStore>();
                services.AddSingleton<ErrorDialogService>();
                services.AddSingleton<GlobalExceptionHandler>();
                services.AddSingleton<SettingsValidator>();
                services.AddSingleton<AtomicFileWriter>();
                services.AddSqliteApplicationSettings();
                services.AddArviDatabase(new Arvi.Infrastructure.Persistence.DatabaseOptions { ApplicationVersion = AppInfo.Version });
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
                services.AddSingleton<IDataStorageDialogs, DataStorageDialogs>();
                services.AddSingleton<DataStorageViewModel>();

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
        using var process = Process.GetCurrentProcess();
        _logging = new LocalLogging(_paths ?? new ApplicationPathProvider(), process.SessionId);
        Record(100);
        var startup = e.Args is ["--startup"];
        Record(101, state: startup ? 1 : 0);
        if (!startup && e.Args.Length != 0)
        {
            Record(114, warning: true);
            Shutdown(2);
            return;
        }

        try
        {
            _instance = _instanceId is null ? new SingleInstanceService() : new SingleInstanceService(_instanceId);
            if (!_instance.IsPrimary)
            {
                var activated = startup || await _instance.ActivatePrimaryAsync();
                Record(111, state: activated ? 1 : 0, warning: !activated);
                if (!activated)
                    MessageBox.Show("Arvi.AI is already running but could not be opened.", "Arvi.AI");
                await FinishAsync();
                return;
            }

            _runtime.Primary = true;
            Record(102);
            _host = BuildHost();
            Record(165, duration: (long)_runtime.Uptime.TotalMilliseconds);
            _exceptions = _host.Services.GetRequiredService<GlobalExceptionHandler>();
            _exceptions.Attach(this, async () =>
            {
                _shutdownReason = "FatalError";
                if (_lifecycle is { } lifecycle)
                    await lifecycle.ExitAsync(true, "FatalError");
                else
                    await FinishAsync();
            }, () => _lifecycle?.BlockForFatalError());
            Record(106);
            await _host.StartAsync(_stopping.Token);
            Record(103, duration: (long)_runtime.Uptime.TotalMilliseconds);
            var settings = _settings = _host.Services.GetRequiredService<ISettingsService>();
            _initializeDatabase = settings.InitializeAsync(_stopping.Token);
            await _initializeDatabase;
            Record(104, duration: (long)_runtime.Uptime.TotalMilliseconds, state: (int)settings.Current.Status);
            if (settings.Current.Status == SettingsStorageStatus.Recovered) Record(136);
            if (settings.Current.Status is SettingsStorageStatus.Unavailable or SettingsStorageStatus.UnsupportedVersion)
                Record(157, state: (int)settings.Current.Status, warning: true);
            var logging = _logging!;
            var loggingSettings = settings.Current.Settings.Logging;
            await Task.Run(() => logging.Configure(loggingSettings), _stopping.Token);
            _stopping.Token.ThrowIfCancellationRequested();
            var loggingReady = (long)_runtime.Uptime.TotalMilliseconds;
            Record(168, duration: loggingReady);
            settings.SettingsChanged += LoggingPreferencesChanged;
            var themeApplied = _host.Services.GetRequiredService<IThemeService>().TryApply(settings.Current.Settings.Appearance.Theme);
            Record(105, duration: (long)_runtime.Uptime.TotalMilliseconds, state: themeApplied ? 1 : 0, warning: !themeApplied);

            MainWindow = _host.Services.GetRequiredService<MainWindow>();
            _lifecycle = _host.Services.GetRequiredService<ApplicationLifecycleService>();
            MainWindow.ContentRendered += OnFirstWindowRender;
            _lifecycle.Start(startup, reason =>
            {
                _shutdownReason = reason;
                return FinishAsync();
            });
            _runtime.TrayAvailable = _lifecycle.TrayAvailable;
            Record(_lifecycle.TrayAvailable ? 108 : 152, warning: !_lifecycle.TrayAvailable);
            Record(109);
            _shutdownReason = "UserExit";
            _listener = _instance.ListenAsync(token => Dispatcher.InvokeAsync(
                RestoreFromActivation, System.Windows.Threading.DispatcherPriority.Normal, token).Task, _stopping.Token,
                running => _runtime.IpcListening = running,
                reason => Record(reason, warning: true));
            Record(107, state: _runtime.IpcListening ? 1 : 0);
            if (!MainWindow.IsVisible)
            {
                MainWindow.ContentRendered -= OnFirstWindowRender;
                CompleteStartup();
            }
        }
        catch (OperationCanceledException) when (_cleaningUp) { }
        catch (Exception error)
        {
            Record(112, error, critical: true);
            if (!_cleaningUp)
                MessageBox.Show("Arvi.AI could not start. Check that the application is installed correctly and try again.", "Arvi.AI");
            await FinishAsync();
        }
    }

    private void OnFirstWindowRender(object? sender, EventArgs args)
    {
        if (sender is Window window)
            window.ContentRendered -= OnFirstWindowRender;

        CompleteStartup();
    }

    private void CompleteStartup()
    {
        if (_cleaningUp)
            return;

        if (_automaticBackups is null && _host is { } host)
            _automaticBackups = RunAutomaticBackupsAsync(host.Services.GetRequiredService<IDatabaseMaintenanceService>(), _stopping.Token);
        _runtime.CompleteStartup();
        Record(110, duration: (long)_runtime.Uptime.TotalMilliseconds);

        if (_logging is { } logging && logging.ActiveSettings is { EnableFileLogging: true } preferences)
        {
            var token = _stopping.Token;
            _logMaintenance = Task.Run(() =>
            {
                if (token.IsCancellationRequested)
                    return;

                var started = Stopwatch.GetTimestamp();
                try
                {
                    logging.ClearArchived(DateTimeOffset.UtcNow.AddDays(-preferences.RetentionDays),
                                          preferences.MaxRetainedFiles);
                    Record(169, duration: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Record(157, error, warning: true);
                }
            });
        }
    }
    private async Task RunAutomaticBackupsAsync(IDatabaseMaintenanceService maintenance, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try { await maintenance.RunAutomaticAsync(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception error) { Record(173, error, warning: true); }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private bool RestoreFromActivation()
    {
        try { return _lifecycle?.Restore() == true; }
        catch (Exception error)
        {
            Record(113, error, warning: true);
            return false;
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (!e.Cancel)
        {
            _shutdownReason = "WindowsSessionEnding";
            _ = _lifecycle?.ExitAsync(true, "WindowsSessionEnding") ?? FinishAsync();
        }
    }

    private async Task FinishAsync()
    {
        if (_cleaningUp)
            return;
        _cleaningUp = true;
        var started = Stopwatch.GetTimestamp();
        var reason = _shutdownReason switch { "UserExit" => 1, "WindowsSessionEnding" => 2, "FatalError" => 3, "WindowClose" => 5, _ => 4 };
        Record(120, state: reason);
        if (_settings is not null)
            _settings.SettingsChanged -= LoggingPreferencesChanged;
        try
        {
            Cleanup(() => _stopping.Cancel());
            if (_host is { } host)
            {
                Cleanup(() => host.Services.GetService<ChatViewModel>()?.Dispose(), 121);
                Cleanup(() => host.Services.GetService<SystemTrayService>()?.Dispose(), 122);
                Cleanup(() => host.Services.GetService<InferenceSettingsViewModel>()?.Dispose());
                if (host.Services.GetService<IThemeService>() is IDisposable theme)
                    Cleanup(theme.Dispose);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await ObserveShutdownAsync(host.Services.GetRequiredService<MicrophoneSettingsViewModel>().StopVoiceAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<MicrophoneSettingsViewModel>().StopSpeechOutputAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<MicrophoneSettingsViewModel>().StopSpeakerAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<ChatViewModel>().StopVoiceAssistantAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<IMicrophoneCaptureService>().StopAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<IInferenceScheduler>().StopAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<LLMHealthService>().StopAsync(), timeout.Token, 0);
                    await ObserveShutdownAsync(host.Services.GetRequiredService<DataStorageViewModel>().StopAsync(), timeout.Token, 0);
                    if (_automaticBackups is { } automatic)
                        await ObserveShutdownAsync(automatic, timeout.Token, 0);
                    if (_initializeDatabase is { } initialization)
                        await ObserveShutdownAsync(initialization, timeout.Token, 0);
                    if (_logMaintenance is { } maintenance)
                        await ObserveShutdownAsync(maintenance, timeout.Token, 0);
                    if (_listener is { } listener)
                        await ObserveShutdownAsync(listener, timeout.Token, 123);
                    await ObserveShutdownAsync(host.StopAsync(timeout.Token), timeout.Token, 124);
                }
                finally
                {
                    await ObserveShutdownAsync(Task.Run(host.Dispose), timeout.Token, 125);
                    _host = null;
                }
            }
        }
        finally
        {
            Cleanup(() => _exceptions?.Dispose(), 128);
            Record(126, duration: (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            Cleanup(CloseLogging);
            Cleanup(() => _instance?.Dispose());
            _instance = null;
            Shutdown();
        }
    }

    private async Task ObserveShutdownAsync(Task operation, CancellationToken timeout, int completionEvent)
    {
        try
        {
            await operation.WaitAsync(timeout);
            if (completionEvent != 0)
                Record(completionEvent);
        }
        catch (OperationCanceledException) when (operation.IsCanceled)
        {
            if (completionEvent != 0)
                Record(completionEvent);
        }
        catch (Exception error)
        {
            Record(127, error, warning: true, state: completionEvent);
            if (!operation.IsCompleted)
                _ = operation.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private void Cleanup(Action action, int completionEvent = 0)
    {
        try { action(); if (completionEvent != 0) Record(completionEvent); }
        catch (Exception error)
        {
            Record(127, error, warning: true, state: completionEvent);
        }
    }

    private void LoggingPreferencesChanged(object? sender, EventArgs args)
    {
        if (_settings is { } settings)
            _logging?.SetLevel(settings.Current.Settings.Logging.MinimumLevel);
        Record(135);
    }

    private void Record(int id, Exception? error = null, bool warning = false, bool critical = false,
                        long duration = 0, int state = 0)
    {
        _logging?.Logger.ForContext("EventId", id).ForContext("Version", AppInfo.Version).ForContext("DurationMs", duration).ForContext("StateCode", state)
            .Write(critical ? Serilog.Events.LogEventLevel.Fatal : warning ? Serilog.Events.LogEventLevel.Warning :
                   Serilog.Events.LogEventLevel.Information, error, "Application lifecycle event");
    }

    private void CloseLogging()
    {
        if (_logging is not { } logging)
            return;
        _logging = null;
        try { logging.Dispose(); }
        finally { logging.Logger.Dispose(); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup(() => _stopping.Cancel());
        Cleanup(() => _host?.Services.GetService<SystemTrayService>()?.Dispose());
        Cleanup(() => _instance?.Dispose());
        _exceptions?.Dispose();
        Cleanup(CloseLogging);
        _stopping.Dispose();
        base.OnExit(e);
    }
}
