using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Ashgate.BackendClient;

/// <summary>Sends one operation and turns every answer, or the lack of one, into a <see cref="BackendResult"/>.</summary>
internal sealed class BackendHttp : IDisposable
{
    public static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private readonly HttpClient _http;
    private volatile bool _disposed;

    public BackendHttp(BackendClientOptions options, HttpMessageHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(options);
        var baseUrl = options.NormalizedBaseUrl();
        var timeout = options.EffectiveTimeout;
        _http = handler is null ? new HttpClient(OwnHandler()) : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = baseUrl;
        _http.Timeout = timeout;
        _http.MaxResponseContentBufferSize = MaxItemAnswerBytes;
    }

    // No redirects: .NET forwards custom headers such as the server key to the redirect's host, and the answer from there
    // would read as the backend's. A 3xx is an UnexpectedStatus instead. A bounded connection lifetime lets a long-running
    // server pick up a moved backend. No system proxy: the server key would pass through it, in clear text over http.
    // No cookies: the contract has none, and one kept from an answer would ride along after a logout.
    private static SocketsHttpHandler OwnHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    // Strict: a missing required field, a null where the contract has none, a number in a string or an unknown enum name
    // is a BadResponse instead of a default value. So are a property name in another case and a repeated property.
    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,
            AllowDuplicateProperties = false,
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new ExactEnumConverterFactory());
        options.Converters.Add(new OffsetDateTimeConverter());
        options.MakeReadOnly();
        return options;
    }

    public async Task<BackendResult<T>> SendAsync<T>(
        BackendOperation op, Guid? id, object? body, Action<HttpRequestHeaders> authorize, CancellationToken ct) where T : class
    {
        var (answer, failed) = await ExchangeAsync(op, id, body, authorize, ct).ConfigureAwait(false);
        if (failed is not null)
        {
            return BackendResult<T>.From(failed);
        }
        using (answer)
        {
            var status = (int)answer!.StatusCode;
            try
            {
                var value = await answer.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false);
                if (value is null)
                {
                    return BackendResult<T>.From(BackendResult.Fail(BackendFailure.BadResponse, status, $"{op.Method} {op.PathTemplate}: the body is empty or null."));
                }
                if (NullElements.FindIn(value) is { } where)
                {
                    return BackendResult<T>.From(BackendResult.Fail(BackendFailure.BadResponse, status, $"{op.Method} {op.PathTemplate}: a list holds a null ({where})."));
                }
                return BackendResult<T>.Ok(value, status);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
            {
                return BackendResult<T>.From(BackendResult.Fail(BackendFailure.BadResponse, status, $"{op.Method} {op.PathTemplate}: the body doesn't fit the contract ({Clean(e.Message)})."));
            }
            catch (Exception e) when (IsNoAnswer(e, ct))
            {
                return BackendResult<T>.From(BackendResult.Fail(BackendFailure.Unreachable, status, $"{op.Method} {op.PathTemplate}: the answer was cut off ({e.GetType().Name})."));
            }
        }
    }

    public async Task<BackendResult> SendAsync(
        BackendOperation op, Guid? id, object? body, Action<HttpRequestHeaders> authorize, CancellationToken ct)
    {
        var (answer, failed) = await ExchangeAsync(op, id, body, authorize, ct).ConfigureAwait(false);
        if (failed is not null)
        {
            return failed;
        }
        using (answer)
        {
            return BackendResult.Ok((int)answer!.StatusCode);
        }
    }

    // Returns the answer when it has the operation's success status, otherwise the failure.
    private async Task<(HttpResponseMessage? Answer, BackendResult? Failed)> ExchangeAsync(
        BackendOperation op, Guid? id, object? body, Action<HttpRequestHeaders> authorize, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(new HttpMethod(op.Method), op.RelativePath(id));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        authorize(request.Headers);
        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, op.RequestBody ?? body.GetType(), Json);
            if (op.MaxRequestBytes is { } limit && Encoding.UTF8.GetByteCount(json) is var size && size > limit)
            {
                return (null, BackendResult.Fail(BackendFailure.Invalid, null,
                    $"{op.Method} {op.PathTemplate}: the body is {size} bytes, over the backend's {limit}-byte request limit; nothing was sent."));
            }
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage answer;
        try
        {
            // The default completion buffers the body, so the timeout covers the whole answer.
            answer = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (IsNoAnswer(e, ct) && !_disposed)
        {
            var reason = e is TaskCanceledException ? $"timed out after {_http.Timeout.TotalSeconds:0.#} s" : $"no connection ({Clean(e.Message)})";
            return (null, BackendResult.Fail(BackendFailure.Unreachable, null, $"{op.Method} {op.PathTemplate}: {reason}."));
        }

        var status = (int)answer.StatusCode;
        if (status == op.SuccessStatus)
        {
            // The client buffers up to the largest operation's limit; each operation holds to its own.
            if (answer.Content.Headers.ContentLength > op.MaxAnswerBytes)
            {
                answer.Dispose();
                return (null, BackendResult.Fail(BackendFailure.Unreachable, status,
                    $"{op.Method} {op.PathTemplate}: the answer was cut off (over {op.MaxAnswerBytes} bytes)."));
            }
            return (answer, null);
        }
        using (answer)
        {
            return (null, await FailureAsync(op, answer, status, ct).ConfigureAwait(false));
        }
    }

    // Far above any real answer; a bigger one is cut off (Unreachable) instead of filling memory.
    internal const int MaxAnswerBytes = 1 << 20;

    // Item state answers: above the largest save the backend takes (its 30,000,000-byte request limit, about 500 full
    // chests), so a stored state can always be read back.
    internal const int MaxItemAnswerBytes = 32 << 20;

    // The caller's own cancellation is not a failure: it propagates. A timeout surfaces as a TaskCanceledException too,
    // but with the caller's token still live.
    private static bool IsNoAnswer(Exception e, CancellationToken ct) =>
        e is HttpRequestException or IOException || (e is TaskCanceledException && !ct.IsCancellationRequested);

    private static async Task<BackendResult> FailureAsync(BackendOperation op, HttpResponseMessage answer, int status, CancellationToken ct)
    {
        var kind = status switch
        {
            400 => BackendFailure.Invalid,
            401 => BackendFailure.Unauthorized,
            403 => BackendFailure.Forbidden,
            404 => BackendFailure.NotFound,
            409 => BackendFailure.Conflict,
            422 => BackendFailure.Rejected,
            _ => BackendFailure.UnexpectedStatus,
        };
        var problem = await ReadProblemAsync(answer, ct).ConfigureAwait(false);
        var text = problem is null ? null : Clean(string.Join(" ", new[] { problem.Title, problem.Detail }.Where(s => !string.IsNullOrWhiteSpace(s))));
        var message = $"{op.Method} {op.PathTemplate}: {status}" + (string.IsNullOrEmpty(text) ? "." : $" {text}");
        return BackendResult.Fail(kind, status, message, problem?.Errors);
    }

    // Problem bodies are read leniently: a missing or odd one only loses the detail, never the failure kind.
    private static async Task<Problem?> ReadProblemAsync(HttpResponseMessage answer, CancellationToken ct)
    {
        try
        {
            var text = await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var root = doc.RootElement;
            var errors = new Dictionary<string, string[]>();
            if (root.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in errs.EnumerateObject().Take(MaxErrorFields))
                {
                    if (field.Value.ValueKind == JsonValueKind.Array)
                    {
                        errors[Clean(field.Name)] = field.Value.EnumerateArray()
                            .Where(v => v.ValueKind == JsonValueKind.String)
                            .Take(MaxErrorFields)
                            .Select(v => Clean(v.GetString()!))
                            .ToArray();
                    }
                }
            }
            return new Problem(StringOrNull(root, "title"), StringOrNull(root, "detail"), errors);
        }
        // InvalidOperationException: a string with a broken UTF-16 character. NotSupportedException: an unknown charset.
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException or InvalidOperationException or NotSupportedException
            || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    private const int MaxProblemText = 300;
    private const int MaxErrorFields = 20;

    // The backend's words go into logs: one line, bounded, so an answer can't forge or flood log lines.
    internal static string Clean(string text)
    {
        var line = new string(text.Select(c => IsLineBreaking(c) ? ' ' : c).ToArray());
        if (line.Length <= MaxProblemText)
        {
            return line;
        }
        var cut = char.IsHighSurrogate(line[MaxProblemText - 1]) ? MaxProblemText - 1 : MaxProblemText;
        return line[..cut] + "...";
    }

    // Control characters, line and paragraph separators, and invisible format characters such as a right-to-left override.
    private static bool IsLineBreaking(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.Control
        or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    /// <summary>A character answer for another id than the one asked for is a <see cref="BackendFailure.BadResponse"/>.</summary>
    public static BackendResult<CharacterResponse> ForCharacter(BackendResult<CharacterResponse> result, Guid id, BackendOperation op) =>
        result.IsOk && result.Value!.Id != id
            ? BackendResult<CharacterResponse>.From(BackendResult.Fail(BackendFailure.BadResponse, result.Status, $"{op.Method} {op.PathTemplate}: the answer is for another character."))
            : result;

    /// <summary>A write answer that doesn't hold what was sent: the write may or may not be stored.</summary>
    public static BackendResult<T> NotWhatWasSent<T>(BackendResult<T> result, BackendOperation op) where T : class =>
        BackendResult<T>.From(BackendResult.Fail(BackendFailure.BadResponse, result.Status,
            $"{op.Method} {op.PathTemplate}: the answer doesn't hold what was written, or kept the old version."));

    private static string? StringOrNull(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // A call still out when the client is disposed throws (cancelled) instead of reporting a timeout.
    public void Dispose()
    {
        _disposed = true;
        _http.Dispose();
    }

    private sealed record Problem(string? Title, string? Detail, IReadOnlyDictionary<string, string[]> Errors);
}
