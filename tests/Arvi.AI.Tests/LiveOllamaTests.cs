using Arvi.Application.Contracts.Inference;
using Arvi.Application.Services;
using System.Diagnostics;
using Arvi.AI.Ollama;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.AI.Tests;

[TestClass]
public sealed class LiveOllamaTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod, TestCategory("LiveOllama")]
    public async Task InstalledModelLifecycleInferenceCancellationAndRecovery()
    {
        if (Environment.GetEnvironmentVariable("ARVI_OLLAMA_LIVE") != "1")
            Assert.Inconclusive("Set ARVI_OLLAMA_LIVE=1 and point ARVI_OLLAMA_URL at a dedicated local Ollama instance.");

        var options = new OllamaOptions
        {
            BaseAddress = Environment.GetEnvironmentVariable("ARVI_OLLAMA_URL") ?? "http://127.0.0.1:11435"
        };
        await using var services = new ServiceCollection().AddLocalInference(options).BuildServiceProvider();
        var client = services.GetRequiredService<ILLMClient>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var health = await client.CheckHealthAsync(token);
        Assert.IsTrue(health.Available, health.Error?.ToString());
        var models = await client.GetInstalledModelsAsync(token);
        Assert.IsTrue(models.Any(model => model.Name == options.DefaultModel));
        TestContext.WriteLine($"Ollama {health.Version}, local models: {string.Join(", ", models.Select(model => model.Name))}");
        var model = await client.GetModelAsync(options.DefaultModel, token);
        Assert.AreEqual("Q4_K_M", model.Quantization);
        Assert.IsFalse((await client.GetLoadedModelsAsync(token)).Any(item => item.Name == model.Name),
            "Use a dedicated instance with the test model initially unloaded.");

        try
        {
            await client.LoadAsync(model.Name, token);
            Assert.IsTrue((await client.GetLoadedModelsAsync(token)).Any(item => item.Name == model.Name));
            var shortRequest = new LLMRequest(model.Name, [new(LLMRole.User, "Name one fruit.")],
                new(MaxOutputTokens: 32));
            var response = await client.ChatAsync(shortRequest, token);
            Assert.IsFalse(string.IsNullOrWhiteSpace(response.Content));
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var longRequest = new LLMRequest(model.Name, [new(LLMRole.User, "List fifty fruits or vegetables, one per line.")]);
            var cancelled = false;
            try
            {
                await foreach (var chunk in client.StreamAsync(longRequest, cancel.Token))
                {
                    if (chunk.Content.Length != 0) await cancel.CancelAsync();
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && !token.IsCancellationRequested)
            {
                cancelled = true;
            }
            Assert.IsTrue(cancelled);
            var clock = Stopwatch.StartNew();
            double? firstMs = null;
            LLMStreamChunk? final = null;
            await foreach (var chunk in client.StreamAsync(shortRequest, token))
            {
                if (chunk.Content.Length != 0) firstMs ??= clock.Elapsed.TotalMilliseconds;
                if (chunk.Done) final = chunk;
            }
            Assert.IsNotNull(final);
            Assert.IsNotNull(firstMs);
            TestContext.WriteLine($"Warm recovery first content {firstMs:F1} ms; {final.Metrics?.TokensPerSecond:F1} tokens/s.");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            await client.UnloadAsync(model.Name, cleanup.Token);
            Assert.IsFalse((await client.GetLoadedModelsAsync(cleanup.Token)).Any(item => item.Name == model.Name));
        }
    }

    [TestMethod, TestCategory("LiveOllama")]
    public async Task SchedulerQueuesCancelsAndStreamsRepeatedRequests()
    {
        if (Environment.GetEnvironmentVariable("ARVI_OLLAMA_LIVE") != "1")
            Assert.Inconclusive("Set ARVI_OLLAMA_LIVE=1 to use the dedicated local runtime.");
        var options = new OllamaOptions
        {
            BaseAddress = Environment.GetEnvironmentVariable("ARVI_OLLAMA_URL") ?? "http://127.0.0.1:11435"
        };
        await using var services = new ServiceCollection().AddLocalInference(options).BuildServiceProvider();
        var scheduler = services.GetRequiredService<IInferenceScheduler>();
        var client = services.GetRequiredService<ILLMClient>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        Assert.IsFalse((await client.GetLoadedModelsAsync(token)).Any(model => model.Name == options.DefaultModel),
            "Use an isolated server with the test model initially unloaded.");
        InferenceRequest Prompt(string text, int output = 128) =>
            new(new(options.DefaultModel, [new(LLMRole.User, text)], new(MaxOutputTokens: output)));

        try
        {
            var active = scheduler.Submit(Prompt("List fifty distinct fruits and vegetables."), token);
            var cancelled = scheduler.Submit(Prompt("Skip me.", 16), token);
            var next = scheduler.Submit(Prompt("Name one fruit." , 32), token);
            Assert.AreEqual(1, scheduler.Snapshot.Active);
            Assert.AreEqual(2, scheduler.Snapshot.Waiting);
            await cancelled.CancelAsync();
            Assert.AreEqual(InferenceRequestStatus.Cancelled, (await cancelled.Completion.WaitAsync(token)).Status);

            await foreach (var chunk in active.ReadAsync(token))
            {
                if (chunk.Content.Length == 0) continue;
                await active.CancelAsync();
                break;
            }
            Assert.AreEqual(InferenceRequestStatus.Cancelled, (await active.Completion.WaitAsync(token)).Status);
            await MeasureAsync(next, token);
            for (var repeat = 0; repeat < 2; repeat++)
                await MeasureAsync(scheduler.Submit(Prompt("Name one fruit.", 32), token), token);
            Assert.AreEqual(3L, scheduler.Snapshot.Completed);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            await scheduler.ChangeResidencyAsync(options.DefaultModel, load: false, cleanup.Token);
            Assert.IsFalse((await client.GetLoadedModelsAsync(cleanup.Token)).Any(model => model.Name == options.DefaultModel));
        }
    }

    private async Task MeasureAsync(InferenceHandle handle, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        double? first = null;
        await foreach (var chunk in ChatResponseService.ReadCompletedStreamAsync(handle, token))
            if (chunk.Content.Length > 0) first ??= clock.Elapsed.TotalMilliseconds;
        var result = await handle.Completion;
        Assert.AreEqual(InferenceRequestStatus.Completed, result.Status);
        Assert.IsNotNull(first);
        TestContext.WriteLine($"Queue {result.QueueTime.TotalMilliseconds:F1} ms; first visible from read {first:F1} ms; " +
            $"execution {result.ExecutionTime.TotalMilliseconds:F1} ms; {result.Metrics?.TokensPerSecond:F1} tokens/s.");
    }
}
