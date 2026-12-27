using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;
using Microsoft.Extensions.Logging;

namespace Arvi.Windows.Audio;

public sealed class MicrophoneCaptureService : IMicrophoneCaptureService, IAsyncDisposable, IDisposable
{
    private readonly IAudioDeviceService _devices;
    private readonly Func<string?, IAudioInput> _open;
    private readonly ILogger<MicrophoneCaptureService>? _logger;
    private readonly SemaphoreSlim _lifecycle = new(1);
    private MicrophonePreferences _preferences = new();
    private AudioCaptureStatus _status = new(AudioCaptureState.Disabled);
    private Session? _session;
    private bool _disposed;

    public MicrophoneCaptureService(NAudioDeviceService devices, ILogger<MicrophoneCaptureService>? logger = null)
        : this(devices, devices.Open, logger) { }

    internal MicrophoneCaptureService(IAudioDeviceService devices, Func<string?, IAudioInput> open,
        ILogger<MicrophoneCaptureService>? logger = null)
    {
        _devices = devices;
        _open = open;
        _logger = logger;
        devices.DevicesChanged += DevicesChanged;
    }

    public AudioCaptureStatus Status
    {
        get
        {
            var status = Volatile.Read(ref _status);
            var session = Volatile.Read(ref _session);
            return session is null ? status : status with
            {
                DroppedFrames = session.Dropped + session.Output.Dropped,
                BufferedFrames = session.Output.Count,
                Peak = status.State == AudioCaptureState.Capturing ? Volatile.Read(ref session.Peak) : 0
            };
        }
    }

