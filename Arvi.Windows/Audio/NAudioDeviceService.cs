using Arvi.Application.Abstractions.Audio;
using Arvi.Domain.Audio;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

using Microsoft.Extensions.Logging;

namespace Arvi.Windows.Audio;

internal interface IAudioInput : IDisposable
{
    string EndpointId { get; }
    string? EndpointName => null;
    AudioFormat Format { get; }
    event Action<byte[], int>? Data;
    event Action<Exception?>? Ended;
    void Start();
}

public sealed class NAudioDeviceService : IAudioDeviceService, IDisposable
{
    private readonly object _gate = new();
    private readonly Notifications _notifications;
    private MMDeviceEnumerator? _enumerator;
    private bool _disposed;
    public event EventHandler? DevicesChanged;

    public NAudioDeviceService(ILogger<NAudioDeviceService>? logger = null) =>
        _notifications = new(kind =>
        {
            logger?.LogDebug(198, "Windows audio endpoint notification {NotificationType}", kind);
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        });

    private MMDeviceEnumerator GetEnumerator()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_enumerator is not null) return _enumerator;
        var created = new MMDeviceEnumerator();
        try { Marshal.ThrowExceptionForHR(created.RegisterEndpointNotificationCallback(_notifications)); }
        catch { created.Dispose(); throw; }
        return _enumerator = created;
    }

    public Task<IReadOnlyList<AudioDevice>> ListAsync(CancellationToken token = default) =>
        Task.Run<IReadOnlyList<AudioDevice>>(() =>
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                var enumerator = GetEnumerator();
                using var defaultDevice = GetDefault(enumerator);
                var result = new List<AudioDevice>();
                foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.All))
                {
                    using (device)
                    {
                        token.ThrowIfCancellationRequested();
                        var active = device.State == DeviceState.Active;
                        result.Add(new(device.ID, device.FriendlyName, active, device.ID == defaultDevice?.ID));
                    }
                }
                return result;
            }
        }, token);

    private static MMDevice? GetDefault(MMDeviceEnumerator enumerator)
    {
        try { return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia); }
        catch (COMException error) when (error.HResult == unchecked((int)0x80070490))
        {
            return null;
        }
    }

    internal IAudioInput Open(string? endpointId)
    {
        lock (_gate)
        {
            var enumerator = GetEnumerator();
            var device = endpointId is null ? GetDefault(enumerator) : enumerator.GetDevice(endpointId);
            if (device is null) throw new AudioDeviceUnavailableException();
            try
            {
                if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Capture)
                    throw new AudioDeviceUnavailableException();
                return new Input(device);
            }
            catch { device.Dispose(); throw; }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_enumerator is not { } enumerator) return;
            try { enumerator.UnregisterEndpointNotificationCallback(_notifications); }
            finally { enumerator.Dispose(); _enumerator = null; }
        }
    }

    private sealed class Notifications(Action<string> changed) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => changed("StateChanged");
        public void OnDeviceAdded(string deviceId) => changed("Added");
        public void OnDeviceRemoved(string deviceId) => changed("Removed");
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Capture && role == Role.Multimedia) changed("DefaultCaptureChanged");
        }
        public void OnPropertyValueChanged(string deviceId, PropertyKey key) => changed("PropertyChanged");
    }

    private sealed class Input : IAudioInput
    {
        private readonly MMDevice _device;
        private readonly WasapiCapture _capture;
        public string EndpointId { get; }
        public string EndpointName { get; }
        public AudioFormat Format { get; }
        public event Action<byte[], int>? Data;
        public event Action<Exception?>? Ended;

        public Input(MMDevice device)
        {
            _device = device;
            EndpointId = device.ID;
            EndpointName = device.FriendlyName;
            _capture = new WasapiCapture(device, true, 20);
            try
            {
                var format = _capture.WaveFormat;
                var encoding = format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat().Encoding : format.Encoding;
                Format = new(format.SampleRate, format.Channels, format.BitsPerSample, encoding switch
                {
                    WaveFormatEncoding.IeeeFloat => AudioEncoding.Float,
                    WaveFormatEncoding.Pcm => AudioEncoding.Pcm,
                    _ => throw new NotSupportedException()
                });
                if (format.BlockAlign != Format.BlockAlign) throw new NotSupportedException();
                _capture.DataAvailable += OnData;
                _capture.RecordingStopped += OnStopped;
            }
            catch { _capture.Dispose(); throw; }
        }

        public void Start() => _capture.StartRecording();
        private void OnData(object? sender, WaveInEventArgs args) => Data?.Invoke(args.Buffer, args.BytesRecorded);
        private void OnStopped(object? sender, StoppedEventArgs args) => Ended?.Invoke(args.Exception);

        public void Dispose()
        {
            _capture.DataAvailable -= OnData;
            _capture.RecordingStopped -= OnStopped;
            try { _capture.Dispose(); }
            finally { _device.Dispose(); }
        }
    }
}

internal sealed class AudioDeviceUnavailableException : Exception;
