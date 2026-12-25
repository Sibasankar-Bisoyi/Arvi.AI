namespace Arvi.Application.Interfaces;

public enum DatabaseStatus
{
    NotStarted,
    Initializing,
    Ready,
    Busy,
    InvalidDatabase,
    Unavailable,
    RecoveryRequired,
    MigrationFailed,
    Cancelled
}

public sealed record DatabaseInitializationResult(DatabaseStatus Status, TimeSpan Duration, int? SqliteErrorCode = null);

public interface IDatabaseInitializer
{
    DatabaseInitializationResult Current { get; }
    Task<DatabaseInitializationResult> InitializeAsync(CancellationToken cancellationToken = default);
}
