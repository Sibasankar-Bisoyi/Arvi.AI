using System.Text;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Application.Services.Context;

public sealed class Utf8TokenEstimator : ITokenEstimator
{
    public int Estimate(string text) => Encoding.UTF8.GetByteCount(text);
}

public sealed class ContextManager(ITokenEstimator estimator) : IContextManager
{
    private const int PerMessage = 16;
    private const int AbsoluteBytes = 24000;
    private const int MaxMessages = 22;

    public ContextBuildResult Build(Conversation conversation, string systemPrompt, LLMGenerationOptions options, int? modelContext = null)
    {
        var context = Math.Min(options.ContextLength, modelContext ?? options.ContextLength);
        if (context is < 512 or > 32768 || options.MaxOutputTokens < 1 || options.MaxOutputTokens > context / 2)
            throw new LLMException(LLMErrorCode.ContextLimitExceeded);
        var safety = Math.Max(128, context / 16);
        var limit = context - safety - options.MaxOutputTokens;
        var history = conversation.Messages;
        if (history.Length == 0 || history[^1] is not { Role: MessageRole.User, Status: MessageStatus.Completed } current ||
            history.Any(message => message.ConversationId != conversation.Id))
            throw new LLMException(LLMErrorCode.InvalidRequest);

        var tokens = PerMessage * 2 + estimator.Estimate(systemPrompt) + estimator.Estimate(current.Content);
        var bytes = Encoding.UTF8.GetByteCount(systemPrompt) + Encoding.UTF8.GetByteCount(current.Content);
        if (tokens > limit || bytes > AbsoluteBytes)
            throw new LLMException(LLMErrorCode.ContextLimitExceeded);

        var recent = new List<LLMMessage>();
        for (var index = history.Length - 2; index > 0 && recent.Count < MaxMessages - 2; index--)
        {
            var assistant = history[index];
            var user = history[index - 1];
            if (assistant.Role != MessageRole.Assistant || user.Role != MessageRole.User ||
                assistant.Status != MessageStatus.Completed || user.Status != MessageStatus.Completed ||
                user.Id == current.Id) continue;

            var turnTokens = PerMessage * 2 + estimator.Estimate(user.Content) + estimator.Estimate(assistant.Content);
            var turnBytes = Encoding.UTF8.GetByteCount(user.Content) + Encoding.UTF8.GetByteCount(assistant.Content);
            if (tokens + turnTokens > limit || bytes + turnBytes > AbsoluteBytes) break;
            tokens += turnTokens;
            bytes += turnBytes;
            recent.Add(new(LLMRole.Assistant, assistant.Content));
            recent.Add(new(LLMRole.User, user.Content));
            index--;
        }

        recent.Reverse();
        recent.Insert(0, new(LLMRole.System, systemPrompt));
        recent.Add(new(LLMRole.User, current.Content));
        return new(recent.AsReadOnly(), new(context, options.MaxOutputTokens, safety, tokens, (recent.Count - 2) / 2));
    }
}
