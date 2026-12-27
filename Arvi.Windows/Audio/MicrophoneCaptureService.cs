using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

namespace Arvi.Windows.Audio;

public sealed class MicrophoneCaptureService : IMicrophoneCaptureService, IAsyncDisposable, IDisposable
{
    private readonly IAudioDeviceService _devices;
    private readonly Func<string?, IAudioInput> _open;
    private readonly SemaphoreSlim _lifecycle = new(1);
    private MicrophonePreferences _preferences = new();
    private AudioCaptureStatus _status = new(AudioCaptureState.Disabled);
    private Session? _session;
    private bool _disposed;

    public MicrophoneCaptureService(NAudioDeviceService devices) : this(devices, devices.Open) { }

    internal MicrophoneCaptureService(IAudioDeviceService devices, Func<string?, IAudioInput> open)
    {
        _devices = devices;
        _open = open;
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
            await StopCoreAsync().ConfigureAwait(false);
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
            await StopCoreAsync().ConfigureAwait(false);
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
        try { if (!_disposed) await StopCoreAsync().ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private async Task StopCoreAsync()
    {
        if (_session is { } session)
        {
            if (!session.Work.IsCompleted) SetState(AudioCaptureState.Stopping);
            session.Cancel.Cancel();
            await session.Work.ConfigureAwait(false);
            var dropped = session.Dropped + session.Output.Dropped;
            Volatile.Write(ref _session, null);
            session.Cancel.Dispose();
            SetIdle(dropped);
        }
        else SetIdle(Status.DroppedFrames);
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
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { failure = error; }
        finally
        {
            session.Raw.Writer.TryComplete();
            while (session.Raw.Reader.TryRead(out _)) { }
            session.Output.Clear();
            if (session.DeviceLost)
                SetState(AudioCaptureState.DeviceUnavailable, "The selected microphone changed or disconnected. Start a new test when it is available.");
            else if (token.IsCancellationRequested && Status.State != AudioCaptureState.Stopping)
                SetIdle();
            else if (failure is not null && !token.IsCancellationRequested)
                ReportFailure(failure);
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
        if (Interlocked.CompareExchange(ref session.Consumer, 1, 0) != 0)
            throw new InvalidOperationException("This microphone session already has a frame consumer.");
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
                    next = false;
                }
                if (!next || !ReferenceEquals(session, Volatile.Read(ref _session)) || session.Token.IsCancellationRequested)
                {
                    if (session.DeviceLost)
                        await session.Work.WaitAsync(token).ConfigureAwait(false);
                    yield break;
                }
                yield return frames.Current;
            }
        }
        finally { Volatile.Write(ref session.Consumer, 0); }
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
                session.Cancel.Cancel();
            }
            finally { _lifecycle.Release(); }
        }
        catch (Exception) when (session.Token.IsCancellationRequested) { }
        catch (Exception)
        {
            // An inventory error is not proof that the current endpoint disconnected.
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
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class Session
    {
        public Session(string? requestedId, CancellationToken token)
        {
            RequestedId = requestedId;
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
        public int Consumer;
        public double Peak;
        private long _sequence;
        private long _dropped;
        public long Dropped => Interlocked.Read(ref _dropped);
        public readonly BoundedAudioBuffer Output = new(50);
        public Channel<(long Sequence, byte[] Bytes)> Raw { get; }

        public void Enqueue(byte[] buffer, int count)
        {
            if (Cancel.IsCancellationRequested || count <= 0) return;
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
