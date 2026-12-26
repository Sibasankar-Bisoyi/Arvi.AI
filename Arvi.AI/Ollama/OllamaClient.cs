using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Arvi.AI.Ollama.Contracts;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;

namespace Arvi.AI.Ollama;

public sealed class OllamaClient(IHttpClientFactory factory, OllamaOptions options) : ILLMClient
{
    internal const string ClientName = "Arvi.Ollama";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private readonly Uri _address = options.ValidatedAddress();
    private readonly SemaphoreSlim _generation = new(1);
    private const int MaxConversationChars = 24_000;

    internal static bool ValidModel(string? model) => model is { Length: > 0 and <= 160 } &&
        Regex.IsMatch(model, @"\A(?:[a-zA-Z0-9][a-zA-Z0-9_.-]*/){0,2}[a-zA-Z0-9][a-zA-Z0-9_.-]*(?::[a-zA-Z0-9][a-zA-Z0-9_.-]*)?\z") &&
        !model.Contains("cloud", StringComparison.OrdinalIgnoreCase);

    public async Task<LLMHealthStatus> CheckHealthAsync(CancellationToken token)
    {
        try
        {
            var value = await RequestAsync<WireVersion>(OllamaEndpoints.Version, null, options.HealthSeconds, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(value.Version) || value.Version.Length > 64)
                throw new LLMException(LLMErrorCode.InvalidResponse);
            return new(true, value.Version);
        }
        catch (LLMException error) { return new(false, null, error.Code); }
    }

    public Task<IReadOnlyList<LLMModelInfo>> GetInstalledModelsAsync(CancellationToken token) =>
        ListAsync(OllamaEndpoints.Tags, null, token);
    public Task<IReadOnlyList<LLMModelInfo>> GetLoadedModelsAsync(CancellationToken token) =>
        ListAsync(OllamaEndpoints.Running, true, token);

    private async Task<IReadOnlyList<LLMModelInfo>> ListAsync(string endpoint, bool? loaded, CancellationToken token)
    {
        var response = await RequestAsync<WireModels>(endpoint, null, options.DiscoverySeconds, token).ConfigureAwait(false);
        return (response.Models ?? throw new LLMException(LLMErrorCode.InvalidResponse))
            .Where(model => model is not null && IsLocal(model)).Select(model => Map(model, model.Name!, loaded)).ToArray();
    }

