using System.Net;
using System.Net.Sockets;
using System.Text;
using Arvi.AI.Ollama;
using Arvi.AI.Health;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.AI.Tests;

[TestClass]
public sealed class OllamaClientTests
{
    internal const string Model = "local:1b";
    internal const string Tags = """
        {"models":[{"name":"local:1b","size":100,"digest":"test","details":{"format":"gguf","family":"qwen2","parameter_size":"1B","quantization_level":"Q4_K_M"}} ,
        {"name":"remote:1b","size":50,"remote_host":"https://example.com","details":{"format":"gguf"}}]}
        """;
    private static LLMRequest Request => new(Model, [new(LLMRole.User, "Hello")]);

    [TestMethod]
    public async Task HealthAndInventoryMapOnlyLocalModels()
    {
        var client = Make((request, _) => Reply(request.RequestUri!.AbsolutePath switch
        {
            "/api/version" => """{"version":"0.40.26"}""",
            "/api/ps" => Tags,
            "/api/show" => """{"details":{"format":"gguf"},"capabilities":["completion"],"model_info":{"general.architecture":"qwen2","qwen2.context_length":32768}}""",
            _ => Tags
        }));
        Assert.AreEqual(new LLMHealthStatus(true, "0.40.26"), await client.CheckHealthAsync(default));
        var model = (await client.GetInstalledModelsAsync(default)).Single();
        Assert.AreEqual("Q4_K_M", model.Quantization);
        Assert.AreEqual("test", model.Digest);
        Assert.AreEqual(true, (await client.GetLoadedModelsAsync(default)).Single().Loaded);
        var details = await client.GetModelAsync(Model, default);
        Assert.AreEqual("completion", details.Capabilities!.Single());
        Assert.AreEqual(32768, details.ContextLength);
        Assert.IsEmpty(await Make((_, _) => Reply("""{"models":[]}""")).GetInstalledModelsAsync(default));
    }

