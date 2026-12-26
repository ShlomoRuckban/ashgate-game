using Ashgate.BackendClient;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Town;

/// <summary>The account a join was checked for: its id, name and role, as the backend gave them at the join.</summary>
public sealed record JoinedAccount(Guid AccountId, string Name, AccountRole Role);

/// <summary>A join check's outcome: the account (<see cref="Refusal"/> is <see cref="JoinRefusal.None"/>), or why not, with a line for the log.</summary>
public sealed record JoinCheckResult(JoinRefusal Refusal, JoinedAccount? Account, string? Detail = null)
{
    public bool IsOk => Account is not null;

    public static JoinCheckResult Ok(JoinedAccount account) => new(JoinRefusal.None, account);

    public static JoinCheckResult Refused(JoinRefusal refusal, string? detail = null) => new(refusal, null, detail);
}

/// <summary>
/// Checks that a joining player's session token belongs to an account that owns the character asked for. Only the caller's
/// cancellation throws (<see cref="OperationCanceledException"/>); every other outcome is a <see cref="JoinCheckResult"/>.
/// The token is used for the check only: never stored, logged or put in a detail.
/// </summary>
public interface IJoinCheck
{
    Task<JoinCheckResult> CheckAsync(string sessionToken, Guid characterId, CancellationToken ct);
}

/// <summary>
/// The check with the player's own session, until the backend can check a player for game servers: a <see cref="PlayerTokenClient"/> built from the token reads
/// <c>GET /accounts/me</c> and <c>GET /characters</c>, and is disposed right after, which drops the token. A backend that
/// doesn't answer refuses the join (<see cref="JoinRefusal.CheckUnavailable"/>); nothing falls back to trusting the client.
/// </summary>
public sealed class SessionJoinCheck : IJoinCheck
{
    private readonly Func<string, PlayerTokenClient> _create;

    public SessionJoinCheck(BackendClientOptions options)
        : this(token => PlayerTokenClient.Create(options, token))
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    /// <summary>With the token client made by <paramref name="create"/> (tests give it a fake backend).</summary>
    public SessionJoinCheck(Func<string, PlayerTokenClient> create)
    {
        _create = create ?? throw new ArgumentNullException(nameof(create));
    }

    public async Task<JoinCheckResult> CheckAsync(string sessionToken, Guid characterId, CancellationToken ct)
    {
        if (!PlayerTokenClient.IsUsableToken(sessionToken)) return JoinCheckResult.Refused(JoinRefusal.BadSession, "the token isn't one a session can have");
        PlayerTokenClient client;
        try
        {
            client = _create(sessionToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Only the type: a message could quote the token.
            return JoinCheckResult.Refused(JoinRefusal.CheckUnavailable, $"the token client couldn't be made ({e.GetType().Name})");
        }
        using var _ = client;
        var me = await client.GetMeAsync(ct).ConfigureAwait(false);
        if (!me.IsOk) return Failed("account", me);
        var list = await client.ListCharactersAsync(ct).ConfigureAwait(false);
        if (!list.IsOk) return Failed("character list", list);
        var account = me.Value!;
        if (!list.Value!.Any(c => c.Id == characterId))
            return JoinCheckResult.Refused(JoinRefusal.NotYourCharacter, $"account {account.Id} has no character {characterId}");
        return JoinCheckResult.Ok(new JoinedAccount(account.Id, account.Name, account.Role));
    }

    // BackendResult's text names the call's outcome and status, never the token.
    private static JoinCheckResult Failed(string read, BackendResult result) => JoinCheckResult.Refused(
        result.Failure == BackendFailure.Unauthorized ? JoinRefusal.BadSession : JoinRefusal.CheckUnavailable,
        $"the {read} read failed: {result}");
}

/// <summary>
/// The check for the in-memory store (scenarios and CI, which have no backend), answering as <see cref="SessionJoinCheck"/>
/// does against the backend: an unknown token is a bad session, a character not on the token's account in the store's list
/// at check time is refused (as the backend's GET /characters answers on every join), and an injected failure answers as an
/// unreachable backend. Safe to call from several tasks at once.
/// </summary>
public sealed class MemoryJoinCheck(MemoryCharacterStore store) : IJoinCheck
{
    private readonly MemoryCharacterStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly object _lock = new();
    private readonly Dictionary<string, JoinedAccount> _sessions = new(StringComparer.Ordinal);
    private int _failNext;
    private int _checks;
    private TaskCompletionSource? _hold;

    /// <summary>The checks answered so far.</summary>
    public int Checks
    {
        get { lock (_lock) return _checks; }
    }

    /// <summary>Adds (or replaces) a session: its token and its account, which owns <paramref name="characters"/> in the store.</summary>
    /// <exception cref="ArgumentException">The token isn't one a session can have.</exception>
    public void Add(string sessionToken, JoinedAccount account, IEnumerable<Guid> characters)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(characters);
        if (!PlayerTokenClient.IsUsableToken(sessionToken)) throw new ArgumentException("not a usable session token", nameof(sessionToken));
        foreach (var id in characters) _store.SetOwner(id, account.AccountId);
        lock (_lock) _sessions[sessionToken] = account;
    }

    /// <summary>The account of the session <paramref name="sessionToken"/>, or null for an unknown one.</summary>
    public JoinedAccount? AccountOf(string sessionToken)
    {
        lock (_lock) return _sessions.GetValueOrDefault(sessionToken);
    }

    /// <summary>The next <paramref name="count"/> checks answer as an unreachable backend.</summary>
    public void FailNext(int count = 1)
    {
        lock (_lock) _failNext += Math.Max(0, count);
    }

    /// <summary>Every later check waits until <see cref="ReleaseHeld"/>, then answers from the sessions and store as they are then.</summary>
    public void HoldChecks()
    {
        lock (_lock) _hold ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Lets the held checks answer; later checks answer at once.</summary>
    public void ReleaseHeld()
    {
        TaskCompletionSource? hold;
        lock (_lock)
        {
            hold = _hold;
            _hold = null;
        }
        hold?.TrySetResult();
    }

    public Task<JoinCheckResult> CheckAsync(string sessionToken, Guid characterId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Task? held;
        lock (_lock) held = _hold?.Task;
        return held is null ? Task.FromResult(Answer(sessionToken, characterId)) : AfterHold(held, sessionToken, characterId, ct);
    }

    private async Task<JoinCheckResult> AfterHold(Task held, string sessionToken, Guid characterId, CancellationToken ct)
    {
        await held.WaitAsync(ct).ConfigureAwait(false);
        return Answer(sessionToken, characterId);
    }

    private JoinCheckResult Answer(string sessionToken, Guid characterId)
    {
        lock (_lock)
        {
            _checks++;
            if (_failNext > 0)
            {
                _failNext--;
                return JoinCheckResult.Refused(JoinRefusal.CheckUnavailable, "the account read failed: Unreachable (injected)");
            }
            if (!PlayerTokenClient.IsUsableToken(sessionToken) || !_sessions.TryGetValue(sessionToken, out var account))
                return JoinCheckResult.Refused(JoinRefusal.BadSession, "no such session in the in-memory store");
            return _store.CharactersOf(account.AccountId).Contains(characterId)
                ? JoinCheckResult.Ok(account)
                : JoinCheckResult.Refused(JoinRefusal.NotYourCharacter, $"account {account.AccountId} has no character {characterId}");
        }
    }
}
