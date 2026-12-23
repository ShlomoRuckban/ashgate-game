using System.Net.Http.Headers;

namespace Ashgate.BackendClient;

/// <summary>
/// The game client's side of the backend: dev login, logout, the logged-in account, its characters (list, read, create,
/// delete) and their skill and item state.
/// Holds the session token after a login and sends it as <c>Authorization: Bearer</c>; never sends a game server key.
/// Calls return a <see cref="BackendResult"/> instead of throwing; only a bad argument (null, or an undefined class), the
/// caller's own cancellation, or disposing the client during or before a call throws (a call made while logged out
/// returns Unauthorized without sending anything, so it doesn't throw for those).
/// Not thread-safe: use one long-lived instance from one thread (the game's main thread), disposed at exit; each instance
/// holds its own connections. A session the backend no longer accepts shows only as <see cref="BackendFailure.Unauthorized"/>
/// on the next call (<see cref="IsLoggedIn"/> stays true): treat that as "log in again".
/// A game server checking a joining player builds a short-lived one with <see cref="FromSessionToken"/> instead.
/// </summary>
public sealed class PlayerBackendClient : IDisposable
{
    private readonly BackendHttp _http;

    // One reference, swapped whole, so a reader never sees a token from one login with the account of another.
    private volatile Session? _session;

    /// <param name="options">The backend's address and timeout.</param>
    public PlayerBackendClient(BackendClientOptions options)
        : this(options, null)
    {
    }

    /// <param name="handler">A handler to send through (tests); the client doesn't dispose it. Null: the client makes and owns its own.</param>
    internal PlayerBackendClient(BackendClientOptions options, HttpMessageHandler? handler)
    {
        _http = new BackendHttp(options, handler);
    }

    /// <summary>
    /// A client that sends an existing session token, for a game server checking a joining player: read the account with
    /// <see cref="GetMeAsync"/> and its characters with <see cref="ListCharactersAsync"/>, then dispose the client. The
    /// session is the player's: don't log it out or write with it. <see cref="Account"/> and <see cref="SessionExpiresAt"/>
    /// stay null (no login answer). The token is never logged nor put in a message; a token that can't go in a header
    /// (empty, spaces, line breaks, non-ASCII) throws <see cref="ArgumentException"/>, so check untrusted input with
    /// <see cref="IsUsableSessionToken"/> first.
    /// </summary>
    public static PlayerBackendClient FromSessionToken(BackendClientOptions options, string sessionToken) =>
        FromSessionToken(options, sessionToken, null);

    internal static PlayerBackendClient FromSessionToken(BackendClientOptions options, string sessionToken, HttpMessageHandler? handler)
    {
        if (!IsUsableSessionToken(sessionToken))
        {
            throw new ArgumentException("A session token must be printable ASCII with no spaces or line breaks.", nameof(sessionToken));
        }
        return new PlayerBackendClient(options, handler) { _session = new Session(sessionToken, null, null) };
    }

    /// <summary>Whether <paramref name="sessionToken"/> can be sent as a bearer token (see <see cref="FromSessionToken"/>).</summary>
    public static bool IsUsableSessionToken(string? sessionToken) => HeaderValue.IsSafe(sessionToken);

    public bool IsLoggedIn => _session is not null;

    /// <summary>For the live check's raw calls only; never logged.</summary>
    internal string? SessionToken => _session?.Token;

    /// <summary>The account of the current session, as the login returned it; null for a client built from a token.</summary>
    public AccountResponse? Account => _session?.Account;

    /// <summary>When the current session expires, as the login returned it.</summary>
    public DateTimeOffset? SessionExpiresAt => _session?.ExpiresAt;

    /// <summary>
    /// Logs in by name (dev login): the first login creates the account. On success the session replaces any earlier one.
    /// <see cref="BackendFailure.NotFound"/> means the backend has dev login turned off; <see cref="BackendFailure.Invalid"/> a name the backend refuses.
    /// </summary>
    public async Task<BackendResult<AccountResponse>> DevLoginAsync(string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        var result = await _http.SendAsync<LoginResponse>(BackendOperations.DevLogin, null, new DevLoginRequest(name), _ => { }, ct)
            .ConfigureAwait(false);
        if (!result.IsOk)
        {
            return BackendResult<AccountResponse>.From(result);
        }
        var login = result.Value!;
        if (!HeaderValue.IsSafe(login.Token))
        {
            return BackendResult<AccountResponse>.From(BackendResult.Fail(
                BackendFailure.BadResponse, result.Status, "POST /auth/dev-login: the session token is empty or can't go in a header."));
        }
        _session = new Session(login.Token, login.Account, login.ExpiresAt);
        return BackendResult<AccountResponse>.Ok(login.Account, result.Status!.Value);
    }

