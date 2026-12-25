using System.Diagnostics;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Desktop.Services;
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

    public ChatViewModel(IConversationStore store, IChatResponseService responses, IChatDialogs dialogs,
                         IChatClipboard clipboard, ILogger<ChatViewModel> logger, ISettingsService settings)
    {
        _store = store;
        _responses = responses;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _logger = logger;
        _settings = settings;
        _dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        _preferences = settings.Current.Settings.Chat;
        settings.SettingsChanged += SettingsChanged;
        _logger.LogInformation(144, "Chat service initialized");
        _conversations = new ObservableCollection<ConversationItem>(
            store.GetConversations().Select(conversation => new ConversationItem(conversation)));
        Conversations = new ReadOnlyObservableCollection<ConversationItem>(_conversations);
    }

    public ReadOnlyObservableCollection<ConversationItem> Conversations { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Messages), nameof(ConversationTitle), nameof(HasMessages),
                              nameof(MessageInput), nameof(ErrorMessage))]
    private ConversationItem? _selectedConversation;

    public IReadOnlyList<ChatMessage> Messages => SelectedConversation?.Messages ?? (IReadOnlyList<ChatMessage>)[];
    public string ConversationTitle => SelectedConversation?.Title ?? Conversation.DefaultTitle;
    public bool HasMessages => Messages.Count > 0;
    public bool IsGenerating => SelectedConversation?.Generation is not null;
    public bool CanSend => !_disposed && !IsGenerating && !string.IsNullOrWhiteSpace(MessageInput);
    public string? ErrorMessage => SelectedConversation is { } row ? row.Error : _unassignedError;
    public string RuntimeStatus => "AI runtime not configured • Simulation mode";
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

    partial void OnSelectedConversationChanged(ConversationItem? value) => UpdateGenerationState();

    [RelayCommand]
    private void NewChat() => CreateAndSelectConversation();

    private ConversationItem CreateAndSelectConversation()
    {
        var conversation = _store.CreateConversation();
        var row = new ConversationItem(conversation);
        _unassignedDraft = "";
        _unassignedError = null;
        _conversations.Insert(GetHistoryIndex(row.Id), row);
        SelectedConversation = row;
        return row;
    }

    [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
    private async Task SendMessageAsync()
    {
        if (!CanSend)
            return;

        var content = MessageInput;
        var row = SelectedConversation ?? CreateAndSelectConversation();
        using var generation = new CancellationTokenSource();
        var operation = Guid.NewGuid();
        var started = Stopwatch.GetTimestamp();
        row.Generation = generation;
        SetError(row, null);
        MessageInput = "";
        UpdateGenerationState();

        try
        {
            var context = _store.AddMessage(row.Id, MessageRole.User, content);
            if (context is null)
                return;

            ApplySnapshot(row, context);
            _logger.LogDebug(140, "Response started {Operation}", operation);
            var response = await _responses.GenerateResponseAsync(context, generation.Token);

            if (ReferenceEquals(row.Generation, generation) && !generation.IsCancellationRequested &&
                _store.AddMessage(row.Id, MessageRole.Assistant, response) is { } completed)
            {
                ApplySnapshot(row, completed);
                _logger.LogInformation(141, "Response complete {Operation} {DurationMs}", operation,
                    (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
        catch (OperationCanceledException) when (generation.IsCancellationRequested)
        {
            _logger.LogDebug(142, "Response cancelled {Operation}", operation);
        }
        catch (Exception exception)
        {
            if (ReferenceEquals(row.Generation, generation))
            {
                _logger.LogWarning(143, exception, "Chat response failed {Operation}", operation);
                SetError(row, "Arvi couldn’t generate a response. You can send another message.");
            }
        }
        finally
        {
            if (ReferenceEquals(row.Generation, generation))
            {
                row.Generation = null;
                if (ReferenceEquals(row, SelectedConversation))
                    UpdateGenerationState();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsGenerating))]
    private void StopResponse()
    {
        if (SelectedConversation is { } row)
        {
            CancelResponse(row);
            UpdateGenerationState();
        }
    }

    [RelayCommand]
    private void RenameConversation(ConversationItem? row)
    {
        if (row is null || _dialogs.RequestTitle(row.Title) is not { } title)
            return;

        if (!Conversation.IsValidTitle(title))
        {
            SetError(row, "Enter a title between 1 and 100 characters.");
            return;
        }

        if (_store.RenameConversation(row.Id, title) is { } renamed)
        {
            SetError(row, null);
            ApplySnapshot(row, renamed);
        }
    }

    [RelayCommand]
    private void DeleteConversation(ConversationItem? row)
    {
        if (row is null || !_dialogs.ConfirmDelete(row.Title) || !_store.DeleteConversation(row.Id))
            return;

        CancelResponse(row);
        if (ReferenceEquals(row, SelectedConversation))
            SelectedConversation = _conversations.FirstOrDefault(item => !ReferenceEquals(item, row));

        _conversations.Remove(row);
    }

    [RelayCommand]
    private void CopyMessage(ChatMessage? message)
    {
        if (message is not null && !_clipboard.TryCopy(message.Content))
            SetError(SelectedConversation, "The clipboard is busy. Try copying again.");
    }

    private void ApplySnapshot(ConversationItem row, Conversation conversation)
    {
        row.Update(conversation);
        var oldIndex = _conversations.IndexOf(row);
        var newIndex = GetHistoryIndex(row.Id);
        if (oldIndex != newIndex)
            _conversations.Move(oldIndex, newIndex);

        if (ReferenceEquals(row, SelectedConversation))
        {
            OnPropertyChanged(nameof(ConversationTitle));
            OnPropertyChanged(nameof(HasMessages));
        }
    }

    private int GetHistoryIndex(Guid id) =>
        _store.GetConversations().TakeWhile(conversation => conversation.Id != id).Count();

    private static CancellationTokenSource? CancelResponse(ConversationItem row)
    {
        var generation = row.Generation;
        row.Generation = null;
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
        OnPropertyChanged(nameof(IsGenerating));
        StopResponseCommand.NotifyCanExecuteChanged();
        UpdateSendAvailability();
    }

    private void UpdateSendAvailability()
    {
        OnPropertyChanged(nameof(CanSend));
        SendMessageCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _settings.SettingsChanged -= SettingsChanged;
        foreach (var row in _conversations)
            CancelResponse(row)?.Dispose();

        UpdateGenerationState();
    }
}
