using Arvi.Application.Abstractions.Persistence;
using Arvi.Application.Contracts.Inference;
using Arvi.Application.Services.Context;
using Arvi.Application.Services.Inference;
using Arvi.Domain.Entities;
using Arvi.AI.Health;
using Arvi.AI.Ollama;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Interfaces;
using Arvi.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Arvi.AI;

public static class DependencyInjection
{
    public static IServiceCollection AddLocalInference(this IServiceCollection services, OllamaOptions options, InferenceSchedulerOptions? scheduler = null)
    {
        options.ValidatedAddress();
        services.AddSingleton(options);
        services.AddHttpClient(OllamaClient.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false
            })
            .RemoveAllLoggers();
        services.AddSingleton<ILLMClient, OllamaClient>();
        services.AddSingleton<LLMHealthService>();
        services.AddSingleton(scheduler ?? new InferenceSchedulerOptions());
        services.AddSingleton<IInferenceScheduler, InferenceScheduler>();
        services.AddSingleton<ITokenEstimator, Utf8TokenEstimator>();
        services.AddSingleton<IContextManager, ContextManager>();
        services.AddSingleton(provider => new InferencePreferences(
            provider.GetRequiredService<IModelConfigurationRepository>(),
            provider.GetRequiredService<IPromptTemplateRepository>(),
            provider.GetRequiredService<IUserSettingsRepository>(), provider.GetRequiredService<IInferenceScheduler>(),
            new ModelConfiguration { Model = options.DefaultModel, DisplayName = options.DefaultModel,
                ContextLength = options.ContextLength, Temperature = options.Temperature,
                MaxOutputTokens = options.MaxOutputTokens, KeepAliveSeconds = options.KeepAliveSeconds,
                TimeoutSeconds = options.InferenceSeconds }));
        services.AddSingleton<IChatResponseService>(provider => new ChatResponseService(
            provider.GetRequiredService<ILLMClient>(), provider.GetRequiredService<IInferenceScheduler>(),
            provider.GetRequiredService<IContextManager>(), provider.GetRequiredService<InferencePreferences>(),
            name => provider.GetRequiredService<LLMHealthService>().Snapshot.Models.FirstOrDefault(model => model.Name == name)));
        return services;
    }
}
