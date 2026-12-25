using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using Arvi.Infrastructure.Chat;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests;

[TestClass]
public sealed class ConversationStoreTests
{
    [TestMethod]
    public void CreateConversation_ReturnsUniqueEmptyConversationsWithUtcTimestamps()
    {
        var clock = new TestClock();
        var store = new InMemoryConversationStore(clock);

        var first = store.CreateConversation();
        var second = store.CreateConversation();

        Assert.AreNotEqual(Guid.Empty, first.Id);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual(Conversation.DefaultTitle, first.Title);
        Assert.AreEqual(clock.GetUtcNow(), first.CreatedAt);
        Assert.AreEqual(first.CreatedAt, first.UpdatedAt);
        Assert.AreEqual(TimeSpan.Zero, first.CreatedAt.Offset);
        Assert.IsEmpty(first.Messages);
        Assert.AreEqual(2, store.GetConversations().Count);
    }

    [TestMethod]
    public void AddMessage_PreservesInputAndReturnsIndependentSnapshots()
    {
        var store = new InMemoryConversationStore();
        var first = store.CreateConversation();
        var second = store.CreateConversation();
        const string content = "  Héllo\r\n  👋  ";

        var updated = store.AddMessage(first.Id, MessageRole.User, content)!;
        var replied = store.AddMessage(first.Id, MessageRole.Assistant, "Simulated answer")!;

        Assert.IsEmpty(first.Messages);
        Assert.IsEmpty(store.GetConversation(second.Id)!.Messages);
        Assert.AreEqual(1, updated.Messages.Length);
        Assert.AreEqual(first.Id, replied.Messages[0].ConversationId);
        Assert.AreEqual(content, replied.Messages[0].Content);
        Assert.AreNotEqual(replied.Messages[0].Id, replied.Messages[1].Id);
        Assert.AreEqual(MessageRole.Assistant, replied.Messages[1].Role);
        Assert.AreEqual("Héllo 👋", replied.Title);
    }

    [TestMethod]
    public void FirstUserMessage_TruncatesWithoutSplittingUnicodeAndKeepsTitleOnLaterMessages()
    {
        var store = new InMemoryConversationStore();
        var conversation = store.CreateConversation();
        var initial = new string('a', 38) + "👩🏽‍💻" + "bc";
        var updated = store.AddMessage(conversation.Id, MessageRole.User, initial)!;

        Assert.AreEqual(new string('a', 38) + "👩🏽‍💻…", updated.Title);
        Assert.AreEqual(updated.Title,
                        store.AddMessage(conversation.Id, MessageRole.User, "Second message")!.Title);
    }

    [TestMethod]
    public void Rename_TrimsTitleRejectsInvalidInputAndPreservesManualTitleOnFirstMessage()
    {
        var store = new InMemoryConversationStore();
        var conversation = store.CreateConversation();

        Assert.ThrowsException<ArgumentException>(() => store.RenameConversation(conversation.Id, "  \t "));
        Assert.ThrowsException<ArgumentException>(() => store.RenameConversation(conversation.Id, new string('x', 101)));
        var renamed = store.RenameConversation(conversation.Id, "  Manual title  ")!;
        var updated = store.AddMessage(conversation.Id, MessageRole.User, "First message")!;

        Assert.IsTrue(renamed.IsTitleManuallySet);
        Assert.AreEqual("Manual title", updated.Title);
        Assert.AreEqual(1, updated.Messages.Length);
    }

    [TestMethod]
    public void History_OrdersByLatestUpdateAndDeleteRemovesConversationAndItsMessages()
    {
        var clock = new TestClock();
        var store = new InMemoryConversationStore(clock);
        var first = store.CreateConversation();
        clock.Advance();
        var second = store.CreateConversation();
        Assert.AreEqual(second.Id, store.GetConversations()[0].Id);

        clock.Advance();
        store.AddMessage(first.Id, MessageRole.User, "First message");
        Assert.AreEqual(first.Id, store.GetConversations()[0].Id);
        clock.Advance();
        store.RenameConversation(second.Id, "Updated title");
        Assert.AreEqual(second.Id, store.GetConversations()[0].Id);
        Assert.AreEqual(clock.GetUtcNow(), store.GetConversations()[0].UpdatedAt);

        Assert.IsTrue(store.DeleteConversation(first.Id));
        Assert.IsFalse(store.DeleteConversation(first.Id));
        Assert.IsNull(store.GetConversation(first.Id));
        Assert.IsNull(store.AddMessage(first.Id, MessageRole.Assistant, "Late reply"));
        Assert.AreEqual(1, store.GetConversations().Count);
    }

    [TestMethod]
    public void History_UsesMutationOrderWhenTimestampsAreIdentical()
    {
        var store = new InMemoryConversationStore(new TestClock());
        var first = store.CreateConversation();
        var second = store.CreateConversation();
        Assert.AreEqual(second.Id, store.GetConversations()[0].Id);

        store.RenameConversation(first.Id, "Latest change");
        Assert.AreEqual(first.Id, store.GetConversations()[0].Id);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance() => _now = _now.AddSeconds(1);
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
