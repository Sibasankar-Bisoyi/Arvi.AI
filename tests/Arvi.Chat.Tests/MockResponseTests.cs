using Arvi.AI.Services;
using Arvi.Infrastructure.Chat;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests;

[TestClass]
public sealed class MockResponseTests
{
    [TestMethod]
    public async Task GenerateResponse_WaitsForTimerAndLabelsDeterministicResponseAsSimulated()
    {
        var time = new ControlledTimer();
        var service = new MockChatResponseService(time);
        var conversation = new InMemoryConversationStore().CreateConversation();

        var first = service.GenerateResponseAsync(conversation, CancellationToken.None);
        Assert.IsFalse(first.IsCompleted);
        Assert.IsTrue(time.Delay >= TimeSpan.FromMilliseconds(500) && time.Delay <= TimeSpan.FromMilliseconds(1500));
        time.Fire();

        var second = service.GenerateResponseAsync(conversation, CancellationToken.None);
        time.Fire();
        StringAssert.Contains(await first, "simulated response");
        Assert.AreEqual(await first, await second);
    }

    [TestMethod]
    public async Task GenerateResponse_CancelsBeforeTimerFires()
    {
        var time = new ControlledTimer();
        var service = new MockChatResponseService(time);
        using var cancellation = new CancellationTokenSource();
        var response = service.GenerateResponseAsync(new InMemoryConversationStore().CreateConversation(),
                                                       cancellation.Token);
        Assert.IsFalse(response.IsCompleted);

        cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => response);
    }

    private sealed class ControlledTimer : TimeProvider
    {
        private Action? _fire;
        public TimeSpan Delay { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delay = dueTime;
            _fire = () => callback(state);
            return new TimerStub();
        }

        public void Fire() => _fire?.Invoke();

        private sealed class TimerStub : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
