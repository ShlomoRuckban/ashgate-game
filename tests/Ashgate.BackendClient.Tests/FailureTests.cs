using System.Net;
using System.Net.Sockets;

namespace Ashgate.BackendClient.Tests;

public sealed class FailureTests
{
    public static TheoryData<string, string> BadCharacterBodies => new()
    {
        { "malformed JSON", "{not json" },
        { "empty body", "" },
        { "JSON null", "null" },
        { "an array instead of an object", "[]" },
        { "missing required field", Samples.Character.Replace("\"version\":7", "\"other\":7") },
        { "null where the contract has none", Samples.Character.Replace("\"name\":\"Ember\"", "\"name\":null") },
        { "unknown enum value", Samples.Character.Replace("\"Warrior\"", "\"Mage\"") },
        { "enum as a number", Samples.Character.Replace("\"Warrior\"", "0") },
        { "number in a string", Samples.Character.Replace("\"level\":3", "\"level\":\"3\"") },
        { "negative version", Samples.Character.Replace("\"version\":7", "\"version\":-1") },
        { "bad id", Samples.Character.Replace("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "not-a-guid") },
        { "enum in another case", Samples.Character.Replace("\"Warrior\"", "\"warrior\"") },
        { "enum with spaces", Samples.Character.Replace("\"Warrior\"", "\" Warrior\"") },
        { "enum flags", Samples.Character.Replace("\"Warrior\"", "\"Warrior, Warrior\"") },
        { "date-time without offset", Samples.Character.Replace("2026-12-18T10:05:00.123456+00:00", "2026-12-18T10:05:00.123456") },
        { "date only", Samples.Character.Replace("2026-12-18T10:05:00.123456+00:00", "2026-12-18") },
        { "property in another case", Samples.Character.Replace("\"name\"", "\"NAME\"") },
        { "date-time with a trailing line break", Samples.Character.Replace("2026-12-18T10:05:00.123456+00:00", "2026-12-18T10:05:00.123456+00:00\\n") },
        { "repeated property", Samples.Character.Replace("\"version\":7", "\"version\":7,\"version\":9") },
    };

    [Theory]
    [InlineData("Player, Admin")]
    [InlineData("player")]
    [InlineData("Admin ")]
    [InlineData("3")]
    public async Task A_role_that_isnt_an_exact_name_is_a_bad_response(string role)
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.Account.Replace("\"Player\"", $"\"{role}\""));

        var result = await client.GetMeAsync();

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{role}: {result}");
    }

