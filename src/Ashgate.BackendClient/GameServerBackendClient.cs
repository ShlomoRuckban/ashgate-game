namespace Ashgate.BackendClient;

/// <summary>
/// The game servers' side of the backend: read any character and its skill state, and write its progress and skill state.
/// Sends the server key as <c>X-Game-Server-Key</c>; never a session. Game clients never hold a server key, so they never
/// make one of these. Safe to call from several tasks at once (the key never changes), but keep at most one write in
/// flight per character (see <see cref="SetProgressAsync"/>). Keep one long-lived instance per process, since each
/// instance opens its own connections.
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
    /// read before; if the character changed since, the result is <see cref="BackendFailure.Conflict"/> and nothing is stored.
    /// On success the result holds the stored character with its new version; an answer that doesn't hold the values sent,
    /// or keeps the old version, is a <see cref="BackendFailure.BadResponse"/>.
    /// Only <see cref="BackendFailure.Invalid"/>, <see cref="BackendFailure.Unauthorized"/>, <see cref="BackendFailure.Forbidden"/>,
    /// <see cref="BackendFailure.NotFound"/>, <see cref="BackendFailure.Conflict"/> and <see cref="BackendFailure.Rejected"/> mean
    /// nothing was stored by this call. Any other failure, or cancelling the call, may have stored the write, possibly later
    /// than a fresh read shows. So after such a failure, send the exact same request again (same values and version, with a
    /// delay between tries) while the answer is <see cref="BackendFailure.Unreachable"/> or <see cref="BackendFailure.UnexpectedStatus"/>
    /// (any status, such as a 5xx or a 429). The version lets at most one of them be stored. Ok settles it as stored. A Conflict on a resend means the
    /// stored version moved past the one sent, so the first try can no longer land: read the character, and if it holds what
    /// was sent the write landed; otherwise something else wrote it, so log that loudly and redo the write from the fresh
    /// read. Progress and skill writes share the version, so keep at most one write in flight per character across both.
    /// Any other answer to a resend says nothing about the first try: stop writing that character until the fault is fixed.
    /// The client reads every 409 as a stale version. Never fold new gains
    /// into a write while an earlier one is unsettled. The values are absolute, so a new write starts from the last stored
    /// state, never from older totals.
    /// </summary>
    public async Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var op = BackendOperations.SetProgress;
        var result = BackendHttp.ForCharacter(
            await _http.SendAsync<CharacterResponse>(op, id, progress, Authorize, ct).ConfigureAwait(false), id, op);
        if (result.IsOk && result.Value is { } c
            && (c.Level != progress.Level || c.Xp != progress.Xp || c.Currency != progress.Currency || c.Version == progress.Version))
        {
            return BackendHttp.NotWhatWasSent<CharacterResponse>(result, op);
        }
        return result;
    }

    /// <summary>Any character's skill tree state.</summary>
    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) =>
        _http.SendAsync<SkillStateResponse>(BackendOperations.ServerGetSkills, id, null, Authorize, ct);

    /// <summary>
    /// Replaces a character's skill tree state. Like <see cref="SetProgressAsync"/> it carries the version read and shares it
    /// with progress writes: a stale one is <see cref="BackendFailure.Conflict"/>, and the returned version is the one the
    /// next write (skills or progress) sends. An advanced class below level 10 is <see cref="BackendFailure.Rejected"/>.
    /// The backend accepts a write that clears the advanced class (needed before such a level-down, a dev or admin edit:
    /// the design makes the choice final). An answer that doesn't hold what was sent, or keeps the old version, is a
    /// <see cref="BackendFailure.BadResponse"/>. Which failures mean nothing was stored: as for <see cref="SetProgressAsync"/>;
    /// after any other, resend the exact same request until the outcome is clear.
    /// </summary>
    public async Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Skills is null || state.Skillbar is null)
        {
            throw new ArgumentException("A skill write needs its lists, with no null entries.", nameof(state));
        }
        // A copy, checked and then sent and compared, so a caller changing its lists meanwhile changes nothing here.
        var sent = state with
        {
            Skills = state.Skills.Select(s => s is null ? null! : s with { Modifiers = s.Modifiers?.ToArray()! }).ToArray(),
            Skillbar = state.Skillbar.ToArray(),
        };
        if (sent.Skills.Any(s => s?.Modifiers is null || s.SkillId is null || s.Modifiers.Any(m => m is null))
            || sent.Skillbar.Any(s => s?.SkillId is null))
        {
            throw new ArgumentException("A skill write needs its lists, with no null entries.", nameof(state));
        }
        if (sent.AdvancedClass is { } branch && !Enum.IsDefined(branch))
        {
            throw new ArgumentException($"Not an advanced class: {(int)branch}.", nameof(state));
        }
        var result = await _http.SendAsync<SkillStateResponse>(BackendOperations.SetSkills, id, sent, Authorize, ct).ConfigureAwait(false);
        if (result.IsOk && result.Value is { } stored && !SameSkills(stored, sent))
        {
            return BackendHttp.NotWhatWasSent<SkillStateResponse>(result, BackendOperations.SetSkills);
        }
        return result;
    }

    private static bool SameSkills(SkillStateResponse stored, SkillStateRequest sent) =>
        stored.Version != sent.Version
        && stored.AdvancedClass == sent.AdvancedClass
        && Sorted(stored.Skills).SequenceEqual(Sorted(sent.Skills), SkillComparer.Instance)
        && SortedSlots(stored.Skillbar).SequenceEqual(SortedSlots(sent.Skillbar));

    private static IEnumerable<LearnedSkillState> Sorted(IEnumerable<LearnedSkillState> skills) =>
        skills.OrderBy(s => s.SkillId, StringComparer.Ordinal).ThenBy(s => s.Rank);

    private static IEnumerable<SkillbarSlot> SortedSlots(IEnumerable<SkillbarSlot> slots) =>
        slots.OrderBy(s => s.Slot).ThenBy(s => s.SkillId, StringComparer.Ordinal);

    // Same id and rank, and the same modifiers in any order; compared field by field, never through joined strings.
    private sealed class SkillComparer : IEqualityComparer<LearnedSkillState>
    {
        public static readonly SkillComparer Instance = new();

        public bool Equals(LearnedSkillState? a, LearnedSkillState? b) =>
            a is not null && b is not null && string.Equals(a.SkillId, b.SkillId, StringComparison.Ordinal) && a.Rank == b.Rank
            && a.Modifiers.Order(StringComparer.Ordinal).SequenceEqual(b.Modifiers.Order(StringComparer.Ordinal), StringComparer.Ordinal);

        public int GetHashCode(LearnedSkillState s) => s.Rank;
    }

    private void Authorize(System.Net.Http.Headers.HttpRequestHeaders headers) => headers.Add(KeyHeader, _serverKey);

    public void Dispose() => _http.Dispose();
}
