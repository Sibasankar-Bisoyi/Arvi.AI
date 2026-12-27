using Arvi.Application.Services.Inference;
using Arvi.AI.Health;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Services;
using System.Diagnostics;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Desktop.Services;
using Arvi.Desktop.Controls;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace Arvi.Desktop.ViewModels;

public sealed partial class ChatViewModel : BaseViewModel, IDisposable
{
    private readonly IConversationStore _store;
    private readonly IChatResponseService _responses;
    private readonly IConversationRepository? _history;
    private readonly IMessageRepository? _messages;
    private readonly ChatPersistenceService? _persistence;
    private readonly IUserSettingsRepository? _preferencesStore;
    private const string SelectedKey = "chat.last-selection";
    private readonly int _pageSize;
    private int _historyOffset;
    private int _selectionRevision;
    private bool _restoring;
    private bool _creating;
    private bool _historyLoaded;
    private readonly SemaphoreSlim _selectionWrites = new(1);

    [ObservableProperty] private string? _historyStatus;
    private readonly IChatDialogs _dialogs;
    private readonly IChatClipboard _clipboard;
    private readonly ILogger<ChatViewModel> _logger;
    private readonly ISettingsService _settings;
    private readonly Dispatcher? _dispatcher;
    private ChatSettings _preferences;
    private readonly ObservableCollection<ConversationItem> _conversations;
    private string _unassignedDraft = "";
    private string? _unassignedError;
    private bool _disposed;
    private int _orbErrorRevision;
    private bool _orbError;
    [ObservableProperty] private AIOrbState _orbState;

    public ChatViewModel(IConversationStore store, IChatResponseService responses, IChatDialogs dialogs,
                         IChatClipboard clipboard, ILogger<ChatViewModel> logger, ISettingsService settings,
                         IConversationRepository? history = null, IMessageRepository? messages = null,
                         IUserSettingsRepository? preferencesStore = null, ChatPersistenceService? persistence = null, int pageSize = 50,
                         LLMHealthService? runtime = null, IInferenceScheduler? scheduler = null,
                         InferencePreferences? inferencePreferences = null,
                         Arvi.Application.Services.Voice.VoiceAssistantService? voiceAssistant = null,
                         Arvi.Application.Services.Voice.VoiceAssistantPreferenceStore? voicePreferences = null,
                         MicrophoneSettingsViewModel? microphoneSettings = null)
    {
        _store = store;
        _pageSize = Math.Clamp(pageSize, 1, 200);
        _history = history;
        _messages = messages;
        _persistence = persistence ?? (history is not null && messages is not null ? new ChatPersistenceService(history, messages) : null);
        _preferencesStore = preferencesStore;
        _responses = responses;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _logger = logger;
        _settings = settings;
        _dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        _runtime = runtime;
        _scheduler = scheduler;
        _inferencePreferences = inferencePreferences;
        _voiceAssistant = voiceAssistant;
        _voicePreferences = voicePreferences;
        _microphoneSettings = microphoneSettings;
        _preferencesReady = inferencePreferences is null;
        _selectedModel = runtime?.DefaultModel;
        if (runtime is not null)
        {
            runtime.Changed += RuntimeChanged;
            RuntimeChanged(runtime.Snapshot);
            runtime.Start();
        }
        _preferences = settings.Current.Settings.Chat;
        settings.SettingsChanged += SettingsChanged;
        _logger.LogInformation(144, "Chat service initialized");
        _conversations = new ObservableCollection<ConversationItem>(
            history is null ? store.GetConversations().Select(conversation => new ConversationItem(conversation)) : []);
        Conversations = new ReadOnlyObservableCollection<ConversationItem>(_conversations);
        if (_inferencePreferences is not null)
        {
            _inferencePreferences.DefaultChanged += ApplySavedDefault;
            _ = RestoreInferencePreferencesAsync();
        }
    }

    public ReadOnlyObservableCollection<ConversationItem> Conversations { get; }

    private ConversationItem? _selectedConversation;
    private bool _selecting;
    private bool _editingHistory;

    public bool CanNavigateConversations => !_disposed && !_selecting && !_editingHistory && !_creating &&
        (_history is null || (!_localBusy && !IsGenerating));

