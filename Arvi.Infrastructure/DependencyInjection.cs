using Arvi.Infrastructure.Configuration;
using Arvi.Infrastructure.Persistence.Repositories;
using Arvi.Infrastructure.Persistence.Services;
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
        services.AddSingleton<DatabaseSession>();
        services.AddSingleton<IConversationRepository, ConversationRepository>();
        services.AddSingleton<IMessageRepository, MessageRepository>();
        services.AddSingleton<Arvi.Application.Services.ChatPersistenceService>();
        services.AddSingleton<UserSettingsRepository>();
        services.AddSingleton<IUserSettingsRepository>(provider => provider.GetRequiredService<UserSettingsRepository>());
        return services;
    }

    public static IServiceCollection AddSqliteApplicationSettings(this IServiceCollection services)
    {
        services.AddSingleton<JsonSettingsService>();
        services.AddSingleton<SettingsMigrationService>();
        services.AddSingleton<ISettingsService, SqliteSettingsService>();
        return services;
    }
}
