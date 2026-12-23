namespace Ashgate.BackendClient;

/// <summary>
/// A game server's check of a joining player, made with the player's own session token: the token's account
/// (<see cref="GetMeAsync"/>) and its characters (<see cref="ListCharactersAsync"/>), nothing else. The session is the
/// player's, so this type can't log it out, write with it or read beyond those two. Dispose it right after the check.
/// The token is never logged nor put in a message. Calls return a <see cref="BackendResult"/> like
/// <see cref="PlayerBackendClient"/>'s; not thread-safe.
/// </summary>
public sealed class PlayerTokenClient : IDisposable
{
    /// <summary>The longest token taken. The backend's are 43 characters; a token comes from an untrusted join message.</summary>
    public const int MaxTokenLength = 256;

    private readonly PlayerBackendClient _client;

    private PlayerTokenClient(PlayerBackendClient client)
    {
        _client = client;
    }

    /// <summary>
    /// A client that sends <paramref name="sessionToken"/> as <c>Authorization: Bearer</c>. A token that isn't usable (see
    /// <see cref="IsUsableToken"/>) throws <see cref="ArgumentException"/> without echoing it, so check untrusted input first.
    /// </summary>
    public static PlayerTokenClient Create(BackendClientOptions options, string sessionToken) => Create(options, sessionToken, null);

    /// <param name="handler">A handler to send through (tests); the client doesn't dispose it.</param>
    internal static PlayerTokenClient Create(BackendClientOptions options, string sessionToken, HttpMessageHandler? handler)
    {
        if (!IsUsableToken(sessionToken))
        {
            throw new ArgumentException(
                $"A session token must be 1 to {MaxTokenLength} printable ASCII characters with no spaces or line breaks.", nameof(sessionToken));
        }
        return new PlayerTokenClient(PlayerBackendClient.FromSessionToken(options, sessionToken, handler));
    }

    /// <summary>Whether <paramref name="sessionToken"/> can be sent: 1 to <see cref="MaxTokenLength"/> printable ASCII characters, no spaces.</summary>
    public static bool IsUsableToken(string? sessionToken) => sessionToken is { Length: <= MaxTokenLength } && HeaderValue.IsSafe(sessionToken);

    /// <summary>The token's account, with its role. <see cref="BackendFailure.Unauthorized"/>: the backend doesn't accept the token.</summary>
    public Task<BackendResult<AccountResponse>> GetMeAsync(CancellationToken ct = default) => _client.GetMeAsync(ct);

    /// <summary>The token's account's characters, oldest first.</summary>
    public Task<BackendResult<IReadOnlyList<CharacterResponse>>> ListCharactersAsync(CancellationToken ct = default) => _client.ListCharactersAsync(ct);

    public void Dispose() => _client.Dispose();
}
