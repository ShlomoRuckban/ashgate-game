using System.Net;

namespace Ashgate.BackendClient.Tests;

public sealed class PlayerClientTests
{
    [Fact]
    public async Task Dev_login_posts_the_name_and_keeps_the_session()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Login);
        using var client = fake.Player();

        var result = await client.DevLoginAsync("Rowan");

        Assert.True(result.IsOk, result.ToString());
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("POST", sent.Method);
        Assert.Equal("http://backend.test/auth/dev-login", sent.Url);
        Assert.Equal("""{"name":"Rowan"}""", sent.Body);
        Assert.StartsWith("application/json", sent.ContentType);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
        Assert.False(sent.Headers.ContainsKey(GameServerBackendClient.KeyHeader));

        Assert.Equal(new AccountResponse(Samples.AccountId, "Rowan", AccountRole.Player, new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero)), result.Value);
        Assert.True(client.IsLoggedIn);
        Assert.Equal(result.Value, client.Account);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero), client.SessionExpiresAt);
    }

    [Fact]
    public async Task Disabled_dev_login_is_not_found_and_leaves_no_session()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.NotFound);
        using var client = fake.Player();

        var result = await client.DevLoginAsync("Rowan");

        Assert.Equal(BackendFailure.NotFound, result.Failure);
        Assert.Equal(404, result.Status);
        Assert.Null(result.Value);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task Refused_name_is_invalid_with_the_field_errors()
    {
        var problem = """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"name":["Names are 3 to 16 characters."]}}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.BadRequest, problem, "application/problem+json");
        using var client = fake.Player();

        var result = await client.DevLoginAsync("x");

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.Equal(["Names are 3 to 16 characters."], result.Errors["name"]);
        Assert.Contains("One or more validation errors occurred.", result.Message);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task Calls_after_login_send_the_session_as_bearer_and_no_server_key()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.Account)
            .Answer(HttpStatusCode.OK, $"[{Samples.Character}]")
            .Answer(HttpStatusCode.OK, Samples.Character);

        Assert.True((await client.GetMeAsync()).IsOk);
        Assert.True((await client.ListCharactersAsync()).IsOk);
        Assert.True((await client.GetCharacterAsync(Samples.CharacterId)).IsOk);

        Assert.Equal(
            ["GET http://backend.test/accounts/me", "GET http://backend.test/characters", "GET http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"],
            fake.Sent.Select(s => $"{s.Method} {s.Url}"));
        Assert.All(fake.Sent, s =>
        {
            Assert.Equal($"Bearer {Samples.Token}", s.Headers["Authorization"]);
            Assert.False(s.Headers.ContainsKey(GameServerBackendClient.KeyHeader));
            Assert.Null(s.Body);
        });
    }

    [Fact]
    public async Task Me_reads_the_account()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, """{"id":"11111111-2222-3333-4444-555555555555","name":"Rowan","role":"Admin","createdAt":"2026-12-18T10:00:00+00:00"}""");

        var result = await client.GetMeAsync();

        Assert.Equal(AccountRole.Admin, result.Value!.Role);
    }

    [Fact]
    public async Task Me_for_another_account_is_a_bad_response()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, """{"id":"99999999-2222-3333-4444-555555555555","name":"Other","role":"Admin","createdAt":"2026-12-18T10:00:00+00:00"}""");

        var result = await client.GetMeAsync();

        Assert.Equal(BackendFailure.BadResponse, result.Failure);
        Assert.Equal("Rowan", client.Account!.Name);
    }

    [Fact]
    public async Task A_body_that_fails_to_parse_reaches_the_message_as_one_bounded_line()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        var key = "evil\\nFORGED LOG LINE\\r\\n" + new string('x', 5000);
        fake.Answer(HttpStatusCode.OK, "{\"" + key + "\": tru}");

        var result = await client.GetMeAsync();

        Assert.Equal(BackendFailure.BadResponse, result.Failure);
        Assert.DoesNotContain('\n', result.Message!);
        Assert.DoesNotContain('\r', result.Message!);
        Assert.True(result.Message!.Length < 400, $"{result.Message.Length} characters");
    }

    [Fact]
    public async Task List_reads_every_character_in_order()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        var second = Samples.Character.Replace("Ember", "Cinder").Replace("aaaaaaaa", "bbbbbbbb").Replace("\"advancedClass\":null", "\"advancedClass\":\"BranchA\"");
        fake.Answer(HttpStatusCode.OK, $"[{Samples.Character},{second}]");

        var result = await client.ListCharactersAsync();

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(["Ember", "Cinder"], result.Value!.Select(c => c.Name));
        var first = result.Value![0];
        Assert.Equal(new CharacterResponse(Samples.CharacterId, "Ember", CharacterClass.Warrior, null, 3, 120, 45,
            new DateTimeOffset(2026, 12, 18, 10, 5, 0, TimeSpan.Zero).AddTicks(1234560), 7u), first);
        Assert.Equal("BranchA", result.Value![1].AdvancedClass);
    }

    [Fact]
    public async Task Empty_list_is_ok()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, "[]");

        var result = await client.ListCharactersAsync();

        Assert.True(result.IsOk);
        Assert.Empty(result.Value!);
    }

    [Fact]
    public async Task A_null_in_the_list_is_a_bad_response()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, $"[{Samples.Character},null]");

        var result = await client.ListCharactersAsync();

        Assert.Equal(BackendFailure.BadResponse, result.Failure);
    }

    [Fact]
    public async Task Another_accounts_character_is_not_found()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.NotFound);

        var result = await client.GetCharacterAsync(Guid.NewGuid());

        Assert.Equal(BackendFailure.NotFound, result.Failure);
    }

    [Fact]
    public async Task Calls_before_login_are_unauthorized_without_a_request()
    {
        var fake = new FakeBackend();
        using var client = fake.Player();

        Assert.Equal(BackendFailure.Unauthorized, (await client.GetMeAsync()).Failure);
        Assert.Equal(BackendFailure.Unauthorized, (await client.ListCharactersAsync()).Failure);
        Assert.Equal(BackendFailure.Unauthorized, (await client.GetCharacterAsync(Samples.CharacterId)).Failure);
        var logout = await client.LogoutAsync();
        Assert.Equal(BackendFailure.Unauthorized, logout.Failure);
        Assert.Null(logout.Status);
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task Logout_revokes_on_the_backend_and_drops_the_session()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.NoContent);

        var result = await client.LogoutAsync();

        Assert.True(result.IsOk, result.ToString());
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("POST http://backend.test/auth/logout", $"{sent.Method} {sent.Url}");
        Assert.Equal($"Bearer {Samples.Token}", sent.Headers["Authorization"]);
        Assert.Null(sent.Body);
        Assert.False(client.IsLoggedIn);
        Assert.Null(client.Account);
        Assert.Null(client.SessionExpiresAt);
    }

    [Fact]
    public async Task Logout_of_a_session_the_backend_no_longer_knows_drops_it_too()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.Unauthorized);

        var result = await client.LogoutAsync();

        Assert.Equal(BackendFailure.Unauthorized, result.Failure);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task Logout_that_gets_no_answer_keeps_the_session_for_a_retry()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Throw(new HttpRequestException("connection refused"));

        var result = await client.LogoutAsync();

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
        Assert.True(client.IsLoggedIn);
    }

    [Fact]
    public async Task A_logout_that_ends_after_a_newer_login_keeps_the_new_session()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        var release = new TaskCompletionSource();
        fake.Gate(release.Task, HttpStatusCode.NoContent)
            .Answer(HttpStatusCode.OK, Samples.Login.Replace(Samples.Token, "second-token").Replace("Rowan", "Wren"));

        var logout = client.LogoutAsync();
        var login = await client.DevLoginAsync("Wren");
        release.SetResult();
        var loggedOut = await logout;

        Assert.True(login.IsOk && loggedOut.IsOk, $"{login} / {loggedOut}");
        Assert.True(client.IsLoggedIn);
        Assert.Equal("Wren", client.Account!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("tok\\r\\nX: 1")]
    [InlineData("tokén")]
    [InlineData("tok en")]
    public async Task A_login_token_that_cant_go_in_a_header_is_a_bad_response_and_keeps_the_old_session(string token)
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.Login.Replace(Samples.Token, token).Replace("Rowan", "Wren"))
            .Answer(HttpStatusCode.OK, Samples.Account);

        var result = await client.DevLoginAsync("Wren");
        await client.GetMeAsync();

        Assert.Equal(BackendFailure.BadResponse, result.Failure);
        Assert.Equal("Rowan", client.Account!.Name);
        Assert.Equal($"Bearer {Samples.Token}", fake.Sent[1].Headers["Authorization"]);
    }

    [Fact]
    public async Task A_second_login_replaces_the_session()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.Login.Replace(Samples.Token, "second-token").Replace("Rowan", "Wren"))
            .Answer(HttpStatusCode.OK, Samples.Account);

        await client.DevLoginAsync("Wren");
        await client.GetMeAsync();

        Assert.Equal("Wren", client.Account!.Name);
        Assert.Equal("Bearer second-token", fake.Sent[1].Headers["Authorization"]);
    }

    [Fact]
    public async Task An_expired_session_is_unauthorized()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.Unauthorized);

        var result = await client.GetMeAsync();

        Assert.Equal(BackendFailure.Unauthorized, result.Failure);
        Assert.Equal(401, result.Status);
    }
}
