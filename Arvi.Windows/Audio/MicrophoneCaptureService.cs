using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;
using Microsoft.Extensions.Logging;

namespace Arvi.Windows.Audio;

public sealed class MicrophoneCaptureService : IMicrophoneCaptureService, IAudioDiagnosticCapture, IAsyncDisposable, IDisposable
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
            return session is null ? status : session.Snapshot(status);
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

    public async Task StartAsync(CancellationToken token = default) =>
        await StartSessionAsync(token, diagnostic: false).ConfigureAwait(false);

    private async Task<Session?> StartSessionAsync(CancellationToken token, bool diagnostic)
    {
        Session session;
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_preferences.Enabled || _preferences.Muted || _session is { Work.IsCompleted: false }) return null;
            await StopCoreAsync("RestartCleanup").ConfigureAwait(false);
            SetState(AudioCaptureState.Starting);
            session = new Session(_preferences.EndpointId, token) { Diagnostic = diagnostic };
            Volatile.Write(ref _session, session);
            session.Work = Task.Run(() => CaptureAsync(session));
        }
        finally { _lifecycle.Release(); }
        await session.Started.Task.ConfigureAwait(false);
        return session;
    }

    public async Task<AudioDiagnosticRecording> RecordAsync(CancellationToken stop, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop, token);
        limit.CancelAfter(TimeSpan.FromSeconds(AudioDiagnosticRecording.MaximumSeconds));
        Session? session = null;
        AudioDiagnosticRecording? recording = null;
        var keep = false;
        try
        {
            session = await StartSessionAsync(limit.Token, diagnostic: true).ConfigureAwait(false);
            if (session is null) throw new InvalidOperationException("Microphone access is off, muted, or in use.");
            recording = session.Recording;
            if (recording is null) throw new InvalidOperationException(Status.Error ?? "The microphone did not start.");
            await foreach (var frame in ReadSessionFramesAsync(session, limit.Token).ConfigureAwait(false))
            {
                recording.AddFrame(frame);
                if (recording.FrameCount == AudioDiagnosticRecording.MaximumSeconds * 50) break;
            }
            token.ThrowIfCancellationRequested();
            var status = Status;
            if (status.Error is { } error) throw new InvalidOperationException(error);
            if (recording.FrameCount == 0) throw new InvalidOperationException("No complete microphone frames arrived.");
            keep = true;
            return recording;
        }
        finally
        {
            if (session is not null)
            {
                await _lifecycle.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (ReferenceEquals(_session, session))
                    {
                        await StopCoreAsync("DiagnosticRecordingEnded").ConfigureAwait(false);
                        if (keep) recording!.CaptureStatus = Status;
                    }
                }
                finally { _lifecycle.Release(); }
            }
            if (!keep) recording?.Dispose();
        }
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
            var final = session.Snapshot(new(IdleState));
            Volatile.Write(ref _status, final);
            Volatile.Write(ref _session, null);
            session.Retire();
        }
        else SetIdle();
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
            session.SetFormat(input.EndpointName, input.Format);
            var converter = new AudioFormatConverter(input.Format);
            if (session.Diagnostic) session.Recording = new(input.Format);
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
                        session.Measure(frame);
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
            else if (token.IsCancellationRequested && Volatile.Read(ref _status).State != AudioCaptureState.Stopping)
                SetIdle();
            else if (failure is not null)
                ReportFailure(failure);
            session.Output.Clear();
            _logger?.LogInformation(193,
                "Microphone capture {CaptureSession} stopped and audio channels completed. State {State}, origin {Origin}, failure code {FailureCode}",
                session.Id, (int)Volatile.Read(ref _status).State, session.DeviceLost ? "DeviceChanged" :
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

    private AudioCaptureState IdleState => !_preferences.Enabled ? AudioCaptureState.Disabled :
        _preferences.Muted ? AudioCaptureState.Muted : AudioCaptureState.Stopped;

    private void SetIdle() => Volatile.Write(ref _status, Volatile.Read(ref _status) with { State = IdleState, Error = null });

    public async IAsyncEnumerable<AudioFrame> ReadFramesAsync([EnumeratorCancellation] CancellationToken token = default)
    {
        var session = Volatile.Read(ref _session);
        if (session is null || session.Diagnostic) yield break;
        await foreach (var frame in ReadSessionFramesAsync(session, token).ConfigureAwait(false)) yield return frame;
    }

    private async IAsyncEnumerable<AudioFrame> ReadSessionFramesAsync(Session session,
        [EnumeratorCancellation] CancellationToken token)
    {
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
                var frame = frames.Current;
                session.CountConsumed(frame.Discontinuity);
                yield return frame;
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
        public bool Diagnostic { get; init; }
        public AudioDiagnosticRecording? Recording { get; set; }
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
        private readonly object _metricsGate = new();
        private string? _endpointName;
        private AudioFormat? _nativeFormat;
        private long _callbacks, _inputBytes, _produced, _consumed, _silentFrames, _discontinuities;
        private long _lastFrame;
        private double _peak, _rms, _sessionPeak, _sumMeanSquares;
        private long _sequence;
        private long _dropped;
        public readonly BoundedAudioBuffer Output = new(50);
        public Channel<(long Sequence, byte[] Bytes)> Raw { get; }

        public void SetFormat(string? name, AudioFormat format)
        {
            lock (_metricsGate)
            {
                _endpointName = name;
                _nativeFormat = format;
            }
        }

        public void Measure(ReadOnlySpan<byte> frame)
        {
            var peak = 0;
            var squares = 0L;
            for (var offset = 0; offset < frame.Length; offset += 2)
            {
                var sample = (int)BinaryPrimitives.ReadInt16LittleEndian(frame[offset..]);
                peak = Math.Max(peak, Math.Abs(sample));
                squares += sample * sample;
            }
            var meanSquare = squares / (frame.Length / 2d * 32768d * 32768d);
            lock (_metricsGate)
            {
                _peak = peak / 32768d;
                _rms = Math.Sqrt(meanSquare);
                _sessionPeak = Math.Max(_sessionPeak, _peak);
                _sumMeanSquares += meanSquare;
                _produced++;
                _lastFrame = Stopwatch.GetTimestamp();
                if (_rms < 0.001) _silentFrames++;
            }
        }

        public void CountConsumed(bool discontinuity)
        {
            Interlocked.Increment(ref _consumed);
            if (discontinuity) Interlocked.Increment(ref _discontinuities);
        }

        public AudioCaptureStatus Snapshot(AudioCaptureStatus status)
        {
            lock (_metricsGate)
            {
                var droppedPackets = Interlocked.Read(ref _dropped);
                var droppedFrames = Output.Dropped;
                var liveLevel = status.State == AudioCaptureState.Capturing && _produced != 0 &&
                    Stopwatch.GetElapsedTime(_lastFrame) < TimeSpan.FromMilliseconds(250);
                return status with
                {
                    Peak = liveLevel ? _peak : 0,
                    BufferedFrames = Output.Count,
                    DroppedFrames = droppedPackets + droppedFrames,
                    Metrics = new(Volatile.Read(ref EndpointId) ?? RequestedId, _endpointName, _nativeFormat,
                        Interlocked.Read(ref _callbacks), Interlocked.Read(ref _inputBytes), _produced,
                        Interlocked.Read(ref _consumed), Raw.Reader.Count, droppedPackets, droppedFrames,
                        Interlocked.Read(ref _discontinuities), liveLevel ? _rms : 0,
                        _produced == 0 ? 0 : Math.Sqrt(_sumMeanSquares / _produced), _sessionPeak, _silentFrames)
                };
            }
        }

        public void Enqueue(byte[] buffer, int count)
        {
            if (Token.IsCancellationRequested) return;
            Interlocked.Increment(ref _callbacks);
            if (count <= 0) return;
            Interlocked.Add(ref _inputBytes, count);
            var sequence = _sequence++;
            if (count > 256 * 1024 || count > buffer.Length)
            {
                Interlocked.Increment(ref _dropped);
                return;
            }
            Recording?.AddOriginal(buffer.AsSpan(0, count));
            Raw.Writer.TryWrite((sequence, buffer.AsSpan(0, count).ToArray()));
        }

        public void End(Exception? failure) =>
            Raw.Writer.TryComplete(failure ?? new AudioDeviceUnavailableException());
    }
}
