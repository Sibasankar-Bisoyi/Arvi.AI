using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Arvi.AI.Services;
using Arvi.Application.Interfaces;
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
    private readonly IHost _host;

    public App() : this(null)
    {
    }

    internal App(IApplicationPaths? applicationPaths)
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<IConversationStore, InMemoryConversationStore>();
                services.AddSingleton<IChatResponseService, MockChatResponseService>();
                services.AddSingleton<DialogService>();
                services.AddSingleton<IChatDialogs>(provider => provider.GetRequiredService<DialogService>());
                services.AddSingleton<ISettingsDialogs>(provider => provider.GetRequiredService<DialogService>());
                services.AddSingleton<IChatClipboard, ClipboardService>();
                services.AddSingleton<IApplicationPaths>(_ => applicationPaths ?? new ApplicationPathProvider());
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

                // Register Windows
                services.AddSingleton<MainWindow>();
            })
            .Build();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        await _host.StartAsync();

        var settings = _host.Services.GetRequiredService<ISettingsService>();
        await settings.InitializeAsync();
        _host.Services.GetRequiredService<IThemeService>().TryApply(settings.Current.Settings.Appearance.Theme);

        MainWindow = _host.Services
            .GetRequiredService<MainWindow>();

        MainWindow.Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        using (_host)
        {
            _host.Services.GetService<ChatViewModel>()?.Dispose();
            if (_host.Services.GetService<IThemeService>() is IDisposable theme)
                theme.Dispose();
            await _host.StopAsync();
        }

        base.OnExit(e);
    }
}
