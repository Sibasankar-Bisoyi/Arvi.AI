using System.Text;
using System.Text.RegularExpressions;

namespace Arvi.Application.Services.Voice;

public sealed class SpeechTextBuffer
{
    public const int SegmentLimit = 240;
    public const int InputLimit = 8192;
    private readonly StringBuilder _line = new();
    private readonly StringBuilder _pending = new();
    private char _fence;
    private int _received;

    public IEnumerable<string> Append(string chunk, bool final, CancellationToken token = default)
    {
        if (chunk.Length > InputLimit - _received)
            throw new ArgumentException("Speech input exceeds 8192 characters.", nameof(chunk));
        _received += chunk.Length;
        foreach (var character in chunk)
        {
            token.ThrowIfCancellationRequested();
            if (character != '\n')
            {
                _line.Append(character);
                continue;
            }
            FlushLine();
            foreach (var segment in Drain(true)) yield return segment;
        }
        if (final)
        {
            FlushLine();
            foreach (var segment in Drain(true)) yield return segment;
            yield break;
        }
        // Hold open Markdown constructs until their line closes.
        if (_fence != 0 || _line.ToString().IndexOfAny(['`', '~', '[', '*', '_', '<', ':', '/']) >= 0) yield break;
        _pending.Append(_line);
        _line.Clear();
        foreach (var segment in Drain(false)) yield return segment;
        // Keep unfinished text raw so a later chunk can complete a URL or Markdown construct.
        _line.Append(_pending);
        _pending.Clear();
    }

    private void FlushLine()
    {
        var line = _line.ToString();
        _line.Clear();
        var marker = line.TrimStart();
        if (marker.StartsWith("```") || marker.StartsWith("~~~"))
        {
            if (_fence == 0) _fence = marker[0];
            else if (_fence == marker[0]) _fence = '\0';
            return;
        }
        if (_fence != 0) return;
        line = Regex.Replace(line, @"!?\[([^\]]*)\]\([^)]*\)", "$1");
        line = Regex.Replace(line, @"https?://\S+|<[^>]*>|^[#>]+\s*|^[-+*]\s+", "");
        line = line.Replace("`", "").Replace("**", "").Replace("__", "");
        line = Regex.Replace(line, @"(?<!\w)[*_](?=\w)|(?<=\w)[*_](?!\w)", "");
        _pending.Append(Regex.Replace(line, @"[\p{Cs}\p{So}\p{Cc}\s]+", " "));
    }

    private IEnumerable<string> Drain(bool flush)
    {
        while (_pending.Length > 0)
        {
            var text = _pending.ToString();
            var limit = Math.Min(text.Length, SegmentLimit);
            var split = 0;
            for (var i = 0; i < limit; i++)
            {
                if (text[i] is not ('.' or '?' or '!')) continue;
                var next = i + 1;
                while (next < limit && text[next] is '.' or '?' or '!' or '"' or '”' or '\'') next++;
                if (next == text.Length && !flush || next < text.Length && !char.IsWhiteSpace(text[next])) continue;
                if (text[i] == '.' && Regex.IsMatch(text[..(i + 1)], @"(?i)\b(?:mr|mrs|ms|dr|prof|vs|e\.g|i\.e|[a-z])\.$"))
                    continue;
                split = next;
                break;
            }
            if (split == 0 && text.Length > SegmentLimit)
            {
                split = text.LastIndexOf(' ', limit - 1);
                if (split <= 0) split = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
            }
            if (split == 0 && flush) split = limit;
            if (split == 0) yield break;
            var segment = Regex.Replace(text[..split].Trim(), @"\s+", " ");
            _pending.Remove(0, split);
            if (segment.Length > 0) yield return segment;
        }
    }
}
