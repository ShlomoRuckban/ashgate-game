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
    };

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
    [InlineData(HttpStatusCode.UnprocessableEntity)]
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
    public async Task A_cancelled_token_throws_before_sending()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Character);
        using var client = fake.Server();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetCharacterAsync(Samples.CharacterId, new CancellationToken(true)));
    }
}
