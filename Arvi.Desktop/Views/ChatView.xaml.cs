using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Data;
using Arvi.Desktop.ViewModels;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Desktop.Views;

public partial class ChatView : UserControl
{
    private ChatViewModel? _viewModel;
    private INotifyCollectionChanged? _messages;
    private readonly DispatcherTimer _voiceMeter = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };

    public ChatView()
    {
        InitializeComponent();
        _voiceMeter.Tick += (_, _) => _viewModel?.RefreshVoiceDiagnostics();
        Loaded += (_, _) => Observe(DataContext as ChatViewModel);
        Unloaded += (_, _) => Observe(null);
        DataContextChanged += (_, e) =>
        {
            if (IsLoaded)
                Observe(e.NewValue as ChatViewModel);
        };
    }

    private void Observe(ChatViewModel? viewModel)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= ConversationChanged;

        _viewModel = viewModel;
        _viewModel?.EnsureHistory();
        if (_viewModel?.LoadVoiceAssistantCommand.CanExecute(null) == true)
            _viewModel.LoadVoiceAssistantCommand.Execute(null);
        if (_viewModel is not null)
            _viewModel.PropertyChanged += ConversationChanged;

        ObserveMessages();
        UpdateVoiceMeter();
    }

    private void VoiceDiagnosticsVisibilityChanged(object sender, RoutedEventArgs e) => UpdateVoiceMeter();

    private void UpdateVoiceMeter()
    {
        if (_viewModel is not null && VoiceDiagnostics.IsExpanded)
        {
            _viewModel.RefreshVoiceDiagnostics();
            _voiceMeter.Start();
        }
        else _voiceMeter.Stop();
    }

    private void ConversationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.SelectedConversation))
            ObserveMessages();
        else if (e.PropertyName is nameof(ChatViewModel.IsGenerating) or nameof(ChatViewModel.GenerationStatus) or nameof(ChatViewModel.StreamingPreview))
        {
            UpdatePlaceholder();
            if (_viewModel?.AutoScroll == true && MessageScroll is { } scroll && scroll.ScrollableHeight - scroll.VerticalOffset <= 48)
                ScrollToLatest();
        }
    }

    private void ObserveMessages()
    {
        if (_messages is not null)
            _messages.CollectionChanged -= MessageAdded;

        _messages = _viewModel?.SelectedConversation?.Messages;
        _transcript = new CompositeCollection();
        if (_messages is System.Collections.IEnumerable messages)
            _transcript.Add(new CollectionContainer { Collection = messages });
        if (_viewModel?.SelectedConversation is { } row)
            _transcript.Add(new CollectionContainer { Collection = row.UnsavedReplies });
        MessageList.ItemsSource = _transcript;
        UpdatePlaceholder();
        if (_messages is not null)
        {
            _messages.CollectionChanged += MessageAdded;
            ScrollToLatest();
        }
    }

    private CompositeCollection? _transcript;

    private void UpdatePlaceholder()
    {
        if (_transcript is null || _viewModel?.SelectedConversation is not { } row) return;
        if (_viewModel.IsGenerating && !_transcript.Contains(row.PendingReply))
            _transcript.Add(row.PendingReply);
        else if (!_viewModel.IsGenerating)
            _transcript.Remove(row.PendingReply);
    }

    private ScrollViewer? MessageScroll => MessageList.Template.FindName("MessageScroll", MessageList) as ScrollViewer;

    private void MessageAdded(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel is { AutoScroll: true } && e.NewStartingIndex == _viewModel.Messages.Count - 1 &&
            e.NewItems?[0] is ChatMessage message &&
            (message.Role == MessageRole.User || MessageScroll is { } scroll && scroll.ScrollableHeight - scroll.VerticalOffset <= 48))
        {
            ScrollToLatest();
        }
    }

    private void ScrollToLatest()
    {
        var conversation = _messages;
        Dispatcher.InvokeAsync(() =>
        {
            if (IsLoaded && ReferenceEquals(_messages, conversation))
            {
                MessageList.ApplyTemplate();
                MessageScroll?.ScrollToEnd();
            }
        }, DispatcherPriority.Loaded);
    }
}
