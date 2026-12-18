using System.Net;

namespace Ashgate.BackendClient.Tests;

public sealed class SkillStateTests
{
    private static readonly SkillStateResponse Expected = new(
        AdvancedBranch.BranchA,
        [new LearnedSkillState("warrior.lunge", 3, ["reach"]), new LearnedSkillState("warrior.whirl", 1, [])],
        [new SkillbarSlot(1, "warrior.lunge"), new SkillbarSlot(4, "warrior.whirl")],
        12);

    [Fact]
    public async Task A_player_reads_a_characters_skills_with_the_session()
    {
        var fake = new FakeBackend();
        using var client = Samples.LoggedIn(fake);
        fake.Answer(HttpStatusCode.OK, Samples.Skills);

        var result = await client.GetSkillsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        AssertSame(Expected, result.Value!);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("GET http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/skills", $"{sent.Method} {sent.Url}");
        Assert.Equal($"Bearer {Samples.Token}", sent.Headers["Authorization"]);
        Assert.False(sent.Headers.ContainsKey(GameServerBackendClient.KeyHeader));
    }

    [Fact]
    public async Task A_player_reading_skills_before_login_is_unauthorized_without_a_request()
    {
        var fake = new FakeBackend();
        using var client = fake.Player();

        Assert.Equal(BackendFailure.Unauthorized, (await client.GetSkillsAsync(Samples.CharacterId)).Failure);
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task A_new_character_reads_as_no_skills_and_no_branch()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, """{"advancedClass":null,"skills":[],"skillbar":[],"version":1}""");
        using var client = fake.Server();

