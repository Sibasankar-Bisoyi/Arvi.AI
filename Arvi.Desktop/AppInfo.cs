namespace Arvi.Desktop;

internal static class AppInfo
{
    public const string Name = "Arvi.AI";
    public const string Description = "Your personal offline AI assistant";
    public const string Stage = "Desktop Foundation";
    public static string Version { get; } = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "Unknown";
}
