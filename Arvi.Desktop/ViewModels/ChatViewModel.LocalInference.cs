using Arvi.Application.Contracts.Inference;
using Arvi.Application.Services;
using Arvi.Application.Services.Inference;
using System.Diagnostics;
using System.Text;
using Arvi.AI.Health;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop.ViewModels;

public sealed partial class ChatViewModel
{
    private readonly LLMHealthService? _runtime;
    private readonly IInferenceScheduler? _scheduler;
    private readonly InferencePreferences? _inferencePreferences;
    private bool _preferencesReady;
    private InferenceHandle? _scheduledRequest;

    public string GenerationStatus => _scheduledRequest?.Status == InferenceRequestStatus.Waiting
        ? "Waiting in the inference queue..." : "Generating response...";

    private async Task RestoreInferencePreferencesAsync()
    {
        if (_inferencePreferences is null) return;
        try
        {
            await _inferencePreferences.RestoreQueueAsync(_lifetime.Token);
            ApplySavedDefault(await _inferencePreferences.DefaultModelAsync(_lifetime.Token));
            _preferencesReady = true;
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception) { _modelOperationStatus = new LLMException(LLMErrorCode.ConfigurationPersistenceFailed).Message; }
        if (!_disposed) UpdateRuntimeState();
    }

    private void ApplySavedDefault(string model)
    {
        if (_disposed) return;
        _selectedModel = model;
        OnPropertyChanged(nameof(SelectedModel));
        UpdateRuntimeState();
    }
    private string? _selectedModel;
    private bool _localBusy;
    private bool _modelBusy;
    private ConversationItem? _activeConversation;
    private string? _modelOperationStatus;
    private IReadOnlyList<string> _availableModels = [];

