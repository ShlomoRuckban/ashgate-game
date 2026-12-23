namespace Ashgate.BackendClient;

internal enum Caller
{
    Player,
    GameServer,
}

/// <summary>One contract operation as the client calls it. The clients build their requests from these entries, and the conformance test checks the same entries against the contract.</summary>
internal sealed record BackendOperation(
    string Method, string PathTemplate, int SuccessStatus, Caller Caller, Type? RequestBody, Type? ResponseBody, bool Anonymous = false,
    int MaxAnswerBytes = BackendHttp.MaxAnswerBytes, int? MaxRequestBytes = null)
{
    /// <summary>The security scheme the client sends: none for an anonymous call, otherwise the caller's.</summary>
    public string? Scheme => Anonymous ? null : Caller == Caller.GameServer ? "GameServer" : "Session";

    public bool IsWrite => Method != "GET";

    /// <summary>The path relative to the base address, with <c>{id}</c> filled in.</summary>
    public string RelativePath(Guid? id = null)
    {
        var path = PathTemplate.TrimStart('/');
        if (path.Contains("{id}", StringComparison.Ordinal))
        {
            if (id is null)
            {
                throw new ArgumentException($"{Method} {PathTemplate} needs an id.");
            }
            path = path.Replace("{id}", id.Value.ToString("D"), StringComparison.Ordinal);
        }
        return path;
    }
}

internal static class BackendOperations
{
    public static readonly BackendOperation DevLogin = new("POST", "/auth/dev-login", 200, Caller.Player, typeof(DevLoginRequest), typeof(LoginResponse), Anonymous: true);
    public static readonly BackendOperation Logout = new("POST", "/auth/logout", 204, Caller.Player, null, null);
    public static readonly BackendOperation Me = new("GET", "/accounts/me", 200, Caller.Player, null, typeof(AccountResponse));
    public static readonly BackendOperation ListCharacters = new("GET", "/characters", 200, Caller.Player, null, typeof(CharacterResponse[]));
    public static readonly BackendOperation GetCharacter = new("GET", "/characters/{id}", 200, Caller.Player, null, typeof(CharacterResponse));
    public static readonly BackendOperation GetSkills = new("GET", "/characters/{id}/skills", 200, Caller.Player, null, typeof(SkillStateResponse));
    public static readonly BackendOperation CreateCharacter = new("POST", "/characters", 201, Caller.Player, typeof(CreateCharacterRequest), typeof(CharacterResponse));
    public static readonly BackendOperation DeleteCharacter = new("DELETE", "/characters/{id}", 204, Caller.Player, null, null);
    public static readonly BackendOperation GetItems = new("GET", "/characters/{id}/items", 200, Caller.Player, null, typeof(ItemStateResponse), MaxAnswerBytes: BackendHttp.MaxItemAnswerBytes);

    public static readonly BackendOperation ServerGetCharacter = new("GET", "/characters/{id}", 200, Caller.GameServer, null, typeof(CharacterResponse));
    public static readonly BackendOperation SetProgress = new("PUT", "/characters/{id}/progress", 200, Caller.GameServer, typeof(ProgressRequest), typeof(CharacterResponse));
    public static readonly BackendOperation ServerGetSkills = new("GET", "/characters/{id}/skills", 200, Caller.GameServer, null, typeof(SkillStateResponse));
    public static readonly BackendOperation SetSkills = new("PUT", "/characters/{id}/skills", 200, Caller.GameServer, typeof(SkillStateRequest), typeof(SkillStateResponse));
    public static readonly BackendOperation ServerGetItems = new("GET", "/characters/{id}/items", 200, Caller.GameServer, null, typeof(ItemStateResponse), MaxAnswerBytes: BackendHttp.MaxItemAnswerBytes);
    public static readonly BackendOperation SetItems = new("PUT", "/characters/{id}/items", 200, Caller.GameServer, typeof(ItemStateRequest), typeof(ItemStateResponse),
        MaxAnswerBytes: BackendHttp.MaxItemAnswerBytes, MaxRequestBytes: GameServerBackendClient.MaxItemWriteBytes);
    public static readonly BackendOperation NextItemId = new("GET", "/items/next-id", 200, Caller.GameServer, null, typeof(NextItemIdResponse));

    public static IReadOnlyList<BackendOperation> All { get; } =
    [
        DevLogin, Logout, Me, ListCharacters, GetCharacter, GetSkills, CreateCharacter, DeleteCharacter, GetItems,
        ServerGetCharacter, SetProgress, ServerGetSkills, SetSkills, ServerGetItems, SetItems, NextItemId,
    ];
}
