using System.Net;

namespace Ashgate.BackendClient.Tests;

/// <summary>A non-seekable body of <paramref name="size"/> bytes of 'x' that counts how much was read from it.</summary>
public sealed class CountingStream(long size) : Stream
{
    public long BytesRead { get; private set; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = (int)Math.Min(count, size - BytesRead);
        Array.Fill(buffer, (byte)'x', offset, n);
        BytesRead += n;
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Every answer is held to its operation's limit while it is read, also without a Content-Length (chunked).</summary>
public sealed class AnswerLimitTests
{
    // What a reader may take past the limit before it notices: one read's worth.
    private const int Slack = 128 * 1024;

    [Fact]
    public async Task A_success_body_without_a_length_over_the_limit_is_cut_off_while_reading()
    {
        var body = new CountingStream(2 * BackendHttp.MaxAnswerBytes);
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.Contains($"over {BackendHttp.MaxAnswerBytes} bytes", result.Message);
        Assert.True(body.BytesRead <= BackendHttp.MaxAnswerBytes + Slack, $"read {body.BytesRead} bytes");
    }

    [Fact]
    public async Task An_error_body_without_a_length_over_the_limit_isnt_buffered_and_keeps_its_kind()
    {
        var body = new CountingStream(2 * BackendHttp.MaxAnswerBytes);
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.AnswerStream(HttpStatusCode.NotFound, body, "application/problem+json");

        var result = await client.GetMeAsync();

        Assert.Equal(BackendFailure.NotFound, result.Failure);
        Assert.Equal(404, result.Status);
        Assert.True(body.BytesRead <= BackendHttp.MaxAnswerBytes + Slack, $"read {body.BytesRead} bytes");
    }

    [Fact]
    public async Task An_item_body_without_a_length_within_the_item_limit_is_read()
    {
        const string row = """{"definitionId":"mat.stone","rarity":"Common","count":3}""";
        var rows = string.Join(",", Enumerable.Repeat(row, 3 * BackendHttp.MaxAnswerBytes / (row.Length + 1)));
        var json = $$"""{"inventory":[],"equipment":[],"runeBoard":[],"pendingChests":[{"contents":[{{rows}}]}],"enhancementRng":null,"version":4}""";
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.OK, new NonSeekable(System.Text.Encoding.UTF8.GetBytes(json)));
        using var client = fake.Server();

        var result = await client.GetItemsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
    }

    [Fact]
    public async Task A_small_body_without_a_length_is_read()
    {
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.OK, new NonSeekable(System.Text.Encoding.UTF8.GetBytes(Samples.Character)));
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
    }

    /// <summary>Fixed bytes behind a stream that can't seek, so the answer has no Content-Length.</summary>
    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