    public ConversationItem? SelectedConversation
    {
        get => _selectedConversation;
        set
        {
            if (ReferenceEquals(value, _selectedConversation)) return;
            if (_history is null) SetActiveConversation(value);
            else if (CanNavigateConversations) _ = SelectSavedConversationAsync(value);
        }
    }

    private void SetActiveConversation(ConversationItem? value)
    {
        if (!SetProperty(ref _selectedConversation, value, nameof(SelectedConversation))) return;
        OnPropertyChanged(nameof(Messages));
        OnPropertyChanged(nameof(ConversationTitle));
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(MessageInput));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(StreamingPreview));
        OnSelectedConversationChanged(value);
    }

    private async Task SelectSavedConversationAsync(ConversationItem? row)
    {
        _selecting = true;
        UpdateSendAvailability();
        try
        {
            if (row is { Loaded: false } && _messages is not null)
            {
                HistoryStatus = "Loading messages...";
                var page = await _messages.ListAsync(row.Id, null, _pageSize);
                if (_disposed || !_conversations.Contains(row)) return;
                row.Merge(page);
                row.HasOlder = page.Count == _pageSize;
                row.Loaded = true;
            }
            if (!_disposed) SetActiveConversation(row);
        }
        catch (Exception error) { if (!_disposed) ReportStorageFailure(error); }
        finally
        {
            _selecting = false;
            OnPropertyChanged(nameof(SelectedConversation));
            UpdateSendAvailability();
        }
    }

    public IReadOnlyList<ChatMessage> Messages => SelectedConversation?.Messages ?? (IReadOnlyList<ChatMessage>)[];
    public string ConversationTitle => SelectedConversation?.Title ?? Conversation.DefaultTitle;
    public bool HasMessages => Messages.Count > 0;
    public bool IsGenerating => SelectedConversation?.Generation is not null;
    public bool CanSend => !_disposed && !_creating && !_selecting && !_editingHistory && !IsGenerating && !_localBusy && !_modelBusy && _preferencesReady && SelectedModelAvailable && !string.IsNullOrWhiteSpace(MessageInput);
    public string? ErrorMessage => SelectedConversation is { } row ? row.Error : _unassignedError;
    public bool EnterToSend => _preferences.EnterToSend;
    public bool ShowTimestamps => _preferences.ShowTimestamps;
    public bool AutoScroll => _preferences.AutoScroll;
    public string KeyboardHint => EnterToSend ? "Enter to send · Shift+Enter for a new line" : "Ctrl+Enter to send · Enter for a new line";

    private void SettingsChanged(object? sender, EventArgs e)
    {
        if (_dispatcher is not null && !_dispatcher.CheckAccess())
            _dispatcher.InvokeAsync(RefreshChatPreferences);
        else
            RefreshChatPreferences();
    }

    private void RefreshChatPreferences()
    {
        if (_disposed || _preferences == _settings.Current.Settings.Chat)
            return;

        _preferences = _settings.Current.Settings.Chat;
        OnPropertyChanged(nameof(EnterToSend));
        OnPropertyChanged(nameof(ShowTimestamps));
        OnPropertyChanged(nameof(AutoScroll));
        OnPropertyChanged(nameof(KeyboardHint));
    }

    public string MessageInput
    {
        get => SelectedConversation?.Draft ?? _unassignedDraft;
        set
        {
            if (value == MessageInput)
                return;

            if (SelectedConversation is { } row)
                row.Draft = value;
            else
                _unassignedDraft = value;

            OnPropertyChanged();
            UpdateSendAvailability();
        }
    }

    private void OnSelectedConversationChanged(ConversationItem? value)
    {
        UpdateGenerationState();
        if (value is null || value.Loaded)
            HistoryStatus = null;
        if (_history is not null && !_restoring && value?.IsDraft != true)
            _ = LoadSelectionAsync(value, ++_selectionRevision);
    }

    public void EnsureHistory()
    {
        if (_history is not null && !_historyLoaded && RefreshHistoryCommand.CanExecute(null))
            RefreshHistoryCommand.Execute(null);
    }

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        if (_history is null || _disposed)
            return;
        HistoryStatus = "Loading conversations…";
        try
        {
            var page = await _history.ListAsync(0, _pageSize);
            if (_disposed)
                return;
            foreach (var snapshot in page)
                UpsertHistory(snapshot);
            _historyOffset = page.Count;
            if (!_historyLoaded && SelectedConversation is null && _preferencesStore is not null &&
                Guid.TryParse(await _preferencesStore.GetAsync(SelectedKey), out var id) &&
                await _history.GetAsync(id) is { IsArchived: false } selected && SelectedConversation is null && !_disposed)
            {
                _restoring = true;
                try { SetActiveConversation(UpsertHistory(selected)); }
                finally { _restoring = false; }
                await LoadSelectionAsync(SelectedConversation, ++_selectionRevision, persist: false);
            }
            _historyLoaded = true;
            HistoryStatus = null;
        }
        catch (Exception error) { ReportStorageFailure(error); }
    }

    [RelayCommand]
    private async Task LoadMoreHistoryAsync()
    {
        if (_history is null || RefreshHistoryCommand.IsRunning)
            return;
        try
        {
            var page = await _history.ListAsync(_historyOffset, _pageSize);
            if (_disposed)
                return;
            foreach (var row in page)
                UpsertHistory(row);
            _historyOffset += page.Count;
            HistoryStatus = page.Count == 0 ? "No more conversations." : null;
        }
        catch (Exception error) { ReportStorageFailure(error); }
    }

    [RelayCommand]
    private async Task LoadOlderMessagesAsync()
    {
        var row = SelectedConversation;
        if (_messages is null || row is null || !row.Loaded || !row.HasOlder)
            return;
        try
        {
            var page = await _messages.ListAsync(row.Id, row.Messages.FirstOrDefault()?.SequenceNumber, _pageSize);
            if (!_disposed && ReferenceEquals(row, SelectedConversation))
            {
                row.Merge(page);
                row.HasOlder = page.Count == _pageSize;
            }
        }
        catch (Exception error) { ReportStorageFailure(error); }
    }

    private async Task LoadSelectionAsync(ConversationItem? row, int revision, bool persist = true)
    {
        try
        {
            if (row is { Loaded: false })
                HistoryStatus = "Loading messages…";
            if (persist && _preferencesStore is not null)
            {
                await _selectionWrites.WaitAsync();
                try
                {
                    if (!_disposed && revision == _selectionRevision)
                        await _preferencesStore.UpsertAsync(new Dictionary<string, string> { [SelectedKey] = row?.Id.ToString() ?? "" });
                }
                finally { _selectionWrites.Release(); }
            }

            if (row is not null && !row.Loaded && _messages is not null)
            {
                var page = await _messages.ListAsync(row.Id, null, _pageSize);
                if (_disposed || revision != _selectionRevision || !ReferenceEquals(row, SelectedConversation))
                    return;
                row.Merge(page);
                row.Loaded = true;
                row.HasOlder = page.Count == _pageSize;
                HistoryStatus = null;
                OnPropertyChanged(nameof(HasMessages));
            }
        }
        catch (Exception error) { if (!_disposed && revision == _selectionRevision) ReportStorageFailure(error); }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateConversations))]
    private Task NewChatAsync()
    {
        if (!CanNavigateConversations) return Task.CompletedTask;
        if (_history is not null)
        {
            _unassignedDraft = "";
            _unassignedError = null;
            SetActiveConversation(null);
            OnPropertyChanged(nameof(MessageInput));
            OnPropertyChanged(nameof(ErrorMessage));
            UpdateSendAvailability();
        }
        else
        {
            try { CreateAndSelectConversation(); }
            catch (Exception error) { ReportStorageFailure(error); }
        }
        return Task.CompletedTask;
    }

    private ConversationItem CreateAndSelectConversation(bool preserveDraft = false)
    {
        _creating = true;
        UpdateSendAvailability();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var row = _history is null
                ? UpsertHistory(_store.CreateConversation())
                : new ConversationItem(new Conversation(Guid.NewGuid(), Conversation.DefaultTitle, now, now, false, [])) { IsDraft = true };
            row.Loaded = true;
            if (preserveDraft)
                row.Draft = _unassignedDraft;
            _unassignedDraft = "";
            _unassignedError = null;
            SetActiveConversation(row);
            return row;
        }
        finally
        {
            _creating = false;
            UpdateSendAvailability();
        }
    }

    private ConversationItem UpsertHistory(Conversation snapshot)
    {
        var row = _conversations.FirstOrDefault(item => item.Id == snapshot.Id);
        if (row is null)
        {
            row = new ConversationItem(snapshot);
            _conversations.Add(row);
        }
        ApplySnapshot(row, snapshot);
        return row;
    }

    private void ReportStorageFailure(Exception error)
    {
        _logger.LogWarning(143, error, "Chat storage operation failed");
        HistoryStatus = "Chat history could not be accessed. Check Diagnostics and retry.";
    }

    [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
    private async Task SendMessageAsync()
    {
        if (!CanSend)
            return;

        var content = MessageInput;
        var streaming = _responses as IStreamingChatResponseService;
        var model = _selectedModel;
        if (streaming is not null && content.Length > ChatResponseService.MaxPromptChars)
        {
            SetError(SelectedConversation, "Enter a prompt of up to 4,000 characters.");
            return;
        }

        var ownsUi = streaming is not null || _history is not null;
        if (ownsUi)
        {
            _localBusy = true;
            _modelOperationStatus = null;
            UpdateRuntimeState();
        }
        try { await SendToConversationAsync(content, streaming, model); }
        finally
        {
            if (ownsUi)
            {
                _activeConversation = null;
                _localBusy = false;
                UpdateRuntimeState();
                UpdateGenerationState();
            }
        }
    }

    private async Task SendToConversationAsync(string content, IStreamingChatResponseService? streaming, string? model,
        Action<string>? voicePreview = null, Action<bool>? voiceCompleted = null, CancellationToken voiceToken = default)
    {
        voiceToken.ThrowIfCancellationRequested();
        var creatingForSend = SelectedConversation is null;
        ConversationItem row;
        try
        {
            row = SelectedConversation ?? CreateAndSelectConversation(creatingForSend);
        }
        catch (Exception error) { ReportStorageFailure(error); return; }
        if (_disposed) return;
        using var generation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, voiceToken);
        var operation = Guid.NewGuid();
        var started = Stopwatch.GetTimestamp();
        row.PendingReply.Content = "";
        row.PendingReply.Status = "Preparing response...";
        row.Generation = generation;
        ClearOrbError();
        if (streaming is not null || _history is not null) _activeConversation = row;
        SetError(row, null);
        UpdateGenerationState();

        var persisting = false;
        try
        {
            if (_persistence is not null)
            {
                var turnCompleted = await RunPersistentTurnAsync(row, operation, content, model, generation.Token,
                    voicePreview: voicePreview);
                voiceCompleted?.Invoke(turnCompleted);
                return;
            }

            if (streaming is not null)
                await streaming.ValidateAsync(model!, generation.Token);
            persisting = true;
            var context = await AppendMessageAsync(row, MessageRole.User, content, generation.Token);
            if (context is null)
                return;

            if (row.Draft == content || _history is null)
            {
                row.Draft = "";
                if (ReferenceEquals(row, SelectedConversation))
                    OnPropertyChanged(nameof(MessageInput));
            }
            ApplySnapshot(row, context);
            _logger.LogDebug(140, "Response started {Operation}", operation);
            persisting = false;
            var response = streaming is null
                ? await _responses.GenerateResponseAsync(context, generation.Token)
                : await ReadReplyAsync(row, context, streaming, model!, generation.Token);
            generation.Token.ThrowIfCancellationRequested();
            persisting = true;

            if (ReferenceEquals(row.Generation, generation) && !generation.IsCancellationRequested &&
                await AppendMessageAsync(row, MessageRole.Assistant, response, generation.Token) is { } completed)
            {
                ApplySnapshot(row, completed);
                _logger.LogInformation(141, "Response complete {Operation} {DurationMs}", operation,
                    (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
        catch (OperationCanceledException) when (generation.IsCancellationRequested)
        {
            if (!persisting) await SaveInterruptedReplyAsync(row, cancelled: true);
            _logger.LogDebug(142, "Response cancelled {Operation} {StateCode}", operation, _disposed ? 1 : 0);
        }
        catch (Exception exception)
        {
            if (ReferenceEquals(row.Generation, generation))
            {
                if (persisting)
                {
                    ReportStorageFailure(exception);
                    SetError(row, "Chat history could not be saved. Check Diagnostics.");
                    ShowOrbError();
                }
                else
                {
                    await SaveInterruptedReplyAsync(row, cancelled: false);
                    _logger.LogWarning(143, "Chat response failed {Operation} {StateCode}", operation,
                        (int)((exception as LLMException)?.Code ?? Arvi.Application.Contracts.AI.LLMErrorCode.UnknownError));
                    SetError(row, exception is LLMException llmError ? llmError.Message :
                        "Arvi could not generate a response. You can send another message.");
                    ShowOrbError();
                }
            }
        }
        finally
        {
            if (ReferenceEquals(row.Generation, generation))
            {
                row.Generation = null;
                row.StreamingPreview = null;
                if (ReferenceEquals(row, SelectedConversation))
                    UpdateGenerationState();
            }
        }
    }

    private Task SaveInterruptedReplyAsync(ConversationItem row, bool cancelled)
    {
        if (!_disposed && _conversations.Contains(row) && !string.IsNullOrWhiteSpace(row.StreamingPreview))
            row.UnsavedReplies.Add(new ChatMessage(Guid.NewGuid(), row.Id, MessageRole.Assistant, row.StreamingPreview, DateTimeOffset.UtcNow)
            {
                Status = cancelled ? MessageStatus.Cancelled : MessageStatus.Failed
            });
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopResponse()
    {
        if (_voiceSubmitting) _voiceAssistant?.CancelInteraction();
        if (_activeConversation?.Generation is { } active)
        {
            if (active.IsCancellationRequested) return;
            _activeConversation.PendingReply.Status = "Stopping...";
            active.Cancel();
            UpdateGenerationState();
            return;
        }
        if (SelectedConversation is { } row)
        {
            CancelResponse(row);
            UpdateGenerationState();
        }
    }

    private bool CanEditConversation(ConversationItem? row) => CanNavigateConversations && row is { IsDraft: false };

    [RelayCommand(CanExecute = nameof(CanEditConversation))]
    private async Task RenameConversationAsync(ConversationItem? row)
    {
        if (!CanNavigateConversations || row is null || _dialogs.RequestTitle(row.Title) is not { } title)
            return;

        if (!Conversation.IsValidTitle(title))
        {
            SetError(row, "Enter a title between 1 and 100 characters.");
            return;
        }

        if (!CanNavigateConversations) return;
        _editingHistory = true;
        UpdateSendAvailability();
        try
        {
            var renamed = _history is null ? _store.RenameConversation(row.Id, title) : await _history.RenameAsync(row.Id, title);
            if (renamed is not null && _conversations.Contains(row))
            {
                SetError(row, null);
                ApplySnapshot(row, renamed);
            }
        }
        catch (Exception error) { ReportStorageFailure(error); }
        finally { _editingHistory = false; UpdateSendAvailability(); }
    }

    [RelayCommand(CanExecute = nameof(CanEditConversation))]
    private async Task DeleteConversationAsync(ConversationItem? row)
    {
        if (!CanNavigateConversations || row is null || !_dialogs.ConfirmDelete(row.Title))
            return;

        if (!CanNavigateConversations) return;
        _editingHistory = true;
        UpdateSendAvailability();
        try
        {
            CancelResponse(row);
            if (!(_history is null ? _store.DeleteConversation(row.Id) : await _history.DeleteAsync(row.Id)))
                return;

            var selected = ReferenceEquals(row, SelectedConversation);
            _conversations.Remove(row);
            if (_history is not null) _historyOffset = 0;
            if (selected)
            {
                SetActiveConversation(null);
                if (_conversations.FirstOrDefault() is { } next)
                {
                    if (_history is null) SetActiveConversation(next);
                    else await SelectSavedConversationAsync(next);
                }
            }
        }
        catch (Exception error) { ReportStorageFailure(error); }
        finally { _editingHistory = false; UpdateSendAvailability(); }
    }

    // A recycled WPF message container can briefly bind the streaming placeholder.
    private static bool CanCopyMessage(object? item) => item is ChatMessage;

    [RelayCommand(CanExecute = nameof(CanCopyMessage))]
    private void CopyMessage(object? item)
    {
        if (item is ChatMessage message)
            CopyText(message.Content);
    }

    [ObservableProperty] private string? _copyFeedback;

    [RelayCommand]
    private void CopyText(string? content)
    {
        if (string.IsNullOrEmpty(content)) return;
        CopyFeedback = _clipboard.TryCopy(content) ? "Copied to clipboard." : null;
        if (CopyFeedback is null)
            SetError(SelectedConversation, "The clipboard is busy. Try copying again.");
    }

    private void ApplySnapshot(ConversationItem row, Conversation conversation)
    {
        row.Update(conversation with { Messages = _history is null ? conversation.Messages : [] });
        MoveToHistoryPosition(row);

        if (ReferenceEquals(row, SelectedConversation))
        {
            OnPropertyChanged(nameof(ConversationTitle));
            OnPropertyChanged(nameof(HasMessages));
        }
    }

    private void MoveToHistoryPosition(ConversationItem row)
    {
        var oldIndex = _conversations.IndexOf(row);
        var newIndex = _conversations.Count(other => other.Id != row.Id &&
            (other.UpdatedAt > row.UpdatedAt || (other.UpdatedAt == row.UpdatedAt && other.Id.CompareTo(row.Id) > 0)));
        if (oldIndex >= 0 && oldIndex != newIndex)
            _conversations.Move(oldIndex, newIndex);
    }

    private Task<Conversation?> AppendMessageAsync(ConversationItem row, MessageRole role, string content, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_store.AddMessage(row.Id, role, content));
    }

    private static CancellationTokenSource? CancelResponse(ConversationItem row)
    {
        var generation = row.Generation;
        row.Generation = null;
        row.StreamingPreview = null;
        generation?.Cancel();
        return generation;
    }

    private void SetError(ConversationItem? row, string? error)
    {
        if (row is null)
            _unassignedError = error;
        else
            row.Error = error;

        if (ReferenceEquals(row, SelectedConversation))
            OnPropertyChanged(nameof(ErrorMessage));
    }

    private void UpdateGenerationState()
    {
        UpdateOrbState();
        OnPropertyChanged(nameof(IsGenerating));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(StreamingPreview));
        OnPropertyChanged(nameof(GenerationStatus));
        StopResponseCommand.NotifyCanExecuteChanged();
        UpdateSendAvailability();
    }

    private void UpdateOrbState()
    {
        if (!_disposed && ApplyVoiceOrb()) return;
        var row = _activeConversation ?? SelectedConversation;
        OrbState = _disposed ? AIOrbState.Idle :
            row?.Generation?.IsCancellationRequested == true ? AIOrbState.Stopping :
            _orbError ? AIOrbState.Error :
            row?.Generation is null ? AIOrbState.Idle :
            row.StreamingPreview is null ? AIOrbState.Thinking : AIOrbState.Generating;
    }

    private void ClearOrbError()
    {
        _orbErrorRevision++;
        _orbError = false;
    }

    private void ShowOrbError()
    {
        if (_disposed) return;
        _orbError = true;
        UpdateOrbState();
        _ = ResetOrbErrorAsync(++_orbErrorRevision, _lifetime.Token);
    }

    private async Task ResetOrbErrorAsync(int revision, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5), token);
            if (_disposed || revision != _orbErrorRevision) return;
            ClearOrbError();
            UpdateOrbState();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void UpdateSendAvailability()
    {
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanNavigateConversations));
        NewChatCommand.NotifyCanExecuteChanged();
        RenameConversationCommand.NotifyCanExecuteChanged();
        DeleteConversationCommand.NotifyCanExecuteChanged();
        SendMessageCommand.NotifyCanExecuteChanged();
        RegenerateCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _voiceAssistant?.RequestStop("Shutdown");
        _settings.SettingsChanged -= SettingsChanged;
        if (_runtime is not null) _runtime.Changed -= RuntimeChanged;
        if (_inferencePreferences is not null) _inferencePreferences.DefaultChanged -= ApplySavedDefault;
        _lifetime.Cancel();
        foreach (var row in _conversations)
            CancelResponse(row);
        _lifetime.Dispose();

        UpdateGenerationState();
    }
}
