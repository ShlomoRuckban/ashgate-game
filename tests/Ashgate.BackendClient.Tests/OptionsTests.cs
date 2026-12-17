using System.Net;

namespace Ashgate.BackendClient.Tests;

public sealed class OptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("/relative/path")]
    [InlineData("ftp://backend.test/")]
    [InlineData("file:///c:/backend")]
    public void A_missing_or_bad_base_url_fails_at_construction_naming_it(string? url)
    {
        var options = new BackendClientOptions { BaseUrl = url is null ? null : new Uri(url, UriKind.RelativeOrAbsolute) };

        var player = Assert.Throws<ArgumentException>(() => new PlayerBackendClient(options));
        var server = Assert.Throws<ArgumentException>(() => new GameServerBackendClient(options, Samples.ServerKey));

        Assert.Contains("BaseUrl", player.Message);
        Assert.Contains("BaseUrl", server.Message);
    }

    [Fact]
    public void Null_options_fail_at_construction()
    {
        Assert.Throws<ArgumentNullException>(() => new PlayerBackendClient(null!));
    }

    [Theory]
    [InlineData("http://backend.test/api", "http://backend.test/api/characters")]
    [InlineData("http://backend.test/api/", "http://backend.test/api/characters")]
    [InlineData("https://backend.test", "https://backend.test/characters")]
    [InlineData("http://backend.test:5080/?q=1#frag", "http://backend.test:5080/characters")]
    public async Task A_base_url_path_is_kept(string baseUrl, string expected)
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Login).Answer(HttpStatusCode.OK, "[]");
        using var client = new PlayerBackendClient(new BackendClientOptions { BaseUrl = new Uri(baseUrl) }, fake);

        await client.DevLoginAsync("Rowan");
        await client.ListCharactersAsync();

        Assert.Equal(expected, fake.Sent[1].Url);
    }

    [Theory]
    [InlineData(null, 10_000)]
    [InlineData(0, 10_000)]
    [InlineData(-5, 10_000)]
    [InlineData(2500, 2500)]
    public void Timeout_falls_back_to_the_default_when_missing_or_not_positive(int? ms, int expectedMs)
    {
        var options = new BackendClientOptions { BaseUrl = FakeBackend.BaseUrl, Timeout = ms is null ? null : TimeSpan.FromMilliseconds(ms.Value) };

        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), options.EffectiveTimeout);
    }

    [Fact]
    public async Task The_client_doesnt_dispose_a_handler_it_was_given()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.NotFound).Answer(HttpStatusCode.NotFound);
        using (var first = fake.Player())
        {
            await first.DevLoginAsync("Rowan");
        }
        using var second = fake.Player();

        var result = await second.DevLoginAsync("Rowan");

        Assert.Equal(BackendFailure.NotFound, result.Failure);
    }
}
