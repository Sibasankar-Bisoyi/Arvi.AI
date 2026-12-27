using Arvi.Application.Abstractions.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Arvi.Windows.Audio;

public sealed class NAudioSpeechPlayback : IAudioPlaybackService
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

    public async Task PlayAsync(SynthesizedAudio audio, float volume, CancellationToken token)
    {
        if (audio.SampleRate != 24000 || audio.Samples.Length is 0 or > 1440000 || volume is not (>= 0 and <= 1))
            throw new ArgumentException("Invalid playback format or volume.");
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Speech playback is already running.");
        try { await Task.Run(() => Play(audio, volume, token), token).ConfigureAwait(false); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private static async Task Play(SynthesizedAudio audio, float volume, CancellationToken token)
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
        output.Init(new SampleToWaveProvider(new VolumeSampleProvider(new Samples(audio)) { Volume = volume }));
        token.ThrowIfCancellationRequested();
        output.Play();
        try { await completion.Task.WaitAsync(token).ConfigureAwait(false); }
        finally { output.Stop(); }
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
