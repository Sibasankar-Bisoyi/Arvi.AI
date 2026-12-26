using Arvi.AI.Health;
using Arvi.AI.Ollama;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Interfaces;
using Arvi.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Arvi.AI;

public static class DependencyInjection
{
    public static IServiceCollection AddLocalInference(this IServiceCollection services, OllamaOptions options)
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
        services.AddSingleton<IChatResponseService>(provider =>
            new ChatResponseService(provider.GetRequiredService<ILLMClient>(), options.DefaultModel));
        return services;
    }
}
