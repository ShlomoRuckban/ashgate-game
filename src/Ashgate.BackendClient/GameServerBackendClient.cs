namespace Ashgate.BackendClient;

/// <summary>
/// The game servers' side of the backend: read any character and its skill state, and write its progress and skill state.
/// Sends the server key as <c>X-Game-Server-Key</c>; never a session. Game clients never hold a server key, so they never
/// make one of these. Safe to call from several tasks at once (the key never changes).
/// Calls return a <see cref="BackendResult"/> instead of throwing; only a bad argument (null, or a skill write with null
/// entries or an undefined class), the caller's own cancellation, or disposing the client during or before a call throws.
/// </summary>
public sealed class GameServerBackendClient : IDisposable
{
    internal const string KeyHeader = "X-Game-Server-Key";

    private readonly BackendHttp _http;
    private readonly string _serverKey;

    /// <param name="options">The backend's address and timeout.</param>
    /// <param name="serverKey">One of the backend's <c>GameServers:Keys</c>, from the server's own configuration. Never logged.</param>
    public GameServerBackendClient(BackendClientOptions options, string serverKey)
        : this(options, serverKey, null)
    {
    }

    // Internal: only the client's own handler is known to refuse redirects, which would carry the key to another host.
    /// <param name="handler">A handler to send through (tests); the client doesn't dispose it. Null: the client makes and owns its own.</param>
    internal GameServerBackendClient(BackendClientOptions options, string serverKey, HttpMessageHandler? handler)
    {
        if (string.IsNullOrWhiteSpace(serverKey))
        {
            throw new ArgumentException("A game server key is required (the backend's GameServers:Keys).", nameof(serverKey));
        }
        // Checked here so a bad key can't make every call throw or look like a network fault. The message never echoes it.
        if (!HeaderValue.IsSafe(serverKey))
        {
            throw new ArgumentException(
                "The game server key must be printable ASCII with no spaces or line breaks (check for a trailing newline in its config).",
                nameof(serverKey));
        }
        _serverKey = serverKey;
        _http = new BackendHttp(options, handler);
    }

    /// <summary>Any character, whichever account owns it.</summary>
    public async Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) =>
        BackendHttp.ForCharacter(
            await _http.SendAsync<CharacterResponse>(BackendOperations.ServerGetCharacter, id, null, Authorize, ct).ConfigureAwait(false),
            id, BackendOperations.ServerGetCharacter);

    /// <summary>
    /// Sets a character's level, XP and currency. <paramref name="progress"/> carries the <see cref="CharacterResponse.Version"/>
    /// read before; if the character changed since, the result is <see cref="BackendFailure.Conflict"/> and nothing is stored:
    /// read it again and retry. The values are absolute, so a retry must start from the fresh read, not from totals held
    /// before it. On success the result holds the stored character with its new version. <see cref="BackendFailure.Unreachable"/>
    /// doesn't mean nothing was stored: the write may have landed before the answer was lost (a retry then gets a conflict).
    /// </summary>
    public async Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var result = await _http.SendAsync<CharacterResponse>(BackendOperations.SetProgress, id, progress, Authorize, ct).ConfigureAwait(false);
        return BackendHttp.ForCharacter(result, id, BackendOperations.SetProgress);
    }

    /// <summary>Any character's skill tree state.</summary>
    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) =>
        _http.SendAsync<SkillStateResponse>(BackendOperations.ServerGetSkills, id, null, Authorize, ct);

    /// <summary>
    /// Replaces a character's skill tree state. Like <see cref="SetProgressAsync"/> it carries the version read and shares it
    /// with progress writes: a stale one is <see cref="BackendFailure.Conflict"/>, and the returned version is the one the
    /// next write (skills or progress) sends. An advanced class below level 10 is <see cref="BackendFailure.Rejected"/>.
    /// To drop below level 10 with a class, write the skills without it first, then the progress with the version returned.
    /// </summary>
    public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Skills is null || state.Skillbar is null || state.Skills.Any(s => s?.Modifiers is null || s.SkillId is null)
            || state.Skillbar.Any(s => s?.SkillId is null) || state.Skills.Any(s => s.Modifiers.Any(m => m is null)))
        {
            throw new ArgumentException("A skill write needs its lists, with no null entries.", nameof(state));
        }
        if (state.AdvancedClass is { } branch && !Enum.IsDefined(branch))
        {
            throw new ArgumentException($"Not an advanced class: {(int)branch}.", nameof(state));
        }
        return _http.SendAsync<SkillStateResponse>(BackendOperations.SetSkills, id, state, Authorize, ct);
    }

    private void Authorize(System.Net.Http.Headers.HttpRequestHeaders headers) => headers.Add(KeyHeader, _serverKey);

    public void Dispose() => _http.Dispose();
}
