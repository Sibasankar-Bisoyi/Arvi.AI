using Microsoft.EntityFrameworkCore;
using Arvi.Domain.Entities;

namespace Arvi.Infrastructure.Persistence;

public sealed class ArviDbContext(DbContextOptions<ArviDbContext> options) : DbContext(options)
{
    internal DbSet<ConversationRow> Conversations => Set<ConversationRow>();
    internal DbSet<ChatMessage> Messages => Set<ChatMessage>();
    internal DbSet<UserSetting> UserSettings => Set<UserSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ArviDbContext).Assembly);
    }
}
