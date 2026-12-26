using System.Collections.Immutable;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Services.Context;
using Arvi.Application.Services.Prompts;
using Arvi.Domain.Entities;
using Arvi.Domain.Enums;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.AI.Tests;

[TestClass]
public sealed class ContextManagerTests
{
    private readonly ContextManager _manager = new(new Utf8TokenEstimator());
    private static readonly Guid Id = Guid.NewGuid();
    private static ChatMessage Msg(MessageRole role, string content, MessageStatus status = MessageStatus.Completed) =>
        new(Guid.NewGuid(), Id, role, content, DateTimeOffset.UtcNow) { Status = status };
    private static Conversation History(params ChatMessage[] messages) =>
        new(Id, "Context test", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, messages.ToImmutableArray());

    [TestMethod]
    public void RecentCompleteTurnsKeepOrderAndCurrentUserAppearsOnce()
    {
        var current = Msg(MessageRole.User, "now");
        var history = History(Msg(MessageRole.User, new string('x', 300)), Msg(MessageRole.Assistant, "old"),
            Msg(MessageRole.User, "failed"), Msg(MessageRole.Assistant, "discard", MessageStatus.Failed),
            Msg(MessageRole.User, "recent"), Msg(MessageRole.Assistant, "answer"), current);
        var result = _manager.Build(history, "system", new(ContextLength: 512, MaxOutputTokens: 128));
        CollectionAssert.AreEqual(new[] { "system", "failed", "recent", "answer", "now" },
            result.Messages.Select(message => message.Content).ToArray());
        Assert.AreEqual(7, history.Messages.Length);
        Assert.AreEqual(1, result.Budget.IncludedTurns);
    }

    [TestMethod]
    public void RequestUsesOneSystemRoleAndKeepsRepeatedTextFromDistinctTurns()
    {
        var current = Msg(MessageRole.User, "same question");
        var history = History(Msg(MessageRole.System, "persisted instructions"), Msg(MessageRole.User, current.Content),
            Msg(MessageRole.Assistant, "earlier answer"), current);
        var prompt = BuiltInPrompts.ResolveInstructions(BuiltInPrompts.Default);
        StringAssert.Contains(prompt.Content, "privacy-focused");
        var request = _manager.Build(history, prompt.Content, new());
        CollectionAssert.AreEqual(new[] { new LLMMessage(LLMRole.System, prompt.Content), new(LLMRole.User, current.Content),
            new(LLMRole.Assistant, "earlier answer"), new(LLMRole.User, current.Content) }, request.Messages.ToArray());
        var edited = BuiltInPrompts.Default with { Content = "Custom instructions" };
        Assert.AreEqual(edited, BuiltInPrompts.ResolveInstructions(edited));
    }

    [TestMethod]
    public void MixedConversationSnapshotIsRejected()
    {
        var foreign = Msg(MessageRole.Assistant, "private reply") with { ConversationId = Guid.NewGuid() };
        var error = Assert.ThrowsException<LLMException>(() =>
            _manager.Build(History(Msg(MessageRole.User, "past"), foreign, Msg(MessageRole.User, "current")), "system", new()));
        Assert.AreEqual(LLMErrorCode.InvalidRequest, error.Code);
    }

    [TestMethod]
    public void InterruptedRepliesAreExcludedWhileTheirQuestionsRemain()
    {
        var history = History(Msg(MessageRole.Assistant, "orphan"),
            Msg(MessageRole.User, "cancelled question"), Msg(MessageRole.Assistant, "cancelled text", MessageStatus.Cancelled),
            Msg(MessageRole.User, "failed question"), Msg(MessageRole.Assistant, "failed text", MessageStatus.Failed),
            Msg(MessageRole.User, "pending question"), Msg(MessageRole.Assistant, "pending text", MessageStatus.Pending),
            Msg(MessageRole.User, "current"));
        var result = _manager.Build(history, "system", new());
        CollectionAssert.AreEqual(new[] { "system", "cancelled question", "failed question", "pending question", "current" },
            result.Messages.Select(message => message.Content).ToArray());
        Assert.AreEqual(0, result.Budget.IncludedTurns);
        Assert.AreEqual(8, history.Messages.Length);
    }

    [TestMethod]
    public void MandatoryMessagesFitExactBoundaryButNeverTruncate()
    {
        var options = new LLMGenerationOptions(ContextLength: 512, MaxOutputTokens: 128);
        var accepted = _manager.Build(History(Msg(MessageRole.User, new string('x', 223))), "s", options);
        Assert.AreEqual(256, accepted.Budget.EstimatedPrompt);
        Assert.AreEqual(128, accepted.Budget.ReservedOutput);
        Assert.AreEqual(LLMErrorCode.ContextLimitExceeded, Assert.ThrowsException<LLMException>(() =>
            _manager.Build(History(Msg(MessageRole.User, new string('x', 224))), "s", options)).Code);
        Assert.AreEqual(LLMErrorCode.ContextLimitExceeded, Assert.ThrowsException<LLMException>(() =>
            _manager.Build(History(Msg(MessageRole.User, "short")), new string('x', 380), options)).Code);
    }

    [TestMethod]
    public void MultilingualAndCodeUseConservativeUtf8BudgetAndRuntimeLimit()
    {
        var text = "var result = \"??\";";
        var result = _manager.Build(History(Msg(MessageRole.User, text)), "s",
            new(ContextLength: 4096, MaxOutputTokens: 128), modelContext: 1024);
        Assert.AreEqual(1024, result.Budget.ContextLength);
        Assert.IsTrue(result.Budget.EstimatedPrompt > text.Length + 32);
        Assert.ThrowsException<LLMException>(() => _manager.Build(History(Msg(MessageRole.User, "x")), "s",
            new(ContextLength: 512, MaxOutputTokens: 300)));
        Assert.ThrowsException<LLMException>(() => _manager.Build(History(), "s", new()));
    }

    [TestMethod]
    public void LargeHistoryKeepsRecentPairsAndRejectsOversizedCurrentCode()
    {
        var current = Msg(MessageRole.User, "Current");
        var rows = Enumerable.Range(0, 40).SelectMany(index => new[]
        {
            Msg(MessageRole.User, $"User {index}"), Msg(MessageRole.Assistant, $"Assistant {index}")
        }).Append(current).ToArray();
        var history = History(rows);
        var result = _manager.Build(history, "System", new());
        Assert.AreEqual(10, result.Budget.IncludedTurns);
        Assert.AreEqual("User 30", result.Messages[1].Content);
        Assert.AreEqual("Assistant 39", result.Messages[^2].Content);
        Assert.AreEqual("Current", result.Messages[^1].Content);
        Assert.AreEqual(81, history.Messages.Length);
        var code = string.Concat(Enumerable.Repeat("var name = \"\u4f60\u597d\";\n", 200));
        Assert.AreEqual(LLMErrorCode.ContextLimitExceeded, Assert.ThrowsException<LLMException>(() =>
            _manager.Build(History(Msg(MessageRole.User, code)), "System", new())).Code);
    }
}
