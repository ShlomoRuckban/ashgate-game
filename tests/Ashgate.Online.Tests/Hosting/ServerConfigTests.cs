using Ashgate.Online.Hosting;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Hosting;

public class ServerConfigTests
{
    private const string Source = "town.json";

    private static ServerConfigResult Parse(string? json) => ServerConfigReader.Parse(json, Source);

    [Fact]
    public void No_file_gives_the_defaults_with_a_note()
    {
        var result = Parse(null);
        Assert.Null(result.Error);
        Assert.Equal(new ServerConfig(), result.Config);
        Assert.Equal(OnlinePorts.DefaultTownPort, result.Config!.Port);
        Assert.Equal("127.0.0.1", result.Config.BindAddress);
        Assert.Equal(StoreKind.Memory, result.Config.Store);
        Assert.Single(result.Notes);
    }

    [Fact]
    public void Every_missing_value_takes_its_fallback_with_a_note()
    {
        var result = Parse("{}");
        Assert.Null(result.Error);
        Assert.Equal(new ServerConfig(), result.Config);
        foreach (var name in new[] { "port", "bind_address", "backend_url", "key_file", "store", "max_peers", "handshake_timeout_ticks", "leaving_timeout_ticks" })
            Assert.Contains(result.Notes, n => n.Contains($"no {name}"));
    }

    [Fact]
    public void A_full_file_is_read()
    {
        var result = Parse("""
            { "port": 25000, "bind_address": "*", "backend_url": "http://127.0.0.1:5290", "key_file": "C:/keys/town.key",
              "store": "backend", "max_peers": 8, "handshake_timeout_ticks": 120, "leaving_timeout_ticks": 60 }
            """);
        Assert.Null(result.Error);
        var c = result.Config!;
        Assert.Equal(25000, c.Port);
        Assert.Equal("*", c.BindAddress);
        Assert.Equal(new Uri("http://127.0.0.1:5290"), c.BackendUrl);
        Assert.Equal("C:/keys/town.key", c.KeyFile);
        Assert.Equal(StoreKind.Backend, c.Store);
        Assert.Equal(new OnlineLimits { MaxPeers = 8, HandshakeTimeoutTicks = 120, LeavingTimeoutTicks = 60 }, c.Limits);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public void No_backend_address_and_the_memory_store_starts()
    {
        var result = Parse("""{ "port": 25001, "store": "memory" }""");
        Assert.Null(result.Error);
        Assert.Equal(StoreKind.Memory, result.Config!.Store);
        Assert.Null(result.Config.BackendUrl);
    }

    [Theory]
    [InlineData("""{ "port": 0 }""", "port 0")]
    [InlineData("""{ "port": 70000 }""", "port 70000")]
    [InlineData("""{ "port": "24650" }""", "port must be a whole number")]
    [InlineData("""{ "port": 1.5 }""", "port must be a whole number")]
    [InlineData("""{ "bind_address": "localhost" }""", "bind_address 'localhost'")]
    [InlineData("""{ "bind_address": "" }""", "bind_address must be a non-empty text")]
    [InlineData("""{ "backend_url": "ftp://x" }""", "backend_url 'ftp://x'")]
    [InlineData("""{ "backend_url": "not a url" }""", "backend_url 'not a url'")]
    [InlineData("""{ "store": "disk" }""", "store 'disk'")]
    [InlineData("""{ "store": "backend", "key_file": "k" }""", "store \"backend\" needs backend_url")]
    [InlineData("""{ "store": "backend", "backend_url": "http://127.0.0.1:5290" }""", "store \"backend\" needs key_file")]
    [InlineData("""{ "max_peers": "many" }""", "max_peers must be a whole number")]
    [InlineData("""[1, 2]""", "must hold one JSON object")]
    [InlineData("""{ "port": """, "not valid JSON")]
    public void A_bad_value_stops_the_start_with_a_message_naming_it(string json, string expected)
    {
        var result = Parse(json);
        Assert.Null(result.Config);
        Assert.NotNull(result.Error);
        Assert.Contains(expected, result.Error);
        Assert.StartsWith(Source, result.Error);
    }

    [Fact]
    public void A_backend_address_without_a_store_setting_falls_back_to_the_backend()
    {
        var result = Parse("""{ "backend_url": "http://127.0.0.1:5290", "key_file": "k" }""");
        Assert.Null(result.Error);
        Assert.Equal(StoreKind.Backend, result.Config!.Store);
        Assert.Contains(result.Notes, n => n.Contains("no store; using \"backend\""));
    }

    [Fact]
    public void Limits_out_of_range_are_sanitized_with_a_note()
    {
        var result = Parse("""{ "max_peers": 0, "handshake_timeout_ticks": 999999, "leaving_timeout_ticks": -3 }""");
        Assert.Null(result.Error);
        Assert.Equal(new OnlineLimits().Sanitized() with { HandshakeTimeoutTicks = OnlineLimits.MaxHandshakeTimeoutTicks }, result.Config!.Limits);
        Assert.Contains(result.Notes, n => n.Contains("max_peers 0 is out of range; using 32"));
        Assert.Contains(result.Notes, n => n.Contains($"handshake_timeout_ticks 999999 is out of range; using {OnlineLimits.MaxHandshakeTimeoutTicks}"));
        Assert.Contains(result.Notes, n => n.Contains("leaving_timeout_ticks -3 is out of range; using 120"));
    }

    [Fact]
    public void An_unknown_setting_is_noted_and_ignored()
    {
        var result = Parse("""{ "prot": 1 }""");
        Assert.Null(result.Error);
        Assert.Contains(result.Notes, n => n.Contains("unknown setting 'prot'"));
    }
}

public class ServerKeyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ashgate-key-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string KeyFile(string content)
    {
        var path = Path.Combine(_dir, "server.key");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void The_key_is_read_trimmed_and_never_printed()
    {
        const string secret = "s3cr3t-key-value";
        var key = ServerKey.Read(KeyFile($"  {secret}\r\n"), out var error);
        Assert.Null(error);
        Assert.Equal(secret, key!.Value);
        Assert.DoesNotContain(secret, key.ToString());
        Assert.DoesNotContain(secret, $"{key}");
    }

