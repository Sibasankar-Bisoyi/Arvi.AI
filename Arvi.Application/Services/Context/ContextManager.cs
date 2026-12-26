using System.Text;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Application.Services.Context;

public sealed class Utf8TokenEstimator : ITokenEstimator
{
    // Without a model tokenizer, count each UTF-8 byte as one token.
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
        // Allow for the model's chat template in addition to the per-message allowance.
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
        var includedTurns = 0;
        for (var index = history.Length - 2; index >= 0; index--)
        {
            var user = history[index];
            if (user is not { Role: MessageRole.User, Status: MessageStatus.Completed } || user.Id == current.Id)
                continue;

            var assistant = history[index + 1] is { Role: MessageRole.Assistant, Status: MessageStatus.Completed } reply
                ? reply : null;
            var turnTokens = PerMessage + estimator.Estimate(user.Content);
            var turnBytes = Encoding.UTF8.GetByteCount(user.Content);
            if (assistant is not null)
            {
                turnTokens += PerMessage + estimator.Estimate(assistant.Content);
                turnBytes += Encoding.UTF8.GetByteCount(assistant.Content);
            }
            if (tokens + turnTokens > limit || bytes + turnBytes > AbsoluteBytes ||
                recent.Count + (assistant is null ? 1 : 2) > MaxMessages - 2) break;
            tokens += turnTokens;
            bytes += turnBytes;
            if (assistant is not null)
            {
                recent.Add(new(LLMRole.Assistant, assistant.Content));
                includedTurns++;
            }
            recent.Add(new(LLMRole.User, user.Content));
        }

        recent.Reverse();
        recent.Insert(0, new(LLMRole.System, systemPrompt));
        recent.Add(new(LLMRole.User, current.Content));
        return new(recent.AsReadOnly(), new(context, options.MaxOutputTokens, safety, tokens, includedTurns));
    }
}
