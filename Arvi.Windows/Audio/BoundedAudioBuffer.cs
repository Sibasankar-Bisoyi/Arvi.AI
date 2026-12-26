using System.Threading.Channels;
using Arvi.Domain.Audio;

namespace Arvi.Windows.Audio;

// Drop the oldest frame to bound latency. The reader detects the gap by sequence.
internal sealed class BoundedAudioBuffer
{
    private readonly Channel<AudioFrame> _frames;
    private long _dropped;
    private long _sequence;
    public int Count => _frames.Reader.Count;
    public long Dropped => Interlocked.Read(ref _dropped);

    internal BoundedAudioBuffer(int capacity)
    {
        _frames = Channel.CreateBounded<AudioFrame>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = true
        }, _ => Interlocked.Increment(ref _dropped));
    }

    public void Write(byte[] owned, bool discontinuity) =>
        _frames.Writer.TryWrite(new(_sequence++, owned, discontinuity));

    public async IAsyncEnumerable<AudioFrame> ReadAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var expected = 0L;
        await foreach (var frame in _frames.Reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            yield return frame with { Discontinuity = frame.Discontinuity || frame.Sequence != expected };
            expected = frame.Sequence + 1;
        }
    }

    public void Clear()
    {
        _frames.Writer.TryComplete();
        while (_frames.Reader.TryRead(out _)) { }
    }
}
