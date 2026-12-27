using Arvi.Application.Abstractions.Audio;
using Arvi.Domain.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Arvi.Windows.Audio;

public sealed class NAudioSpeechPlayback : IAudioPlaybackService, IAudioDiagnosticPlayback
{
    private int _busy;

    public Task<bool> CheckAsync(CancellationToken token) => Task.Run(() =>
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var endpoint = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return endpoint.State == DeviceState.Active;
        }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }, token);

    public Task PlayAsync(SynthesizedAudio audio, float volume, CancellationToken token)
    {
        if (audio.SampleRate != 24000 || audio.Samples.Length is 0 or > 1440000 || volume is not (>= 0 and <= 1))
            throw new ArgumentException("Invalid playback format or volume.");
        return PlayExclusiveAsync(new Samples(audio), volume, token);
    }

    public Task PlayRecordingAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, CancellationToken token)
    {
        if (pcm.IsEmpty || pcm.Length % format.BlockAlign != 0)
            throw new ArgumentException("Recording audio is incomplete.", nameof(pcm));
        return PlayExclusiveAsync(new RecordedSamples(pcm, format).ToSampleProvider(), 0.5f, token);
    }

    private async Task PlayExclusiveAsync(ISampleProvider samples, float volume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Speech playback is already running.");
        try { await Task.Run(() => Play(samples, volume, token), token).ConfigureAwait(false); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private static async Task Play(ISampleProvider samples, float volume, CancellationToken token)
    {
        using var devices = new MMDeviceEnumerator();
        using var endpoint = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var output = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 50);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, result) =>
        {
            if (result.Exception is { } error) completion.TrySetException(error);
            else completion.TrySetResult();
        };
        output.Init(new SampleToWaveProvider(new VolumeSampleProvider(samples) { Volume = volume }));
        token.ThrowIfCancellationRequested();
        output.Play();
        try { await completion.Task.WaitAsync(token).ConfigureAwait(false); }
        finally { output.Stop(); }
    }

    private sealed class RecordedSamples(ReadOnlyMemory<byte> pcm, AudioFormat format) : IWaveProvider
    {
        private int _offset;
        public WaveFormat WaveFormat { get; } = format.Encoding == AudioEncoding.Float
            ? WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels)
            : new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);

        public int Read(byte[] buffer, int offset, int count)
        {
            var length = Math.Min(count, pcm.Length - _offset);
            pcm.Span.Slice(_offset, length).CopyTo(buffer.AsSpan(offset));
            _offset += length;
            return length;
        }
    }

    private sealed class Samples(SynthesizedAudio audio) : ISampleProvider
    {
        private int _offset;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(audio.SampleRate, 1);
        public int Read(float[] buffer, int offset, int count)
        {
            var length = Math.Min(count, audio.Samples.Length - _offset);
            audio.Samples.Span.Slice(_offset, length).CopyTo(buffer.AsSpan(offset));
            _offset += length;
            return length;
        }
    }
}
