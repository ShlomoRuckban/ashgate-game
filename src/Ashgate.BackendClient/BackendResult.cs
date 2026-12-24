namespace Ashgate.BackendClient;

public enum BackendFailure
{
    None,

    /// <summary>401: no session, or the session or server key was refused.</summary>
    Unauthorized,

    /// <summary>403: the caller is known but may not do this.</summary>
    Forbidden,

    /// <summary>404: no such resource, another account's character, or the dev login is turned off.</summary>
    NotFound,

    /// <summary>409: for a progress, skill or item write, the character changed since its version was read; for a character create, the name is taken.</summary>
    Conflict,

    /// <summary>400: the backend refused a value; see <see cref="BackendResult.Errors"/>. Also 413, 414 and 431: the request was too large for the backend or a proxy in front of it. Nothing was stored; don't resend.</summary>
    Invalid,

    /// <summary>
    /// 422: a well-formed write that breaks a stored rule (an advanced class below level 10, or a character create past the
    /// account's character limit); see <see cref="BackendResult.Message"/>.
    /// </summary>
    Rejected,

    /// <summary>No usable answer: the connection failed, the call timed out, or the answer was cut off: its body went past the call's limit while being read (1 MiB, or 32 MiB for item state; also without a Content-Length), or the connection broke mid-answer. For a write, the backend may still have stored it.</summary>
    Unreachable,

    /// <summary>
    /// The answer doesn't fit the contract (malformed JSON, a missing or null required field, an unknown enum value), or it
    /// is for another character or account than asked, or a write answer doesn't hold what was sent. For a write, the
    /// backend may still have stored it.
    /// </summary>
    BadResponse,

    /// <summary>A status the client doesn't expect for this call, redirects included (they are never followed).</summary>
    UnexpectedStatus,
}

/// <summary>The outcome of a backend call that returns no body.</summary>
public class BackendResult
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>());

    protected BackendResult(BackendFailure failure, int? status, string? message, IReadOnlyDictionary<string, string[]>? errors)
    {
        Failure = failure;
        Status = status;
        Message = message;
        Errors = errors ?? NoErrors;
    }

    public bool IsOk => Failure == BackendFailure.None;

    public BackendFailure Failure { get; }

    /// <summary>The HTTP status, or null when there was no answer.</summary>
    public int? Status { get; }

    /// <summary>What went wrong, for logs: the backend's problem title and detail, or the client's reason. Never holds a token or key.</summary>
    public string? Message { get; }

    /// <summary>Field errors from the failure answer's problem body, by field name (mostly an <see cref="BackendFailure.Invalid"/> answer's).</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    /// <summary>A success with <paramref name="status"/>. Public so a store that stands in for the backend (tests, scenarios) answers the same way.</summary>
    public static BackendResult Ok(int status) => new(BackendFailure.None, status, null, null);

    /// <summary>A failure of <paramref name="failure"/>; public for the same reason as <see cref="Ok(int)"/>.</summary>
    public static BackendResult Fail(BackendFailure failure, int? status, string? message, IReadOnlyDictionary<string, string[]>? errors = null) =>
        new(failure, status, message, errors);

    public override string ToString() => IsOk ? $"Ok ({Status})" : $"{Failure} ({Status?.ToString() ?? "no answer"}): {Message}";
}

/// <summary>The outcome of a backend call that returns a body: <see cref="Value"/> when <see cref="BackendResult.IsOk"/>.</summary>
public sealed class BackendResult<T> : BackendResult where T : class
{
    private BackendResult(T? value, BackendFailure failure, int? status, string? message, IReadOnlyDictionary<string, string[]>? errors)
        : base(failure, status, message, errors)
    {
        Value = value;
    }

    public T? Value { get; }

    public static BackendResult<T> Ok(T value, int status) => new(value, BackendFailure.None, status, null, null);

    /// <summary>The failure <paramref name="failed"/> with no value.</summary>
    public static BackendResult<T> From(BackendResult failed) =>
        new(null, failed.Failure, failed.Status, failed.Message, failed.Errors);
}
