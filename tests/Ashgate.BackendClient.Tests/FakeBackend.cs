using System.Net;
using System.Text;

namespace Ashgate.BackendClient.Tests;

/// <summary>A sent request as the fake saw it, with the body already read.</summary>
public sealed record SentRequest(string Method, string Url, IReadOnlyDictionary<string, string> Headers, string? Body, string? ContentType);

/// <summary>An HTTP handler that answers from a queue and records every request. No network.</summary>
public sealed class FakeBackend : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _answers = new();

    public List<SentRequest> Sent { get; } = [];

    public static readonly Uri BaseUrl = new("http://backend.test/");

    public FakeBackend Answer(HttpStatusCode status, string? json = null, string contentType = "application/json")
    {
        _answers.Enqueue((_, _) =>
        {
            var answer = new HttpResponseMessage(status);
            if (json is not null)
            {
                // Set as a header, so a test can send any parameters (a charset) the backend might.
                answer.Content = new StringContent(json, Encoding.UTF8);
                answer.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(
                    contentType.Contains(';', StringComparison.Ordinal) ? contentType : contentType + "; charset=utf-8");
            }
            return Task.FromResult(answer);
        });
        return this;
    }

    /// <summary>Answers with <paramref name="status"/> only once <paramref name="release"/> completes.</summary>
    public FakeBackend Gate(Task release, HttpStatusCode status, string? json = null)
    {
        _answers.Enqueue(async (_, ct) =>
        {
            await release.WaitAsync(ct);
            var answer = new HttpResponseMessage(status);
            if (json is not null)
            {
                answer.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            return answer;
        });
        return this;
    }

    public FakeBackend Throw(Exception e)
    {
        _answers.Enqueue((_, _) => Task.FromException<HttpResponseMessage>(e));
        return this;
    }

    /// <summary>Never answers; the call ends only when its token is cancelled (the client's timeout or the caller's).</summary>
    public FakeBackend Hang()
    {
        _answers.Enqueue(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Sent.Add(new SentRequest(request.Method.Method, request.RequestUri!.ToString(), headers, body, request.Content?.Headers.ContentType?.ToString()));
        if (_answers.Count == 0)
        {
            throw new InvalidOperationException($"FakeBackend: no answer queued for {request.Method} {request.RequestUri}.");
        }
        return await _answers.Dequeue()(request, ct);
    }

    public PlayerBackendClient Player(TimeSpan? timeout = null) =>
        new(new BackendClientOptions { BaseUrl = BaseUrl, Timeout = timeout }, this);

    public GameServerBackendClient Server(string key = Samples.ServerKey, TimeSpan? timeout = null) =>
        new(new BackendClientOptions { BaseUrl = BaseUrl, Timeout = timeout }, key, this);
}

/// <summary>Bodies shaped like the contract's schemas.</summary>
public static class Samples
{
    public const string ServerKey = "test-server-key-0123456789abcdefghijklmnop";
    public const string Token = "session-token-abc";
    public static readonly Guid AccountId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    public static readonly Guid CharacterId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    public const string Account = """{"id":"11111111-2222-3333-4444-555555555555","name":"Rowan","role":"Player","createdAt":"2026-12-18T10:00:00+00:00"}""";

    public static readonly string Login = $$"""{"token":"{{Token}}","expiresAt":"2026-12-25T10:00:00+00:00","account":{{Account}}}""";

    public const string Character = """{"id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","name":"Ember","class":"Warrior","advancedClass":null,"level":3,"xp":120,"currency":45,"createdAt":"2026-12-18T10:05:00.123456+00:00","version":7}""";

    public const string Skills = """{"advancedClass":"BranchA","skills":[{"skillId":"warrior.lunge","rank":3,"modifiers":["reach"]},{"skillId":"warrior.whirl","rank":1,"modifiers":[]}],"skillbar":[{"slot":1,"skillId":"warrior.lunge"},{"slot":4,"skillId":"warrior.whirl"}],"version":12}""";

    public static PlayerBackendClient LoggedIn(FakeBackend fake)
    {
        var client = fake.Answer(HttpStatusCode.OK, Login).Player();
        var login = client.DevLoginAsync("Rowan").GetAwaiter().GetResult();
        Assert.True(login.IsOk, $"setup: dev login failed: {login}");
        fake.Sent.Clear();
        return client;
    }
}