    [Theory]
    [InlineData("2026-12-18T10:05:00Z")]
    [InlineData("2026-12-18T12:05:00+02:00")]
    [InlineData("2026-12-18T10:05:00.1234567+00:00")]
    public async Task Date_times_with_an_offset_are_read_exactly(string createdAt)
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character.Replace("2026-12-18T10:05:00.123456+00:00", createdAt));
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(DateTimeOffset.Parse(createdAt, System.Globalization.CultureInfo.InvariantCulture), result.Value!.CreatedAt);
        Assert.Equal(DateTimeOffset.Parse(createdAt, System.Globalization.CultureInfo.InvariantCulture).Offset, result.Value!.CreatedAt.Offset);
    }

    [Theory]
    [MemberData(nameof(BadCharacterBodies))]
    public async Task A_body_that_breaks_the_contract_is_a_bad_response(string what, string body)
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Equal(200, result.Status);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, BackendFailure.Conflict)]
    [InlineData(HttpStatusCode.InternalServerError, BackendFailure.UnexpectedStatus)]
    public async Task A_failure_answer_in_an_unknown_charset_keeps_its_kind(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend().Answer(status, """{"title":"stale"}""", "application/problem+json; charset=utf-7");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(1, 0, 0, 1));

        Assert.Equal(expected, result.Failure);
    }

    [Fact]
    public async Task A_bad_login_body_leaves_no_session()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Login.Replace("\"token\"", "\"tok\""));
        using var client = fake.Player();

        var result = await client.DevLoginAsync("Rowan");

        Assert.Equal(BackendFailure.BadResponse, result.Failure);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task Unknown_extra_fields_are_ignored()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character.Replace("{\"id\"", "{\"extra\":[1,2],\"id\""));
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_status_the_contract_doesnt_list_is_unexpected(HttpStatusCode status)
    {
        var fake = new FakeBackend().Answer(status, "{\"title\":\"Boom.\"}");
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.Equal(BackendFailure.UnexpectedStatus, result.Failure);
        Assert.Equal((int)status, result.Status);
        Assert.Contains("Boom.", result.Message);
    }

    [Fact]
    public async Task A_failure_with_an_odd_problem_body_keeps_its_kind()
    {
        var fake = new FakeBackend()
            .Answer(HttpStatusCode.BadRequest, "<html>oops</html>", "text/html")
            .Answer(HttpStatusCode.Conflict, "[1,2]")
            .Answer(HttpStatusCode.BadRequest, """{"errors":{"level":"not an array","xp":[1,"XP can't be negative."]}}""");
        using var client = fake.Server();
        var write = new ProgressRequest(1, 0, 0, 1);

        var html = await client.SetProgressAsync(Samples.CharacterId, write);
        var array = await client.SetProgressAsync(Samples.CharacterId, write);
        var oddErrors = await client.SetProgressAsync(Samples.CharacterId, write);

        Assert.Equal(BackendFailure.Invalid, html.Failure);
        Assert.Empty(html.Errors);
        Assert.Equal(BackendFailure.Conflict, array.Failure);
        Assert.Equal(BackendFailure.Invalid, oddErrors.Failure);
        Assert.Equal(["XP can't be negative."], oddErrors.Errors["xp"]);
        Assert.False(oddErrors.Errors.ContainsKey("level"));
    }

    [Theory]
    [InlineData("""{"title":"\ud800bad"}""")]
    [InlineData("""{"errors":{"name":["\udc00x"]}}""")]
    [InlineData("""{"errors":{"\ud800":["x"]}}""")]
    public async Task A_problem_body_with_a_broken_character_keeps_its_kind_without_throwing(string body)
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.BadRequest, body, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(1, 0, 0, 1));

        Assert.Equal(BackendFailure.Invalid, result.Failure);
    }

    [Fact]
    public async Task A_refused_connection_is_unreachable()
    {
        // A real socket: a port that was just free and now has no listener.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var client = new PlayerBackendClient(new BackendClientOptions { BaseUrl = new Uri($"http://127.0.0.1:{port}/") });

        var result = await client.DevLoginAsync("Rowan");

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.Null(result.Status);
        Assert.Contains("no connection", result.Message);
    }

    [Fact]
    public async Task A_call_past_the_timeout_is_unreachable()
    {
        var fake = new FakeBackend().Hang();
        using var client = fake.Player(timeout: TimeSpan.FromMilliseconds(100));

        var result = await client.DevLoginAsync("Rowan");

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.Contains("timed out", result.Message);
    }

    [Fact]
    public async Task The_callers_cancellation_throws()
    {
        var fake = new FakeBackend().Hang();
        using var client = fake.Server(timeout: TimeSpan.FromMinutes(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetCharacterAsync(Samples.CharacterId, cts.Token));
    }

    [Fact]
    public async Task A_redirect_is_not_followed_and_the_key_stays_home()
    {
        // Real sockets: the default handler is the one that would follow redirects.
        using var elsewhere = new OneShotServer("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
        using var backend = new OneShotServer($"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://127.0.0.1:{elsewhere.Port}/elsewhere\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        using var client = new GameServerBackendClient(new BackendClientOptions { BaseUrl = new Uri($"http://127.0.0.1:{backend.Port}/") }, Samples.ServerKey);

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(2, 0, 0, 1));

        Assert.Equal(BackendFailure.UnexpectedStatus, result.Failure);
        Assert.Equal(307, result.Status);
        Assert.Contains(Samples.ServerKey, await backend.Received);
        var first = await Task.WhenAny(elsewhere.Received, Task.Delay(300));
        Assert.True(first != elsewhere.Received, "the redirect's host got a request");
    }

    [Fact]
    public async Task No_errors_cant_be_changed_into_another_results_errors()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.NotFound).Answer(HttpStatusCode.NotFound);
        using var client = fake.Server();
        var first = await client.GetCharacterAsync(Samples.CharacterId);

        if (first.Errors is IDictionary<string, string[]> writable)
        {
            Assert.Throws<NotSupportedException>(() => writable["poison"] = []);
        }
        var second = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.Empty(second.Errors);
    }

    [Fact]
    public async Task A_cookie_from_an_answer_is_never_sent_back()
    {
        var character = Samples.Character;
        var ok = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {character.Length}\r\nConnection: close\r\n";
        using var backend = new OneShotServer(ok + "Set-Cookie: sid=from-backend; Path=/\r\n\r\n" + character, ok + "\r\n" + character);
        using var client = new GameServerBackendClient(new BackendClientOptions { BaseUrl = new Uri($"http://127.0.0.1:{backend.Port}/") }, Samples.ServerKey);

        Assert.True((await client.GetCharacterAsync(Samples.CharacterId)).IsOk);
        Assert.True((await client.GetCharacterAsync(Samples.CharacterId)).IsOk);

        var requests = await backend.Requests;
        Assert.DoesNotContain("sid=from-backend", requests[1]);
    }

    [Fact]
    public async Task A_garbled_answer_reaches_the_message_as_one_bounded_line()
    {
        // .NET quotes the bad status line in its exception message.
        using var backend = new OneShotServer("XTTP/1.1 200 OK\rFORGED LOG LINE " + new string('y', 20000) + "\r\n\r\n");
        using var client = new GameServerBackendClient(new BackendClientOptions { BaseUrl = new Uri($"http://127.0.0.1:{backend.Port}/") }, Samples.ServerKey);

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.DoesNotContain('\r', result.Message!);
        Assert.True(result.Message!.Length < 400, $"{result.Message.Length} characters");
    }

    [Fact]
    public async Task Disposing_the_client_during_a_call_throws_instead_of_reporting_a_timeout()
    {
        var fake = new FakeBackend().Hang();
        var client = fake.Server(timeout: TimeSpan.FromMinutes(5));

        var call = client.GetCharacterAsync(Samples.CharacterId);
        await Task.Delay(50);
        client.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task A_cancelled_token_throws_before_sending()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character);
        using var client = fake.Server();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetCharacterAsync(Samples.CharacterId, new CancellationToken(true)));
    }
}

