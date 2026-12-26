namespace Arvi.Desktop.ViewModels;

public sealed class DashboardViewModel : BaseViewModel
{
    public string ApplicationStatus => "Running";
    public string RuntimeStatus => "Local Ollama";
    public string VersionText => $"v{AppInfo.Version} • {AppInfo.Stage}";
}
