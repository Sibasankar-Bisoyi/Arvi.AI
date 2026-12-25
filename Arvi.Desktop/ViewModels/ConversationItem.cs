using System.Collections.ObjectModel;
using Arvi.Domain.Entities;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Arvi.Desktop.ViewModels;

public sealed class ConversationItem : ObservableObject
{
    private readonly ObservableCollection<ChatMessage> _messages;
    private string _title;

    public ConversationItem(Conversation conversation)
    {
        Id = conversation.Id;
        _title = conversation.Title;
        _messages = new ObservableCollection<ChatMessage>(conversation.Messages);
        Messages = new ReadOnlyObservableCollection<ChatMessage>(_messages);
    }

    public Guid Id { get; }
    public string Title => _title;
    public ReadOnlyObservableCollection<ChatMessage> Messages { get; }

    internal string Draft { get; set; } = "";
    internal string? Error { get; set; }
    internal CancellationTokenSource? Generation { get; set; }

    internal void Update(Conversation conversation)
    {
        SetProperty(ref _title, conversation.Title, nameof(Title));
        for (var index = _messages.Count; index < conversation.Messages.Length; index++)
            _messages.Add(conversation.Messages[index]);
    }
}