    /// <summary>
    /// Ends the session on the backend. The local session is dropped when the backend confirms (Ok) or no longer knows it
    /// (<see cref="BackendFailure.Unauthorized"/>): after either the player is logged out, so check <see cref="IsLoggedIn"/>, not the result.
    /// </summary>
    public async Task<BackendResult> LogoutAsync(CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.Logout) is { } none)
        {
            return none;
        }
        var sent = _session!;
        var result = await _http.SendAsync(BackendOperations.Logout, null, null, h => Bearer(h, sent.Token), ct).ConfigureAwait(false);
        // A login that finished while this logout was out keeps its own session.
        if (result.IsOk || result.Failure == BackendFailure.Unauthorized)
        {
            Interlocked.CompareExchange(ref _session, null, sent);
        }
        return result;
    }

    /// <summary>
    /// The session's account, read from the backend. After a login, an answer for another account is a
    /// <see cref="BackendFailure.BadResponse"/>; a client built from a token has no account to compare with.
    /// </summary>
    public async Task<BackendResult<AccountResponse>> GetMeAsync(CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.Me) is { } none)
        {
            return BackendResult<AccountResponse>.From(none);
        }
        var sent = _session!;
        var result = await _http.SendAsync<AccountResponse>(BackendOperations.Me, null, null, Authorize, ct).ConfigureAwait(false);
        if (result.IsOk && sent.Account is { } known && result.Value!.Id != known.Id)
        {
            return BackendResult<AccountResponse>.From(BackendResult.Fail(BackendFailure.BadResponse, result.Status,
                $"{BackendOperations.Me.Method} {BackendOperations.Me.PathTemplate}: the answer is for another account."));
        }
        return result;
    }

    /// <summary>The account's characters, oldest first.</summary>
    public async Task<BackendResult<IReadOnlyList<CharacterResponse>>> ListCharactersAsync(CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.ListCharacters) is { } none)
        {
            return BackendResult<IReadOnlyList<CharacterResponse>>.From(none);
        }
        var result = await _http.SendAsync<CharacterResponse[]>(BackendOperations.ListCharacters, null, null, Authorize, ct)
            .ConfigureAwait(false);
        if (!result.IsOk)
        {
            return BackendResult<IReadOnlyList<CharacterResponse>>.From(result);
        }
        return BackendResult<IReadOnlyList<CharacterResponse>>.Ok(result.Value!, result.Status!.Value);
    }

    /// <summary>One of the account's characters. Another account's character is <see cref="BackendFailure.NotFound"/>, like a missing one.</summary>
    public async Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.GetCharacter) is { } none)
        {
            return BackendResult<CharacterResponse>.From(none);
        }
        var result = await _http.SendAsync<CharacterResponse>(BackendOperations.GetCharacter, id, null, Authorize, ct).ConfigureAwait(false);
        return BackendHttp.ForCharacter(result, id, BackendOperations.GetCharacter);
    }

    /// <summary>One of the account's characters' skill tree state (advanced class, learned skills, skillbar).</summary>
    public async Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid characterId, CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.GetSkills) is { } none)
        {
            return BackendResult<SkillStateResponse>.From(none);
        }
        return await _http.SendAsync<SkillStateResponse>(BackendOperations.GetSkills, characterId, null, Authorize, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a character on the account at level 1. <see cref="BackendFailure.Invalid"/>: a name the backend refuses (see
    /// <see cref="BackendResult.Errors"/>); <see cref="BackendFailure.Conflict"/>: the name is taken (names ignore case, across
    /// all accounts); <see cref="BackendFailure.Rejected"/>: the account has reached its character limit. An answer that
    /// doesn't hold the name and class sent is a <see cref="BackendFailure.BadResponse"/>. Only those first three failures,
    /// and <see cref="BackendFailure.Unauthorized"/>, mean nothing was created; after any other, list the characters before
    /// trying again.
    /// </summary>
    public async Task<BackendResult<CharacterResponse>> CreateCharacterAsync(string name, CharacterClass characterClass, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!Enum.IsDefined(characterClass))
        {
            throw new ArgumentException($"Not a character class: {(int)characterClass}.", nameof(characterClass));
        }
        var op = BackendOperations.CreateCharacter;
        if (NotLoggedIn(op) is { } none)
        {
            return BackendResult<CharacterResponse>.From(none);
        }
        var result = await _http.SendAsync<CharacterResponse>(op, null, new CreateCharacterRequest(name, characterClass), Authorize, ct)
            .ConfigureAwait(false);
        if (result.IsOk && (!string.Equals(result.Value!.Name, name, StringComparison.Ordinal) || result.Value.Class != characterClass))
        {
            return BackendHttp.NotWhatWasSent(result, op);
        }
        return result;
    }

    /// <summary>
    /// Deletes one of the account's characters with its skills and items. <see cref="BackendFailure.NotFound"/>: no such
    /// character on this account (already deleted, or another account's).
    /// </summary>
    public async Task<BackendResult> DeleteCharacterAsync(Guid id, CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.DeleteCharacter) is { } none)
        {
            return none;
        }
        return await _http.SendAsync(BackendOperations.DeleteCharacter, id, null, Authorize, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// One of the account's characters' item state, as a player sees it: every pending chest's contents empty and no
    /// enhancement generator. Another account's character is <see cref="BackendFailure.NotFound"/>, like a missing one.
    /// </summary>
    public async Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid characterId, CancellationToken ct = default)
    {
        if (NotLoggedIn(BackendOperations.GetItems) is { } none)
        {
            return BackendResult<ItemStateResponse>.From(none);
        }
        return await _http.SendAsync<ItemStateResponse>(BackendOperations.GetItems, characterId, null, Authorize, ct).ConfigureAwait(false);
    }

    private BackendResult? NotLoggedIn(BackendOperation op) => _session is null
        ? BackendResult.Fail(BackendFailure.Unauthorized, null, $"{op.Method} {op.PathTemplate}: not logged in.")
        : null;

    private void Authorize(HttpRequestHeaders headers) => Bearer(headers, _session?.Token);

    private static void Bearer(HttpRequestHeaders headers, string? token) => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    public void Dispose() => _http.Dispose();

    // Account and ExpiresAt are null for a client built from a token.
    private sealed record Session(string Token, AccountResponse? Account, DateTimeOffset? ExpiresAt);
}
