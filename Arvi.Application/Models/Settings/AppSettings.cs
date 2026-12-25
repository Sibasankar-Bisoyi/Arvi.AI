using System.Text.Json.Serialization;

namespace Arvi.Application.Models.Settings;

public enum AppTheme
{
    Dark,
    Light,
    System
}

public sealed record GeneralSettings(bool LaunchAtStartup = false, bool MinimizeToTray = false, bool CloseToTray = false);
public sealed record AppearanceSettings(AppTheme Theme = AppTheme.Dark);
public sealed record ChatSettings(bool EnterToSend = true, bool ShowTimestamps = false, bool AutoScroll = true);

public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 1;

    [JsonRequired]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonRequired]
    public GeneralSettings General { get; init; } = new();

    [JsonRequired]
    public AppearanceSettings Appearance { get; init; } = new();

    [JsonRequired]
    public ChatSettings Chat { get; init; } = new();
    public LoggingSettings Logging { get; init; } = new();
}
