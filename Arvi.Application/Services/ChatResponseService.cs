using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Application.Services;

public sealed class ChatResponseService(ILLMClient client, string defaultModel) : IStreamingChatResponseService
{
    public const int MaxPromptChars = 4000;

    public async Task ValidateAsync(string model, CancellationToken token)
    {
        var health = await client.CheckHealthAsync(token).ConfigureAwait(false);
        if (!health.Available) throw new LLMException(health.Error ?? LLMErrorCode.RuntimeUnavailable);
        var installed = await client.GetInstalledModelsAsync(token).ConfigureAwait(false);
        if (!installed.Any(entry => entry.Name == model)) throw new LLMException(LLMErrorCode.ModelNotFound);
    }

    public async Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken cancellationToken) =>
        (await client.ChatAsync(Build(conversation, defaultModel), cancellationToken).ConfigureAwait(false)).Content;

    public IAsyncEnumerable<LLMStreamChunk> StreamAsync(Conversation conversation, string model, CancellationToken token) =>
        client.StreamAsync(Build(conversation, model), token);

    private static LLMRequest Build(Conversation conversation, string model)
    {
        var messages = new List<LLMMessage>();
        var remaining = 8000;
        foreach (var message in conversation.Messages.Reverse())
        {
            if (message.Status != MessageStatus.Completed) continue;
            if (messages.Count == 20 || message.Content.Length > remaining)
            {
                if (messages.Count == 0) throw new LLMException(LLMErrorCode.InvalidRequest);
                break;
            }
            remaining -= message.Content.Length;
            var role = message.Role switch
            {
                MessageRole.System => LLMRole.System,
                MessageRole.Assistant => LLMRole.Assistant,
                _ => LLMRole.User
            };
            messages.Add(new(role, message.Content));
        }
        messages.Reverse();
        return new(model, messages);
    }
}
