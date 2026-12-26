using System.Net;

namespace Ashgate.BackendClient.Tests;

public sealed class CharacterWriteTests
{
    private static readonly string Created = Samples.Character.Replace("\"level\":3", "\"level\":1").Replace("\"xp\":120", "\"xp\":0").Replace("\"currency\":45", "\"currency\":0");

    [Fact]
    public async Task Create_posts_the_name_and_class_with_the_session()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.Created, Created);

        var result = await client.CreateCharacterAsync("Ember", CharacterClass.Warrior);

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(201, result.Status);
        Assert.Equal((Samples.CharacterId, "Ember", 1), (result.Value!.Id, result.Value.Name, result.Value.Level));
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("POST http://backend.test/characters", $"{sent.Method} {sent.Url}");
        Assert.Equal("""{"name":"Ember","class":"Warrior"}""", sent.Body);
        Assert.StartsWith("application/json", sent.ContentType);
        Assert.Equal($"Bearer {Samples.Token}", sent.Headers["Authorization"]);
        Assert.False(sent.Headers.ContainsKey(GameServerBackendClient.KeyHeader));
    }

    [Fact]
    public async Task A_taken_name_is_a_conflict_with_the_backends_reason()
    {
        var problem = """{"title":"Name taken.","status":409,"detail":"A character named 'Ember' already exists (names ignore case)."}""";
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.Conflict, problem, "application/problem+json");

        var result = await client.CreateCharacterAsync("Ember", CharacterClass.Warrior);

        Assert.Equal(BackendFailure.Conflict, result.Failure);
        Assert.Contains("Name taken.", result.Message);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task The_accounts_character_limit_is_rejected_with_the_backends_reason()
    {
        var problem = """{"title":"Character limit reached.","status":422,"detail":"An account can have at most 4 characters."}""";
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.UnprocessableEntity, problem, "application/problem+json");

        var result = await client.CreateCharacterAsync("Ember", CharacterClass.Warrior);

        Assert.Equal(BackendFailure.Rejected, result.Failure);
        Assert.Contains("at most 4 characters", result.Message);
    }

    [Fact]
    public async Task A_refused_name_is_invalid_with_the_field_errors()
    {
        var problem = """{"title":"One or more validation errors occurred.","status":400,"errors":{"name":["Names are 3 to 16 characters."]}}""";
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.BadRequest, problem, "application/problem+json");

        var result = await client.CreateCharacterAsync("x", CharacterClass.Warrior);

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.Equal(["Names are 3 to 16 characters."], result.Errors["name"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, BackendFailure.Unauthorized)]
    [InlineData(HttpStatusCode.OK, BackendFailure.UnexpectedStatus)]
    [InlineData(HttpStatusCode.InternalServerError, BackendFailure.UnexpectedStatus)]
    public async Task Other_create_answers_map_to_their_kind(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(status, Created);

        var result = await client.CreateCharacterAsync("Ember", CharacterClass.Warrior);

        Assert.Equal(expected, result.Failure);
        Assert.Equal((int)status, result.Status);
    }

    [Theory]
    [InlineData("\"name\":\"Ember\"", "\"name\":\"Cinder\"", "another name")]
    [InlineData("\"name\":\"Ember\"", "\"name\":\"ember\"", "the name in another case")]
    [InlineData("\"version\":7", "\"other\":7", "a body that breaks the contract")]
    public async Task A_create_answer_that_doesnt_hold_the_write_is_a_bad_response(string from, string to, string what)
    {
        Assert.Contains(from, Created);
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.Created, Created.Replace(from, to));

        var result = await client.CreateCharacterAsync("Ember", CharacterClass.Warrior);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task A_bad_create_argument_throws_before_sending()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.CreateCharacterAsync(null!, CharacterClass.Warrior));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CreateCharacterAsync("Ember", (CharacterClass)3));
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task Delete_sends_the_session_and_no_body()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.NoContent);

        var result = await client.DeleteCharacterAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("DELETE http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", $"{sent.Method} {sent.Url}");
        Assert.Null(sent.Body);
        Assert.Equal($"Bearer {Samples.Token}", sent.Headers["Authorization"]);
        Assert.False(sent.Headers.ContainsKey(GameServerBackendClient.KeyHeader));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, BackendFailure.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized, BackendFailure.Unauthorized)]
    [InlineData(HttpStatusCode.OK, BackendFailure.UnexpectedStatus)]
    public async Task Delete_answers_map_to_their_kind(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(status);

        var result = await client.DeleteCharacterAsync(Samples.CharacterId);

        Assert.Equal(expected, result.Failure);
        Assert.Equal((int)status, result.Status);
    }

    [Fact]
    public async Task Create_and_delete_before_login_are_unauthorized_without_a_request()
    {
        var fake = new FakeBackend();
        using var client = fake.Player();

        Assert.Equal(BackendFailure.Unauthorized, (await client.CreateCharacterAsync("Ember", CharacterClass.Warrior)).Failure);
        Assert.Equal(BackendFailure.Unauthorized, (await client.DeleteCharacterAsync(Samples.CharacterId)).Failure);
        Assert.Empty(fake.Sent);
    }
}

public sealed class TokenClientTests
{
    private const string Token = "joining-player-token-SECRET-0123456789";