    public async Task<LLMModelInfo> GetModelAsync(string model, CancellationToken token)
    {
        var entry = await RequireLocalAsync(model, token).ConfigureAwait(false);
        var details = await RequestAsync<WireModel>(OllamaEndpoints.Show, new ModelBody(model),
            options.DiscoverySeconds, token).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(details.RemoteHost) || !string.IsNullOrWhiteSpace(details.RemoteModel))
            throw new LLMException(LLMErrorCode.ModelNotFound);
        var contextLength = details.ContextLength ?? details.Details?.ContextLength;
        if (contextLength is not > 0 && details.ModelInfo is { } metadata &&
            metadata.TryGetValue("general.architecture", out var architecture) && architecture.ValueKind == JsonValueKind.String &&
            metadata.TryGetValue(architecture.GetString() + ".context_length", out var length) &&
            length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var advertised) && advertised > 0)
            contextLength = advertised;
        return entry with
        {
            Family = details.Details?.Family ?? entry.Family,
            Parameters = details.Details?.ParameterSize ?? entry.Parameters,
            Quantization = details.Details?.QuantizationLevel ?? entry.Quantization,
            Capabilities = details.Capabilities ?? entry.Capabilities,
            ContextLength = contextLength is > 0 ? contextLength : entry.ContextLength
        };
    }

    public Task LoadAsync(string model, CancellationToken token) => LifecycleAsync(model, true, token);
    public Task UnloadAsync(string model, CancellationToken token) => LifecycleAsync(model, false, token);

    private async Task LifecycleAsync(string model, bool load, CancellationToken token)
    {
        Enter(token);
        try
        {
            await RequireLocalAsync(model, token).ConfigureAwait(false);
            var result = await RequestAsync<WireResult>(OllamaEndpoints.Generate,
                new LifecycleBody(model, false, load ? Math.Max(1, options.KeepAliveSeconds) : 0),
                load ? options.LoadSeconds : options.UnloadSeconds, token, load).ConfigureAwait(false);
            if (!result.Done) throw new LLMException(LLMErrorCode.InvalidResponse);
        }
        finally { _generation.Release(); }
    }

    public async Task<LLMResponse> ChatAsync(LLMRequest request, CancellationToken token)
    {
        var body = Build(request, false);
        Enter(token);
        try
        {
            await RequireLocalAsync(request.Model, token).ConfigureAwait(false);
            var result = await RequestAsync<WireResult>(OllamaEndpoints.Chat, body, request.Options?.RequestTimeoutSeconds ?? options.InferenceSeconds, token).ConfigureAwait(false);
            if (!result.Done || string.IsNullOrWhiteSpace(result.Message?.Content))
                throw new LLMException(LLMErrorCode.InvalidResponse);
            return new(result.Message.Content, Metrics(result), result.DoneReason);
        }
        finally { _generation.Release(); }
    }

    public async IAsyncEnumerable<LLMStreamChunk> StreamAsync(LLMRequest request, [EnumeratorCancellation] CancellationToken token)
    {
        var body = Build(request, true);
        Enter(token);
        try
        {
            await RequireLocalAsync(request.Model, token).ConfigureAwait(false);
            using var client = factory.CreateClient(ClientName);
            using var total = CancellationTokenSource.CreateLinkedTokenSource(token);
            total.CancelAfter(TimeSpan.FromSeconds(request.Options?.RequestTimeoutSeconds ?? options.InferenceSeconds));
            using var first = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            first.CancelAfter(TimeSpan.FromSeconds(options.FirstContentSeconds));
            using var response = await ExecuteAsync(() => SendAsync(client, OllamaEndpoints.Chat, body, first.Token), token).ConfigureAwait(false);
            await ExecuteAsync(async () => { await EnsureSuccessAsync(response, false, first.Token).ConfigureAwait(false); return true; }, token).ConfigureAwait(false);
            await using var input = await ExecuteAsync(() => response.Content.ReadAsStreamAsync(first.Token), token).ConfigureAwait(false);
            using var reader = new OllamaStreamReader(input, options.MaxRecordChars, options.MaxResponseBytes);
            var visible = false;
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(visible ? total.Token : first.Token);
                idle.CancelAfter(TimeSpan.FromSeconds(options.InactivitySeconds));
                var line = await ExecuteAsync(() => reader.ReadAsync(idle.Token), token, streaming: true).ConfigureAwait(false);
                if (line is null) throw new LLMException(LLMErrorCode.StreamInterrupted);
                if (string.IsNullOrWhiteSpace(line)) continue;
                var result = Parse<WireResult>(line);
                if (result.Error is not null) throw OllamaErrorMapper.FromStatus(HttpStatusCode.InternalServerError, result.Error);
                if (!result.Done && result.Message is null) throw new LLMException(LLMErrorCode.InvalidResponse);
                var content = result.Message?.Content ?? "";
                visible |= !string.IsNullOrWhiteSpace(content);
                if (result.Done && !visible) throw new LLMException(LLMErrorCode.InvalidResponse);
                yield return new(content, result.Message?.Thinking, result.Done, result.Done ? Metrics(result) : null, result.DoneReason);
                if (result.Done) yield break;
            }
        }
        finally { _generation.Release(); }
    }

    private ChatBody Build(LLMRequest request, bool stream)
    {
        var tuning = request.Options ?? options.Generation;
        if (!ValidModel(request.Model) || !OllamaOptions.ValidGeneration(tuning) ||
            request.Messages.Count is < 1 or > 24)
            throw new LLMException(LLMErrorCode.InvalidRequest);
        var remaining = MaxConversationChars;
        var messages = new List<WireMessage>(request.Messages.Count);
        foreach (var message in request.Messages)
        {
            if (message?.Content is null || !Enum.IsDefined(message.Role) || message.Content.Length > remaining)
                throw new LLMException(LLMErrorCode.InvalidRequest);
            remaining -= message.Content.Length;
            messages.Add(new(message.Role.ToString().ToLowerInvariant(), message.Content));
        }
        return new(request.Model, messages.ToArray(), stream, tuning.Reasoning, tuning.KeepAliveSeconds ?? options.KeepAliveSeconds,
            new(tuning.Temperature, tuning.ContextLength, tuning.MaxOutputTokens, tuning.Seed, tuning.TopP, tuning.TopK, tuning.RepeatPenalty));
    }

    private async Task<LLMModelInfo> RequireLocalAsync(string model, CancellationToken token)
    {
        if (!ValidModel(model)) throw new LLMException(LLMErrorCode.InvalidRequest);
        var installed = await GetInstalledModelsAsync(token).ConfigureAwait(false);
        return installed.FirstOrDefault(entry => entry.Name == model) ?? throw new LLMException(LLMErrorCode.ModelNotFound);
    }

    private void Enter(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_generation.Wait(0)) throw new LLMException(LLMErrorCode.InvalidRequest);
    }

    private async Task<T> RequestAsync<T>(string path, object? body, int seconds, CancellationToken token, bool loading = false)
    {
        using var client = factory.CreateClient(ClientName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        return await ExecuteAsync(async () =>
        {
            using var response = await SendAsync(client, path, body, deadline.Token).ConfigureAwait(false);
            await EnsureSuccessAsync(response, loading, deadline.Token).ConfigureAwait(false);
            var data = await ReadBodyAsync(response.Content, options.MaxResponseBytes, deadline.Token).ConfigureAwait(false);
            var result = Parse<T>(data);
            if (result is WireResult { Error: { } error })
                throw OllamaErrorMapper.FromStatus(HttpStatusCode.InternalServerError, error, loading);
            return result;
        }, token).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(_address, path));
        if (body is not null)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(body, Json);
            if (payload.Length > options.MaxRequestBytes) throw new LLMException(LLMErrorCode.InvalidRequest);
            request.Content = new ByteArrayContent(payload);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, bool loading, CancellationToken token)
    {
        if (response.IsSuccessStatusCode) return;
        string? error = null;
        if ((int)response.StatusCode >= 400)
        {
            try { error = Parse<WireResult>(await ReadBodyAsync(response.Content, 8192, token).ConfigureAwait(false)).Error; }
            catch (LLMException) { }
        }
        throw OllamaErrorMapper.FromStatus(response.StatusCode, error, loading);
    }

    private static async Task<string> ReadBodyAsync(HttpContent content, int limit, CancellationToken token)
    {
        if (content.Headers.ContentLength > limit) throw new LLMException(LLMErrorCode.InvalidResponse);
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        int read;
        while ((read = await input.ReadAsync(bytes, token).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + read > limit) throw new LLMException(LLMErrorCode.InvalidResponse);
            buffer.Write(bytes, 0, read);
        }
        return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static async Task<T> ExecuteAsync<T>(Func<Task<T>> action, CancellationToken token, bool streaming = false)
    {
        try { return await action().ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new LLMException(LLMErrorCode.RequestTimeout); }
        catch (HttpRequestException error) { throw OllamaErrorMapper.Connection(error); }
        catch (DecoderFallbackException) { throw new LLMException(LLMErrorCode.InvalidResponse); }
        catch (IOException) { throw new LLMException(streaming ? LLMErrorCode.StreamInterrupted : LLMErrorCode.ConnectionFailed); }
    }

    private static T Parse<T>(string data)
    {
        try { return JsonSerializer.Deserialize<T>(data, Json) ?? throw new LLMException(LLMErrorCode.InvalidResponse); }
        catch (JsonException) { throw new LLMException(LLMErrorCode.InvalidResponse); }
    }

    private static bool IsLocal(WireModel entry) => ValidModel(entry.Name) && entry.Size > 0 &&
        (entry.Capabilities is not { Length: > 0 } || entry.Capabilities.Contains("completion", StringComparer.OrdinalIgnoreCase)) &&
        string.Equals(entry.Details?.Format, "gguf", StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrWhiteSpace(entry.RemoteHost) && string.IsNullOrWhiteSpace(entry.RemoteModel);
    private static LLMModelInfo Map(WireModel entry, string name, bool? loaded) =>
        new(name, entry.Details?.Family, entry.Details?.ParameterSize, entry.Details?.QuantizationLevel,
            entry.Size, entry.Digest, entry.ModifiedAt, loaded, entry.Capabilities, entry.ContextLength ?? entry.Details?.ContextLength);
    private static TimeSpan? Duration(long? ns) => ns is >= 0 ? TimeSpan.FromTicks(ns.Value / 100) : null;
    private static LLMInferenceMetrics Metrics(WireResult result) => new(result.PromptEvalCount, result.EvalCount,
        Duration(result.LoadDuration), Duration(result.PromptEvalDuration), Duration(result.EvalDuration), Duration(result.TotalDuration));
}
