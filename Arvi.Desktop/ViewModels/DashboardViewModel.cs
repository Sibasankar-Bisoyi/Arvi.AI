namespace Arvi.Desktop.ViewModels;

public sealed class DashboardViewModel(ChatViewModel chat) : BaseViewModel
{
    public ChatViewModel Chat { get; } = chat;
    public string ApplicationStatus => "Running";
    public string RuntimeStatus => "Local Ollama";
    public string VersionText => $"v{AppInfo.Version} • {AppInfo.Stage}";
}
