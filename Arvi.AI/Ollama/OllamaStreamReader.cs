using System.Text;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;

namespace Arvi.AI.Ollama;

internal sealed class OllamaStreamReader(Stream stream, int maxChars, int maxBytes) : IDisposable
{
    private readonly StreamReader _reader = new(stream, new UTF8Encoding(false, true), false, 4096, leaveOpen: true);
    private readonly char[] _buffer = new char[4096];
    private int _offset, _length, _total;

    public async Task<string?> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var line = new StringBuilder();
        while (true)
        {
            if (_offset == _length)
            {
                _length = await _reader.ReadAsync(_buffer.AsMemory(), token).ConfigureAwait(false);
                _offset = 0;
                if (_length == 0) return line.Length == 0 ? null : line.ToString();
                _total += Encoding.UTF8.GetByteCount(_buffer.AsSpan(0, _length));
                if (_total > maxBytes) throw new LLMException(LLMErrorCode.InvalidResponse);
            }
            var end = Array.IndexOf(_buffer, '\n', _offset, _length - _offset);
            var count = (end < 0 ? _length : end) - _offset;
            if (line.Length + count > maxChars) throw new LLMException(LLMErrorCode.InvalidResponse);
            line.Append(_buffer, _offset, count);
            _offset += count;
            if (end >= 0)
            {
                _offset++;
                return line.ToString();
            }
        }
    }

    public void Dispose() => _reader.Dispose();
}
