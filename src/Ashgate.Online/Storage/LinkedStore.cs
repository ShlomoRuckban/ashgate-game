using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ashgate.BackendClient;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Storage;

/// <summary>The JSON both ends of the store link use for the backend's request and answer shapes.</summary>
internal static class StoreLinkJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.Strict, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>
/// A dungeon's <see cref="ICharacterStore"/> when its town uses the in-memory store: every call goes over the control link to
/// the town (<see cref="StoreCallMessage"/>), which makes it on its own store and answers (<see cref="StoreLinkServer"/>), so one
/// store log holds the town's and the dungeon's calls in order. Calls may be made from any thread; the glue sends
/// <see cref="TakeOutgoing"/> and hands answers to <see cref="Receive"/> on its main thread. While the link is down every call
/// answers <see cref="BackendFailure.Unreachable"/> (nothing was stored), and so do the calls out when it goes down: the save
/// queue then settles a write as for a lost answer. Bounded by the calls in flight (the save queue keeps one per character).
/// </summary>
public sealed class LinkCharacterStore(int partBytes = StoreLinkParts.MaxPartBytes) : ICharacterStore
{
    private readonly object _lock = new();
    private readonly Dictionary<uint, Pending> _pending = [];
    private readonly List<IMessage> _outgoing = [];
    private uint _nextId = 1;
    private bool _up;

    private sealed class Pending(StoreCall call, Func<StoreAnswerMessage, string, object> finish)
    {
        public StoreCall Call { get; } = call;
        public Func<StoreAnswerMessage, string, object> Finish { get; } = finish;
        public TaskCompletionSource<object> Done { get; } = new();
        public StringBuilder Body { get; } = new();
        public int NextPart { get; set; }
        public CancellationTokenRegistration Cancel { get; set; }
    }

    /// <summary>Calls waiting for their answer.</summary>
    public int InFlight
    {
        get { lock (_lock) return _pending.Count; }
    }

    /// <summary>The link is up (linked to the town): calls go out. Down: every call out fails as unreachable.</summary>
    public void SetUp(bool up)
    {
        List<Pending> failed;
        lock (_lock)
        {
            _up = up;
            if (up) return;
            failed = [.. _pending.Values];
            _pending.Clear();
            _outgoing.Clear();
        }
        foreach (var p in failed) p.Done.TrySetResult(Unreachable(p, "the control link to the town closed"));
    }

    /// <summary>The call parts to send to the town, in order.</summary>
    public IReadOnlyList<IMessage> TakeOutgoing()
    {
        lock (_lock)
        {
            if (_outgoing.Count == 0) return [];
            var taken = _outgoing.ToArray();
            _outgoing.Clear();
            return taken;
        }
    }

    /// <summary>One answer part from the town; the call completes with its last part. False for an answer no call waits for, or a part out of order.</summary>
    public bool Receive(StoreAnswerMessage answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        Pending? done = null;
        lock (_lock)
        {
            if (!_pending.TryGetValue(answer.RequestId, out var p) || answer.Part != p.NextPart) return false;
            p.Body.Append(answer.Body);
            p.NextPart++;
            if (p.NextPart == answer.Parts)
            {
                _pending.Remove(answer.RequestId);
                done = p;
            }
        }
        if (done is null) return true;
        done.Cancel.Dispose();
        object result;
        try
        {
            result = done.Finish(answer, done.Body.ToString());
        }
        catch (JsonException e)
        {
            result = Unreachable(done, $"the town's answer couldn't be read ({e.Message})");
        }
        done.Done.TrySetResult(result);
        return true;
    }

