using System.Net;
using System.Text;
using System.Text.Json;
using Ashgate.BackendClient;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Storage;

/// <summary>
/// The store over <see cref="GameServerBackendClient"/>, through a fake HTTP backend that answers from a
/// <see cref="MemoryCharacterStore"/>, and the three-part read at one version.
/// </summary>
public class BackendStoreTests
{
    /// <summary>Serves the game-server character endpoints from a memory store; can drop an answer after storing.</summary>
    private sealed class MemoryBackend(MemoryCharacterStore store) : HttpMessageHandler
    {
        public int DropAnswers { get; set; }

        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            Requests.Add($"{request.Method} /{string.Join('/', path)}");
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            var id = Guid.Parse(path[1]);
            BackendResult result;
            object? value;
            switch (request.Method.Method, path.Length > 2 ? path[2] : "")
            {
                case ("GET", ""): (result, value) = Unpack(await store.GetCharacterAsync(id, ct)); break;
                case ("GET", "skills"): (result, value) = Unpack(await store.GetSkillsAsync(id, ct)); break;
                case ("GET", "items"): (result, value) = Unpack(await store.GetItemsAsync(id, ct)); break;
                case ("PUT", "progress"): (result, value) = Unpack(await store.SetProgressAsync(id, Read<ProgressRequest>(body), ct)); break;
                case ("PUT", "skills"): (result, value) = Unpack(await store.SetSkillsAsync(id, Read<SkillStateRequest>(body), ct)); break;
                case ("PUT", "items"): (result, value) = Unpack(await store.SetItemsAsync(id, Read<ItemStateRequest>(body), ct)); break;
                default: throw new InvalidOperationException($"no route for {request.Method} {request.RequestUri}");
            }
            if (request.Method == HttpMethod.Put && DropAnswers > 0)
            {
                DropAnswers--;
                throw new HttpRequestException("connection reset (test)");
            }
            if (result.IsOk)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(value, value!.GetType(), BackendHttp.Json), Encoding.UTF8, "application/json"),
                };
            }
            var answer = new HttpResponseMessage((HttpStatusCode)result.Status!.Value)
            {
                Content = new StringContent("""{"title":"from the memory store"}""", Encoding.UTF8),
            };
            answer.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json");
            return answer;
        }

        private static T Read<T>(string? body) => JsonSerializer.Deserialize<T>(body!, BackendHttp.Json)!;

        private static (BackendResult, object?) Unpack<T>(BackendResult<T> r) where T : class => (r, r.Value);
    }

    [Fact]
    public void A_lost_answer_over_the_backend_client_is_resent_and_settled_by_a_fresh_read()
    {
        var memory = new MemoryCharacterStore();
        var backend = new MemoryBackend(memory);
        using var client = new GameServerBackendClient(new BackendClientOptions { BaseUrl = new Uri("http://backend.test/") },
            "test-server-key-0123456789abcdefghijklmnop", backend);
        var store = new BackendCharacterStore(client);
        var w = new SaveWorld(store);
        var id = SeedInto(memory);
        var record = w.Load(id);
        backend.DropAnswers = 1;
        record.Progress.AddExp(5);
        w.Saves.Save(id);

        // One tick per millisecond, so the 60-tick resend delay passes quickly while the client's calls finish on their own threads.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!w.Saves.IsSettled(id) && w.Alerts.Count == 0 && watch.ElapsedMilliseconds < TestWaits.DeadlineMs)
        {
            w.Run();
            Thread.Sleep(1);
        }

        Assert.Empty(w.Alerts);
        var puts = memory.Log.Where(e => e.Call == StoreCall.SetProgress).ToList();
        Assert.Equal([BackendFailure.None, BackendFailure.Conflict], puts.Select(e => e.Outcome));
        Assert.Equal(5, memory.Stored(id)!.Value.Character.Xp);
        Assert.Equal(3, backend.Requests.Skip(5).Count(r => r.StartsWith("GET")));
    }

    private static Guid SeedInto(MemoryCharacterStore memory)
    {
        var id = Guid.NewGuid();
        memory.Add(
            new CharacterResponse(id, "Tester", CharacterClass.Warrior, null, 5, 0, 55, DateTimeOffset.UnixEpoch, 7),
            new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 1, [])], [], 7),
            new ItemStateResponse([new InventorySlotState(0, new ItemState(10, SaveWorld.Sword.Id, Rarity.Rare, 0, 1))], [], [], [], SaveWorld.Generator, 7));
        return id;
    }

    /// <summary>Writes as another server right after the first character read, once.</summary>
    private sealed class RacingStore(MemoryCharacterStore inner, int races) : ICharacterStore
    {
        private int _races = races;

        public async Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default)
        {
            var read = await inner.GetCharacterAsync(id, ct);
            if (_races-- > 0) inner.ForeignWrite(id);
            return read;
        }

        public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) => inner.GetSkillsAsync(id, ct);
        public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) => inner.GetItemsAsync(id, ct);
        public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest p, CancellationToken ct = default) => inner.SetProgressAsync(id, p, ct);
        public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest s, CancellationToken ct = default) => inner.SetSkillsAsync(id, s, ct);
        public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest i, CancellationToken ct = default) => inner.SetItemsAsync(id, i, ct);
        public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default) => inner.GetNextItemIdAsync(ct);
    }

    [Fact]
    public async Task The_three_reads_are_taken_again_when_a_write_lands_between_them()
    {
        var memory = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        memory.AddNew(id, "Tester");

        var outcome = await new RacingStore(memory, 1).ReadAllAsync(id);

        Assert.True(outcome.IsOk, outcome.Message);
        Assert.Equal(2u, outcome.Reads!.Character.Version);
        Assert.Equal(2u, outcome.Reads.Items.Version);
        Assert.Equal(6, memory.Log.Count(e => e.Call is StoreCall.GetCharacter or StoreCall.GetSkills or StoreCall.GetItems));
    }

    [Fact]
    public async Task Reads_that_keep_differing_give_up_with_a_conflict_and_a_failed_read_ends_with_its_failure()
    {
        var memory = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        memory.AddNew(id, "Tester");

        var racing = await new RacingStore(memory, 10).ReadAllAsync(id, attempts: 3);
        Assert.Equal(BackendFailure.Conflict, racing.Failure);
        Assert.Null(racing.Reads);

        memory.Inject(id, StoreCall.GetItems, StoreInjection.Fail(BackendFailure.Unreachable));
        var failed = await memory.ReadAllAsync(id);
        Assert.Equal(BackendFailure.Unreachable, failed.Failure);
        Assert.Contains("items", failed.Message);

        Assert.Equal(BackendFailure.NotFound, (await memory.ReadAllAsync(Guid.NewGuid())).Failure);
    }
}
