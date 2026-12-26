using Arvi.Application.Abstractions.AI;
using System.Diagnostics;
using System.Text;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Contracts.Inference;
using Arvi.Application.Exceptions;
using Arvi.Domain.Enums;
using System.Collections.Immutable;
using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;

namespace Arvi.Application.Services;

public sealed class ChatPersistenceService(IConversationRepository conversations, IMessageRepository messages)
{
    private readonly SemaphoreSlim _generation = new(1);

    public async Task<ChatTurnResult> RunTurnAsync(Guid requestId, Guid conversationId, string content, int pageSize,
        IChatResponseService responses, string? model, Action<Conversation> accepted,
        Action<string> preview, Action<InferenceHandle, ContextBudget>? queued, CancellationToken token,
        Action<LLMStreamChunk>? completedChunk = null, Action<ChatMessage>? userSaved = null, bool createConversation = false, ChatMessage? replacement = null)
    {
        if (!await _generation.WaitAsync(0, token))
            return new(null, null, new LLMException(LLMErrorCode.InvalidRequest), false, false);

        var answer = new StringBuilder();
        var status = MessageStatus.Completed;
        Exception? inferenceError = null;
        var assistant = new ChatMessage(Guid.NewGuid(), conversationId, MessageRole.Assistant, "", DateTimeOffset.UtcNow);
        var saving = false;
        try
        {
            saving = true;
            if (await messages.GetAsync(requestId, token) is not null)
                return new(null, null, new LLMException(LLMErrorCode.InvalidRequest), false, false);

            saving = false;
            var streaming = responses as IStreamingChatResponseService;
            if (streaming is not null)
                await streaming.ValidateAsync(model!, token);

            saving = true;
            Conversation? context;
            if (replacement is null)
            {
                var user = new ChatMessage(requestId, conversationId, MessageRole.User, content, DateTimeOffset.UtcNow);
                if (await (createConversation ? messages.AddFirstAsync(user, token) : messages.AddAsync(user, token)) is not { } storedUser)
                    return new(null, null, null, true, false);
                userSaved?.Invoke(storedUser);
                context = await ReadResponseContextAsync(storedUser, pageSize, token);
            }
            else
            {
                var stored = await messages.GetAsync(replacement.Id, token);
                if (stored != replacement || stored.ConversationId != conversationId || stored.Role != MessageRole.Assistant ||
                    stored.Status == MessageStatus.Pending)
                    return new(null, null, new LLMException(LLMErrorCode.InvalidRequest), false, false);

                context = await ReadResponseContextAsync(stored, pageSize, token);
                if (context is null)
                    return new(null, null, new LLMException(LLMErrorCode.InvalidRequest), false, false);
            }
            if (context is null)
                return new(null, null, null, false, false);

            accepted(context);
            saving = false;
            try
            {
                if (streaming is null)
                    answer.Append(await responses.GenerateResponseAsync(context, token));
                else
                {
                    IAsyncEnumerable<LLMStreamChunk> chunks;
                    InferenceHandle? handle = null;
                    if (streaming is ChatResponseService managed)
                    {
                        var submission = await managed.SubmitAsync(context, model!, token);
                        handle = submission.Handle;
                        queued?.Invoke(handle, submission.Budget);
                        chunks = ChatResponseService.ReadCompletedStreamAsync(handle, token);
                    }
                    else chunks = streaming.StreamAsync(context, model!, token);

                    var last = Stopwatch.GetTimestamp();
                    var completed = false;
                    try
                    {
                        await foreach (var chunk in chunks.WithCancellation(token))
                        {
                            if (answer.Length + chunk.Content.Length > 120_000)
                                throw new LLMException(LLMErrorCode.InvalidResponse);
                            var first = answer.Length == 0;
                            answer.Append(chunk.Content);
                            if (answer.Length > 0 && (first || chunk.Done ||
                                Stopwatch.GetElapsedTime(last) >= TimeSpan.FromMilliseconds(60)))
                            {
                                preview(answer.ToString());
                                last = Stopwatch.GetTimestamp();
                            }
                            if (!chunk.Done) continue;
                            completedChunk?.Invoke(chunk);
                            if (chunk.FinishReason == "length")
                                throw new LLMException(LLMErrorCode.StreamInterrupted);
                            completed = true;
                            break;
                        }
                    }
                    finally
                    {
                        if (handle is not null && !handle.Completion.IsCompleted)
                        {
                            await handle.CancelAsync();
                            await handle.Completion;
                        }
                    }
                    if (!completed) throw new LLMException(LLMErrorCode.StreamInterrupted);
                }
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(answer.ToString()))
                    throw new LLMException(LLMErrorCode.StreamInterrupted);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                status = MessageStatus.Cancelled;
            }
            catch (Exception error)
            {
                inferenceError = error;
                status = token.IsCancellationRequested ? MessageStatus.Cancelled : MessageStatus.Failed;
            }

            var response = answer.ToString();
            if (replacement is not null)
            {
                if (status != MessageStatus.Completed)
                    return new(null, null, inferenceError, false, status == MessageStatus.Cancelled);

                saving = true;
                using var replacementDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                replacementDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                var replaced = await messages.ReplaceAssistantAsync(replacement, response, replacementDeadline.Token);
                return new(replaced ? replacement with { Content = response, Status = MessageStatus.Completed } : null,
                    null, null, !replaced, false);
            }

            if (string.IsNullOrWhiteSpace(response))
                return new(null, null, inferenceError, false, status == MessageStatus.Cancelled);

            assistant = assistant with { Content = response, Status = status, CreatedAt = DateTimeOffset.UtcNow };
            saving = true;
            // The terminal write has its own deadline because Stop also cancels the inference token.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var saved = await messages.AddAsync(assistant, deadline.Token);
            return new(saved, saved is null ? assistant : null, inferenceError, saved is null, status == MessageStatus.Cancelled);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && string.IsNullOrEmpty(assistant.Content))
        {
            return new(null, null, null, false, true);
        }
        catch (Exception error)
        {
            return new(null, string.IsNullOrEmpty(assistant.Content) ? null : assistant, error, saving, token.IsCancellationRequested);
        }
        finally
        {
            _generation.Release();
        }
    }

    public Task<ChatMessage?> PersistAsync(ChatMessage message, CancellationToken token = default) =>
        messages.AddAsync(message, token);

    public Task<ChatMessage?> PersistInterruptedAsync(Guid conversationId, string content, bool cancelled,
        CancellationToken token = default) =>
        messages.AddAsync(new ChatMessage(Guid.NewGuid(), conversationId, Arvi.Domain.Enums.MessageRole.Assistant,
            content, DateTimeOffset.UtcNow)
        {
            Status = cancelled ? Arvi.Domain.Enums.MessageStatus.Cancelled : Arvi.Domain.Enums.MessageStatus.Failed
        }, token);

    private async Task<Conversation?> ReadResponseContextAsync(ChatMessage anchor, int pageSize, CancellationToken token)
    {
        var conversation = await conversations.GetAsync(anchor.ConversationId, token).ConfigureAwait(false);
        if (conversation is not { IsArchived: false })
            return null;

        if (anchor.Role == MessageRole.User)
        {
            var history = pageSize > 1
                ? await messages.ListAsync(anchor.ConversationId, anchor.SequenceNumber, pageSize - 1, token).ConfigureAwait(false)
                : [];
            return conversation with { Messages = history.Append(anchor).ToImmutableArray() };
        }

        var preceding = await messages.ListAsync(anchor.ConversationId, anchor.SequenceNumber, pageSize, token).ConfigureAwait(false);
        var user = preceding.ToList().FindLastIndex(message => message is { Role: MessageRole.User, Status: MessageStatus.Completed });
        return user < 0 ? null : conversation with { Messages = preceding.Take(user + 1).ToImmutableArray() };
    }
}


public sealed record ChatTurnResult(ChatMessage? SavedReply, ChatMessage? UnsavedReply, Exception? Error,
    bool StorageFailed, bool Cancelled);
