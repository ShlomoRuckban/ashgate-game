using System.Net;
using System.Text;
using Ashgate.BackendClient;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

public class JoinCheckTests
{
    private const string Token = "session-token-SECRET";
    private static readonly Guid AccountId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Mine = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private const string Account = """{"id":"11111111-2222-3333-4444-555555555555","name":"Rowan","role":"Moderator","createdAt":"2026-12-18T10:00:00+00:00"}""";
    private const string Characters = """[{"id":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","name":"Ember","class":"Warrior","advancedClass":null,"level":3,"xp":120,"currency":45,"createdAt":"2026-12-18T10:05:00+00:00","version":7}]""";

    /// <summary>Answers each request with the next queued answer, and records what was asked and with which session.</summary>
    public sealed class Backend : HttpMessageHandler
    {
        private readonly Queue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();

        public List<(string Path, string? Bearer)> Sent { get; } = [];

        /// <summary>The token clients the check made, to see that each was disposed.</summary>
        public List<PlayerTokenClient> Created { get; } = [];

        public Backend Answer(HttpStatusCode status, string json) => Then(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, status == HttpStatusCode.OK ? "application/json" : "application/problem+json"),
        }));

        public Backend Throw(Exception e) => Then(_ => Task.FromException<HttpResponseMessage>(e));

        public Backend Hang() => Then(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });

        private Backend Then(Func<CancellationToken, Task<HttpResponseMessage>> answer)
        {
            _answers.Enqueue(answer);
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.Parameter));
            return _answers.Dequeue()(ct);
        }

        public SessionJoinCheck Check() => new(token =>
        {
            var client = PlayerTokenClient.Create(new BackendClientOptions { BaseUrl = new Uri("http://backend.test/"), Timeout = TimeSpan.FromSeconds(5) }, token, this);
            Created.Add(client);
            return client;
        });

        /// <summary>Every client made is disposed: a call on it throws instead of reaching this handler.</summary>
        public async Task AssertAllDisposed()
        {
            var sent = Sent.Count;
            foreach (var client in Created) await Assert.ThrowsAnyAsync<ObjectDisposedException>(() => client.GetMeAsync());
            Assert.Equal(sent, Sent.Count);
        }
    }

    [Fact]
    public async Task The_session_check_reads_the_account_and_its_characters_with_the_token_and_drops_it()
    {
        var backend = new Backend().Answer(HttpStatusCode.OK, Account).Answer(HttpStatusCode.OK, Characters);

        var result = await backend.Check().CheckAsync(Token, Mine, CancellationToken.None);

        Assert.True(result.IsOk);
        Assert.Equal(new JoinedAccount(AccountId, "Rowan", AccountRole.Moderator), result.Account);
        Assert.Equal([("/accounts/me", Token), ("/characters", Token)], backend.Sent);
        Assert.Single(backend.Created);
        await backend.AssertAllDisposed();
    }

    [Fact]
    public async Task A_character_not_on_the_account_is_refused()
    {
        var backend = new Backend().Answer(HttpStatusCode.OK, Account).Answer(HttpStatusCode.OK, Characters);

        var result = await backend.Check().CheckAsync(Token, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(JoinRefusal.NotYourCharacter, result.Refusal);
        Assert.Null(result.Account);
    }

    public static TheoryData<string, Func<Backend, Backend>, JoinRefusal> Failures => new()
    {
        { "an expired session", b => b.Answer(HttpStatusCode.Unauthorized, """{"title":"Session expired."}"""), JoinRefusal.BadSession },
        { "the list after the account says 401", b => b.Answer(HttpStatusCode.OK, Account).Answer(HttpStatusCode.Unauthorized, "{}"), JoinRefusal.BadSession },
        { "a backend that is down", b => b.Throw(new HttpRequestException("connection refused")), JoinRefusal.CheckUnavailable },
        { "a backend error", b => b.Answer(HttpStatusCode.InternalServerError, """{"title":"Boom."}"""), JoinRefusal.CheckUnavailable },
        { "a list that isn't one", b => b.Answer(HttpStatusCode.OK, Account).Answer(HttpStatusCode.OK, "{not json"), JoinRefusal.CheckUnavailable },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failed_read_refuses_the_join_and_its_detail_never_holds_the_token(string because, Func<Backend, Backend> answers, JoinRefusal expected)
    {
        var backend = answers(new Backend());

        var result = await backend.Check().CheckAsync(Token, Mine, CancellationToken.None);

        Assert.Equal(expected, result.Refusal);
        Assert.Null(result.Account);
        Assert.NotNull(result.Detail);
        Assert.DoesNotContain("SECRET", result.Detail, StringComparison.Ordinal);
        await backend.AssertAllDisposed();
        Assert.False(string.IsNullOrEmpty(because));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tokén")]
    public async Task A_token_that_cant_be_a_session_is_refused_without_a_call(string token)
    {
        var backend = new Backend();

        var result = await backend.Check().CheckAsync(token, Mine, CancellationToken.None);

        Assert.Equal(JoinRefusal.BadSession, result.Refusal);
        Assert.Empty(backend.Sent);
    }

    [Fact]
    public async Task Cancelling_a_check_that_is_out_throws_the_cancellation_and_disposes_the_client()
    {
        var backend = new Backend().Hang();
        using var cts = new CancellationTokenSource();

        var check = backend.Check().CheckAsync(Token, Mine, cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
        await backend.AssertAllDisposed();
    }

    [Fact]
    public async Task The_memory_check_answers_like_the_backend()
    {
        var store = new MemoryCharacterStore();
        store.AddNew(Mine, "Ember");
        var check = new MemoryJoinCheck(store);
        var ann = new JoinedAccount(Guid.NewGuid(), "ann", AccountRole.Player);
        check.Add("token_ann", ann, [Mine]);

        Assert.Equal(ann, (await check.CheckAsync("token_ann", Mine, CancellationToken.None)).Account);
        Assert.Equal(JoinRefusal.NotYourCharacter, (await check.CheckAsync("token_ann", Guid.NewGuid(), CancellationToken.None)).Refusal);
        Assert.Equal(JoinRefusal.BadSession, (await check.CheckAsync("token_bob", Mine, CancellationToken.None)).Refusal);
        check.FailNext();
        Assert.Equal(JoinRefusal.CheckUnavailable, (await check.CheckAsync("token_ann", Mine, CancellationToken.None)).Refusal);
        Assert.Equal(ann, (await check.CheckAsync("token_ann", Mine, CancellationToken.None)).Account);
        Assert.Equal(5, check.Checks);
    }

    [Fact]
    public async Task A_held_memory_check_answers_only_once_released()
    {
        var store = new MemoryCharacterStore();
        store.AddNew(Mine, "Ember");
        var check = new MemoryJoinCheck(store);
        var ann = new JoinedAccount(Guid.NewGuid(), "ann", AccountRole.Player);
        check.Add("token_ann", ann, [Mine]);

        check.HoldChecks();
        var held = check.CheckAsync("token_ann", Mine, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(held.IsCompleted);
        Assert.Equal(0, check.Checks);

        check.ReleaseHeld();
        Assert.Equal(ann, (await held.WaitAsync(TimeSpan.FromMilliseconds(TestWaits.DeadlineMs))).Account);
        Assert.True(check.CheckAsync("token_ann", Mine, CancellationToken.None).IsCompletedSuccessfully);
        Assert.Equal(2, check.Checks);
    }

    [Fact]
    public async Task A_character_deleted_after_the_session_started_is_refused_by_both_checks_alike()
    {
        var store = new MemoryCharacterStore();
        store.AddNew(Mine, "Ember");
        var memory = new MemoryJoinCheck(store);
        memory.Add(Token, new JoinedAccount(AccountId, "Rowan", AccountRole.Moderator), [Mine]);
        store.Delete(Mine);
        // The backend's list after the delete holds no character.
        var backend = new Backend().Answer(HttpStatusCode.OK, Account).Answer(HttpStatusCode.OK, "[]");

        var fromMemory = await memory.CheckAsync(Token, Mine, CancellationToken.None);
        var fromBackend = await backend.Check().CheckAsync(Token, Mine, CancellationToken.None);

        Assert.Equal(JoinRefusal.NotYourCharacter, fromBackend.Refusal);
        Assert.Equal(fromBackend.Refusal, fromMemory.Refusal);
    }

    [Fact]
    public async Task A_token_client_that_cant_be_made_refuses_the_join_as_unavailable_without_throwing_or_naming_the_token()
    {
        var check = new SessionJoinCheck(token => throw new ArgumentException($"bad options for {token}"));

        var result = await check.CheckAsync(Token, Mine, CancellationToken.None);

        Assert.Equal(JoinRefusal.CheckUnavailable, result.Refusal);
        Assert.DoesNotContain("SECRET", result.Detail);
        Assert.Contains(nameof(ArgumentException), result.Detail);
    }
}
