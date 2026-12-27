using System.Threading.Channels;
using Arvi.Application.Abstractions.Audio;

namespace Arvi.Application.Services.Voice;

public static class SpeechOutputSession
{
    public static async Task<bool> RunAsync(ITextToSpeechService synthesis, IAudioPlaybackService playback,
        IEnumerable<string> segments, float speed, float volume, Action<SynthesizedAudio> playing, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var queue = Channel.CreateBounded<SynthesizedAudio>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        var producer = Task.Run(ProduceAsync);
        var spoken = false;
        try
        {
            await foreach (var audio in queue.Reader.ReadAllAsync(stop.Token))
            {
                stop.Token.ThrowIfCancellationRequested();
                playing(audio);
                await playback.PlayAsync(audio, volume, stop.Token);
                spoken = true;
            }
            stop.Token.ThrowIfCancellationRequested();
            return spoken;
        }
        finally
        {
            stop.Cancel();
            await producer;
        }

        async Task ProduceAsync()
        {
            try
            {
                foreach (var segment in segments)
                {
                    if (!await queue.Writer.WaitToWriteAsync(stop.Token).ConfigureAwait(false)) break;
                    stop.Token.ThrowIfCancellationRequested();
                    var audio = await synthesis.SynthesizeAsync(segment, speed, stop.Token).ConfigureAwait(false);
                    await queue.Writer.WriteAsync(audio, stop.Token).ConfigureAwait(false);
                }
                queue.Writer.TryComplete();
            }
            catch (Exception error) { queue.Writer.TryComplete(error); }
        }
    }
}
