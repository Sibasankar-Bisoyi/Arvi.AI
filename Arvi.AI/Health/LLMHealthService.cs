using Arvi.AI.Ollama;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;

namespace Arvi.AI.Health;

public sealed record RuntimeSnapshot(LLMHealthStatus Health, IReadOnlyList<LLMModelInfo> Models);

public sealed class LLMHealthService(ILLMClient client, OllamaOptions options) : IAsyncDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _refresh = new(1);
    private Task? _monitor;
    private volatile RuntimeSnapshot _snapshot = new(new(false, null), []);

    public string DefaultModel => options.DefaultModel;
    public RuntimeSnapshot Snapshot => _snapshot;
    public event Action<RuntimeSnapshot>? Changed;

    public void Start() => _monitor ??= Task.Run(MonitorAsync);

    public async Task RefreshAsync()
    {
        var token = _shutdown.Token;
        if (!await _refresh.WaitAsync(0, token).ConfigureAwait(false)) return;
        try
        {
            var health = await client.CheckHealthAsync(token).ConfigureAwait(false);
            IReadOnlyList<LLMModelInfo> models = [];
            if (health.Available)
            {
                try
                {
                    var installed = await client.GetInstalledModelsAsync(token).ConfigureAwait(false);
                    var loaded = await client.GetLoadedModelsAsync(token).ConfigureAwait(false);
                    var names = loaded.Select(model => model.Name).ToHashSet(StringComparer.Ordinal);
                    models = installed.Select(model => model with { Loaded = names.Contains(model.Name) }).ToArray();
                }
                catch (LLMException error) { health = health with { Available = false, Error = error.Code }; }
            }
            _snapshot = new(health, models);
            Changed?.Invoke(_snapshot);
        }
        finally { _refresh.Release(); }
    }

    private async Task MonitorAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.PollSeconds));
        try
        {
            do { await RefreshAsync().ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(_shutdown.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    public Task StopAsync() => _shutdown.CancelAsync();

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        if (_monitor is not null) await _monitor.ConfigureAwait(false);
        await _refresh.WaitAsync().ConfigureAwait(false);
        _refresh.Dispose();
        _shutdown.Dispose();
    }
}
