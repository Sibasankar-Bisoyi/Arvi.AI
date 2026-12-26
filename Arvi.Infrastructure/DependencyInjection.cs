using Arvi.Application.Abstractions.Persistence;
using Arvi.Infrastructure.Persistence.Backup;
using Arvi.Infrastructure.Persistence.Restore;
using Arvi.Infrastructure.Persistence.Maintenance;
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
        services.AddSingleton<DatabaseManagementHooks>();
        services.AddSingleton<DatabasePathProvider>();
        services.AddSingleton<DatabaseReadiness>();
        services.AddSingleton<IDatabaseOperationCoordinator, DatabaseOperationCoordinator>();
        services.AddSingleton<DatabaseBackupService>();
        services.AddSingleton<IDatabaseBackupService>(provider => provider.GetRequiredService<DatabaseBackupService>());
        services.AddSingleton<DatabaseRestoreService>();
        services.AddSingleton<IDatabaseRestoreService>(provider => provider.GetRequiredService<DatabaseRestoreService>());
        services.AddSingleton<DatabaseMaintenanceService>();
        services.AddSingleton<IDatabaseHealthService>(provider => provider.GetRequiredService<DatabaseMaintenanceService>());
        services.AddSingleton<IDatabaseMaintenanceService>(provider => provider.GetRequiredService<DatabaseMaintenanceService>());
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        services.AddDbContextFactory<ArviDbContext>((provider, builder) =>
        {
            var readiness = provider.GetRequiredService<DatabaseReadiness>();
            SqliteDatabase.Configure(builder, provider.GetRequiredService<DatabasePathProvider>().Resolve(), options, readiness, provider.GetRequiredService<IDatabaseOperationCoordinator>());
        });
        services.AddSingleton<DatabaseSession>();
        services.AddSingleton<IModelConfigurationRepository, ModelConfigurationRepository>();
        services.AddSingleton<IPromptTemplateRepository, PromptTemplateRepository>();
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