        var result = await client.GetSkillsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        Assert.Null(result.Value!.AdvancedClass);
        Assert.Empty(result.Value.Skills);
        Assert.Empty(result.Value.Skillbar);
    }

    [Fact]
    public async Task A_server_reads_skills_with_the_key()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Skills);
        using var client = fake.Server();

        var result = await client.GetSkillsAsync(Samples.CharacterId);

        Assert.True(result.IsOk, result.ToString());
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("GET http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/skills", $"{sent.Method} {sent.Url}");
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task A_skill_write_puts_the_whole_state_and_the_version_read()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Echo);
        using var client = fake.Server();
        var state = new SkillStateRequest(null, [new LearnedSkillState("warrior.lunge", 2, ["reach"])], [new SkillbarSlot(1, "warrior.lunge")], 12);

        var result = await client.SetSkillsAsync(Samples.CharacterId, state);

        Assert.True(result.IsOk, result.ToString());
        Assert.Equal(13u, result.Value!.Version);
        var sent = Assert.Single(fake.Sent);
        Assert.Equal("PUT http://backend.test/characters/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/skills", $"{sent.Method} {sent.Url}");
        Assert.Equal("""{"advancedClass":null,"skills":[{"skillId":"warrior.lunge","rank":2,"modifiers":["reach"]}],"skillbar":[{"slot":1,"skillId":"warrior.lunge"}],"version":12}""", sent.Body);
        Assert.Equal(Samples.ServerKey, sent.Headers[GameServerBackendClient.KeyHeader]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));
    }

    private const string Echo = """{"advancedClass":null,"skills":[{"skillId":"warrior.lunge","rank":2,"modifiers":["reach"]}],"skillbar":[{"slot":1,"skillId":"warrior.lunge"}],"version":13}""";

    [Theory]
    [InlineData("\"advancedClass\":null", "\"advancedClass\":\"BranchA\"", "another branch")]
    [InlineData("\"rank\":2", "\"rank\":1", "another rank")]
    [InlineData("\"skillId\":\"warrior.lunge\",\"rank\"", "\"skillId\":\"warrior.whirl\",\"rank\"", "another skill")]
    [InlineData("\"slot\":1", "\"slot\":2", "another slot")]
    [InlineData("\"version\":13", "\"version\":12", "the version sent")]
    [InlineData("\"modifiers\":[\"reach\"]", "\"modifiers\":[]", "a dropped modifier")]
    [InlineData("\"modifiers\":[\"reach\"]", "\"modifiers\":[\"sweep\"]", "another modifier")]
    public async Task A_skill_answer_that_doesnt_hold_the_write_is_a_bad_response(string from, string to, string what)
    {
        Assert.Contains(from, Echo);
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Echo.Replace(from, to));
        using var client = fake.Server();
        var state = new SkillStateRequest(null, [new LearnedSkillState("warrior.lunge", 2, ["reach"])], [new SkillbarSlot(1, "warrior.lunge")], 12);

        var result = await client.SetSkillsAsync(Samples.CharacterId, state);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
    }

    [Fact]
    public async Task A_modifier_split_in_two_is_a_bad_response()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, """{"advancedClass":null,"skills":[{"skillId":"s","rank":1,"modifiers":["a","b"]}],"skillbar":[],"version":13}""");
        using var client = fake.Server();

        var result = await client.SetSkillsAsync(Samples.CharacterId, new SkillStateRequest(null, [new LearnedSkillState("s", 1, ["a b"])], [], 12));

        Assert.Equal(BackendFailure.BadResponse, result.Failure);
    }

    [Fact]
    public async Task Changing_the_lists_while_the_write_is_out_changes_nothing()
    {
        var release = new TaskCompletionSource();
        var fake = new FakeBackend().Gate(release.Task, HttpStatusCode.OK, Echo);
        using var client = fake.Server();
        var skills = new List<LearnedSkillState> { new("warrior.lunge", 2, ["reach"]) };
        var skillbar = new List<SkillbarSlot> { new(1, "warrior.lunge") };

        var write = client.SetSkillsAsync(Samples.CharacterId, new SkillStateRequest(null, skills, skillbar, 12));
        skills.Add(new LearnedSkillState("warrior.whirl", 1, []));
        skillbar.Clear();
        release.SetResult();
        var result = await write;

        Assert.True(result.IsOk, result.ToString());
    }

    [Fact]
    public async Task A_skill_answer_in_another_order_is_ok()
    {
        var answer = """{"advancedClass":"BranchA","skills":[{"skillId":"warrior.whirl","rank":1,"modifiers":[]},{"skillId":"warrior.lunge","rank":3,"modifiers":["wide","reach"]}],"skillbar":[{"slot":4,"skillId":"warrior.whirl"},{"slot":1,"skillId":"warrior.lunge"}],"version":13}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, answer);
        using var client = fake.Server();
        var state = new SkillStateRequest(AdvancedBranch.BranchA,
            [new LearnedSkillState("warrior.lunge", 3, ["reach", "wide"]), new LearnedSkillState("warrior.whirl", 1, [])],
            [new SkillbarSlot(1, "warrior.lunge"), new SkillbarSlot(4, "warrior.whirl")], 12);

        var result = await client.SetSkillsAsync(Samples.CharacterId, state);

        Assert.True(result.IsOk, result.ToString());
    }

    [Fact]
    public async Task A_branch_goes_out_by_its_exact_name()
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, Samples.Skills);
        using var client = fake.Server();

        await client.SetSkillsAsync(Samples.CharacterId, new SkillStateRequest(AdvancedBranch.BranchB, [], [], 3));

        Assert.Equal("""{"advancedClass":"BranchB","skills":[],"skillbar":[],"version":3}""", fake.Sent[0].Body);
    }

    [Fact]
    public async Task A_skill_write_with_a_null_list_or_entry_fails_before_sending()
    {
        var fake = new FakeBackend();
        using var client = fake.Server();
        var lunge = new LearnedSkillState("warrior.lunge", 1, []);

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.SetSkillsAsync(Samples.CharacterId, null!));
        foreach (var bad in new[]
        {
            new SkillStateRequest(null, null!, [], 1),
            new SkillStateRequest(null, [], null!, 1),
            new SkillStateRequest(null, [null!], [], 1),
            new SkillStateRequest(null, [lunge], [null!], 1),
            new SkillStateRequest(null, [lunge with { Modifiers = null! }], [], 1),
            new SkillStateRequest(null, [lunge with { Modifiers = [null!] }], [], 1),
            new SkillStateRequest((AdvancedBranch)7, [], [], 1),
        })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => client.SetSkillsAsync(Samples.CharacterId, bad));
        }
        Assert.Empty(fake.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, BackendFailure.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity, BackendFailure.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, BackendFailure.Invalid)]
    [InlineData(HttpStatusCode.Forbidden, BackendFailure.Forbidden)]
    public async Task Skill_write_refusals_map_to_their_failure(HttpStatusCode status, BackendFailure expected)
    {
        var fake = new FakeBackend().Answer(status, """{"title":"Level too low for an advanced class."}""", "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetSkillsAsync(Samples.CharacterId, new SkillStateRequest(AdvancedBranch.BranchA, [], [], 1));

        Assert.Equal(expected, result.Failure);
        Assert.Contains("Level too low", result.Message);
    }

    [Fact]
    public async Task A_progress_write_below_the_class_level_is_rejected()
    {
        var problem = """{"title":"Level too low for the advanced class.","status":422,"detail":"Clear it with a skill write first."}""";
        var fake = new FakeBackend().Answer(HttpStatusCode.UnprocessableEntity, problem, "application/problem+json");
        using var client = fake.Server();

        var result = await client.SetProgressAsync(Samples.CharacterId, new ProgressRequest(5, 0, 0, 12));

        Assert.Equal(BackendFailure.Rejected, result.Failure);
        Assert.Equal(422, result.Status);
        Assert.Contains("Clear it with a skill write first.", result.Message);
    }

    public static TheoryData<string, string> BadSkillBodies => new()
    {
        { "null skill", Samples.Skills.Replace("{\"skillId\":\"warrior.whirl\",\"rank\":1,\"modifiers\":[]}", "null") },
        { "null slot", Samples.Skills.Replace("{\"slot\":4,\"skillId\":\"warrior.whirl\"}", "null") },
        { "null modifier", Samples.Skills.Replace("[\"reach\"]", "[\"reach\",null]") },
        { "unknown branch", Samples.Skills.Replace("BranchA", "BranchC") },
        { "branch in another case", Samples.Skills.Replace("BranchA", "brancha") },
        { "missing skillbar", Samples.Skills.Replace("\"skillbar\":", "\"bar\":") },
        { "null skills list", Samples.Skills.Replace("\"skills\":[{\"skillId\":\"warrior.lunge\",\"rank\":3,\"modifiers\":[\"reach\"]},{\"skillId\":\"warrior.whirl\",\"rank\":1,\"modifiers\":[]}]", "\"skills\":null") },
    };

    [Theory]
    [MemberData(nameof(BadSkillBodies))]
    public async Task A_skill_body_that_breaks_the_contract_is_a_bad_response(string what, string body)
    {
        var fake = new FakeBackend().Answer(HttpStatusCode.OK, body);
        using var client = fake.Server();

        var result = await client.GetSkillsAsync(Samples.CharacterId);

        Assert.True(result.Failure == BackendFailure.BadResponse, $"{what}: {result}");
    }

    private static void AssertSame(SkillStateResponse expected, SkillStateResponse actual)
    {
        Assert.Equal(expected.AdvancedClass, actual.AdvancedClass);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Skillbar, actual.Skillbar);
        Assert.Equal(expected.Skills.Select(s => (s.SkillId, s.Rank, string.Join(",", s.Modifiers))), actual.Skills.Select(s => (s.SkillId, s.Rank, string.Join(",", s.Modifiers))));
    }
}
