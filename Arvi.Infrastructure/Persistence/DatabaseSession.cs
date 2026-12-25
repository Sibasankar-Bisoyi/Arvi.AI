using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence;

// Infrastructure repositories own the entire operation and materialize results inside this boundary.
internal sealed class DatabaseSession(IDbContextFactory<ArviDbContext> factory, DatabaseReadiness readiness)
{
    public Task<TResult> ExecuteAsync<TResult>(Func<ArviDbContext, CancellationToken, Task<TResult>> operation,
                                               CancellationToken cancellationToken = default) =>
        RunAsync(operation, transactional: false, cancellationToken);

    public Task<TResult> ExecuteTransactionAsync<TResult>(Func<ArviDbContext, CancellationToken, Task<TResult>> operation,
                                                          CancellationToken cancellationToken = default) =>
        RunAsync(operation, transactional: true, cancellationToken);

    private Task<TResult> RunAsync<TResult>(Func<ArviDbContext, CancellationToken, Task<TResult>> operation,
                                            bool transactional, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            readiness.RequireReady();
            await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!transactional)
                return await operation(db, cancellationToken).ConfigureAwait(false);

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var result = await operation(db, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }, cancellationToken);
}
