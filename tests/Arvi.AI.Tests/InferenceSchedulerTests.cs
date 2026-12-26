using System.Runtime.CompilerServices;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Contracts.Inference;
using Arvi.Application.Exceptions;
using Arvi.Application.Services.Inference;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.AI.Tests;

[TestClass]
public sealed class InferenceSchedulerTests
{
    private static InferenceRequest Request(string text, int seconds = 10) =>
        new(new("local:1b", [new(LLMRole.User, text)]), seconds);
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task FifoCapacitySnapshotAndLifecycleExclusion()
    {
        var runtime = new ControlledClient();
        await using var scheduler = new InferenceScheduler(runtime, new() { Capacity = 2 });
        var first = scheduler.Submit(Request("one"));
        await runtime.Entered.Task.WaitAsync(Bound);
        var messages = new List<LLMMessage> { new(LLMRole.User, "two") };
        var second = scheduler.Submit(new(new("local:1b", messages)));
        messages[0] = new(LLMRole.User, "mutated");
        var third = scheduler.Submit(Request("three"));

        Assert.AreEqual(1, scheduler.Snapshot.Active);
        Assert.AreEqual(2, scheduler.Snapshot.Waiting);
        Assert.AreEqual(LLMErrorCode.QueueFull, Assert.ThrowsException<LLMException>(
            () => scheduler.Submit(Request("overflow"))).Code);
        Assert.AreEqual(LLMErrorCode.SchedulerUnavailable, (await Assert.ThrowsExceptionAsync<LLMException>(
            () => scheduler.ChangeResidencyAsync("local:1b", true, default))).Code);
        scheduler.SetCapacity(1);
        Assert.AreEqual(2, scheduler.Snapshot.Waiting);

        runtime.Release.TrySetResult();
        await Task.WhenAll(first.Completion, second.Completion, third.Completion).WaitAsync(Bound);
        CollectionAssert.AreEqual(new[] { "one", "two", "three" }, runtime.Seen.ToArray());
        Assert.AreEqual(1, runtime.Maximum);
        Assert.AreEqual(3L, scheduler.Snapshot.Completed);
        var chunks = new List<LLMStreamChunk>();
        await foreach (var chunk in second.ReadAsync()) chunks.Add(chunk);
        Assert.AreEqual("two", chunks.Single().Content);
        Assert.IsTrue(chunks.Single().Done);
        await scheduler.ChangeResidencyAsync("local:1b", false, default);
        Assert.AreEqual(1, runtime.LifecycleCalls);
    }

    [TestMethod]
    public async Task CancelledQueueEntryReleasesCapacityAndActiveCancellationRecovers()
    {
        var runtime = new ControlledClient();
        await using var scheduler = new InferenceScheduler(runtime, new() { Capacity = 1 });
        var first = scheduler.Submit(Request("one"));
        await runtime.Entered.Task.WaitAsync(Bound);
        var queued = scheduler.Submit(Request("cancel queued"));
        await queued.CancelAsync();
        Assert.AreEqual(InferenceRequestStatus.Cancelled, (await queued.Completion.WaitAsync(Bound)).Status);
        Assert.IsFalse(await queued.Started);
        var next = scheduler.Submit(Request("next"));
        await first.CancelAsync();
        Assert.AreEqual(InferenceRequestStatus.Cancelled, (await first.Completion.WaitAsync(Bound)).Status);
        runtime.Release.TrySetResult();
        Assert.AreEqual(InferenceRequestStatus.Completed, (await next.Completion.WaitAsync(Bound)).Status);
        CollectionAssert.AreEqual(new[] { "one", "next" }, runtime.Seen.ToArray());
        Assert.AreEqual(2L, scheduler.Snapshot.Cancelled);
    }

    [TestMethod]
    public async Task QueueAndExecutionDeadlinesAreDistinct()
    {
        var runtime = new ControlledClient();
        await using var scheduler = new InferenceScheduler(runtime, new() { QueueSeconds = 1 });
        var first = scheduler.Submit(Request("one", seconds: 4));
        await runtime.Entered.Task.WaitAsync(Bound);
        var queued = scheduler.Submit(Request("expired"));
        Assert.AreEqual(LLMErrorCode.QueueTimeout, (await queued.Completion.WaitAsync(Bound)).Error);
        Assert.AreEqual(LLMErrorCode.RequestTimeout, (await first.Completion.WaitAsync(Bound)).Error);
        CollectionAssert.AreEqual(new[] { "one" }, runtime.Seen.ToArray());
    }

    [TestMethod]
    public async Task UnreadOutputTimesOutAndBrokenStreamDoesNotStopWorker()
    {
        var runtime = new ControlledClient();
        await using var scheduler = new InferenceScheduler(runtime, new() { BackpressureSeconds = 1 });
        var flood = scheduler.Submit(Request("flood"));
        var failed = scheduler.Submit(Request("broken"));
        var next = scheduler.Submit(Request("next"));
        runtime.Release.TrySetResult();
        Assert.AreEqual(LLMErrorCode.RequestCancelled, (await flood.Completion.WaitAsync(Bound)).Error);
        Assert.AreEqual(LLMErrorCode.StreamInterrupted, (await failed.Completion.WaitAsync(Bound)).Error);
        Assert.AreEqual(InferenceRequestStatus.Completed, (await next.Completion.WaitAsync(Bound)).Status);
    }