    [TestMethod]
    public async Task HealthRefreshDoesNotOverlapAndRecoversAfterConnectionLoss()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probes = 0;
        var client = Make(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/version")
            {
                if (Interlocked.Increment(ref probes) == 1)
                {
                    started.SetResult();
                    await release.Task.WaitAsync(token);
                    throw new HttpRequestException("offline", new SocketException((int)SocketError.ConnectionRefused));
                }
                return await Reply("""{"version":"0.40.26"}""");
            }
            return await Reply(Tags);
        });
        await using var monitor = new LLMHealthService(client, new());
        var refresh = monitor.RefreshAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await monitor.RefreshAsync();
        Assert.AreEqual(1, probes);
        release.SetResult();
        await refresh;
        Assert.IsFalse(monitor.Snapshot.Health.Available);
        await monitor.RefreshAsync();
        Assert.IsTrue(monitor.Snapshot.Health.Available);
        Assert.AreEqual(true, monitor.Snapshot.Models.Single().Loaded);
    }

    [TestMethod]
    public async Task ConnectionRefusedAndInvalidVersionHaveDifferentHealthCodes()
    {
        var down = Make((_, _) => throw new HttpRequestException("private", new SocketException((int)SocketError.ConnectionRefused)));
        Assert.AreEqual(LLMErrorCode.RuntimeUnavailable, (await down.CheckHealthAsync(default)).Error);
        Assert.AreEqual(LLMErrorCode.InvalidResponse,
            (await Make((_, _) => Reply("""{"version":""}""")).CheckHealthAsync(default)).Error);
    }

    [TestMethod]
    public async Task LifecycleUsesKeepAliveAndNonStreamingMapsMetrics()
    {
        var requests = new List<string>();
        var client = Make(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return await Reply(Tags);
            requests.Add(await request.Content!.ReadAsStringAsync(token));
            return await Reply("""{"done":true,"message":{"content":"answer"},"eval_count":20,"eval_duration":2000000000,"prompt_eval_count":7}""");
        });
        await client.LoadAsync(Model, default);
        await client.UnloadAsync(Model, default);
        var result = await client.ChatAsync(Request, default);
        StringAssert.Contains(requests[0], "\"keep_alive\":120");
        StringAssert.Contains(requests[1], "\"keep_alive\":0");
        StringAssert.Contains(requests[2], "\"stream\":false");
        StringAssert.Contains(requests[2], "\"num_ctx\":2048");
        Assert.AreEqual("answer", result.Content);
        Assert.AreEqual(10d, result.Metrics.TokensPerSecond);
    }

    [TestMethod]
    public async Task StreamKeepsThinkingSeparateAndRequiresCompletion()
    {
        using var body = new TrackingContent("""
            {"message":{"content":"","thinking":"internal"},"done":false}
            {"message":{"content":"Hi"},"done":false}
            {"done":true,"eval_count":5}
            """);
        var client = Make((request, _) => request.Method == HttpMethod.Get ? Reply(Tags) :
            Task.FromResult(new HttpResponseMessage { Content = body }));
        var chunks = new List<LLMStreamChunk>();
        await foreach (var item in client.StreamAsync(Request, default)) chunks.Add(item);
        Assert.AreEqual("internal", chunks[0].Thinking);
        Assert.AreEqual("Hi", chunks[1].Content);
        Assert.IsTrue(chunks[2].Done);
        Assert.AreEqual(5, chunks[2].Metrics!.GeneratedTokens);
        Assert.IsTrue(body.Disposed);
    }

    [DataTestMethod]
    [DataRow("{broken", LLMErrorCode.InvalidResponse)]
    [DataRow("{\"message\":{\"content\":\"partial\"},\"done\":false}", LLMErrorCode.StreamInterrupted)]
    [DataRow("{\"error\":\"out of memory\"}", LLMErrorCode.InsufficientResources)]
    public async Task InvalidStreamsAreNeverSuccessful(string payload, LLMErrorCode expected)
    {
        var client = Make((request, _) => Reply(request.Method == HttpMethod.Get ? Tags : payload));
        var error = await Assert.ThrowsExceptionAsync<LLMException>(async () =>
        {
            await foreach (var _ in client.StreamAsync(Request, default)) { }
        });
        Assert.AreEqual(expected, error.Code);
    }

    [TestMethod]
    public async Task MissingModelsNeverReachInferenceAndRedirectsFail()
    {
        var missing = Make((request, _) => request.Method == HttpMethod.Get ? Reply("""{"models":[]}""") :
            throw new AssertFailedException("Missing model was sent to inference."));
        Assert.AreEqual(LLMErrorCode.ModelNotFound,
            (await Assert.ThrowsExceptionAsync<LLMException>(() => missing.ChatAsync(Request, default))).Code);
        var redirect = Make((_, _) => Reply("", HttpStatusCode.Redirect));
        Assert.AreEqual(LLMErrorCode.InvalidResponse, (await redirect.CheckHealthAsync(default)).Error);
    }

    [DataTestMethod]
    [DataRow("http://localhost:11434")]
    [DataRow("http://192.168.1.1:11434")]
    [DataRow("http://127.0.0.1:11434/api")]
    [DataRow("http://127.0.0.1@external.example")]
    [DataRow("http://127.0.0.1:11434/?x=1")]
    [DataRow("https://127.0.0.1:11434")]
    public void UnsafeEndpointIsRejected(string address) =>
        Assert.ThrowsException<InvalidOperationException>(() => Make((_, _) => Reply(""), new() { BaseAddress = address }));

    [TestMethod]
    public async Task BoundedRequestsResponsesAndStreamRecords()
    {
        var limits = new OllamaOptions { MaxRequestBytes = 1024, MaxResponseBytes = 1024, MaxRecordChars = 256 };
        var client = Make((request, _) => Reply(request.Method == HttpMethod.Get ? Tags :
            new string(' ', 300) + """{"done":true,"message":{"content":"ok"}}"""), limits);
        var big = new LLMRequest(Model, [new(LLMRole.User, new string('x', 1500))]);
        Assert.AreEqual(LLMErrorCode.InvalidRequest,
            (await Assert.ThrowsExceptionAsync<LLMException>(() => client.ChatAsync(big, default))).Code);
        Assert.AreEqual(LLMErrorCode.InvalidResponse,
            (await Assert.ThrowsExceptionAsync<LLMException>(async () =>
            { await foreach (var _ in client.StreamAsync(Request, default)) { } })).Code);
        var oversized = Make((_, _) => Reply(new string('x', 1025)), limits);
        Assert.AreEqual(LLMErrorCode.InvalidResponse, (await oversized.CheckHealthAsync(default)).Error);
    }

    [TestMethod]
    public async Task CallerCancellationIsDistinctFromDeadlineAndReleasesGuard()
    {
        using var cancel = new CancellationTokenSource();
        var client = Make(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return await Reply(Tags);
            if (!cancel.IsCancellationRequested)
            {
                await cancel.CancelAsync();
                token.ThrowIfCancellationRequested();
            }
            return await Reply("""{"done":true,"message":{"content":"Recovered"}}""");
        });
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () =>
        {
            try { await client.ChatAsync(Request, cancel.Token); }
            catch (TaskCanceledException) { throw new OperationCanceledException(); }
        });
        Assert.AreEqual("Recovered", (await client.ChatAsync(Request, default)).Content);
        var deadline = Make(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return await Reply("");
        }, new() { HealthSeconds = 1 });
        Assert.AreEqual(LLMErrorCode.RequestTimeout, (await deadline.CheckHealthAsync(default)).Error);
    }

    [TestMethod]
    public async Task StreamInactivityTimesOutAndDisposesBody()
    {
        using var stalled = new StalledStream();
        var client = Make((request, _) => request.Method == HttpMethod.Get ? Reply(Tags) :
            Task.FromResult(new HttpResponseMessage { Content = new StreamContent(stalled) }),
            new() { InactivitySeconds = 1, FirstContentSeconds = 5 });
        var error = await Assert.ThrowsExceptionAsync<LLMException>(async () =>
        { await foreach (var _ in client.StreamAsync(Request, default)) { } });
        Assert.AreEqual(LLMErrorCode.RequestTimeout, error.Code);
        Assert.IsTrue(stalled.Disposed);
    }

    internal static OllamaClient Make(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler, OllamaOptions? options = null) =>
        new(new Factory(new Handler(handler)), options ?? new());
    private static Task<HttpResponseMessage> Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> action) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            action(request, cancellationToken);
    }
    private sealed class TrackingContent(string content) : StringContent(content)
    {
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
    private sealed class StalledStream : MemoryStream
    {
        public bool Disposed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