    public IReadOnlyList<string> AvailableModels => _availableModels;
    public string? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (value is null || value == _selectedModel || !CanChangeModel) return;
            _selectedModel = value;
            _modelOperationStatus = null;
            OnPropertyChanged();
            UpdateRuntimeState();
        }
    }

    public bool CanChangeModel => !_localBusy && !_modelBusy;
    public bool CanManageModel => !_disposed && CanChangeModel && SelectedModelAvailable && _scheduler is not null;
    public bool CanStop => _responses is IStreamingChatResponseService
        ? _activeConversation?.Generation is { IsCancellationRequested: false }
        : IsGenerating;
    public string? StreamingPreview => SelectedConversation?.StreamingPreview;
    private bool SelectedModelAvailable => _runtime is null || (_runtime.Snapshot.Health.Available &&
        _runtime.Snapshot.Models.Any(model => model.Name == _selectedModel));

    public string RuntimeStatus
    {
        get
        {
            if (_runtime is null) return "Simulation mode";
            if (_modelOperationStatus is { } status) return status;
            var snapshot = _runtime.Snapshot;
            if (!snapshot.Health.Available)
                return snapshot.Health.Error is { } error ? new LLMException(error).Message : "Checking local Ollama...";
            if (!SelectedModelAvailable)
                return $"Ollama {snapshot.Health.Version} | {_selectedModel} unavailable. Choose an installed model.";
            var loaded = snapshot.Models.Any(model => model.Name == _selectedModel && model.Loaded == true);
            return $"Ollama {snapshot.Health.Version} | {(loaded ? "Model loaded" : "Ready to load model")}";
        }
    }

    private void RuntimeChanged(RuntimeSnapshot snapshot)
    {
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            if (!dispatcher.HasShutdownStarted) _ = dispatcher.InvokeAsync(() => RuntimeChanged(snapshot));
            return;
        }
        if (_disposed) return;
        var names = snapshot.Models.Select(model => model.Name).ToArray();
        if (!_availableModels.SequenceEqual(names))
        {
            _availableModels = names;
            OnPropertyChanged(nameof(AvailableModels));
            OnPropertyChanged(nameof(SelectedModel));
        }
        UpdateRuntimeState();
    }

    private void UpdateRuntimeState()
    {
        OnPropertyChanged(nameof(RuntimeStatus));
        OnPropertyChanged(nameof(CanChangeModel));
        LoadModelCommand.NotifyCanExecuteChanged();
        UnloadModelCommand.NotifyCanExecuteChanged();
        UpdateSendAvailability();
    }

    [RelayCommand]
    private async Task RefreshRuntimeAsync()
    {
        if (_runtime is null || _disposed) return;
        _modelOperationStatus = null;
        try
        {
            if (!_preferencesReady) await RestoreInferencePreferencesAsync();
            await _runtime.RefreshAsync();
        }
        catch (OperationCanceledException) { }
        if (!_disposed) RuntimeChanged(_runtime.Snapshot);
    }

    [RelayCommand(CanExecute = nameof(CanManageModel))]
    private Task LoadModelAsync() => ManageModelAsync(true);

    [RelayCommand(CanExecute = nameof(CanManageModel))]
    private Task UnloadModelAsync() => ManageModelAsync(false);

    private async Task ManageModelAsync(bool load)
    {
        if (!CanManageModel || _scheduler is null || _selectedModel is not { } model) return;
        _modelBusy = true;
        _modelOperationStatus = load ? "Loading model..." : "Unloading model...";
        UpdateRuntimeState();
        try
        {
            await _scheduler.ChangeResidencyAsync(model, load, _lifetime.Token);
            await RefreshRuntimeAsync();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (LLMException error) { _modelOperationStatus = error.Message; }
        finally
        {
            _modelBusy = false;
            if (!_disposed) UpdateRuntimeState();
        }
    }

    private readonly CancellationTokenSource _lifetime = new();

    private bool CanRegenerate(object? item) =>
        _persistence is not null && CanNavigateConversations && !_modelBusy && _preferencesReady &&
        SelectedModelAvailable && item is ChatMessage { Role: MessageRole.Assistant, Status: not MessageStatus.Pending } message &&
        SelectedConversation is { IsDraft: false, Loaded: true } row && row.Id == message.ConversationId &&
        row.Messages.LastOrDefault(entry => entry.Role == MessageRole.Assistant) == message;

    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private async Task RegenerateAsync(object? item)
    {
        if (item is not ChatMessage message || !CanRegenerate(message) || SelectedConversation is not { } row) return;
        using var generation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _localBusy = true;
        _activeConversation = row;
        row.Generation = generation;
        ClearOrbError();
        row.StreamingPreview = null;
        row.PendingReply.Content = "";
        row.PendingReply.Status = "Preparing replacement...";
        SetError(row, null);
        UpdateGenerationState();
        try
        {
            await RunPersistentTurnAsync(row, Guid.NewGuid(), "", _selectedModel, generation.Token, message);
        }
        finally
        {
            row.Generation = null;
            row.StreamingPreview = null;
            _activeConversation = null;
            _localBusy = false;
            UpdateRuntimeState();
            UpdateGenerationState();
        }
    }

    private async Task<bool> RunPersistentTurnAsync(ConversationItem row, Guid operation, string content,
        string? model, CancellationToken token, ChatMessage? replacement = null, Action<string>? voicePreview = null)
    {
        try
        {
            var result = await _persistence!.RunTurnAsync(operation, row.Id, content, Math.Min(_pageSize, 48),
                _responses, model, context =>
                {
                    if (_disposed || !_conversations.Contains(row)) return;
                    if (replacement is null) row.Merge(context.Messages);
                    ApplySnapshot(row, context);
                    row.PendingReply.Status = "Thinking...";
                    _logger.LogDebug(140, "Response started {Operation}", operation);
                }, text =>
                {
                    if (_disposed || token.IsCancellationRequested) return;
                    row.StreamingPreview = text;
                    row.PendingReply.Content = text;
                    row.PendingReply.Status = "Generating...";
                    voicePreview?.Invoke(text);
                    UpdateOrbState();
                    if (ReferenceEquals(row, SelectedConversation)) OnPropertyChanged(nameof(StreamingPreview));
                }, (handle, budget) =>
                {
                    _scheduledRequest = handle;
                    if (handle.Status == InferenceRequestStatus.Waiting) row.PendingReply.Status = "Waiting in queue...";
                    _ = ObserveStartAsync(handle, row);
                    _logger.LogInformation(146, "Context budget {EstimatedPromptTokens} {ContextLength} {IncludedTurns}",
                        budget.EstimatedPrompt, budget.ContextLength, budget.IncludedTurns);
                }, token, chunk => _logger.LogInformation(145,
                    "Local inference metrics {PromptTokens} {GeneratedTokens} {LoadMs} {PromptMs} {GenerationMs} {DurationMs} {StateCode}",
                    chunk.Metrics?.PromptTokens, chunk.Metrics?.GeneratedTokens,
                    (long?)chunk.Metrics?.Load?.TotalMilliseconds, (long?)chunk.Metrics?.Prompt?.TotalMilliseconds,
                    (long?)chunk.Metrics?.Generation?.TotalMilliseconds, (long?)chunk.Metrics?.Total?.TotalMilliseconds,
                    chunk.FinishReason == "length" ? 1 : 0), userSaved: savedUser =>
                {
                    if (_disposed) return;
                    if (row.IsDraft)
                    {
                        row.IsDraft = false;
                        _conversations.Add(row);
                        OnPropertyChanged(nameof(SelectedConversation));
                        _historyOffset = 0;
                        _ = LoadSelectionAsync(row, ++_selectionRevision);
                    }
                    if (!_conversations.Contains(row)) return;
                    row.Merge([savedUser]);
                    if (row.Draft == content)
                    {
                        row.Draft = "";
                        if (ReferenceEquals(row, SelectedConversation)) OnPropertyChanged(nameof(MessageInput));
                    }
                    if (ReferenceEquals(row, SelectedConversation)) OnPropertyChanged(nameof(HasMessages));
                }, createConversation: row.IsDraft, replacement: replacement);

            if (_disposed || !ReferenceEquals(row, SelectedConversation)) return false;
            if (result.SavedReply is { } saved)
            {
                if (replacement is not null) row.ReplaceReply(saved);
                else
                {
                    row.Merge([saved]);
                    row.Touch(saved.CreatedAt);
                    MoveToHistoryPosition(row);
                }
            }
            if (result.UnsavedReply is { } unsaved) row.UnsavedReplies.Add(unsaved);
            if (result.StorageFailed)
            {
                if (result.Error is { } failure) ReportStorageFailure(failure);
                SetError(row, "Chat history could not be saved. Check Diagnostics.");
                if (!result.Cancelled) ShowOrbError();
            }
            else if (!result.Cancelled && result.Error is { } error)
            {
                _logger.LogWarning(143, "Chat response failed {Operation}", operation);
                SetError(row, error is LLMException llmError ? llmError.Message : "Arvi could not generate a response.");
                ShowOrbError();
            }
            return !result.Cancelled && !result.StorageFailed && result.Error is null && result.SavedReply is not null;
        }
        finally
        {
            _scheduledRequest = null;
            OnPropertyChanged(nameof(GenerationStatus));
        }
    }

    private async Task<string> ReadReplyAsync(ConversationItem row, Conversation context,
        IStreamingChatResponseService streaming, string model, CancellationToken token)
    {
        row.PendingReply.Content = "";
        row.PendingReply.Status = "Thinking...";
        OnPropertyChanged(nameof(GenerationStatus));
        var answer = new StringBuilder();
        var lastRender = Stopwatch.GetTimestamp();
        var finished = false;
        IAsyncEnumerable<LLMStreamChunk> chunks;
        if (streaming is ChatResponseService managed)
        {
            var (handle, budget) = await managed.SubmitAsync(context, model, token);
            _scheduledRequest = handle;
            OnPropertyChanged(nameof(GenerationStatus));
            if (handle.Status == InferenceRequestStatus.Waiting) row.PendingReply.Status = "Waiting in queue...";
            _ = ObserveStartAsync(handle, row);
            chunks = ChatResponseService.ReadCompletedStreamAsync(handle, token);
            _logger.LogInformation(146, "Context budget {EstimatedPromptTokens} {ContextLength} {IncludedTurns}",
                budget.EstimatedPrompt, budget.ContextLength, budget.IncludedTurns);
        }
        else chunks = streaming.StreamAsync(context, model, token);

        try
        {
            await foreach (var chunk in chunks.WithCancellation(token))
            {
                token.ThrowIfCancellationRequested();
                if (answer.Length + chunk.Content.Length > 120_000)
                    throw new LLMException(LLMErrorCode.InvalidResponse);
                answer.Append(chunk.Content);
                if (answer.Length > 0 && (row.StreamingPreview is null || chunk.Done ||
                    Stopwatch.GetElapsedTime(lastRender) >= TimeSpan.FromMilliseconds(60)))
                {
                    row.PendingReply.Content = answer.ToString();
                    row.PendingReply.Status = "Generating...";
                    row.StreamingPreview = row.PendingReply.Content;
                    UpdateOrbState();
                    if (ReferenceEquals(row, SelectedConversation)) OnPropertyChanged(nameof(StreamingPreview));
                    lastRender = Stopwatch.GetTimestamp();
                }
                if (!chunk.Done) continue;
                finished = chunk.FinishReason != "length";
                _logger.LogInformation(145,
                    "Local inference metrics {PromptTokens} {GeneratedTokens} {LoadMs} {PromptMs} {GenerationMs} {DurationMs} {StateCode}",
                    chunk.Metrics?.PromptTokens, chunk.Metrics?.GeneratedTokens,
                    (long?)chunk.Metrics?.Load?.TotalMilliseconds, (long?)chunk.Metrics?.Prompt?.TotalMilliseconds,
                    (long?)chunk.Metrics?.Generation?.TotalMilliseconds, (long?)chunk.Metrics?.Total?.TotalMilliseconds,
                    chunk.FinishReason == "length" ? 1 : 0);
                break;
            }
        }
        finally
        {
            row.PendingReply.Content = answer.ToString();
            row.StreamingPreview = answer.Length == 0 ? null : row.PendingReply.Content;
            _scheduledRequest = null;
            OnPropertyChanged(nameof(GenerationStatus));
        }
        return finished && !string.IsNullOrWhiteSpace(answer.ToString()) ? answer.ToString() :
            throw new LLMException(LLMErrorCode.StreamInterrupted);
    }

    private async Task ObserveStartAsync(InferenceHandle handle, ConversationItem row)
    {
        if (await handle.Started && ReferenceEquals(handle, _scheduledRequest) && row.PendingReply.Status == "Waiting in queue...")
            row.PendingReply.Status = "Thinking...";
    }
}
