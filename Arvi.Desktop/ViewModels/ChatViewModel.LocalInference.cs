using System.Diagnostics;
using System.Text;
using Arvi.AI.Health;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop.ViewModels;

public sealed partial class ChatViewModel
{
    private readonly LLMHealthService? _runtime;
    private readonly ILLMClient? _llm;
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
    public bool CanManageModel => !_disposed && CanChangeModel && SelectedModelAvailable && _llm is not null;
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
                return snapshot.Health.Error is { } error ? new LLMException(error).Message : "Checking local Ollama�";
            if (!SelectedModelAvailable)
                return $"Ollama {snapshot.Health.Version} � {_selectedModel} unavailable. Choose an installed model.";
            var loaded = snapshot.Models.Any(model => model.Name == _selectedModel && model.Loaded == true);
            return $"Ollama {snapshot.Health.Version} � {(loaded ? "Model loaded" : "Ready to load model")}";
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
        try { await _runtime.RefreshAsync(); }
        catch (OperationCanceledException) { }
        if (!_disposed) RuntimeChanged(_runtime.Snapshot);
    }

    [RelayCommand(CanExecute = nameof(CanManageModel))]
    private Task LoadModelAsync() => ManageModelAsync(true);

    [RelayCommand(CanExecute = nameof(CanManageModel))]
    private Task UnloadModelAsync() => ManageModelAsync(false);

    private async Task ManageModelAsync(bool load)
    {
        if (!CanManageModel || _llm is null || _selectedModel is not { } model) return;
        _modelBusy = true;
        _modelOperationStatus = load ? "Loading model�" : "Unloading model�";
        UpdateRuntimeState();
        try
        {
            if (load) await _llm.LoadAsync(model, _lifetime.Token);
            else await _llm.UnloadAsync(model, _lifetime.Token);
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

    private async Task<string> ReadReplyAsync(ConversationItem row, Conversation context,
        IStreamingChatResponseService streaming, string model, CancellationToken token)
    {
        var answer = new StringBuilder();
        var lastRender = Stopwatch.GetTimestamp();
        var finished = false;
        await foreach (var chunk in streaming.StreamAsync(context, model, token).WithCancellation(token))
        {
            if (answer.Length + chunk.Content.Length > 120_000)
                throw new LLMException(LLMErrorCode.InvalidResponse);
            answer.Append(chunk.Content);
            if (answer.Length > 0 && (row.StreamingPreview is null || chunk.Done ||
                Stopwatch.GetElapsedTime(lastRender) >= TimeSpan.FromMilliseconds(60)))
            {
                row.StreamingPreview = answer.ToString();
                if (ReferenceEquals(row, SelectedConversation)) OnPropertyChanged(nameof(StreamingPreview));
                lastRender = Stopwatch.GetTimestamp();
            }
            if (!chunk.Done) continue;
            finished = true;
            _logger.LogInformation(145,
                "Local inference metrics {PromptTokens} {GeneratedTokens} {LoadMs} {PromptMs} {GenerationMs} {DurationMs} {StateCode}",
                chunk.Metrics?.PromptTokens, chunk.Metrics?.GeneratedTokens,
                (long?)chunk.Metrics?.Load?.TotalMilliseconds, (long?)chunk.Metrics?.Prompt?.TotalMilliseconds,
                (long?)chunk.Metrics?.Generation?.TotalMilliseconds, (long?)chunk.Metrics?.Total?.TotalMilliseconds,
                chunk.FinishReason == "length" ? 1 : 0);
            break;
        }
        return finished && !string.IsNullOrWhiteSpace(answer.ToString()) ? answer.ToString() :
            throw new LLMException(LLMErrorCode.StreamInterrupted);
    }
}
