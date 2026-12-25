namespace Arvi.Application.Models.Settings;

public enum ApplicationLogLevel { Trace, Debug, Information, Warning, Error, Critical, None }

public sealed record LoggingSettings(bool EnableFileLogging = true,
    ApplicationLogLevel MinimumLevel = ApplicationLogLevel.Information, int RetentionDays = 30,
    long MaxFileSizeBytes = 10 * 1024 * 1024, int MaxRetainedFiles = 60);
