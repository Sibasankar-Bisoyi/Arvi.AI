using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Repositories;

internal sealed class ConversationRepository(DatabaseSession session) : IConversationRepository
{
    private static Conversation Snapshot(ConversationRow row) =>
        new Conversation(row.Id, row.Title, row.CreatedAt, row.UpdatedAt, row.IsTitleManuallySet, [])
        { IsArchived = row.IsArchived, LastMessageAt = row.LastMessageAt };

    public Task<IReadOnlyList<Conversation>> ListAsync(int offset, int limit, bool archived = false, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        return session.ExecuteAsync<IReadOnlyList<Conversation>>(async (db, ct) =>
            (await db.Conversations.AsNoTracking().Where(row => row.IsArchived == archived)
                .OrderByDescending(row => row.UpdatedAt).ThenByDescending(row => row.Id)
                .Skip(offset).Take(Math.Clamp(limit, 1, 200)).ToListAsync(ct)).Select(Snapshot).ToArray(), token);
    }

    public Task<Conversation?> GetAsync(Guid id, CancellationToken token = default) =>
        session.ExecuteAsync(async (db, ct) =>
            await db.Conversations.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct) is { } row
                ? Snapshot(row) : null, token);

    public Task<Conversation> CreateAsync(CancellationToken token = default) =>
        session.ExecuteAsync(async (db, ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var row = new ConversationRow { Id = Guid.NewGuid(), CreatedAt = now, UpdatedAt = now };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            return Snapshot(row);
        }, token);

    public Task<Conversation?> RenameAsync(Guid id, string title, CancellationToken token = default)
    {
        if (!Conversation.IsValidTitle(title))
            throw new ArgumentException("The conversation title is invalid.", nameof(title));
        return session.ExecuteTransactionAsync<Conversation?>(async (db, ct) =>
        {
            var row = await db.Conversations.FindAsync([id], ct);
            if (row is null)
                return null;
            row.Title = title.Trim();
            row.IsTitleManuallySet = true;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Snapshot(row);
        }, token);
    }

    public Task<bool> SetArchivedAsync(Guid id, bool archived, CancellationToken token = default) =>
        session.ExecuteAsync(async (db, ct) =>
            await db.Conversations.Where(row => row.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsArchived, archived), ct) != 0, token);

    public Task<bool> DeleteAsync(Guid id, CancellationToken token = default) =>
        session.ExecuteAsync(async (db, ct) =>
            await db.Conversations.Where(row => row.Id == id).ExecuteDeleteAsync(ct) != 0, token);
}
