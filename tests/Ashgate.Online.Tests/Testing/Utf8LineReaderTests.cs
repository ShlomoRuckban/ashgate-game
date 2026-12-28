using System.Text;
using Ashgate.Online.Testing;

namespace Ashgate.Online.Tests.Testing;

/// <summary>A child's output read in chunks: lines come out whole, also when a chunk edge splits a multi-byte character.</summary>
public class Utf8LineReaderTests
{
    private static List<string> Read(byte[] bytes, int chunk)
    {
        var reader = new Utf8LineReader();
        var lines = new List<string>();
        for (var at = 0; at < bytes.Length; at += chunk) reader.Feed(bytes.AsSpan(at, Math.Min(chunk, bytes.Length - at)), lines);
        return lines;
    }

    [Fact]
    public void A_multi_byte_character_split_across_a_chunk_edge_reads_whole()
    {
        // 4095 ASCII bytes, then "é" (2 bytes) and "😀" (4 bytes): a 4 KiB chunk ends after the first byte of "é".
        var text = new string('a', 4095) + "é😀 chat\n";
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(0xC3, bytes[4095]);

        var lines = Read(bytes, 4096);

        Assert.Equal([text[..^1]], lines);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void Every_chunk_size_gives_the_same_lines(int chunk)
    {
        var bytes = Encoding.UTF8.GetBytes("[bot] report line Ünïcödé ✓ 😀\r\nsecond\n\nthird no end");
        Assert.Equal(["[bot] report line Ünïcödé ✓ 😀", "second", ""], Read(bytes, chunk));
    }

    [Fact]
    public void A_line_not_ended_waits_for_the_next_chunk()
    {
        var reader = new Utf8LineReader();
        var lines = new List<string>();
        reader.Feed("par"u8, lines);
        Assert.Empty(lines);
        reader.Feed("tial\nnext"u8, lines);
        Assert.Equal(["partial"], lines);
    }
}
