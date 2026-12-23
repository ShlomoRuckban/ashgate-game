using System.Text.Json.Nodes;

namespace Ashgate.BackendClient.Tests;

/// <summary>
/// The client against the committed copy of the backend contract (contract/backend-openapi-v1.json). The mutation cases
/// change the copy in memory and prove each kind of drift is reported.
/// </summary>
public sealed class ContractConformanceTests
{
    [Fact]
    public void The_client_matches_the_committed_contract()
    {
        var contract = ContractChecker.LoadCommitted();

        Assert.StartsWith("3.1", (string?)contract["openapi"]);
        Assert.Equal("1.0.0", (string?)contract["info"]?["version"]);
        Assert.Contains("v1", (string?)contract["info"]?["title"]);
        Assert.Empty(ContractChecker.Check(contract));
    }

    [Fact]
    public void Every_operation_is_checked()
    {
        Assert.Equal(16, BackendOperations.All.Count);
        Assert.Equal(BackendOperations.All.Count, BackendOperations.All.Distinct().Count());
    }

    [Fact]
    public void A_read_the_client_calls_only_with_the_server_key_still_needs_a_pin()
    {
        var withoutPlayerSkills = BackendOperations.All.Where(op => op != BackendOperations.GetSkills).ToList();
        Assert.Contains(BackendOperations.ServerGetSkills, withoutPlayerSkills);

        var problems = ContractChecker.Check(ContractChecker.LoadCommitted(), withoutPlayerSkills);

        Assert.Equal(["GET /characters/{id}/skills: a reviewed player read the client doesn't call, with no pinned answer."], problems);
    }

    [Fact]
    public void A_reviewed_read_neither_called_pinned_nor_exempt_is_reported()
    {
        var problems = ContractChecker.UnpinnedReads(
            ["GET /a", "GET /b", "GET /c", "GET /d"], called: ["GET /a"], pinned: ["GET /b"], exempt: ["GET /c"]);

        Assert.Equal(["GET /d: a reviewed player read the client doesn't call, with no pinned answer."], problems);
    }

