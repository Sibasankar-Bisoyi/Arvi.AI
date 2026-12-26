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
        UpdatedAt = conversation.UpdatedAt;
        _title = conversation.Title;
        _messages = new ObservableCollection<ChatMessage>(conversation.Messages);
        Messages = new ReadOnlyObservableCollection<ChatMessage>(_messages);
    }

    public Guid Id { get; }
    public string Title => _title;
    public ReadOnlyObservableCollection<ChatMessage> Messages { get; }

    internal DateTimeOffset UpdatedAt { get; private set; }
    internal bool IsDraft { get; set; }
    internal bool Loaded { get; set; }
    internal bool HasOlder { get; set; }

    internal void Merge(IEnumerable<ChatMessage> messages)
    {
        var known = _messages.Select(message => message.Id).ToHashSet();
        foreach (var message in messages.Where(message => known.Add(message.Id)).OrderBy(message => message.SequenceNumber))
        {
            var index = 0;
            while (index < _messages.Count && _messages[index].SequenceNumber <= message.SequenceNumber)
                index++;

            _messages.Insert(index, message);
        }
    }

    public ObservableCollection<ChatMessage> UnsavedReplies { get; } = [];
    public StreamingReply PendingReply { get; } = new();
    internal string? StreamingPreview { get; set; }
    internal string Draft { get; set; } = "";
    internal string? Error { get; set; }
    internal CancellationTokenSource? Generation { get; set; }

    internal void ReplaceReply(ChatMessage replacement)
    {
        for (var index = 0; index < _messages.Count; index++)
        {
            if (_messages[index].Id != replacement.Id) continue;
            _messages[index] = replacement;
            return;
        }
    }

    internal void Touch(DateTimeOffset timestamp) => UpdatedAt = timestamp > UpdatedAt ? timestamp : UpdatedAt;

    internal void Update(Conversation conversation)
    {
        UpdatedAt = conversation.UpdatedAt;
        SetProperty(ref _title, conversation.Title, nameof(Title));
        for (var index = _messages.Count; index < conversation.Messages.Length; index++)
            _messages.Add(conversation.Messages[index]);
    }
}
