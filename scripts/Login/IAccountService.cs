using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Ashgate.BackendClient;

namespace Ashgate.Login;

/// <summary>
/// What the login and character select screens ask of the backend, above <see cref="PlayerBackendClient"/>, so scenarios
/// can put <see cref="FakeAccountService"/> in its place. Calls answer with an <see cref="AccountResult"/>, never an
/// exception for a backend answer; only the caller's own cancellation throws (<see cref="OperationCanceledException"/>).
/// Main thread only, like the client.
/// </summary>
public interface IAccountService : IDisposable
{
    /// <summary>The account the last login returned, or null while logged out.</summary>
    AccountResponse? Account { get; }

    /// <summary>The logged-in session's token for the town's join check, or null while logged out. Never log it or show it.</summary>
    string? SessionToken { get; }

    Task<AccountResult<AccountResponse>> DevLoginAsync(string name, CancellationToken ct);

    /// <summary>Logged out afterwards when the answer is Ok or <see cref="BackendFailure.Unauthorized"/>.</summary>
    Task<AccountResult> LogoutAsync(CancellationToken ct);

    Task<AccountResult<IReadOnlyList<CharacterResponse>>> ListCharactersAsync(CancellationToken ct);

    Task<AccountResult<CharacterResponse>> CreateCharacterAsync(string name, CharacterClass characterClass, CancellationToken ct);

    Task<AccountResult> DeleteCharacterAsync(Guid id, CancellationToken ct);

    /// <summary>A player's item read: chest contents empty, no generator.</summary>
    Task<AccountResult<ItemStateResponse>> GetItemsAsync(Guid characterId, CancellationToken ct);
}

/// <summary>A call's outcome: <see cref="BackendFailure.None"/> when it worked. <see cref="Detail"/> is for logs and never holds a token.</summary>
public record AccountResult(BackendFailure Failure, string? Detail = null)
{
    public bool IsOk => Failure == BackendFailure.None;

    public static AccountResult From(BackendResult result) => new(result.Failure, result.IsOk ? null : result.ToString());
}

/// <summary>A call's outcome with its value, set when <see cref="AccountResult.IsOk"/>.</summary>
public sealed record AccountResult<T>(BackendFailure Failure, T? Value, string? Detail = null) : AccountResult(Failure, Detail)
    where T : class
{
    public static AccountResult<T> From(BackendResult<T> result) =>
        new(result.Failure, result.IsOk ? result.Value : null, result.IsOk ? null : result.ToString());

    public static AccountResult<T> Ok(T value) => new(BackendFailure.None, value);

    public static AccountResult<T> Fail(BackendFailure failure, string? detail = null) => new(failure, null, detail);
}
