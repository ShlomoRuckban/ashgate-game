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

    [Fact]
    public async Task A_body_that_never_finishes_times_out_on_the_calls_timer()
    {
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.OK, new StalledStream());
        using var client = fake.Server(timeout: TimeSpan.FromMilliseconds(200));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = await client.GetCharacterAsync(Samples.CharacterId).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.Contains("timed out", result.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"took {watch.Elapsed}");
    }

    // A save queue settles a 409 by a fresh read and stops on a 404, so a failure body that stalls must keep its kind.
    [Fact]
    public async Task A_stalled_conflict_body_on_an_item_write_stays_a_conflict()
    {
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.Conflict, new StalledStream(), "application/problem+json");
        using var client = fake.Server(timeout: TimeSpan.FromMilliseconds(200));

        var result = await client.SetItemsAsync(Samples.CharacterId, new ItemStateRequest([], [], [], [], new RngState(1, 2, 3, 4), 7))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BackendFailure.Conflict, result.Failure);
        Assert.Equal(409, result.Status);
    }

    [Fact]
    public async Task A_stalled_not_found_body_on_a_progress_write_stays_not_found()
    {
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.NotFound, new StalledStream(), "application/problem+json");
        using var client = fake.Server(timeout: TimeSpan.FromMilliseconds(200));

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(3, 120, 45, 7)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(BackendFailure.NotFound, result.Failure);
        Assert.Equal(404, result.Status);
    }

    [Fact]
    public async Task Disposing_the_client_while_a_body_is_being_read_throws_without_hanging()
    {
        var fake = new FakeBackend().AnswerStream(HttpStatusCode.OK, new StalledStream());
        var client = fake.Server(timeout: TimeSpan.FromMinutes(5));

        var call = client.GetCharacterAsync(Samples.CharacterId);
        await Task.Delay(50);
        client.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>A body whose reads wait until their token is cancelled: headers arrived, the rest never does.</summary>
    private sealed class StalledStream : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("async only");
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

    /// <summary>Fixed bytes behind a stream that can't seek, so the answer has no Content-Length.</summary>
    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
