using System.Buffers.Binary;
using Arvi.Application.Abstractions.Audio;
using Arvi.Domain.Audio;
using NAudio.Dsp;

namespace Arvi.Windows.Audio;

public sealed class AudioFormatConverter : IAudioFormatConverter
{
    private readonly AudioFormat _format;
    private readonly byte[] _partial;
    private readonly float[] _samples = new float[1024];
    private readonly float[] _output;
    private readonly WdlResampler? _resampler;
    private byte[] _frame;
    private int _partialCount, _count, _written;

    public AudioFormatConverter(AudioFormat input, int frameMilliseconds = 20)
    {
        if (input.SampleRate is < 8000 or > 192000 || input.Channels is < 1 or > 8 ||
            (input.Encoding, input.BitsPerSample) is not ((AudioEncoding.Float, 32) or
                (AudioEncoding.Pcm, 16 or 24 or 32)))
            throw new NotSupportedException("Unsupported microphone audio format.");
        if (frameMilliseconds is < 5 or > 100)
            throw new ArgumentOutOfRangeException(nameof(frameMilliseconds));
        _format = input;
        _partial = new byte[input.BlockAlign];
        _frame = new byte[frameMilliseconds * 32];
        _output = new float[(int)Math.Ceiling(_samples.Length * 16000d / input.SampleRate) + 128];
        if (input.SampleRate != 16000)
        {
            _resampler = new WdlResampler();
            _resampler.SetMode(true, 0, true);
            _resampler.SetFeedMode(true);
            _resampler.SetRates(input.SampleRate, 16000);
        }
    }

    public void Convert(ReadOnlySpan<byte> input, Action<byte[]> publish)
    {
        if (_format == AudioFormat.Speech)
        {
            CopyPcm(input, publish);
            return;
        }
        while (!input.IsEmpty)
        {
            if (_partialCount != 0 || input.Length < _partial.Length)
            {
                var take = Math.Min(input.Length, _partial.Length - _partialCount);
                input[..take].CopyTo(_partial.AsSpan(_partialCount));
                input = input[take..];
                _partialCount += take;
                if (_partialCount != _partial.Length) break;
                _partialCount = 0;
                AddSample(_partial);
            }
            else
            {
                AddSample(input[.._partial.Length]);
                input = input[_partial.Length..];
            }
            if (_count == _samples.Length) Process(publish);
        }
        if (_count != 0) Process(publish);
    }

    private void CopyPcm(ReadOnlySpan<byte> input, Action<byte[]> publish)
    {
        while (!input.IsEmpty)
        {
            var count = Math.Min(input.Length, _frame.Length - _written);
            input[..count].CopyTo(_frame.AsSpan(_written));
            input = input[count..];
            _written += count;
            if (_written == _frame.Length) PublishFrame(publish);
        }
    }

    private void AddSample(ReadOnlySpan<byte> sample)
    {
        var sum = 0d;
        var width = _format.BitsPerSample / 8;
        for (var offset = 0; offset < sample.Length; offset += width)
        {
            var value = (_format.Encoding, width) switch
            {
                (AudioEncoding.Float, _) => BinaryPrimitives.ReadSingleLittleEndian(sample[offset..]),
                (_, 2) => BinaryPrimitives.ReadInt16LittleEndian(sample[offset..]) / 32768d,
                (_, 3) => ((sample[offset] | sample[offset + 1] << 8 | sample[offset + 2] << 16) << 8) / 2147483648d,
                _ => BinaryPrimitives.ReadInt32LittleEndian(sample[offset..]) / 2147483648d
            };
            if (double.IsFinite(value)) sum += Math.Clamp(value, -1, 1);
        }
        _samples[_count++] = (float)(sum / _format.Channels);
    }

    private void Process(Action<byte[]> publish)
    {
        ReadOnlySpan<float> samples = _samples.AsSpan(0, _count);
        if (_resampler is { } resampler)
        {
            if (resampler.ResamplePrepare(_count, 1, out var buffer, out var offset) != _count)
                throw new InvalidOperationException("Audio resampler could not accept the input.");
            samples.CopyTo(buffer.AsSpan(offset));
            samples = _output.AsSpan(0, resampler.ResampleOut(_output, 0, _count, _output.Length, 1));
        }
        foreach (var value in samples)
        {
            var pcm = (short)Math.Clamp(Math.Round(value * 32768), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(_frame.AsSpan(_written), pcm);
            _written += 2;
            if (_written == _frame.Length) PublishFrame(publish);
        }
        _count = 0;
    }

    private void PublishFrame(Action<byte[]> publish)
    {
        var completed = _frame;
        _frame = new byte[completed.Length];
        _written = 0;
        publish(completed);
    }

    public void Reset()
    {
        _resampler?.Reset();
        _partialCount = _count = _written = 0;
        Array.Clear(_partial);
        Array.Clear(_frame);
        Array.Clear(_samples);
        Array.Clear(_output);
    }
}
