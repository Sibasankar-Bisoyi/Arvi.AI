using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence;

public sealed class ArviDbContext(DbContextOptions<ArviDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ArviDbContext).Assembly);
    }
}
