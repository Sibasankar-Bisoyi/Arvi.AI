using System.Runtime.CompilerServices;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Chat.Tests.Settings;
using Arvi.Desktop.Services;
using Arvi.Desktop.ViewModels;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using Arvi.Infrastructure.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests;

[TestClass]
public sealed class ChatViewModelTests
{
    [TestMethod]
    public async Task Send_DisablesWhitespaceAndAutomaticallyCreatesConversationForValidInput()
    {
        using var chat = new ChatFixture();
        chat.ViewModel.MessageInput = " \r\n\t ";
        Assert.IsFalse(chat.ViewModel.SendMessageCommand.CanExecute(null));
        await chat.ViewModel.SendMessageCommand.ExecuteAsync(null);
        Assert.IsEmpty(chat.ViewModel.Conversations);

        chat.ViewModel.MessageInput = "Hello";
        var sending = chat.ViewModel.SendMessageCommand.ExecuteAsync(null);
        Assert.AreEqual("Hello", chat.ViewModel.ConversationTitle);
        Assert.AreEqual("Hello", chat.ViewModel.Messages.Single().Content);
        Assert.AreEqual("", chat.ViewModel.MessageInput);
        Assert.IsTrue(chat.ViewModel.IsGenerating);
        chat.ViewModel.MessageInput = "Another draft";
        Assert.IsFalse(chat.ViewModel.SendMessageCommand.CanExecute(null));

        chat.Responses.Requests.Single().Complete();
        await sending;
        Assert.IsTrue(chat.ViewModel.SendMessageCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task SwitchingDuringGeneration_KeepsResponsesAndDraftsWithTheirOrigin()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;

        view.NewChatCommand.Execute(null);
        var first = view.SelectedConversation!;
        view.MessageInput = "First message";
        var firstSend = view.SendMessageCommand.ExecuteAsync(null);
        view.MessageInput = "First draft";

        view.NewChatCommand.Execute(null);
        var second = view.SelectedConversation!;
        Assert.AreEqual("", view.MessageInput);
        Assert.IsFalse(view.IsGenerating);
        view.MessageInput = "Second message";
        var secondSend = view.SendMessageCommand.ExecuteAsync(null);
        view.MessageInput = "Second draft";

        chat.Responses.Requests[0].Complete("First reply");
        await firstSend;
        Assert.AreSame(second, view.SelectedConversation);
        Assert.AreEqual("Second message", view.Messages.Single().Content);
        Assert.IsTrue(view.IsGenerating);

        view.SelectedConversation = first;
        Assert.AreEqual("First draft", view.MessageInput);
        Assert.AreEqual("First reply", view.Messages[1].Content);
        Assert.IsFalse(view.IsGenerating);

        chat.Responses.Requests[1].Complete("Second reply");
        await secondSend;
        view.SelectedConversation = second;
        Assert.AreEqual("Second draft", view.MessageInput);
        Assert.AreEqual("Second reply", view.Messages[1].Content);
        Assert.IsFalse(view.IsGenerating);
    }

    [TestMethod]
    public async Task DeletingGeneratingConversation_CancelsItAndCannotRestoreDeletedMessages()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;
        view.NewChatCommand.Execute(null);
        var remaining = view.SelectedConversation;

        view.NewChatCommand.Execute(null);
        var deleted = view.SelectedConversation!;
        view.MessageInput = "Delete this";
        var sending = view.SendMessageCommand.ExecuteAsync(null);
        var request = chat.Responses.Requests.Single();

        view.DeleteConversationCommand.Execute(deleted);
        Assert.IsFalse(request.Token.IsCancellationRequested);
        chat.Dialogs.DeleteConfirmed = true;
        view.DeleteConversationCommand.Execute(deleted);
        Assert.IsTrue(request.Token.IsCancellationRequested);
        Assert.AreSame(remaining, view.SelectedConversation);

        request.Complete("Uncooperative response after deletion");
        await sending;
        Assert.IsNull(chat.Store.GetConversation(deleted.Id));
        Assert.AreEqual(1, view.Conversations.Count);
        Assert.IsEmpty(view.Messages);
    }

    [TestMethod]
    public async Task Stop_AllowsRetryAndDropsLateCompletionWithoutClearingNewGeneration()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;
        view.MessageInput = "First message";
        var firstSend = view.SendMessageCommand.ExecuteAsync(null);