    public static TheoryData<string, string, string> Drifts => new()
    {
        { "renamed path", "/paths/~1characters~1{id}~1progress=>rename:/characters/{id}/progression", "PUT /characters/{id}/progress (GameServer): not in the contract." },
        { "removed method", "/paths/~1accounts~1me/get=>remove", "GET /accounts/me (Player): not in the contract." },
        { "dropped server scheme", "/paths/~1characters~1{id}~1progress/put/security=>json:[{\"Session\":[]}]", "PUT /characters/{id}/progress (GameServer): the client sends GameServer alone, the contract takes Session." },
        { "server-only read", "/paths/~1characters~1{id}/get/security=>json:[{\"GameServer\":[]}]", "GET /characters/{id} (Player): the client sends Session alone, the contract takes GameServer." },
        { "player may write progress", "/paths/~1characters~1{id}~1progress/put/security=>json:[{\"Session\":[]},{\"GameServer\":[]}]", "PUT /characters/{id}/progress (GameServer): a server-only write takes more than the server key (security: Session | GameServer)." },
        { "anyone may write progress", "/paths/~1characters~1{id}~1progress/put/security=>json:[{\"GameServer\":[]},{}]", "PUT /characters/{id}/progress (GameServer): the contract lets anyone call it (security: GameServer | {})." },
        { "list open to anyone", "/paths/~1characters/get/security=>remove", "GET /characters (Player): the client sends Session alone, the contract takes none." },
        { "both schemes together", "/paths/~1characters~1{id}/get/security=>json:[{\"GameServer\":[],\"Session\":[]}]", "GET /characters/{id} (GameServer): the client sends GameServer alone, the contract takes GameServer+Session." },
        { "dev login needs a session", "/paths/~1auth~1dev-login/post/security=>json:[{\"Session\":[]}]", "POST /auth/dev-login (Player): the client calls it anonymously, the contract needs Session." },
        { "new required query", "/paths/~1characters/get/parameters=>json:[{\"name\":\"realm\",\"in\":\"query\",\"required\":true,\"schema\":{\"type\":\"string\"}}]", "GET /characters (Player): the contract requires query parameter 'realm', which the client doesn't send." },
        { "required parameter on the path item", "/paths/~1accounts~1me/parameters=>json:[{\"name\":\"X-Realm\",\"in\":\"header\",\"required\":true}]", "GET /accounts/me (Player): the contract requires header parameter 'X-Realm', which the client doesn't send." },
        { "default response", "/paths/~1characters~1{id}~1progress/put/responses/default=>json:{\"description\":\"Error\"}", "PUT /characters/{id}/progress (GameServer): the contract has a response \"default\", which is no status the client can map." },
        { "new error status", "/paths/~1characters~1{id}~1progress/put/responses/429=>json:{\"description\":\"Too Many Requests\"}", "PUT /characters/{id}/progress (GameServer): the contract may answer 429, which the client has no failure kind for." },
        { "skill write open to players", "/paths/~1characters~1{id}~1skills/put/security=>json:[{\"Session\":[]},{\"GameServer\":[]}]", "PUT /characters/{id}/skills (GameServer): a server-only write takes more than the server key (security: Session | GameServer)." },
        { "new branch", "/components/schemas/AdvancedBranch/enum=>json:[\"BranchA\",\"BranchB\",\"BranchC\",null]", "GET /characters/{id}/skills (Player) response.advancedClass: the client's AdvancedBranch is [BranchA, BranchB], the contract's [BranchA, BranchB, BranchC] (string)." },
        { "branch no longer nullable", "/components/schemas/SkillStateResponse/properties/advancedClass=>json:{\"$ref\":\"#/components/schemas/AdvancedBranch\"}", "GET /characters/{id}/skills (Player) response.advancedClass: the client allows null, the contract refuses it." },
        { "request branch no longer nullable", "/components/schemas/SkillStateRequest/properties/advancedClass/type=>json:\"string\"", "PUT /characters/{id}/skills (GameServer) request.advancedClass: the client allows null, the contract refuses it." },
        { "nested property removed", "/components/schemas/LearnedSkillState/properties/rank=>remove", "GET /characters/{id}/skills (Player) response.skills[].rank: not in the contract's LearnedSkillState." },
        { "inline request item changed", "/components/schemas/SkillStateRequest/properties/skillbar/items/properties/slot/format=>json:\"int64\"", "PUT /characters/{id}/skills (GameServer) request.skillbar[].slot: the client has Int32 (integer/int32), the contract integer/int64." },
        { "string list became a string", "/components/schemas/LearnedSkillState/properties/modifiers=>json:{\"type\":\"string\"}", "GET /characters/{id}/skills (Player) response.skills[].modifiers: the client has a list, the contract 'string'." },
        { "nullable list items", "/components/schemas/SkillStateResponse/properties/skillbar/items=>json:{\"oneOf\":[{\"type\":\"null\"},{\"$ref\":\"#/components/schemas/SkillbarSlot\"}]}", "GET /characters/{id}/skills (Player) response.skillbar[]: the contract allows null items, the client refuses them." },
        { "session in a cookie", "/components/securitySchemes/Session=>json:{\"type\":\"apiKey\",\"in\":\"cookie\",\"name\":\"sid\"}", "Session: the client sends it as Authorization: Bearer, the contract's scheme differs." },
        { "key header renamed", "/components/securitySchemes/GameServer/name=>json:\"X-Server-Key\"", "GameServer: the client sends it as the header X-Game-Server-Key, the contract's scheme differs." },
        { "document-level security", "/security=>json:[{\"GameServer\":[]}]", "POST /auth/dev-login (Player): the client calls it anonymously, the contract needs GameServer." },
        { "mixed types", "/components/schemas/CharacterResponse/properties/level/type=>json:[\"integer\",\"string\"]", "GET /characters/{id} (Player) response.level: the client has Int32 (integer/int32), the contract integer|string/int32." },
        { "player XP endpoint the client doesn't call", "/paths/~1characters~1{id}~1xp=>json:{\"post\":{\"requestBody\":{\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/ProgressRequest\"}}}},\"responses\":{\"204\":{\"description\":\"No Content\"}},\"security\":[{\"Session\":[]}]}}", "POST /characters/{id}/xp: a write that takes more than the server key and isn't a reviewed player write." },
        { "player skillbar write", "/paths/~1characters~1{id}~1skillbar=>json:{\"put\":{\"requestBody\":{\"content\":{\"application/json\":{\"schema\":{\"type\":\"object\",\"properties\":{\"slots\":{\"type\":\"array\",\"items\":{\"$ref\":\"#/components/schemas/SkillbarSlot\"}}}}}}},\"responses\":{\"204\":{\"description\":\"No Content\"}},\"security\":[{\"Session\":[]}]}}", "PUT /characters/{id}/skillbar: a write that takes more than the server key and isn't a reviewed player write." },
        { "bodyless player level-up", "/paths/~1characters~1{id}~1level-up=>json:{\"post\":{\"responses\":{\"204\":{\"description\":\"No Content\"}},\"security\":[{\"Session\":[]}]}}", "POST /characters/{id}/level-up: a write that takes more than the server key and isn't a reviewed player write." },
        { "anonymous write", "/paths/~1characters~1{id}~1grant=>json:{\"post\":{\"parameters\":[{\"name\":\"xp\",\"in\":\"query\",\"schema\":{\"type\":\"integer\"}}],\"responses\":{\"204\":{\"description\":\"No Content\"}}}}", "POST /characters/{id}/grant: a write that takes more than the server key and isn't a reviewed player write." },
        { "level on character create", "/components/schemas/CreateCharacterRequest/properties/level=>json:{\"type\":\"integer\"}", "POST /characters: a player write sends fields outside its reviewed set (level)." },
        { "synonym on character create", "/components/schemas/CreateCharacterRequest/properties/experience=>json:{\"type\":\"integer\"}", "POST /characters: a player write sends fields outside its reviewed set (experience)." },
        { "progress nested in character create", "/components/schemas/CreateCharacterRequest/properties/start=>json:{\"oneOf\":[{\"type\":\"null\"},{\"$ref\":\"#/components/schemas/ProgressRequest\"}]}", "POST /characters: a player write sends fields outside its reviewed set (currency, level, start, version, xp)." },
        { "skills in another media type on character create", "/paths/~1characters/post/requestBody/content/application~1merge-patch+json=>json:{\"schema\":{\"type\":\"array\",\"items\":{\"$ref\":\"#/components/schemas/LearnedSkillState\"}}}", "POST /characters: a player write sends fields outside its reviewed set (modifiers, rank, skillId)." },
        { "level as a query on character create", "/paths/~1characters/post/parameters=>json:[{\"name\":\"level\",\"in\":\"query\",\"schema\":{\"type\":\"integer\"}}]", "POST /characters: a player write takes parameter 'level', which isn't reviewed." },
        { "xp as a header on character delete", "/paths/~1characters~1{id}/delete/parameters=>json:[{\"name\":\"id\",\"in\":\"path\",\"required\":true,\"schema\":{\"type\":\"string\",\"format\":\"uuid\"}},{\"name\":\"xp\",\"in\":\"header\"}]", "DELETE /characters/{id}: a player write takes parameter 'xp', which isn't reviewed." },
        { "body by reference on character create", "/paths/~1characters/post/requestBody=>json:{\"$ref\":\"#/components/requestBodies/Create\"}", "POST /characters: a player write takes its body by reference, which the check doesn't follow." },
        { "body on logout", "/paths/~1auth~1logout/post/requestBody=>json:{\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/ProgressRequest\"}}}}", "POST /auth/logout: a player write that takes no body now takes one." },
        { "path item by reference", "/paths/~1characters~1{id}~1xp=>json:{\"$ref\":\"#/components/pathItems/Xp\"}", "/characters/{id}/xp: a path item by reference, which the check doesn't follow." },
        { "pointer into a component", "/components/schemas/CreateCharacterRequest/properties/loadout=>json:{\"$ref\":\"#/components/schemas/SkillStateRequest/properties/skills\"}", "POST /characters: a player write's body uses the reference '#/components/schemas/SkillStateRequest/properties/skills', which the check doesn't read." },
        { "unknown keyword", "/components/schemas/CreateCharacterRequest/patternProperties=>json:{\"^level$\":{\"type\":\"integer\"}}", "POST /characters: a player write's body uses 'patternProperties', which the check doesn't read." },
        { "open additional properties", "/components/schemas/RoleChangeRequest/additionalProperties=>json:{\"type\":\"integer\"}", "PUT /accounts/{id}/role: a player write's body uses 'additionalProperties' other than false, which the check doesn't read." },
        { "read with a body", "/paths/~1characters/get/requestBody=>json:{\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/ProgressRequest\"}}}}", "GET /characters: a read takes a body." },
        { "second success status", "/paths/~1auth~1logout/post/responses/200=>json:{\"description\":\"OK\"}", "POST /auth/logout (Player): the contract may answer 200, which the client reports as an unexpected status." },
        { "other success status", "/paths/~1auth~1logout/post/responses/204=>rename:200", "POST /auth/logout (Player): the contract doesn't list the status 204 the client expects." },
        { "removed response property", "/components/schemas/CharacterResponse/properties/version=>remove", "GET /characters/{id} (Player) response.version: not in the contract's CharacterResponse." },
        { "added response property", "/components/schemas/AccountResponse/properties/email=>json:{\"type\":\"string\"}", "GET /accounts/me (Player) response.email: in the contract's AccountResponse but not in the client's." },
        { "optional response property", "/components/schemas/CharacterResponse/required=>json:[\"id\",\"name\",\"class\",\"advancedClass\",\"level\",\"xp\",\"currency\",\"createdAt\"]", "GET /characters/{id} (Player) response.version: the client requires it but the contract has it optional." },
        { "now nullable", "/components/schemas/CharacterResponse/properties/name/type=>json:[\"null\",\"string\"]", "GET /characters/{id} (Player) response.name: the client refuses null, the contract allows it." },
        { "no longer nullable", "/components/schemas/CharacterResponse/properties/advancedClass/type=>json:\"string\"", "GET /characters/{id} (Player) response.advancedClass: the client allows null, the contract refuses it." },
        { "wider number", "/components/schemas/CharacterResponse/properties/level/format=>json:\"int64\"", "GET /characters/{id} (Player) response.level: the client has Int32 (integer/int32), the contract integer/int64." },
        { "new enum value", "/components/schemas/CharacterClass/enum=>json:[\"Warrior\",\"Mage\"]", "GET /characters/{id} (Player) response.class: the client's CharacterClass is [Warrior], the contract's [Warrior, Mage] (string)." },
        { "renamed component", "/components/schemas/AccountRole=>rename:Role", "POST /auth/dev-login (Player) response.account.role: #/components/schemas/AccountRole is missing from the contract's components." },
        { "request field renamed", "/components/schemas/ProgressRequest/properties/xp=>rename:exp", "PUT /characters/{id}/progress (GameServer) request.xp: not in the contract's ProgressRequest." },
        { "request field optional", "/components/schemas/ProgressRequest/required=>json:[\"level\",\"xp\",\"currency\"]", "PUT /characters/{id}/progress (GameServer) request.version: the client always sends it but the contract has it optional." },
        { "request body dropped", "/paths/~1characters~1{id}~1progress/put/requestBody=>remove", "PUT /characters/{id}/progress (GameServer): the client sends a body the contract doesn't take as application/json." },
        { "list became object", "/paths/~1characters/get/responses/200/content/application~1json/schema=>json:{\"$ref\":\"#/components/schemas/CharacterResponse\"}", "GET /characters (Player) response: the contract has CharacterResponse, the client CharacterResponse[]." },
        { "id not a uuid", "/paths/~1characters~1{id}/get/parameters/0/schema/format=>json:\"int32\"", "GET /characters/{id} (Player): no uuid path parameter 'id'." },
        { "player read with arguments", "/paths/~1characters~1{id}/get/parameters=>json:[{\"name\":\"id\",\"in\":\"path\",\"required\":true,\"schema\":{\"type\":\"string\",\"format\":\"uuid\"}},{\"name\":\"xp\",\"in\":\"query\",\"schema\":{\"type\":\"integer\"}}]", "GET /characters/{id}: a read a player may make takes parameters beyond the id; review it (a read with arguments can change state)." },
        { "unreviewed player read", "/paths/~1characters~1{id}~1claim-reward=>json:{\"get\":{\"security\":[{\"Session\":[]}],\"responses\":{\"200\":{\"description\":\"OK\"}}}}", "GET /characters/{id}/claim-reward: a read a player may make that isn't reviewed." },
        { "anonymous read", "/paths/~1status=>json:{\"get\":{\"security\":[],\"responses\":{\"200\":{\"description\":\"OK\"}}}}", "GET /status: a read a player may make that isn't reviewed." },
        { "reviewed write made anonymous", "/paths/~1characters~1{id}/delete/security=>json:[]", "DELETE /characters/{id}: a reviewed player write that anyone may call." },
        { "reviewed write with an empty way", "/paths/~1accounts~1{id}~1role/put/security=>json:[{\"Session\":[]},{}]", "PUT /accounts/{id}/role: a reviewed player write that anyone may call." },
        { "parameter by reference", "/paths/~1characters~1{id}~1progress/put/parameters=>json:[{\"name\":\"id\",\"in\":\"path\",\"required\":true,\"schema\":{\"type\":\"string\",\"format\":\"uuid\"}},{\"$ref\":\"#/components/parameters/Idem\"}]", "PUT /characters/{id}/progress (GameServer): a parameter by reference (#/components/parameters/Idem), which the check doesn't follow." },
        { "operation servers", "/paths/~1characters~1{id}~1progress/put/servers=>json:[{\"url\":\"/v2\"}]", "PUT /characters/{id}/progress: the operation has its own servers, which the client doesn't follow." },
        { "path item servers", "/paths/~1characters~1{id}/servers=>json:[{\"url\":\"/v2\"}]", "/characters/{id}: the path item has its own servers, which the client doesn't follow." },
        { "409 dropped from a write", "/paths/~1characters~1{id}~1progress/put/responses/409=>remove", "PUT /characters/{id}/progress (GameServer): the contract no longer answers 409, which the client's retry rules rely on." },
        { "422 dropped from a write", "/paths/~1characters~1{id}~1skills/put/responses/422=>remove", "PUT /characters/{id}/skills (GameServer): the contract no longer answers 422, which the client's retry rules rely on." },
        { "document servers moved", "/servers=>json:[{\"url\":\"http://localhost/api/v2/\"}]", "servers: 'http://localhost/api/v2/' isn't a host root; the client calls paths from its base URL." },
        { "reviewed read made anonymous", "/paths/~1accounts/get/security=>json:[{}]", "GET /accounts: a read anyone may make." },
        { "new field on the player's item read", "/components/schemas/ItemStateResponse/properties/lootRng=>json:{\"$ref\":\"#/components/schemas/RngState\"}", "GET /characters/{id}/items: a player read answers fields outside its reviewed set (lootRng)." },
        { "new field on a stored item", "/components/schemas/ItemState/properties/rollSeed=>json:{\"type\":\"integer\"}", "GET /characters/{id}/items: a player read answers fields outside its reviewed set (rollSeed)." },
        { "player item read answered by reference", "/paths/~1characters~1{id}~1items/get/responses/200=>json:{\"$ref\":\"#/components/responses/Items\"}", "GET /characters/{id}/items: a player read's 200 answer is by reference, which the check doesn't follow." },
        { "unread shape on a stored item", "/components/schemas/ItemState/patternProperties=>json:{\"^x-\":{\"type\":\"integer\"}}", "GET /characters/{id}/items: a player read's answer uses 'patternProperties', which the check doesn't read." },
        { "headers on the player item read", "/paths/~1characters~1{id}~1items/get/responses/200/headers=>json:{\"X-Seed\":{\"schema\":{\"type\":\"integer\"}}}", "GET /characters/{id}/items: a player read's 200 answer has 'headers', which the check doesn't read." },
        { "pinned player read renamed", "/paths/~1characters~1{id}~1items=>rename:/characters/{id}/gear", "GET /characters/{id}/items: a pinned player read that isn't in the contract." },
        { "new field on the health answer", "/components/schemas/HealthResponse/properties/build=>json:{\"type\":\"string\"}", "GET /health: a player read answers fields outside its reviewed set (build)." },
        { "path-level argument", "/paths/~1characters/parameters=>json:[{\"name\":\"claim\",\"in\":\"query\",\"schema\":{\"type\":\"string\"}}]", "GET /characters: a read a player may make takes parameters beyond the id; review it (a read with arguments can change state)." },

        // Character create and delete, both item reads, the item write and next id: each one removed from the copy is reported.
        { "character create removed", "/paths/~1characters/post=>remove", "POST /characters (Player): not in the contract." },
        { "character delete removed", "/paths/~1characters~1{id}/delete=>remove", "DELETE /characters/{id} (Player): not in the contract." },
        { "player item read removed", "/paths/~1characters~1{id}~1items/get=>remove", "GET /characters/{id}/items (Player): not in the contract." },
        { "server item read removed", "/paths/~1characters~1{id}~1items/get=>remove", "GET /characters/{id}/items (GameServer): not in the contract." },
        { "item write removed", "/paths/~1characters~1{id}~1items/put=>remove", "PUT /characters/{id}/items (GameServer): not in the contract." },
        { "next id removed", "/paths/~1items~1next-id=>remove", "GET /items/next-id (GameServer): not in the contract." },
        { "character create answers 200", "/paths/~1characters/post/responses/201=>rename:200", "POST /characters (Player): the contract doesn't list the status 201 the client expects." },
        { "character create class renamed", "/components/schemas/CreateCharacterRequest/properties/class=>rename:characterClass", "POST /characters (Player) request.class: not in the contract's CreateCharacterRequest." },
        { "item write open to players", "/paths/~1characters~1{id}~1items/put/security=>json:[{\"Session\":[]},{\"GameServer\":[]}]", "PUT /characters/{id}/items (GameServer): a server-only write takes more than the server key (security: Session | GameServer)." },
        { "409 dropped from the item write", "/paths/~1characters~1{id}~1items/put/responses/409=>remove", "PUT /characters/{id}/items (GameServer): the contract no longer answers 409, which the client's retry rules rely on." },
        { "next id open to players", "/paths/~1items~1next-id/get/security=>json:[{\"Session\":[]}]", "GET /items/next-id (GameServer): the client sends GameServer alone, the contract takes Session." },
        { "next id renamed", "/components/schemas/NextItemIdResponse/properties/nextId=>rename:next", "GET /items/next-id (GameServer) response.nextId: not in the contract's NextItemIdResponse." },
        { "generator word narrowed", "/components/schemas/RngState/properties/s0/format=>json:\"int64\"", "GET /characters/{id}/items (GameServer) response.enhancementRng.s0: the client has UInt64 (integer/uint64), the contract integer/int64." },
        { "request generator word narrowed", "/components/schemas/ItemStateRequest/properties/enhancementRng/properties/s3/format=>json:\"int64\"", "PUT /characters/{id}/items (GameServer) request.enhancementRng.s3: the client has UInt64 (integer/uint64), the contract integer/int64." },
        { "generator no longer nullable", "/components/schemas/ItemStateResponse/properties/enhancementRng=>json:{\"$ref\":\"#/components/schemas/RngState\"}", "GET /characters/{id}/items (Player) response.enhancementRng: the client allows null, the contract refuses it." },
        { "item id narrowed", "/components/schemas/ItemState/properties/id/format=>json:\"int32\"", "GET /characters/{id}/items (Player) response.inventory[].item.id: the client has Int64 (integer/int64), the contract integer/int32." },
        { "new rarity", "/components/schemas/Rarity/enum=>json:[\"Common\",\"Uncommon\",\"Rare\",\"Epic\",\"Mythic\",\"Legendary\"]", "GET /characters/{id}/items (Player) response.inventory[].item.rarity: the client's Rarity is [Common, Uncommon, Rare, Epic, Mythic], the contract's [Common, Uncommon, Rare, Epic, Mythic, Legendary] (string)." },
        { "new inline request rarity", "/components/schemas/ItemStateRequest/properties/pendingChests/items/properties/contents/items/properties/rarity/enum=>json:[\"Common\"]", "PUT /characters/{id}/items (GameServer) request.pendingChests[].contents[].rarity: the client's Rarity is [Common, Uncommon, Rare, Epic, Mythic], the contract's [Common] (string)." },
        { "new chest field", "/components/schemas/ChestState/properties/seed=>json:{\"type\":\"integer\"}", "GET /characters/{id}/items (Player) response.pendingChests[].seed: in the contract's ChestState but not in the client's." },

        // The answer rules apply to every player read the client calls, not only to the pinned ones.
        { "headers on a called player read", "/paths/~1characters~1{id}/get/responses/200/headers=>json:{\"X-Xp\":{\"schema\":{\"type\":\"integer\"}}}", "GET /characters/{id}: a player read's 200 answer has 'headers', which the check doesn't read." },
        { "links on a called player read", "/paths/~1accounts~1me/get/responses/401/links=>json:{}", "GET /accounts/me: a player read's 401 answer has 'links', which the check doesn't read." },
        { "called player read answered by reference", "/paths/~1characters/get/responses/401=>json:{\"$ref\":\"#/components/responses/Unauthorized\"}", "GET /characters: a player read's 401 answer is by reference, which the check doesn't follow." },
        { "second media type on a called player read", "/paths/~1characters~1{id}~1skills/get/responses/200/content/text~1plain=>json:{\"schema\":{\"type\":\"string\"}}", "GET /characters/{id}/skills: a player read's 200 answer comes as 'text/plain', which the client doesn't read." },
        { "second media type on a pinned read", "/paths/~1health/get/responses/200/content/application~1xml=>json:{\"schema\":{\"$ref\":\"#/components/schemas/HealthResponse\"}}", "GET /health: a player read's 200 answer comes as 'application/xml', which the client doesn't read." },
        { "error body with fields", "/paths/~1characters~1{id}/get/responses/404/content=>json:{\"application/problem+json\":{\"schema\":{\"type\":\"object\",\"properties\":{\"xp\":{\"type\":\"integer\"}}}}}", "GET /characters/{id}: a player read's 404 body isn't ProblemDetails or HttpValidationProblemDetails." },
        { "error body as another component", "/paths/~1characters~1{id}~1items/get/responses/404/content=>json:{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/ItemStateResponse\"}}}", "GET /characters/{id}/items: a player read's 404 body isn't ProblemDetails or HttpValidationProblemDetails." },
        { "problem reference with extra keys", "/paths/~1accounts~1me/get/responses/401/content=>json:{\"application/problem+json\":{\"schema\":{\"$ref\":\"#/components/schemas/ProblemDetails\",\"properties\":{\"xp\":{}}}}}", "GET /accounts/me: a player read's 401 body isn't ProblemDetails or HttpValidationProblemDetails." },
    };