    [Fact]
    public void A_missing_key_file_names_the_path()
    {
        var path = Path.Combine(_dir, "missing.key");
        Assert.Null(ServerKey.Read(path, out var error));
        Assert.Contains(path, error);
    }

    [Theory]
    [InlineData("", "is empty")]
    [InlineData("   \n", "is empty")]
    [InlineData("first-secret\nsecond-secret", "more than one line")]
    public void A_bad_key_file_is_refused_without_its_content(string content, string expected)
    {
        Assert.Null(ServerKey.Read(KeyFile(content), out var error));
        Assert.Contains(expected, error);
        Assert.DoesNotContain("secret", error);
    }

    [Fact]
    public void A_huge_key_file_is_refused()
    {
        Assert.Null(ServerKey.Read(KeyFile(new string('k', ServerKey.MaxFileBytes + 1)), out var error));
        Assert.Contains("larger than", error);
    }
}

public class ClientConfigTests
{
    private const string Source = "user://online.json";

    [Fact]
    public void No_file_connects_to_localhost_on_the_default_port()
    {
        var config = ClientConfigReader.Parse(null, Source, out var notes);
        Assert.Equal("127.0.0.1", config.Address);
        Assert.Equal(OnlinePorts.DefaultTownPort, config.Port);
        Assert.Single(notes);
    }

    [Fact]
    public void A_file_is_read()
    {
        var config = ClientConfigReader.Parse("""{ "address": "192.0.2.10", "port": 25000 }""", Source, out var notes);
        Assert.Equal(new ClientConfig { Address = "192.0.2.10", Port = 25000 }, config);
        Assert.Empty(notes);
    }

    [Theory]
    [InlineData("""{ "address": "", "port": 0 }""")]
    [InlineData("""{ "address": "two words", "port": "x" }""")]
    [InlineData("""{ "address": 5, "port": 65536 }""")]
    [InlineData("""not json""")]
    [InlineData("""[]""")]
    public void Bad_values_fall_back_with_a_note(string json)
    {
        var config = ClientConfigReader.Parse(json, Source, out var notes);
        Assert.Equal(new ClientConfig(), config);
        Assert.NotEmpty(notes);
    }
}
