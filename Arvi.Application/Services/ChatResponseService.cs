using System.Runtime.CompilerServices;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Contracts.Inference;
using Arvi.Application.Exceptions;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Inference;
using Arvi.Domain.Entities;

namespace Arvi.Application.Services;

public sealed class ChatResponseService(ILLMClient client, IInferenceScheduler scheduler, IContextManager context,
    InferencePreferences preferences, Func<string, LLMModelInfo?> knownModel) : IStreamingChatResponseService
{
    public const int MaxPromptChars = 4000;

    public async Task ValidateAsync(string model, CancellationToken token)
    {
        var health = await client.CheckHealthAsync(token).ConfigureAwait(false);
        if (!health.Available) throw new LLMException(health.Error ?? LLMErrorCode.RuntimeUnavailable);
        var installed = await client.GetInstalledModelsAsync(token).ConfigureAwait(false);
        if (!installed.Any(entry => entry.Name == model)) throw new LLMException(LLMErrorCode.ModelNotFound);
    }

    public async Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        var model = await preferences.DefaultModelAsync(cancellationToken).ConfigureAwait(false);
        var answer = new System.Text.StringBuilder();
        await foreach (var chunk in StreamAsync(conversation, model, cancellationToken).ConfigureAwait(false))
            answer.Append(chunk.Content);
        return answer.ToString();
    }

    public async IAsyncEnumerable<LLMStreamChunk> StreamAsync(Conversation conversation, string model,
        [EnumeratorCancellation] CancellationToken token)
    {
        var (handle, _) = await SubmitAsync(conversation, model, token).ConfigureAwait(false);
        await foreach (var chunk in ReadCompletedStreamAsync(handle, token).ConfigureAwait(false)) yield return chunk;
    }

    public async Task<(InferenceHandle Handle, ContextBudget Budget)> SubmitAsync(Conversation conversation, string model, CancellationToken token)
    {
        (ModelConfiguration Model, PromptTemplate Prompt) profile;
        try { profile = await preferences.ResolveAsync(model, token).ConfigureAwait(false); }
        catch (Exception error) when (error is not (OperationCanceledException or LLMException))
        { throw new LLMException(LLMErrorCode.ConfigurationPersistenceFailed); }

        var (configuration, prompt) = profile;
        var capabilities = knownModel(model);
        if (capabilities?.ContextLength is not > 0)
            capabilities = await client.GetModelAsync(model, token).ConfigureAwait(false);
        var options = new LLMGenerationOptions(configuration.Temperature, configuration.ContextLength,
            configuration.MaxOutputTokens, TopP: configuration.TopP, TopK: configuration.TopK,
            RepeatPenalty: configuration.RepeatPenalty, KeepAliveSeconds: configuration.KeepAliveSeconds,
            Reasoning: configuration.Reasoning && capabilities?.Capabilities?.Contains("thinking") == true,
            RequestTimeoutSeconds: configuration.TimeoutSeconds);
        var modelContext = capabilities?.ContextLength;
        var built = context.Build(conversation, prompt.Content, options, modelContext is > 0 ? modelContext : null);
        var request = new LLMRequest(model, built.Messages, options with { ContextLength = built.Budget.ContextLength });
        return (scheduler.Submit(new(request, configuration.TimeoutSeconds, conversation.Id), token), built.Budget);
    }

    public static async IAsyncEnumerable<LLMStreamChunk> ReadCompletedStreamAsync(InferenceHandle handle,
        [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var chunk in handle.ReadAsync(token).ConfigureAwait(false))
        {
            if (chunk.Done && (await handle.Completion.ConfigureAwait(false)).Error is { } error)
                throw new LLMException(error);
            yield return chunk;
        }
    }
}