    [TestMethod]
    public async Task DisposingReaderCancelsAnAbandonedRequest()
    {
        var runtime = new ControlledClient();
        await using var scheduler = new InferenceScheduler(runtime, new());
        runtime.Release.TrySetResult();
        var job = scheduler.Submit(Request("abandon"));
        await using (var reader = job.ReadAsync().GetAsyncEnumerator())
        {
            Assert.IsTrue(await reader.MoveNextAsync());
            Assert.IsFalse(reader.Current.Done);
        }
        Assert.AreEqual(InferenceRequestStatus.Cancelled, (await job.Completion.WaitAsync(Bound)).Status);
        Assert.AreEqual(0, runtime.Active);
    }

    [TestMethod]
    public async Task ParallelAdmissionAndShutdownHaveOneTerminalOutcomePerRequest()
    {
        var runtime = new ControlledClient();
        await using var scheduler = new InferenceScheduler(runtime, new() { Capacity = 10 });
        var accepted = await Task.WhenAll(Enumerable.Range(0, 11).Select(index =>
            Task.Run(() => scheduler.Submit(Request(index.ToString())))));
        await runtime.Entered.Task.WaitAsync(Bound);
        Assert.AreEqual(11, accepted.Select(handle => handle.Id).Distinct().Count());
        await scheduler.StopAsync().WaitAsync(Bound);
        var results = await Task.WhenAll(accepted.Select(handle => handle.Completion));
        Assert.IsTrue(results.All(result => result.Status == InferenceRequestStatus.ShuttingDown));
        Assert.AreEqual(11L, scheduler.Snapshot.Cancelled);
        Assert.AreEqual(0, scheduler.Snapshot.Waiting);
        Assert.AreEqual(0, runtime.Active);
    }

    [TestMethod]
    public async Task ParallelCancellationAndCompletionPreserveTerminalAccounting()
    {
        for (var iteration = 0; iteration < 12; iteration++)
        {
            var runtime = new ControlledClient();
            await using var scheduler = new InferenceScheduler(runtime, new() { Capacity = 8 });
            var active = scheduler.Submit(Request("active"));
            await runtime.Entered.Task.WaitAsync(Bound);
            var queued = await Task.WhenAll(Enumerable.Range(0, 8)
                .Select(index => Task.Run(() => scheduler.Submit(Request(index.ToString())))));
            var removed = queued.Take(4).ToArray();
            await Task.WhenAll(removed.Select(handle => handle.CancelAsync())).WaitAsync(Bound);
            foreach (var handle in removed)
                Assert.AreEqual(InferenceRequestStatus.Cancelled, (await handle.Completion.WaitAsync(Bound)).Status);
            Assert.AreEqual(4, scheduler.Snapshot.Waiting);
            var cancel = Task.Run(active.CancelAsync);
            runtime.Release.TrySetResult();
            await cancel.WaitAsync(Bound);
            var results = await Task.WhenAll(queued.Select(handle => handle.Completion).Append(active.Completion)).WaitAsync(Bound);
            Assert.IsTrue(results.All(result => result.Status is InferenceRequestStatus.Completed or InferenceRequestStatus.Cancelled));
            Assert.AreEqual(9L, scheduler.Snapshot.Cancelled + scheduler.Snapshot.Completed);
            Assert.AreEqual(0, scheduler.Snapshot.Active);
            Assert.AreEqual(0, scheduler.Snapshot.Waiting);
            Assert.AreEqual(1, runtime.Maximum);
            Assert.AreEqual(5, runtime.Seen.Count);
        }
    }

    private sealed class ControlledClient : ILLMClient
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Seen { get; } = [];
        public int Active { get; private set; }
        public int Maximum { get; private set; }
        public int LifecycleCalls { get; private set; }
        public async IAsyncEnumerable<LLMStreamChunk> StreamAsync(LLMRequest request, [EnumeratorCancellation] CancellationToken token)
        {
            var text = request.Messages.Single().Content;
            Seen.Add(text);
            Maximum = Math.Max(Maximum, ++Active);
            Entered.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(token);
                if (text == "broken") yield break;
                if (text == "flood")
                    for (var index = 0; index < 80; index++) yield return new("chunk", null, false, null, null);
                if (text == "abandon")
                {
                    yield return new("first", null, false, null, null);
                    await Task.Delay(Timeout.Infinite, token);
                }
                yield return new(text, null, true, new(null, 1, null, null, null, null), "stop");
            }
            finally { Active--; }
        }
        public Task LoadAsync(string model, CancellationToken token) { LifecycleCalls++; return Task.CompletedTask; }
        public Task UnloadAsync(string model, CancellationToken token) => LoadAsync(model, token);
        public Task<LLMHealthStatus> CheckHealthAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<LLMModelInfo>> GetInstalledModelsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<LLMModelInfo>> GetLoadedModelsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<LLMModelInfo> GetModelAsync(string model, CancellationToken token) => throw new NotSupportedException();
        public Task<LLMResponse> ChatAsync(LLMRequest request, CancellationToken token) => throw new NotSupportedException();
    }
}
