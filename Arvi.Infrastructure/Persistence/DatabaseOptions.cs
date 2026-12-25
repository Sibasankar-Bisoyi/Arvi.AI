namespace Arvi.Infrastructure.Persistence;

public sealed record DatabaseOptions
{
    public string ApplicationVersion { get; init; } = "Unknown";
    public int CommandTimeoutSeconds { get; init; } = 30;
    public TimeSpan InitializationTimeout { get; init; } = TimeSpan.FromSeconds(60);

    internal void Validate()
    {
        if (CommandTimeoutSeconds is < 1 or > 30 ||
            InitializationTimeout <= TimeSpan.Zero || InitializationTimeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(DatabaseOptions), "Database timeouts must be positive and bounded.");
    }
}
