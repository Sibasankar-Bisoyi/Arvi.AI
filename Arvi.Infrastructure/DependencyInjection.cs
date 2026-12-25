using Arvi.Application.Interfaces;
using Arvi.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Arvi.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddArviDatabase(this IServiceCollection services, DatabaseOptions? options = null)
    {
        options ??= new DatabaseOptions();
        options.Validate();

        services.AddSingleton(options);
        services.AddSingleton<DatabasePathProvider>();
        services.AddSingleton<DatabaseReadiness>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddDbContextFactory<ArviDbContext>((provider, builder) =>
        {
            var readiness = provider.GetRequiredService<DatabaseReadiness>();
            SqliteDatabase.Configure(builder, provider.GetRequiredService<DatabasePathProvider>().Resolve(), options, readiness);
        });
        services.AddScoped<DatabaseSession>();
        return services;
    }
}
