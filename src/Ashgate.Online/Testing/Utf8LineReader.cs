using System.Text;

namespace Ashgate.Online.Testing;

/// <summary>
/// Turns one pipe's output, read in chunks, into lines. One UTF-8 decoder per pipe keeps a character whose bytes a chunk edge
/// splits until its last byte arrives, so non-ASCII text (chat lines) reads whole. Lines end at <c>\n</c>, with trailing
/// <c>\r</c>s dropped; a line not ended yet waits for the next chunk.
/// </summary>
public sealed class Utf8LineReader
{
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _partial = new();
    private char[] _chars = [];

    /// <summary>Decodes <paramref name="bytes"/> and adds every line they complete to <paramref name="lines"/>.</summary>
    public void Feed(ReadOnlySpan<byte> bytes, List<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var most = _decoder.GetCharCount(bytes, flush: false);
        if (_chars.Length < most) _chars = new char[Math.Max(most, 2 * _chars.Length)];
        var count = _decoder.GetChars(bytes, _chars, flush: false);
        var start = 0;
        for (var i = 0; i < count; i++)
        {
            if (_chars[i] != '\n') continue;
            _partial.Append(_chars, start, i - start);
            lines.Add(_partial.ToString().TrimEnd('\r'));
            _partial.Clear();
            start = i + 1;
        }
        _partial.Append(_chars, start, count - start);
    }
}
