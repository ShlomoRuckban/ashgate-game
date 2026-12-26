using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ashgate.BackendClient;

namespace Ashgate.Login;

/// <summary>
/// An in-memory stand-in for the backend's player endpoints, for scenarios (and the default in any scenario run, so no
/// scenario reaches the network). It keeps the backend's name rules, its case-blind name uniqueness and a character
/// limit, counts calls per operation, and can fail the next call of an operation or hold calls until released.
/// </summary>
public sealed class FakeAccountService : IAccountService
{
    public const string Login = "login", Logout = "logout", List = "list", Create = "create", Delete = "delete", Items = "items";

    private readonly Dictionary<string, List<Stored>> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BackendFailure> _failNext = [];
    private readonly Dictionary<string, BackendFailure> _storeThenFail = [];
    private readonly HashSet<string> _held = [];
    private readonly HashSet<Guid> _itemsNotFound = [];
    private readonly Dictionary<string, List<TaskCompletionSource>> _waiting = [];
    private readonly Dictionary<string, int> _calls = [];
    private readonly Dictionary<string, int> _cancelled = [];
    private string? _session;

    /// <summary>The backend's character limit per account (its default is 4).</summary>
    public int MaxCharacters { get; set; } = 4;

    public AccountResponse? Account { get; private set; }

    public string? SessionToken => _session is null ? null : TokenOf(_session);

    /// <summary>The session token a login as <paramref name="account"/> gets, so a scenario can give a town server the same session.</summary>
    public static string TokenOf(string account) => $"fake_session_{account.ToLowerInvariant()}";

    /// <summary>Calls made to <paramref name="op"/> so far, held or cancelled ones included.</summary>
    public int Calls(string op) => _calls.GetValueOrDefault(op);

    /// <summary>Held calls to <paramref name="op"/> that were cancelled before being released.</summary>
    public int Cancelled(string op) => _cancelled.GetValueOrDefault(op);

    /// <summary>Calls to <paramref name="op"/> waiting for <see cref="Release"/>.</summary>
    public int Waiting(string op) => _waiting.TryGetValue(op, out var list) ? list.Count : 0;

    /// <summary>Every stored character of the account, in creation order (empty for an unknown account).</summary>
    public IReadOnlyList<CharacterResponse> CharactersOf(string account) =>
        _accounts.TryGetValue(account, out var list) ? list.Select(s => s.Character).ToList() : [];

    /// <summary>Stores a character for <paramref name="account"/> (creating the account), as if made earlier.</summary>
    public CharacterResponse Seed(string account, string name, int level = 1, string? advancedClass = null, ItemStateResponse? items = null, Guid? id = null)
    {
        var character = new CharacterResponse(id ?? Guid.NewGuid(), name, CharacterClass.Warrior, advancedClass, level, 0, 0, DateTimeOffset.UnixEpoch, 1);
        AccountList(account).Add(new Stored(character, items ?? EmptyItems));
        return character;
    }

