using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Arvi.Infrastructure.Persistence;

public sealed class ArviDbContextFactory : IDesignTimeDbContextFactory<ArviDbContext>
{
    public ArviDbContext CreateDbContext(string[] args)
    {
        if (args is not ["--database", var file])
            throw new ArgumentException("Pass -- --database <absolute temporary .db path> to the EF command.");

        var paths = DatabasePathProvider.ForDesignTime(file);
        var options = new DbContextOptionsBuilder<ArviDbContext>();
        SqliteDatabase.Configure(options, paths.Prepare(), new DatabaseOptions());
        return new ArviDbContext(options.Options);
    }
}