    [Theory]
    [InlineData("ProblemDetails")]
    [InlineData("HttpValidationProblemDetails")]
    public void A_problem_body_on_a_player_reads_error_passes(string schema)
    {
        var contract = ContractChecker.LoadCommitted();
        Mutate(contract, $"/paths/~1characters~1{{id}}/get/responses/404/content=>json:{{\"application/problem+json\":{{\"schema\":{{\"$ref\":\"#/components/schemas/{schema}\"}}}}}}");

        Assert.Empty(ContractChecker.Check(contract));
    }

    [Theory]
    [MemberData(nameof(Drifts))]
    public void Drift_in_the_contract_is_reported(string what, string mutation, string expected)
    {
        var contract = ContractChecker.LoadCommitted();
        Mutate(contract, mutation);

        var problems = ContractChecker.Check(contract);

        Assert.True(problems.Contains(expected), $"{what}: expected \"{expected}\" in:\n{string.Join("\n", problems)}");
    }

    // "<json pointer>=>remove", "=>rename:<new key>" or "=>json:<value>" (sets or adds the key).
    private static void Mutate(JsonObject root, string mutation)
    {
        var parts = mutation.Split("=>", 2);
        var segments = parts[0].Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Replace("~1", "/").Replace("~0", "~"))
            .ToArray();
        JsonNode parent = root;
        foreach (var s in segments[..^1])
        {
            parent = (parent is JsonArray a ? a[int.Parse(s)] : parent[s])
                ?? throw new InvalidOperationException($"setup: no '{s}' in {parts[0]}");
        }
        var key = segments[^1];
        var parentObject = parent.AsObject();
        var action = parts[1];
        if (action == "remove")
        {
            Assert.True(parentObject.Remove(key), $"setup: nothing to remove at {parts[0]}");
        }
        else if (action.StartsWith("rename:", StringComparison.Ordinal))
        {
            var node = parentObject[key] ?? throw new InvalidOperationException($"setup: nothing to rename at {parts[0]}");
            parentObject.Remove(key);
            parentObject[action["rename:".Length..]] = node;
        }
        else if (action.StartsWith("json:", StringComparison.Ordinal))
        {
            parentObject[key] = JsonNode.Parse(action["json:".Length..]);
        }
        else
        {
            throw new InvalidOperationException($"setup: unknown mutation {action}");
        }
    }
}