    public Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) => Call<CharacterResponse>(StoreCall.GetCharacter, id, null, ct);

    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) => Call<SkillStateResponse>(StoreCall.GetSkills, id, null, ct);

    public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) => Call<ItemStateResponse>(StoreCall.GetItems, id, null, ct);

    public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default) =>
        Call<CharacterResponse>(StoreCall.SetProgress, id, progress ?? throw new ArgumentNullException(nameof(progress)), ct);

    public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default) =>
        Call<SkillStateResponse>(StoreCall.SetSkills, id, skills ?? throw new ArgumentNullException(nameof(skills)), ct);

    public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default) =>
        Call<ItemStateResponse>(StoreCall.SetItems, id, items ?? throw new ArgumentNullException(nameof(items)), ct);

    public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default) => Call<NextItemIdResponse>(StoreCall.NextItemId, Guid.Empty, null, ct);

    private async Task<BackendResult<T>> Call<T>(StoreCall call, Guid id, object? body, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        var text = body is null ? "" : JsonSerializer.Serialize(body, body.GetType(), StoreLinkJson.Options);
        if (StoreLinkParts.Split(text, partBytes) is not { } parts)
            return BackendResult<T>.From(BackendResult.Fail(BackendFailure.Invalid, null, $"store link: the {call} body is too large to send"));
        var pending = new Pending(call, (answer, json) => answer.Failure == BackendFailure.None
            ? BackendResult<T>.Ok(JsonSerializer.Deserialize<T>(json, StoreLinkJson.Options) ?? throw new JsonException("the answer is null"), answer.Status == 0 ? 200 : answer.Status)
            : BackendResult<T>.From(BackendResult.Fail(answer.Failure, answer.Status == 0 ? null : answer.Status, json)));
        lock (_lock)
        {
            if (!_up) return BackendResult<T>.From(BackendResult.Fail(BackendFailure.Unreachable, null, "store link: the control link to the town is down"));
            var requestId = _nextId++;
            if (_nextId == 0) _nextId = 1;
            _pending[requestId] = pending;
            for (var i = 0; i < parts.Count; i++) _outgoing.Add(new StoreCallMessage(requestId, i, parts.Count, call, id, parts[i]));
            if (ct.CanBeCanceled)
                pending.Cancel = ct.Register(() =>
                {
                    lock (_lock) _pending.Remove(requestId);
                    pending.Done.TrySetCanceled(ct);
                });
        }
        return (BackendResult<T>)await pending.Done.Task.ConfigureAwait(false);
    }

    private static object Unreachable(Pending p, string why) => p.Call switch
    {
        StoreCall.GetCharacter or StoreCall.SetProgress => BackendResult<CharacterResponse>.From(Fail(why)),
        StoreCall.GetSkills or StoreCall.SetSkills => BackendResult<SkillStateResponse>.From(Fail(why)),
        StoreCall.GetItems or StoreCall.SetItems => BackendResult<ItemStateResponse>.From(Fail(why)),
        _ => BackendResult<NextItemIdResponse>.From(Fail(why)),
    };

    private static BackendResult Fail(string why) => BackendResult.Fail(BackendFailure.Unreachable, null, $"store link: {why}");
}

/// <summary>
/// The town's end of the store link: makes each dungeon's <see cref="StoreCallMessage"/> on the town's own store and queues
/// the answer for <see cref="TakeAnswers"/>. A call's parts are put together per link; at most <see cref="MaxCallsPerLink"/>
/// calls per link are put together or in flight at once (the rest are answered <see cref="BackendFailure.Unreachable"/>), and
/// a closed link's are dropped. A closed link's calls already made on the store still run to their end there, so
/// <see cref="InFlight"/> counts them per character until they did. Store calls complete on any thread; everything else runs on
/// the town's main thread.
/// </summary>
public sealed class StoreLinkServer(ICharacterStore store, int partBytes = StoreLinkParts.MaxPartBytes)
{
    public const int MaxCallsPerLink = 64;

    private readonly ICharacterStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly object _lock = new();
    private readonly Dictionary<(int Link, uint Id), (StoreCallMessage First, StringBuilder Body)> _assembling = [];
    private readonly Dictionary<int, int> _open = [];
    private readonly Dictionary<Guid, int> _inFlight = [];
    private readonly List<(int Link, IMessage Answer)> _answers = [];

    /// <summary>Calls being put together or in flight, for all links.</summary>
    public int Open
    {
        get { lock (_lock) return _open.Values.Sum(); }
    }

    /// <summary>
    /// Calls for <paramref name="characterId"/> made on the store and not ended there yet, whatever became of their link: the
    /// town reads the character only once this is 0, so a dungeon's late write can't land after the town's read.
    /// </summary>
    public int InFlight(Guid characterId)
    {
        lock (_lock) return _inFlight.GetValueOrDefault(characterId);
    }

    /// <summary>One call part from <paramref name="link"/> (the link already checked the instance holds the character).</summary>
    public void Receive(int link, StoreCallMessage part)
    {
        ArgumentNullException.ThrowIfNull(part);
        StoreCallMessage first;
        string body;
        lock (_lock)
        {
            var key = (link, part.RequestId);
            if (part.Part == 0)
            {
                if (_assembling.ContainsKey(key)) return;
                if (_open.GetValueOrDefault(link) >= MaxCallsPerLink)
                {
                    QueueAnswer(link, part.RequestId, BackendFailure.Unreachable, 0, $"store link: more than {MaxCallsPerLink} calls at once");
                    return;
                }
                _open[link] = _open.GetValueOrDefault(link) + 1;
                _assembling[key] = (part, new StringBuilder());
            }
            if (!_assembling.TryGetValue(key, out var entry) || entry.First.Parts != part.Parts || entry.First.Call != part.Call
                || entry.First.CharacterId != part.CharacterId) return;
            entry.Body.Append(part.Body);
            if (part.Part != part.Parts - 1) return;
            _assembling.Remove(key);
            first = entry.First;
            body = entry.Body.ToString();
            _inFlight[first.CharacterId] = _inFlight.GetValueOrDefault(first.CharacterId) + 1;
        }
        _ = MakeCounted(link, first, body);
    }