    [Fact]
    public async Task A_client_from_a_token_sends_that_token_as_bearer_and_nothing_else()
    {
        var fake = new FakeBackend()
            .Answer(HttpStatusCode.OK, Samples.Account)
            .Answer(HttpStatusCode.OK, $"[{Samples.Character}]");
        using var client = fake.PlayerFromToken(Token);

        var me = await client.GetMeAsync();
        var list = await client.ListCharactersAsync();

        Assert.True(me.IsOk && list.IsOk, $"{me} / {list}");
        Assert.Equal((Samples.AccountId, AccountRole.Player), (me.Value!.Id, me.Value.Role));
        Assert.Equal(Samples.CharacterId, Assert.Single(list.Value!).Id);
        Assert.Equal(["GET http://backend.test/accounts/me", "GET http://backend.test/characters"], fake.Sent.Select(s => $"{s.Method} {s.Url}"));
        Assert.All(fake.Sent, s =>
        {
            Assert.Equal($"Bearer {Token}", s.Headers["Authorization"]);
            Assert.Equal(["Accept", "Authorization"], s.Headers.Keys.Order(StringComparer.Ordinal));
            Assert.Null(s.Body);
        });
    }

    [Fact]
    public void A_token_client_offers_only_the_two_reads()
    {
        var methods = typeof(PlayerTokenClient)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Select(m => m.Name)
            .Order(StringComparer.Ordinal);
        var properties = typeof(PlayerTokenClient).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        Assert.Equal(["Dispose", "GetMeAsync", "ListCharactersAsync"], methods);
        Assert.Empty(properties);
        Assert.Empty(typeof(PlayerTokenClient).GetConstructors());
        // The game reads its own session's token to send the join; nothing public builds a client from a token.
        Assert.DoesNotContain(typeof(PlayerBackendClient).GetMethods(), m => m.IsPublic && m.Name.Contains("Token", StringComparison.Ordinal)
            && m.Name != "get_SessionToken");
        Assert.False(typeof(PlayerBackendClient).GetProperty(nameof(PlayerBackendClient.SessionToken))!.CanWrite);
    }

    [Fact]
    public async Task No_failure_from_a_token_client_holds_the_token()
    {
        var fake = new FakeBackend()
            .Answer(HttpStatusCode.Unauthorized, """{"title":"Session expired."}""", "application/problem+json")
            .Answer(HttpStatusCode.InternalServerError, """{"title":"Boom.","detail":"Something broke."}""", "application/problem+json")
            .Answer(HttpStatusCode.OK, "{not json")
            .Answer(HttpStatusCode.OK, "[null]")
            .Answer(HttpStatusCode.BadRequest, """{"errors":{"token":["bad"]}}""", "application/problem+json")
            .Throw(new HttpRequestException("connection refused"))
            .Hang();
        using var client = fake.PlayerFromToken(Token, timeout: TimeSpan.FromMilliseconds(200));

        var results = new BackendResult[]
        {
            await client.GetMeAsync(),
            await client.ListCharactersAsync(),
            await client.GetMeAsync(),
            await client.ListCharactersAsync(),
            await client.GetMeAsync(),
            await client.ListCharactersAsync(),
            await client.GetMeAsync(),
        };

        Assert.Equal(
            [BackendFailure.Unauthorized, BackendFailure.UnexpectedStatus, BackendFailure.BadResponse, BackendFailure.BadResponse,
             BackendFailure.Invalid, BackendFailure.Unreachable, BackendFailure.Unreachable],
            results.Select(r => r.Failure));
        Assert.All(results, r =>
        {
            Assert.DoesNotContain("SECRET", r.ToString());
            Assert.All(r.Errors, e => Assert.DoesNotContain("SECRET", e.Key + string.Join(" ", e.Value)));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tok en-SECRET")]
    [InlineData("tok-SECRET\r\nX-Game-Server-Key: 1")]
    [InlineData("tok-SECRET\n")]
    [InlineData("tokén-SECRET")]
    public void A_token_that_cant_go_in_a_header_throws_without_echoing_it(string? token)
    {
        Assert.False(PlayerTokenClient.IsUsableToken(token));

        var e = Assert.Throws<ArgumentException>(() => PlayerTokenClient.Create(new BackendClientOptions { BaseUrl = FakeBackend.BaseUrl }, token!));

        Assert.DoesNotContain("SECRET", e.Message);
    }

    [Fact]
    public void The_session_record_never_prints_its_token()
    {
        var session = typeof(PlayerBackendClient).GetNestedType("Session", System.Reflection.BindingFlags.NonPublic)!;
        var account = new AccountResponse(Samples.AccountId, "Rowan", AccountRole.Player, DateTimeOffset.UnixEpoch);

        var text = Activator.CreateInstance(session, Token, account, DateTimeOffset.UnixEpoch)!.ToString()!;

        Assert.DoesNotContain("SECRET", text);
        Assert.Contains("Rowan", text);
    }

    [Fact]
    public void Token_length_is_capped()
    {
        var atCap = "SECRET" + new string('x', PlayerTokenClient.MaxTokenLength - 6);
        var over = atCap + "x";

        Assert.True(PlayerTokenClient.IsUsableToken(Token));
        Assert.True(PlayerTokenClient.IsUsableToken(atCap));
        Assert.False(PlayerTokenClient.IsUsableToken(over));
        var e = Assert.Throws<ArgumentException>(() => PlayerTokenClient.Create(new BackendClientOptions { BaseUrl = FakeBackend.BaseUrl }, over));
        Assert.DoesNotContain("SECRET", e.Message);
    }
}
