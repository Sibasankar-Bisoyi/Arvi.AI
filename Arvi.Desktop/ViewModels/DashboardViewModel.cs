namespace Arvi.Desktop.ViewModels;

public sealed class DashboardViewModel : BaseViewModel
{
    public string ApplicationStatus => "Running";
    public string RuntimeStatus => "Not configured";
    public string VersionText => $"v{AppInfo.Version} • {AppInfo.Stage}";
}