    private async Task MakeCounted(int link, StoreCallMessage call, string body)
    {
        try
        {
            await Make(link, call, body).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                var left = _inFlight.GetValueOrDefault(call.CharacterId) - 1;
                if (left > 0) _inFlight[call.CharacterId] = left;
                else _inFlight.Remove(call.CharacterId);
            }
        }
    }

    /// <summary>The link closed: calls being put together are dropped, and answers still to come for it are not queued.</summary>
    public void Closed(int link)
    {
        lock (_lock)
        {
            foreach (var key in _assembling.Keys.Where(k => k.Link == link).ToList()) _assembling.Remove(key);
            _open.Remove(link);
            _answers.RemoveAll(a => a.Link == link);
        }
    }

    /// <summary>The answer parts ready to send, in order, with their link.</summary>
    public IReadOnlyList<(int Link, IMessage Answer)> TakeAnswers()
    {
        lock (_lock)
        {
            if (_answers.Count == 0) return [];
            var taken = _answers.ToArray();
            _answers.Clear();
            return taken;
        }
    }

    private async Task Make(int link, StoreCallMessage call, string body)
    {
        BackendResult result;
        object? value = null;
        try
        {
            switch (call.Call)
            {
                case StoreCall.GetCharacter: (result, value) = Split(await _store.GetCharacterAsync(call.CharacterId).ConfigureAwait(false)); break;
                case StoreCall.GetSkills: (result, value) = Split(await _store.GetSkillsAsync(call.CharacterId).ConfigureAwait(false)); break;
                case StoreCall.GetItems: (result, value) = Split(await _store.GetItemsAsync(call.CharacterId).ConfigureAwait(false)); break;
                case StoreCall.NextItemId: (result, value) = Split(await _store.GetNextItemIdAsync().ConfigureAwait(false)); break;
                case StoreCall.SetProgress:
                    (result, value) = Split(await _store.SetProgressAsync(call.CharacterId, Read<ProgressRequest>(body)).ConfigureAwait(false));
                    break;
                case StoreCall.SetSkills:
                    (result, value) = Split(await _store.SetSkillsAsync(call.CharacterId, Read<SkillStateRequest>(body)).ConfigureAwait(false));
                    break;
                case StoreCall.SetItems:
                    (result, value) = Split(await _store.SetItemsAsync(call.CharacterId, Read<ItemStateRequest>(body)).ConfigureAwait(false));
                    break;
                default:
                    result = BackendResult.Fail(BackendFailure.Invalid, 400, $"store link: unknown call {call.Call}");
                    break;
            }
        }
        // Any fault is answered, so the dungeon's call never waits for an answer that can't come.
        catch (Exception e)
        {
            result = BackendResult.Fail(e is JsonException or ArgumentException ? BackendFailure.Invalid : BackendFailure.Unreachable, null,
                $"store link: the {call.Call} call failed ({e.GetType().Name})");
        }
        var text = result.IsOk ? JsonSerializer.Serialize(value, value!.GetType(), StoreLinkJson.Options) : result.Message ?? "";
        lock (_lock)
        {
            if (!_open.TryGetValue(link, out var open)) return;
            _open[link] = open - 1;
            QueueAnswer(link, call.RequestId, result.Failure, result.Status ?? 0, text);
        }
    }

    // Called under the lock.
    private void QueueAnswer(int link, uint requestId, BackendFailure failure, int status, string text)
    {
        var parts = StoreLinkParts.Split(text, partBytes);
        if (parts is null)
        {
            failure = BackendFailure.Unreachable;
            status = 0;
            parts = ["store link: the answer is too large to send"];
        }
        for (var i = 0; i < parts.Count; i++) _answers.Add((link, new StoreAnswerMessage(requestId, i, parts.Count, failure, Math.Clamp(status, 0, 999), parts[i])));
    }

    private static T Read<T>(string body) => JsonSerializer.Deserialize<T>(body, StoreLinkJson.Options) ?? throw new JsonException("the call's body is null");

    private static (BackendResult, object?) Split<T>(BackendResult<T> result) where T : class => (result, result.Value);
}
