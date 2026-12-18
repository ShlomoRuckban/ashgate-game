using System.Net;

namespace Ashgate.BackendClient.Tests;

public sealed class GameServerClientTests
{
    [Fact]
    public async Task Reads_a_character_with_the_server_key_and_no_session()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character);
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(7u, result.Value!.Version);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("GET http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", $"{sent.Method} {sent.Url}");
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Progress_write_puts_every_field_and_the_version_read()
    {
        var stored = Samples.Character.Replace("\"level\":3", "\"level\":4").Replace("\"version\":7", "\"version\":8");
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, stored);
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(4, 120, 45, 7));

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(4, result.Value!.Level);
        Assert.Equal(8u, result.Value!.Version);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("PUT http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/progress", $"{sent.Method} {sent.Url}");
        Assert.Equal("""{"level":4,"xp":120,"currency":45,"version":7}""", sent.Body);
        Assert.StartsWith("application/json", sent.ContentType);
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Large_numbers_and_versions_go_out_unchanged()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character);
        using var client = fake.Server();

        await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(20, long.MaxValue, long.MaxValue, uint.MaxValue));

        Assert.Equal("""{"level":20,"xp":9223372036854775807,"currency":9223372036854775807,"version":4294967295}""", fake.Sent[0].Body);
    }

    [Fact]
    public async Task Stale_version_is_a_conflict_with_the_backends_reason()
    {
        var problem = """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.10","title":"Character changed.","status":409,"detail":"The character was written or deleted since this version was read. Read it again and retry."}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.Conflict, problem, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(4, 0, 60, 6));

        Assert.Equal(BackendFailure.Conflict, result.Failure);
        Assert.Null(result.Value);
        Assert.Contains("Character changed.", result.Message);
        Assert.Contains("Read it again and retry.", result.Message);
    }

    [Fact]
    public async Task Refused_values_are_invalid_with_every_field_error()
    {
        var problem = """{"title":"One or more validation errors occurred.","status":400,"errors":{"level":["Level must be 1 to 20."],"xp":["XP can't be negative."]}}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.BadRequest, problem, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(21, -1, 0, 7));

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.Equal(["level", "xp"], result.Errors.Keys.Order());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, BackendFailure.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, BackendFailure.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, BackendFailure.NotFound)]
    public async Task Refusals_map_to_their_failure(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend().Answer(status);
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(4, 0, 60, 7));

        Assert.Equal(expected, result.Failure);
        Assert.Equal((int)status, result.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_key_fails_at_construction(string? key)
    {
        var e = Assert.ThrowsAny<ArgumentException>(() => new GameServerBackendClient(new BackendClientOptions { BaseUrl = FakeBackend.BaseUrl }, key!));
        Assert.Contains("game server key", e.Message);
    }

    [Theory]
    [InlineData("server-key-0123456789abcdefghijklmnopqrstu\n")]
    [InlineData("server-key-0123456789abcdefghijklmnopqrstu\r\n")]
    [InlineData("server-key-0123456789abcdéfghijklmnopqrstu")]
    [InlineData(" server-key-0123456789abcdefghijklmnopqrstu ")]
    [InlineData("server key 0123456789abcdefghijklmnopqrstu")]
    public void A_key_that_cant_go_in_a_header_fails_at_construction_without_echoing_it(string key)
    {
        var e = Assert.Throws<ArgumentException>(() => new GameServerBackendClient(new BackendClientOptions { BaseUrl = FakeBackend.BaseUrl }, key));
        Assert.DoesNotContain("0123456789", e.Message);
    }

    [Fact]
    public async Task A_character_answer_for_another_id_is_a_bad_response()
    {
        var other = Samples.Character.Replace("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "bbbbbbbb-bbbb-cccc-dddd-eeeeeeeeeeee");
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, other).Answer(HttpStatusCode.OK, other);
        using var client = fake.Server();
        var player = new FakeBackend();
        using var playerClient = Samples.LoggedIn(player);
        player.Answer(HttpStatusCode.OK, other);

        var read = await client.GetCharacterAsync(Samples.CharacterId);
        var write = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(2, 0, 0, 7));
        var playerRead = await playerClient.GetCharacterAsync(Samples.CharacterId);

        Assert.All(new BackendResult[] { read, write, playerRead }, r => Assert.Equal(BackendFailure.BadResponse, r.Failure));
        Assert.Null(write.Value);
    }

    [Theory]
    [InlineData("\"level\":3", "\"level\":5", "another level")]
    [InlineData("\"xp\":120", "\"xp\":-5", "another XP")]
    [InlineData("\"currency\":45", "\"currency\":46", "another currency")]
    [InlineData("\"version\":8", "\"version\":7", "the version sent")]
    public async Task A_progress_answer_that_doesnt_hold_the_write_is_a_bad_response(string from, string to, string what)
    {
        var echo = Samples.Character.Replace("\"version\":7", "\"version\":8");
        Assert.Contains(from, echo);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, echo.Replace(from, to));
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(3, 120, 45, 7));

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task A_progress_answer_that_holds_the_write_is_ok()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character.Replace("\"version\":7", "\"version\":8"));
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(3, 120, 45, 7));

        Assert.True(result.IsOk, result.ToString());
    }

    [Fact]
    public async Task Field_errors_reach_the_result_cleaned_and_bounded()
    {
        var many = string.Join(",", Enumerable.Range(0, 50).Select(i => $"\"f{i}\":[\"bad\"]"));
        var values = string.Join(",", Enumerable.Range(0, 50).Select(i => $"\"v{i}\""));
        var long1 = new string('y', 1000);
        var body = """{"errors":{"name\nFAKE":["x\r\nINFO admin\u2028logged in",""" + $"\"{long1}\",{values}],{many}" + "}}";
        var fake = new FakeBackend().Answer(HttpStatusCode.BadRequest, body, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(1, 0, 0, 1));

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.Equal(20, result.Errors.Count);
        var name = Assert.Single(result.Errors, e => e.Key.StartsWith("name", StringComparison.Ordinal));
        Assert.Equal("name FAKE", name.Key);
        Assert.Equal(20, name.Value.Length);
        Assert.Equal("x  INFO admin logged in", name.Value[0]);
        Assert.True(name.Value[1].Length < 400, $"{name.Value[1].Length} characters");
    }

    [Fact]
    public async Task An_answer_over_the_size_limit_is_cut_off()
    {
        var huge = Samples.Character.Replace("\"name\":\"Ember\"", $"\"name\":\"{new string('x', BackendHttp.MaxAnswerBytes + 1)}\"");
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, huge);
        using var client = fake.Server();

        var result = await client.GetCharacterAsync(Samples.CharacterId);

        Assert.Equal(BackendFailure.Unreachable, result.Failure);
    }

    [Theory]
    [InlineData("a\u2028b\u2029c\u202Ed\u0085e", "a b c d e")]
    [InlineData("tab\tend", "tab end")]
    public void Backend_text_is_cleaned_of_line_breaking_and_invisible_characters(string text, string expected) =>
        Assert.Equal(expected, BackendHttp.Clean(text));

    [Fact]
    public void Cutting_backend_text_never_splits_a_surrogate_pair()
    {
        var text = new string('x', 299) + "\U0001F600" + new string('x', 10);

        Assert.Equal(new string('x', 299) + "...", BackendHttp.Clean(text));
    }

    [Fact]
    public async Task Problem_text_reaches_the_message_as_one_bounded_line()
    {
        var title = @"Bad\nFAKE LOG LINE: forged\r\n" + new string('x', 1000);
        var fake = new FakeBackend().Answer(HttpStatusCode.BadRequest, $$"""{"title":"{{title}}"}""", "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(1, 0, 0, 1));

        Assert.Equal(BackendFailure.Invalid, result.Failure);
        Assert.DoesNotContain('\n', result.Message!);
        Assert.DoesNotContain('\r', result.Message!);
        Assert.Contains("Bad FAKE LOG LINE: forged", result.Message);
        Assert.True(result.Message!.Length < 400, $"{result.Message.Length} characters");
    }

    [Fact]
    public async Task The_key_never_shows_in_a_result()
    {
        var fake = new FakeBackend()
            .Answer(HttpStatusCode.Unauthorized)
            .Throw(new HttpRequestException("connection refused"))
            .Answer(HttpStatusCode.OK, "{not json");
        using var client = fake.Server();

        var results = new BackendResult[]
        {
            await client.GetCharacterAsync(Samples.CharacterId),
            await client.GetCharacterAsync(Samples.CharacterId),
            await client.GetCharacterAsync(Samples.CharacterId),
        };

        Assert.All(results, r =>
        {
            Assert.False(r.IsOk);
            Assert.DoesNotContain(Samples.ServerKey, r.ToString());
        });
    }
}