    /// <summary>Removes a stored character without a call, as if deleted from another PC.</summary>
    public void RemoveStored(string account, string name) =>
        AccountList(account).RemoveAll(s => string.Equals(s.Character.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>From now on every item read for <paramref name="characterId"/> answers NotFound while it stays listed, like a backend without the item route.</summary>
    public void ItemsAlwaysNotFound(Guid characterId) => _itemsNotFound.Add(characterId);

    /// <summary>The next call to <paramref name="op"/> answers <paramref name="failure"/> and changes nothing (logout: see <see cref="LogoutAsync"/>).</summary>
    public void FailNext(string op, BackendFailure failure) => _failNext[op] = failure;

    /// <summary>The next create or delete does its change, then answers <paramref name="failure"/>, like a write whose answer was lost.</summary>
    public void StoreThenFail(string op, BackendFailure failure) => _storeThenFail[op] = failure;

    /// <summary>From now on calls to <paramref name="op"/> wait until <see cref="Release"/>.</summary>
    public void Hold(string op) => _held.Add(op);

    /// <summary>Stops holding <paramref name="op"/> and lets its waiting calls answer.</summary>
    public void Release(string op)
    {
        _held.Remove(op);
        if (!_waiting.Remove(op, out var list)) return;
        foreach (var gate in list) gate.TrySetResult();
    }

    public async Task<AccountResult<AccountResponse>> DevLoginAsync(string name, CancellationToken ct)
    {
        if (await Begin(Login, ct) is { } failure) return AccountResult<AccountResponse>.Fail(failure);
        if (!ValidName(name, 3, 16)) return AccountResult<AccountResponse>.Fail(BackendFailure.Invalid, "name");
        AccountList(name);
        var key = _accounts.Keys.First(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        _session = key;
        Account = new AccountResponse(AccountId(key), key, AccountRole.Player, DateTimeOffset.UnixEpoch);
        return AccountResult<AccountResponse>.Ok(Account);
    }

    /// <summary>Like the client: the session is dropped on Ok and on an injected Unauthorized, kept on any other failure.</summary>
    public async Task<AccountResult> LogoutAsync(CancellationToken ct)
    {
        var failure = await Begin(Logout, ct);
        if (failure is null or BackendFailure.Unauthorized)
        {
            _session = null;
            Account = null;
        }
        return new AccountResult(failure ?? BackendFailure.None);
    }

    public async Task<AccountResult<IReadOnlyList<CharacterResponse>>> ListCharactersAsync(CancellationToken ct)
    {
        if (await Begin(List, ct) is { } failure) return AccountResult<IReadOnlyList<CharacterResponse>>.Fail(failure);
        return AccountResult<IReadOnlyList<CharacterResponse>>.Ok(CharactersOf(_session!));
    }

    public async Task<AccountResult<CharacterResponse>> CreateCharacterAsync(string name, CharacterClass characterClass, CancellationToken ct)
    {
        if (await Begin(Create, ct) is { } failure) return AccountResult<CharacterResponse>.Fail(failure);
        if (!ValidName(name, 3, 12)) return AccountResult<CharacterResponse>.Fail(BackendFailure.Invalid, "name");
        if (_accounts.Values.SelectMany(l => l).Any(s => string.Equals(s.Character.Name, name, StringComparison.OrdinalIgnoreCase)))
            return AccountResult<CharacterResponse>.Fail(BackendFailure.Conflict, "name taken");
        var mine = AccountList(_session!);
        if (mine.Count >= MaxCharacters) return AccountResult<CharacterResponse>.Fail(BackendFailure.Rejected, "character limit");
        var character = new CharacterResponse(Guid.NewGuid(), name, characterClass, null, 1, 0, 0, DateTimeOffset.UnixEpoch, 1);
        mine.Add(new Stored(character, EmptyItems));
        if (_storeThenFail.Remove(Create, out var lost)) return AccountResult<CharacterResponse>.Fail(lost, "answer lost");
        return AccountResult<CharacterResponse>.Ok(character);
    }

    public async Task<AccountResult> DeleteCharacterAsync(Guid id, CancellationToken ct)
    {
        if (await Begin(Delete, ct) is { } failure) return new AccountResult(failure);
        var removed = AccountList(_session!).RemoveAll(s => s.Character.Id == id) > 0;
        if (removed && _storeThenFail.Remove(Delete, out var lost)) return new AccountResult(lost, "answer lost");
        return removed
            ? new AccountResult(BackendFailure.None)
            : new AccountResult(BackendFailure.NotFound);
    }

    public async Task<AccountResult<ItemStateResponse>> GetItemsAsync(Guid characterId, CancellationToken ct)
    {
        if (await Begin(Items, ct) is { } failure) return AccountResult<ItemStateResponse>.Fail(failure);
        var stored = AccountList(_session!).FirstOrDefault(s => s.Character.Id == characterId);
        return stored is null || _itemsNotFound.Contains(characterId)
            ? AccountResult<ItemStateResponse>.Fail(BackendFailure.NotFound)
            : AccountResult<ItemStateResponse>.Ok(stored.Items);
    }

    public void Dispose()
    {
    }

    // Counts the call, waits while the operation is held, then returns the failure to answer, if any.
    private async Task<BackendFailure?> Begin(string op, CancellationToken ct)
    {
        _calls[op] = Calls(op) + 1;
        ct.ThrowIfCancellationRequested();
        if (_held.Contains(op))
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_waiting.TryGetValue(op, out var list)) _waiting[op] = list = [];
            list.Add(gate);
            using (ct.Register(() =>
            {
                if (!gate.TrySetCanceled(ct)) return;
                list.Remove(gate);
                _cancelled[op] = Cancelled(op) + 1;
            }))
            {
                await gate.Task;
            }
        }
        if (_failNext.Remove(op, out var failure)) return failure;
        if (op != Login && _session is null) return BackendFailure.Unauthorized;
        return null;
    }

    private List<Stored> AccountList(string account)
    {
        if (!_accounts.TryGetValue(account, out var list)) _accounts[account] = list = [];
        return list;
    }

    private static Guid AccountId(string key)
    {
        var bytes = new byte[16];
        var hash = key.ToLowerInvariant().GetHashCode();
        BitConverter.GetBytes(hash).CopyTo(bytes, 0);
        return new Guid(bytes);
    }

    // The backend's rule (NameRules): ASCII letters, digits and '_'.
    private static bool ValidName(string name, int min, int max) =>
        name.Length >= min && name.Length <= max && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static readonly ItemStateResponse EmptyItems = new([], [], [], [], null, 1);

    private sealed record Stored(CharacterResponse Character, ItemStateResponse Items);
}