/// <summary>A loopback socket that reads one request, answers with a fixed raw response and closes.</summary>
public sealed class OneShotServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    /// <summary>Answers one connection per raw response, in order.</summary>
    public OneShotServer(params string[] rawResponses)
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Requests = Task.Run(async () =>
        {
            var requests = new List<string>();
            foreach (var rawResponse in rawResponses)
            {
                requests.Add(await AnswerOneAsync(rawResponse));
            }
            return requests;
        });
        Received = Requests.ContinueWith(t => t.Result[0], TaskScheduler.Default);
    }

    private async Task<string> AnswerOneAsync(string rawResponse)
    {
        {
            using var socket = await _listener.AcceptTcpClientAsync();
            var stream = socket.GetStream();
            var buffer = new byte[8192];
            var text = new System.Text.StringBuilder();
            // Headers, then the body the Content-Length names (bodies here are small).
            while (true)
            {
                var n = await stream.ReadAsync(buffer);
                if (n == 0) break;
                text.Append(System.Text.Encoding.UTF8.GetString(buffer, 0, n));
                var all = text.ToString();
                var end = all.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) continue;
                var lengthLine = all[..end].Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                var length = lengthLine is null ? 0 : int.Parse(lengthLine["Content-Length:".Length..].Trim());
                if (all.Length - end - 4 >= length) break;
            }
            var bytes = System.Text.Encoding.UTF8.GetBytes(rawResponse);
            await stream.WriteAsync(bytes);
            return text.ToString();
        }
    }

    public int Port { get; }

    /// <summary>The first raw request, once it arrives.</summary>
    public Task<string> Received { get; }

    /// <summary>Every raw request, once all have arrived.</summary>
    public Task<List<string>> Requests { get; }

    public void Dispose() => _listener.Stop();
}