        view.StopResponseCommand.Execute(null);
        Assert.IsTrue(chat.Responses.Requests[0].Token.IsCancellationRequested);
        Assert.IsFalse(view.IsGenerating);
        Assert.IsNull(view.ErrorMessage);

        view.MessageInput = "Retry";
        var retry = view.SendMessageCommand.ExecuteAsync(null);
        chat.Responses.Requests[0].Complete("Stale answer");
        await firstSend;
        Assert.IsTrue(view.IsGenerating);
        Assert.AreEqual(2, view.Messages.Count);

        chat.Responses.Requests[1].Complete("New answer");
        await retry;
        Assert.IsFalse(view.IsGenerating);
        Assert.AreEqual("New answer", view.Messages[2].Content);
        Assert.AreEqual(MessageRole.Assistant, view.Messages[2].Role);
    }

    [TestMethod]
    public async Task RecoveryAndCopy_PreserveOriginalMessageWhenResponseFails()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;
        view.MessageInput = "Keep\nmy draft 👋";
        var sending = view.SendMessageCommand.ExecuteAsync(null);
        chat.Responses.Requests.Single().Fail();
        await sending;

        Assert.IsFalse(view.IsGenerating);
        Assert.IsNotNull(view.ErrorMessage);
        view.CopyMessageCommand.Execute(view.Messages.Single());
        Assert.AreEqual("Keep\nmy draft 👋", chat.Clipboard.Text);
    }

    [TestMethod]
    public async Task SavedPreferencesUpdateTheLiveChatWithoutChangingMessagesDraftOrGeneration()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;
        view.MessageInput = "First message";
        var sending = view.SendMessageCommand.ExecuteAsync(null);
        view.MessageInput = "Draft";
        var row = view.SelectedConversation;
        var changed = chat.Settings.Current.Settings with { Chat = new ChatSettings(false, true, false) };
        Assert.IsTrue(view.EnterToSend);
        Assert.IsFalse(view.ShowTimestamps);
        Assert.IsTrue(view.AutoScroll);

        await chat.Settings.SaveAsync(changed);

        Assert.IsFalse(view.EnterToSend);
        Assert.IsTrue(view.ShowTimestamps);
        Assert.IsFalse(view.AutoScroll);
        StringAssert.Contains(view.KeyboardHint, "Ctrl+Enter");
        Assert.AreSame(row, view.SelectedConversation);
        Assert.AreEqual("Draft", view.MessageInput);
        Assert.IsTrue(view.IsGenerating);
        chat.Responses.Requests.Single().Complete("Still generating");
        await sending;
        Assert.AreEqual(2, view.Messages.Count);
    }

    [TestMethod]
    public async Task Shutdown_CancelsEveryPendingConversation()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;
        view.MessageInput = "First";
        var first = view.SendMessageCommand.ExecuteAsync(null);
        view.NewChatCommand.Execute(null);
        view.MessageInput = "Second";
        var second = view.SendMessageCommand.ExecuteAsync(null);

        view.Dispose();

        foreach (var request in chat.Responses.Requests)
        {
            Assert.IsTrue(request.Token.IsCancellationRequested);
            request.Complete();
        }

        await Task.WhenAll(first, second);
        Assert.IsTrue(view.Conversations.All(row => row.Messages.Count == 1));
        Assert.IsFalse(view.CanSend);
    }

    [TestMethod]
    public void Rename_CancelAndInvalidTitlePreserveOldTitle()
    {
        using var chat = new ChatFixture();
        var view = chat.ViewModel;
        view.NewChatCommand.Execute(null);
        var row = view.SelectedConversation!;
        view.RenameConversationCommand.Execute(row);
        Assert.AreEqual(Conversation.DefaultTitle, row.Title);

        chat.Dialogs.EnteredTitle = " ";
        view.RenameConversationCommand.Execute(row);
        Assert.AreEqual(Conversation.DefaultTitle, row.Title);
        Assert.IsNotNull(view.ErrorMessage);

        chat.Dialogs.EnteredTitle = "Renamed";
        view.RenameConversationCommand.Execute(row);
        Assert.AreEqual("Renamed", view.ConversationTitle);
        Assert.IsNull(view.ErrorMessage);
    }

    [TestMethod]
    public async Task LocalStreamKeepsSingleActiveRequestAndPersistsOnlyItsOrigin()
    {
        var stream = new ControlledStream();
        using var chat = new ChatFixture(stream);
        var view = chat.ViewModel;
        view.MessageInput = "Original";
        var send = view.SendMessageCommand.ExecuteAsync(null);
        var origin = view.SelectedConversation!;
        Assert.AreEqual("Partial", view.StreamingPreview);
        Assert.AreEqual("Partial", origin.PendingReply.Content);
        Assert.AreEqual(1, chat.Store.GetConversation(origin.Id)!.Messages.Length);

        await view.NewChatCommand.ExecuteAsync(null);
        view.MessageInput = "Other draft";
        Assert.IsNull(view.StreamingPreview);
        Assert.IsFalse(view.CanSend);
        await view.SendMessageCommand.ExecuteAsync(null);
        Assert.AreEqual(1, stream.Requests);
        Assert.IsEmpty(view.Messages);

        stream.Complete();
        await send;
        Assert.IsEmpty(view.Messages);
        Assert.AreEqual("Partial answer", chat.Store.GetConversation(origin.Id)!.Messages[1].Content);
        Assert.IsTrue(view.CanSend);
    }

    [TestMethod]
    public async Task CancellingLocalStreamPreservesPartialTextAndAllowsAnotherSend()
    {
        var stream = new ControlledStream();
        using var chat = new ChatFixture(stream);
        var view = chat.ViewModel;
        view.MessageInput = "Original";
        var send = view.SendMessageCommand.ExecuteAsync(null);
        view.StopResponseCommand.Execute(null);
        await send;
        Assert.IsNull(view.StreamingPreview);
        Assert.AreEqual(1, view.Messages.Count);
        var partial = view.SelectedConversation!.UnsavedReplies.Single();
        Assert.AreEqual(MessageStatus.Cancelled, partial.Status);
        view.CopyMessageCommand.Execute(partial);
        Assert.AreEqual("Partial", chat.Clipboard.Text);
        view.MessageInput = "Retry";
        var retry = view.SendMessageCommand.ExecuteAsync(null);
        stream.Complete();
        await retry;
        Assert.AreEqual(3, view.Messages.Count);
        Assert.AreEqual("Partial answer", view.Messages[2].Content);
    }

    private sealed class ControlledStream : IStreamingChatResponseService
    {
        private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests { get; private set; }
        public Task ValidateAsync(string model, CancellationToken token) => Task.CompletedTask;
        public Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken cancellationToken) =>
            throw new AssertFailedException("Streaming must use the stream service.");
        public async IAsyncEnumerable<LLMStreamChunk> StreamAsync(Conversation conversation, string model,
            [EnumeratorCancellation] CancellationToken token)
        {
            Requests++;
            yield return new("Partial", "Hidden reasoning", false, null, null);
            await _finish.Task.WaitAsync(token);
            yield return new(" answer", null, true, null, "stop");
        }
        public void Complete() => _finish.TrySetResult();
    }

    private sealed class ChatFixture : IDisposable
    {
        public InMemoryConversationStore Store { get; } = new();
        public ControlledResponses Responses { get; } = new();
        public TestDialogs Dialogs { get; } = new();
        public TestClipboard Clipboard { get; } = new();
        public TestSettingsService Settings { get; } = new();
        public ChatViewModel ViewModel { get; }

        public ChatFixture(IChatResponseService? responses = null) =>
            ViewModel = new ChatViewModel(Store, responses ?? Responses, Dialogs, Clipboard,
                                          NullLogger<ChatViewModel>.Instance, Settings);

        public void Dispose() => ViewModel.Dispose();
    }

    private sealed class TestDialogs : IChatDialogs
    {
        public bool DeleteConfirmed { get; set; }
        public string? EnteredTitle { get; set; }
        public bool ConfirmDelete(string title) => DeleteConfirmed;
        public string? RequestTitle(string currentTitle) => EnteredTitle;
    }

    private sealed class TestClipboard : IChatClipboard
    {
        public string? Text { get; private set; }
        public bool TryCopy(string content)
        {
            Text = content;
            return true;
        }
    }

    private sealed class ControlledResponses : IChatResponseService
    {
        public List<Request> Requests { get; } = new();

        public Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken cancellationToken)
        {
            var request = new Request(cancellationToken);
            Requests.Add(request);
            return request.Result;
        }
    }

    private sealed class Request(CancellationToken token)
    {
        private readonly TaskCompletionSource<string> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; } = token;
        public Task<string> Result => _completion.Task;
        public void Complete(string text = "Simulated reply") => _completion.SetResult(text);
        public void Fail() => _completion.SetException(new InvalidOperationException("Simulated failure"));
    }
}
