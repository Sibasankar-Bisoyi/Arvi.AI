using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Contracts.Inference;
using Arvi.Application.Exceptions;

namespace Arvi.Application.Services.Inference;

public sealed class InferenceScheduler : IInferenceScheduler, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly LinkedList<Job> _waiting = new();
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ILLMClient _client;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _queueLimit;
    private readonly TimeSpan _backpressure;
    private readonly Task _worker;
    private Job? _active;
    private int _capacity;
    private bool _stopping;
    private long _completed, _failed, _cancelled, _rejected;

    public InferenceScheduler(ILLMClient client, InferenceSchedulerOptions options, TimeProvider? clock = null)
    {
        if (options.QueueSeconds is < 1 or > 600 || options.BackpressureSeconds is < 1 or > 60)
            throw new ArgumentOutOfRangeException(nameof(options));
        _client = client;
        _clock = clock ?? TimeProvider.System;
        _queueLimit = TimeSpan.FromSeconds(options.QueueSeconds);
        _backpressure = TimeSpan.FromSeconds(options.BackpressureSeconds);
        SetCapacity(options.Capacity);
        _worker = Task.Run(WorkAsync);
    }

    public InferenceSchedulerStatus Snapshot
    {
        get
        {
            lock (_gate) return new(_capacity, _active is null ? 0 : 1, _waiting.Count,
                _stopping, _completed, _failed, _cancelled, _rejected);
        }
    }

    public void SetCapacity(int capacity)
    {
        if (capacity is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(capacity));
        lock (_gate) _capacity = capacity; // Existing entries retain their place after a reduction.
    }

    public InferenceHandle Submit(InferenceRequest request, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var messages = request.Request.Messages.Take(25).ToArray();
        if (request.ExecutionSeconds is < 1 or > 600 || request.Request.Model.Length is < 1 or > 160 ||
            messages.Length is < 1 or > 24 ||
            messages.Any(message => message?.Content is null || message.Content.Length > 24000) ||
            messages.Sum(message => message.Content.Length) > 24000)
            throw new LLMException(LLMErrorCode.InvalidRequest);
        var snapshot = request with { Request = request.Request with { Messages = Array.AsReadOnly(messages) } };
        var job = new Job(snapshot, null, token, _clock.GetTimestamp());
        Admit(job);
        return new(job.Id, () => job.Status, ct => ReadAsync(job, ct), job.Active.Task, job.Completion.Task, job.CancelAsync);
    }

    public async Task ChangeResidencyAsync(string model, bool load, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (model.Length is < 1 or > 160) throw new LLMException(LLMErrorCode.InvalidRequest);
        var job = new Job(null, ct => load ? _client.LoadAsync(model, ct) : _client.UnloadAsync(model, ct),
            token, _clock.GetTimestamp());
        Admit(job);
        var result = await job.Completion.Task.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.Error is { } error) throw new LLMException(error);
    }

    private void Admit(Job job)
    {
        lock (_gate)
        {
            if (_stopping || (_active is not null && (job.Operation is not null || _waiting.Count >= _capacity)))
            {
                _rejected++;
                job.Dispose();
                throw new LLMException(_stopping ? LLMErrorCode.SchedulerShuttingDown :
                    job.Operation is not null ? LLMErrorCode.SchedulerUnavailable : LLMErrorCode.QueueFull);
            }

            if (_active is null)
            {
                Activate(job);
                _wake.Writer.TryWrite(true);
            }
            else
            {
                job.Node = _waiting.AddLast(job);
                _ = WatchQueueAsync(job);
            }
        }
    }

    private void Activate(Job job)
    {
        job.Node = null;
        job.Started = _clock.GetTimestamp();
        job.Status = InferenceRequestStatus.Running;
        _active = job;
        job.Active.TrySetResult(true);
        _ = job.Dequeued.CancelAsync();
    }

    private async Task WatchQueueAsync(Job job)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Dequeued.Token, job.Stop.Token, job.Caller, _shutdown.Token);
        try { await Task.Delay(_queueLimit, _clock, linked.Token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); }
        catch (OperationCanceledException) { }
        lock (_gate)
        {
            if (job.Node is null)
            {
                if (job.Started is null) job.Dispose();
                return;
            }
            _waiting.Remove(job.Node);
            job.Node = null;
            var error = _stopping ? LLMErrorCode.SchedulerShuttingDown :
                linked.IsCancellationRequested ? LLMErrorCode.RequestCancelled : LLMErrorCode.QueueTimeout;
            Finish(job, error, null);
        }
        job.Dispose();
    }

    private async Task WorkAsync()
    {
        await foreach (var signal in _wake.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            while (true)
            {
                Job? job;
                lock (_gate) job = _active;
                if (job is null) break;
                var (error, metrics) = await ExecuteAsync(job).ConfigureAwait(false);
                lock (_gate)
                {
                    Finish(job, error, metrics);
                    _active = null;
                    while (!_stopping && _active is null && _waiting.First is { } first)
                    {
                        _waiting.RemoveFirst();
                        var next = first.Value;
                        next.Node = null;
                        if (next.Caller.IsCancellationRequested || next.Stop.IsCancellationRequested ||
                            _clock.GetElapsedTime(next.Queued) >= _queueLimit)
                        {
                            Finish(next, next.Caller.IsCancellationRequested || next.Stop.IsCancellationRequested
                                ? LLMErrorCode.RequestCancelled : LLMErrorCode.QueueTimeout, null);
                            _ = next.Dequeued.CancelAsync();
                        }
                        else Activate(next);
                    }
                }
                job.Dispose();
            }
        }
    }

    private async Task<(LLMErrorCode?, LLMInferenceMetrics?)> ExecuteAsync(Job job)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(job.Request?.ExecutionSeconds ?? 150), _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Stop.Token, job.Caller, _shutdown.Token, deadline.Token);
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (job.Operation is { } operation)
            {
                await operation(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return (null, null);
            }

            await foreach (var chunk in _client.StreamAsync(job.Request!.Request, token).WithCancellation(token).ConfigureAwait(false))
            {
                // Reasoning is not consumed by application chat or stored in the queue.
                token.ThrowIfCancellationRequested();
                if (chunk.Content.Length > 65536) return (LLMErrorCode.InvalidResponse, null);
                var output = chunk.Thinking is null ? chunk : chunk with { Thinking = null };
                if (!job.Output.Writer.TryWrite(output))
                {
                    using var slow = new CancellationTokenSource(_backpressure, _clock);
                    using var write = CancellationTokenSource.CreateLinkedTokenSource(token, slow.Token);
                    try { await job.Output.Writer.WriteAsync(output, write.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (slow.IsCancellationRequested && !token.IsCancellationRequested)
                    { return (LLMErrorCode.RequestCancelled, null); }
                }
                if (chunk.Done) return (null, chunk.Metrics);
            }
            return (LLMErrorCode.StreamInterrupted, null);
        }
        catch (OperationCanceledException)
        {
            return (_shutdown.IsCancellationRequested ? LLMErrorCode.SchedulerShuttingDown :
                deadline.IsCancellationRequested ? LLMErrorCode.RequestTimeout : LLMErrorCode.RequestCancelled, null);
        }
        catch (LLMException error) { return (error.Code, null); }
        catch (Exception) { return (LLMErrorCode.UnknownError, null); }
    }

    private void Finish(Job job, LLMErrorCode? error, LLMInferenceMetrics? metrics)
    {
        var status = error switch
        {
            null => InferenceRequestStatus.Completed,
            LLMErrorCode.RequestCancelled => InferenceRequestStatus.Cancelled,
            LLMErrorCode.RequestTimeout or LLMErrorCode.QueueTimeout => InferenceRequestStatus.TimedOut,
            LLMErrorCode.SchedulerShuttingDown => InferenceRequestStatus.ShuttingDown,
            _ => InferenceRequestStatus.Failed
        };
        job.Status = status;
        job.Active.TrySetResult(false);
        var now = _clock.GetTimestamp();
        if (status == InferenceRequestStatus.Completed) _completed++;
        else if (status is InferenceRequestStatus.Cancelled or InferenceRequestStatus.ShuttingDown) _cancelled++;
        else _failed++;
        job.Completion.TrySetResult(new(status, error, metrics, _clock.GetElapsedTime(job.Queued, job.Started ?? now),
            job.Started is { } start ? _clock.GetElapsedTime(start, now) : TimeSpan.Zero));
        job.Output.Writer.TryComplete(error is { } code ? new LLMException(code) : null);
    }

    private static async IAsyncEnumerable<LLMStreamChunk> ReadAsync(Job job, [EnumeratorCancellation] CancellationToken token)
    {
        if (Interlocked.Exchange(ref job.HasReader, 1) != 0) throw new InvalidOperationException("An inference stream has one reader.");
        try
        {
            await foreach (var chunk in job.Output.Reader.ReadAllAsync(token).ConfigureAwait(false)) yield return chunk;
        }
        finally
        {
            if (!job.Completion.Task.IsCompleted) await job.CancelAsync().ConfigureAwait(false);
        }
    }

    public async Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            _wake.Writer.TryComplete();
        }
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _worker.ConfigureAwait(false);
        Job[] remaining;
        lock (_gate) remaining = _waiting.ToArray();
        await Task.WhenAll(remaining.Select(job => job.Completion.Task)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }

    private sealed class Job(InferenceRequest? request, Func<CancellationToken, Task>? operation, CancellationToken caller, long queued) : IDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public InferenceRequest? Request { get; } = request;
        public Func<CancellationToken, Task>? Operation { get; } = operation;
        public CancellationToken Caller { get; } = caller;
        public long Queued { get; } = queued;
        public long? Started { get; set; }
        public volatile InferenceRequestStatus Status = InferenceRequestStatus.Waiting;
        public LinkedListNode<Job>? Node { get; set; }
        public CancellationTokenSource Stop { get; } = new();
        public CancellationTokenSource Dequeued { get; } = new();
        public Channel<LLMStreamChunk> Output { get; } = Channel.CreateBounded<LLMStreamChunk>(16);
        public TaskCompletionSource<bool> Active { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<InferenceResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int HasReader;
        public async Task CancelAsync()
        {
            try { await Stop.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
        }
        public void Dispose() { Dequeued.Dispose(); Stop.Dispose(); }
    }
}
