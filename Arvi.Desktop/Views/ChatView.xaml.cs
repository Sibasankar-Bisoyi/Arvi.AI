using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Arvi.Desktop.ViewModels;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;

namespace Arvi.Desktop.Views;

public partial class ChatView : UserControl
{
    private ChatViewModel? _viewModel;
    private INotifyCollectionChanged? _messages;

    public ChatView()
    {
        InitializeComponent();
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
        if (_viewModel is not null)
            _viewModel.PropertyChanged += ConversationChanged;

        ObserveMessages();
    }

    private void ConversationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.SelectedConversation))
            ObserveMessages();
    }

    private void ObserveMessages()
    {
        if (_messages is not null)
            _messages.CollectionChanged -= MessageAdded;

        _messages = _viewModel?.SelectedConversation?.Messages;
        if (_messages is not null)
        {
            _messages.CollectionChanged += MessageAdded;
            ScrollToLatest();
        }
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
