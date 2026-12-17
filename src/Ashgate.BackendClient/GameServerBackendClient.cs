namespace Ashgate.BackendClient;

/// <summary>
/// The game servers' side of the backend: read any character and write its progress. Sends the server key as
/// <c>X-Game-Server-Key</c>; never a session. Game clients never hold a server key, so they never make one of these.
/// Calls return a <see cref="BackendResult"/> instead of throwing; only the caller's own cancellation throws.
/// </summary>
public sealed class GameServerBackendClient : IDisposable
{
    internal const string KeyHeader = "X-Game-Server-Key";

    private readonly BackendHttp _http;
    private readonly string _serverKey;

    /// <param name="options">The backend's address and timeout.</param>
    /// <param name="serverKey">One of the backend's <c>GameServers:Keys</c>, from the server's own configuration. Never logged.</param>
    /// <param name="handler">A handler to send through (tests); the client doesn't dispose it. Null: the client makes and owns its own.</param>
    public GameServerBackendClient(BackendClientOptions options, string serverKey, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(serverKey))
        {
            throw new ArgumentException("A game server key is required (the backend's GameServers:Keys).", nameof(serverKey));
        }
        _serverKey = serverKey;
        _http = new BackendHttp(options, handler);
    }

    /// <summary>Any character, whichever account owns it.</summary>
    public Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) =>
        _http.SendAsync<CharacterResponse>(BackendOperations.ServerGetCharacter, id, null, Authorize, ct);

    /// <summary>
    /// Sets a character's level, XP and currency. <paramref name="progress"/> carries the <see cref="CharacterResponse.Version"/>
    /// read before; if the character changed since, the result is <see cref="BackendFailure.Conflict"/> and nothing is stored:
    /// read it again and retry. On success the result holds the stored character with its new version.
    /// </summary>
    public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return _http.SendAsync<CharacterResponse>(BackendOperations.SetProgress, id, progress, Authorize, ct);
    }

    private void Authorize(System.Net.Http.Headers.HttpRequestHeaders headers) => headers.Add(KeyHeader, _serverKey);

    public void Dispose() => _http.Dispose();
}