    public async Task ConfigureAsync(MicrophonePreferences preferences, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!preferences.IsValid) throw new ArgumentException("Invalid microphone preference.", nameof(preferences));
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_preferences == preferences) return;
            _preferences = preferences;
            await StopCoreAsync("PreferencesChanged").ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    public async Task StartAsync(CancellationToken token = default)
    {
        Task started;
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_preferences.Enabled || _preferences.Muted || _session is { Work.IsCompleted: false }) return;
            await StopCoreAsync("RestartCleanup").ConfigureAwait(false);
            SetState(AudioCaptureState.Starting);
            var session = new Session(_preferences.EndpointId, token);
            Volatile.Write(ref _session, session);
            session.Work = Task.Run(() => CaptureAsync(session));
            started = session.Started.Task;
        }
        finally { _lifecycle.Release(); }
        await started.ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try { if (!_disposed) await StopCoreAsync("ExplicitStop").ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private async Task StopCoreAsync(string reason)
    {
        if (_session is { } session)
        {
            if (!session.Work.IsCompleted) SetState(AudioCaptureState.Stopping);
            CancelCapture(session, reason);
            await session.Work.ConfigureAwait(false);
            var dropped = session.Dropped + session.Output.Dropped;
            Volatile.Write(ref _session, null);
            session.Retire();
            SetIdle(dropped);
        }
        else SetIdle(Status.DroppedFrames);
    }

    private void CancelCapture(Session session, string reason)
    {
        if (session.Token.IsCancellationRequested) return;
        _logger?.LogInformation(190, "Microphone capture {CaptureSession} cancellation requested by {Origin}", session.Id, reason);
        session.Cancel.Cancel();
    }

    private async Task CaptureAsync(Session session)
    {
        var token = session.Token;
        Exception? failure = null;
        try
        {
            token.ThrowIfCancellationRequested();
            using var input = _open(session.RequestedId);
            Volatile.Write(ref session.EndpointId, input.EndpointId);
            var converter = new AudioFormatConverter(input.Format);
            input.Data += session.Enqueue;
            input.Ended += session.End;
            try
            {
                token.ThrowIfCancellationRequested();
                input.Start();
                token.ThrowIfCancellationRequested();
                SetState(AudioCaptureState.Capturing);
                _logger?.LogInformation(191, "Microphone capture {CaptureSession} started", session.Id);
                session.Started.TrySetResult();
                var expected = 0L;
                var discontinuity = false;
                await foreach (var packet in session.Raw.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    if (packet.Sequence != expected)
                    {
                        converter.Reset();
                        discontinuity = true;
                    }
                    expected = packet.Sequence + 1;
                    converter.Convert(packet.Bytes, frame =>
                    {
                        if (token.IsCancellationRequested) return;
                        var peak = 0;
                        for (var offset = 0; offset < frame.Length; offset += 2)
                            peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(offset))));
                        Volatile.Write(ref session.Peak, peak / 32768d);
                        session.Output.Write(frame, discontinuity);
                        discontinuity = false;
                    });
                }
                failure = new AudioDeviceUnavailableException();
            }
            finally
            {
                input.Data -= session.Enqueue;
                input.Ended -= session.End;
                converter.Reset();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _logger?.LogDebug(192, "Microphone capture {CaptureSession} observed capture token cancellation", session.Id);
        }
        catch (Exception error) { failure = error; }
        finally
        {
            session.Raw.Writer.TryComplete();
            while (session.Raw.Reader.TryRead(out _)) { }
            if (session.DeviceLost)
                SetState(AudioCaptureState.DeviceUnavailable, "The selected microphone changed or disconnected. Start a new test when it is available.");
            else if (token.IsCancellationRequested && Status.State != AudioCaptureState.Stopping)
                SetIdle();
            else if (failure is not null)
                ReportFailure(failure);
            session.Output.Clear();
            _logger?.LogInformation(193,
                "Microphone capture {CaptureSession} stopped and audio channels completed. State {State}, origin {Origin}, failure code {FailureCode}",
                session.Id, (int)Status.State, session.DeviceLost ? "DeviceChanged" :
                    session.ParentToken.IsCancellationRequested ? "ParentCancellation" :
                    token.IsCancellationRequested ? "CaptureCancellation" : "CaptureEnded", failure?.HResult);
            session.Started.TrySetResult();
        }
    }

    private void ReportFailure(Exception error)
    {
        if (error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005))
            SetState(AudioCaptureState.Faulted, "Microphone access was denied. Check Windows microphone privacy settings.");
        else if (error is AudioDeviceUnavailableException || error.HResult is unchecked((int)0x88890004) or unchecked((int)0x80070490))
            SetState(AudioCaptureState.DeviceUnavailable, "The selected microphone is unavailable.");
        else if (error is NotSupportedException)
            SetState(AudioCaptureState.Faulted, "This microphone audio format is unsupported.");
        else if (error.HResult == unchecked((int)0x8889000A))
            SetState(AudioCaptureState.Faulted, "The microphone is in use. Close the app using it and try again.");
        else
            SetState(AudioCaptureState.Faulted, "Windows could not initialize the microphone. Check it in Windows Sound settings and try again.");
    }

    private void SetState(AudioCaptureState state, string? error = null) =>
        Volatile.Write(ref _status, new(state, error));

    private void SetIdle(long dropped = 0) => Volatile.Write(ref _status, new(
        !_preferences.Enabled ? AudioCaptureState.Disabled : _preferences.Muted ? AudioCaptureState.Muted : AudioCaptureState.Stopped,
        DroppedFrames: dropped));

    public async IAsyncEnumerable<AudioFrame> ReadFramesAsync([EnumeratorCancellation] CancellationToken token = default)
    {
        var session = Volatile.Read(ref _session);
        if (session is null) yield break;
        if (!session.TryAcquireReader()) yield break;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, session.Token);
            await using var frames = session.Output.ReadAsync(linked.Token).GetAsyncEnumerator();
            while (true)
            {
                bool next;
                try { next = await frames.MoveNextAsync().ConfigureAwait(false); }
                catch (OperationCanceledException) when (session.Token.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    _logger?.LogDebug(194, "Audio reader for capture {CaptureSession} cancelled by capture", session.Id);
                    next = false;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    _logger?.LogDebug(195, "Audio reader for capture {CaptureSession} cancelled by reader token", session.Id);
                    yield break;
                }
                if (token.IsCancellationRequested) yield break;
                if (!next || !ReferenceEquals(session, Volatile.Read(ref _session)) || session.Token.IsCancellationRequested)
                {
                    try { await session.Work.WaitAsync(token).ConfigureAwait(false); }
                    catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
                    {
                        _logger?.LogDebug(195, "Audio reader for capture {CaptureSession} cancelled while closing", session.Id);
                    }
                    yield break;
                }
                yield return frames.Current;
            }
        }
        finally { session.ReleaseReader(); }
    }

    private void DevicesChanged(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _session) is { Work.IsCompleted: false } session)
        {
            Interlocked.Increment(ref session.DeviceRevision);
            _ = CheckDeviceAsync(session);
        }
    }

    private async Task CheckDeviceAsync(Session session)
    {
        if (Interlocked.Exchange(ref session.Checking, 1) != 0) return;
        var revision = Volatile.Read(ref session.DeviceRevision);
        try
        {
            var devices = await _devices.ListAsync(session.Token).ConfigureAwait(false);
            await _lifecycle.WaitAsync(session.Token).ConfigureAwait(false);
            try
            {
                if (!ReferenceEquals(_session, session) || session.Work.IsCompleted ||
                    Volatile.Read(ref session.EndpointId) is not { } endpoint) return;
                if (devices.Any(device => device.Available && device.Id == endpoint &&
                    (session.RequestedId is not null || device.IsDefault))) return;
                session.DeviceLost = true;
                CancelCapture(session, "DeviceChanged");
            }
            finally { _lifecycle.Release(); }
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            _logger?.LogDebug(196, "Endpoint check for capture {CaptureSession} cancelled", session.Id);
        }
        catch (Exception error)
        {
            _logger?.LogWarning(197, "Endpoint check for capture {CaptureSession} failed with code {FailureCode}",
                session.Id, error.HResult);
        }
        finally
        {
            Interlocked.Exchange(ref session.Checking, 0);
            if (!session.Token.IsCancellationRequested && revision != Volatile.Read(ref session.DeviceRevision))
                _ = CheckDeviceAsync(session);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            _devices.DevicesChanged -= DevicesChanged;
            _preferences = new();
            await StopCoreAsync("Shutdown").ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class Session
    {
        public Session(string? requestedId, CancellationToken token)
        {
            RequestedId = requestedId;
            ParentToken = token;
            Cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            Token = Cancel.Token;
            Raw = Channel.CreateBounded<(long, byte[])>(
                new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest },
                _ => Interlocked.Increment(ref _dropped));
        }
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Cancel;
        public CancellationToken Token { get; }
        public string? RequestedId { get; }
        public string? EndpointId;
        public Task Work = Task.CompletedTask;
        public volatile bool DeviceLost;
        public int Checking;
        public int DeviceRevision;
        public Guid Id { get; } = Guid.NewGuid();
        public CancellationToken ParentToken { get; }
        private readonly object _readerGate = new();
        private bool _readerActive;
        private bool _retired;

        public bool TryAcquireReader()
        {
            lock (_readerGate)
            {
                if (_retired) return false;
                if (_readerActive)
                    throw new InvalidOperationException("This microphone session already has a frame consumer.");
                return _readerActive = true;
            }
        }

        public void ReleaseReader()
        {
            lock (_readerGate)
            {
                _readerActive = false;
                if (_retired) Cancel.Dispose();
            }
        }

        public void Retire()
        {
            lock (_readerGate)
            {
                _retired = true;
                if (!_readerActive) Cancel.Dispose();
            }
        }
        public double Peak;
        private long _sequence;
        private long _dropped;
        public long Dropped => Interlocked.Read(ref _dropped);
        public readonly BoundedAudioBuffer Output = new(50);
        public Channel<(long Sequence, byte[] Bytes)> Raw { get; }

        public void Enqueue(byte[] buffer, int count)
        {
            if (Token.IsCancellationRequested || count <= 0) return;
            var sequence = _sequence++;
            if (count > 256 * 1024 || count > buffer.Length)
            {
                Interlocked.Increment(ref _dropped);
                return;
            }
            Raw.Writer.TryWrite((sequence, buffer.AsSpan(0, count).ToArray()));
        }

        public void End(Exception? failure) =>
            Raw.Writer.TryComplete(failure ?? new AudioDeviceUnavailableException());
    }
}
