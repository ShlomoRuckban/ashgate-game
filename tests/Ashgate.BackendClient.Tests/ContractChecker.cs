using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Ashgate.BackendClient.Tests;

/// <summary>
/// Compares the client's operations and body types with an OpenAPI document and lists every difference.
/// Types are read through the client's own serializer settings, so the check sees what actually goes over the wire.
/// </summary>
public static class ContractChecker
{
    public static JsonObject LoadCommitted()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "contract", "backend-openapi-v1.json");
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }

    public static List<string> Check(JsonObject contract) => Check(contract, BackendOperations.All);

    /// <summary>Checks <paramref name="operations"/> in place of the client's table (tests of the checker itself).</summary>
    internal static List<string> Check(JsonObject contract, IReadOnlyList<BackendOperation> operations)
    {
        var problems = new List<string>();
        CheckSchemes(contract, problems);
        foreach (var server in contract["servers"] as JsonArray ?? [])
        {
            if (!Uri.TryCreate((string?)server?["url"], UriKind.Absolute, out var url) || url.AbsolutePath != "/")
            {
                problems.Add($"servers: '{(string?)server?["url"]}' isn't a host root; the client calls paths from its base URL.");
            }
        }
        foreach (var op in operations)
        {
            CheckOperation(contract, op, problems);
        }
        CheckProgressWrites(contract, operations, problems);
        return problems;
    }

    // How each credential is sent: the client puts the session in Authorization: Bearer and the key in its own header.
    private static void CheckSchemes(JsonObject contract, List<string> problems)
    {
        var schemes = contract["components"]?["securitySchemes"];
        var session = schemes?["Session"];
        if ((string?)session?["type"] != "http" || !string.Equals((string?)session?["scheme"], "bearer", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("Session: the client sends it as Authorization: Bearer, the contract's scheme differs.");
        }
        var server = schemes?["GameServer"];
        if ((string?)server?["type"] != "apiKey" || (string?)server?["in"] != "header" || (string?)server?["name"] != GameServerBackendClient.KeyHeader)
        {
            problems.Add($"GameServer: the client sends it as the header {GameServerBackendClient.KeyHeader}, the contract's scheme differs.");
        }
    }

    // Clients never write progress. Across the whole contract, not only what this client calls, a write a player session
    // (or anyone) may make must be one of these reviewed account writes, with exactly the body fields listed (null: no
    // body). Every other write must take the server key only. The check fails closed: a shape it can't read on a player
    // write (a parameter, a reference it doesn't follow, an unknown schema keyword) is a problem until reviewed here.
    private static readonly Dictionary<string, string[]?> PlayerWrites = new()
    {
        ["POST /auth/dev-login"] = ["name"],
        ["POST /auth/logout"] = null,
        ["POST /characters"] = ["name", "class"],
        ["DELETE /characters/{id}"] = null,
        ["PUT /accounts/{id}/role"] = ["role"],
    };

    // Reads a player session (or anyone) may make. A new one fails the check until reviewed: a read can change state too.
    private static readonly HashSet<string> PlayerReads =
    [
        "GET /health", "GET /accounts/me", "GET /accounts", "GET /characters", "GET /characters/{id}", "GET /characters/{id}/skills",
        "GET /characters/{id}/items",
    ];

    // Every field a reviewed read may answer, for reads the client doesn't call as a player, and for the item read, which
    // it does call, as a second fence. Whether players get chest contents and enhancementRng blanked is beyond this check;
    // the backend's ItemStateTests cover it.
    private static readonly Dictionary<string, string[]> PlayerReadAnswers = new()
    {
        ["GET /health"] = ["status", "service"],
        ["GET /characters/{id}/items"] =
        [
            "inventory", "equipment", "runeBoard", "pendingChests", "enhancementRng", "version", "slot", "item",
            "id", "definitionId", "rarity", "level", "count", "contents", "s0", "s1", "s2", "s3",
        ],
    };

    // Reviewed reads the client doesn't call and whose answer isn't pinned; any other such read fails the check.
    private static readonly HashSet<string> UnpinnedPlayerReads = ["GET /accounts"];

    private static readonly HashSet<string> KnownKeywords =
    [
        "type", "properties", "required", "enum", "const", "format", "items", "$ref", "oneOf", "anyOf", "allOf",
        "additionalProperties", "description", "title", "default", "example", "examples", "deprecated", "nullable",
        "minimum", "maximum", "minLength", "maxLength", "pattern", "readOnly", "writeOnly",
    ];

    private static readonly HashSet<string> PathItemKeys = ["summary", "description", "servers", "parameters"];

    // The writes whose docs promise Rejected (422) for a broken stored rule, beside Conflict (409) for a stale version.
    private static readonly HashSet<string> RejectingWrites = ["PUT /characters/{id}/progress", "PUT /characters/{id}/skills"];

    private static void CheckProgressWrites(JsonObject contract, IReadOnlyList<BackendOperation> operations, List<string> problems)
    {
        // Only what the client calls with a player session: a read it calls only with the server key says nothing about
        // what a player may read.
        var called = operations.Where(op => op.Caller == Caller.Player).Select(op => $"{op.Method} {op.PathTemplate}").ToHashSet();
        problems.AddRange(UnpinnedReads(PlayerReads, called, PlayerReadAnswers.Keys, UnpinnedPlayerReads));
        foreach (var pinned in PlayerReadAnswers.Keys)
        {
            var parts = pinned.Split(' ', 2);
            if (contract["paths"]?[parts[1]]?[parts[0].ToLowerInvariant()] is not JsonObject)
            {
                problems.Add($"{pinned}: a pinned player read that isn't in the contract.");
            }
        }
        foreach (var (path, itemNode) in contract["paths"] as JsonObject ?? [])
        {
            if (itemNode is not JsonObject item || item["$ref"] is not null)
            {
                problems.Add($"{path}: a path item by reference, which the check doesn't follow.");
                continue;
            }
            if (item["servers"] is not null)
            {
                problems.Add($"{path}: the path item has its own servers, which the client doesn't follow.");
            }
            foreach (var (method, node) in item)
            {
                if (PathItemKeys.Contains(method))
                {
                    continue;
                }
                var name = $"{method.ToUpperInvariant()} {path}";
                if (node is not JsonObject spec)
                {
                    problems.Add($"{name}: not an operation object.");
                    continue;
                }
                if (spec["servers"] is not null)
                {
                    problems.Add($"{name}: the operation has its own servers, which the client doesn't follow.");
                }
                if (method.ToLowerInvariant() is "get" or "head" or "options")
                {
                    if (spec["requestBody"] is not null)
                    {
                        problems.Add($"{name}: a read takes a body.");
                    }
                    var readWays = Ways(contract, spec);
                    var serverOnly = readWays.Count > 0 && readWays.All(w => w.Count == 1 && w.Contains("GameServer"));
                    if (!serverOnly && !PlayerReads.Contains(name))
                    {
                        problems.Add($"{name}: a read a player may make that isn't reviewed.");
                    }
                    if (name != "GET /health" && (readWays.Count == 0 || readWays.Any(w => w.Count == 0)))
                    {
                        problems.Add($"{name}: a read anyone may make.");
                    }
                    var parameters = (item["parameters"] as JsonArray ?? []).Concat(spec["parameters"] as JsonArray ?? []);
                    if (!serverOnly && parameters.Any(p => !(p?["in"]?.GetValue<string>() == "path" && p?["name"]?.GetValue<string>() == "id")))
                    {
                        problems.Add($"{name}: a read a player may make takes parameters beyond the id; review it (a read with arguments can change state).");
                    }
                    var pinned = PlayerReadAnswers.TryGetValue(name, out var answers);
                    if (!serverOnly && (pinned || called.Contains(name)))
                    {
                        CheckPlayerReadAnswerRules(name, spec, problems);
                    }
                    if (!serverOnly && pinned)
                    {
                        CheckPlayerReadAnswer(contract, name, spec, answers!, problems);
                    }
                    continue;
                }
                var ways = Ways(contract, spec);
                if (ways.Count > 0 && ways.All(w => w.Count == 1 && w.Contains("GameServer")))
                {
                    continue;
                }
                if (!PlayerWrites.TryGetValue(name, out var allowed))
                {
                    problems.Add($"{name}: a write that takes more than the server key and isn't a reviewed player write.");
                    continue;
                }
                if (name != "POST /auth/dev-login" && (ways.Count == 0 || ways.Any(w => w.Count == 0)))
                {
                    problems.Add($"{name}: a reviewed player write that anyone may call.");
                }
                CheckPlayerWrite(contract, name, item, spec, allowed, problems);
            }
        }
    }

    private static void CheckPlayerWrite(JsonObject contract, string name, JsonObject item, JsonObject spec, string[]? allowed, List<string> problems)
    {
        foreach (var parameter in (item["parameters"] as JsonArray ?? []).Concat(spec["parameters"] as JsonArray ?? []))
        {
            var isId = (string?)parameter?["name"] == "id" && (string?)parameter?["in"] == "path" && parameter?["$ref"] is null;
            if (!isId)
            {
                problems.Add($"{name}: a player write takes parameter '{(string?)parameter?["name"] ?? (string?)parameter?["$ref"]}', which isn't reviewed.");
            }
        }

        if (spec["requestBody"] is not JsonNode body)
        {
            return;
        }
        if (allowed is null)
        {
            problems.Add($"{name}: a player write that takes no body now takes one.");
            return;
        }
        if (body["$ref"] is not null)
        {
            problems.Add($"{name}: a player write takes its body by reference, which the check doesn't follow.");
            return;
        }
        var fields = new SortedSet<string>(StringComparer.Ordinal);
        var unread = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, media) in body["content"] as JsonObject ?? [])
        {
            CollectFields(contract, media?["schema"], fields, unread, []);
        }
        foreach (var what in unread)
        {
            problems.Add($"{name}: a player write's body uses {what}, which the check doesn't read.");
        }
        var extra = fields.Where(f => !allowed.Contains(f, StringComparer.Ordinal)).ToList();
        if (extra.Count > 0)
        {
            problems.Add($"{name}: a player write sends fields outside its reviewed set ({string.Join(", ", extra)}).");
        }
    }

    internal static List<string> UnpinnedReads(IEnumerable<string> reviewed, IEnumerable<string> called, IEnumerable<string> pinned, IEnumerable<string> exempt) =>
        reviewed.Except(called).Except(pinned).Except(exempt)
            .Select(read => $"{read}: a reviewed player read the client doesn't call, with no pinned answer.")
            .ToList();

    private static readonly HashSet<string> ProblemBodies = ["#/components/schemas/ProblemDetails", "#/components/schemas/HttpValidationProblemDetails"];

    // What a player read may answer besides its body's fields: no headers, links or other keys, a success body only as
    // application/json (the one the client reads), and an error body only as a problem (which the client reads leniently).
    private static void CheckPlayerReadAnswerRules(string name, JsonObject spec, List<string> problems)
    {
        foreach (var (status, response) in spec["responses"] as JsonObject ?? [])
        {
            if (response?["$ref"] is not null)
            {
                problems.Add($"{name}: a player read's {status} answer is by reference, which the check doesn't follow.");
                continue;
            }
            foreach (var (key, _) in response as JsonObject ?? [])
            {
                if (key is not ("description" or "content"))
                {
                    problems.Add($"{name}: a player read's {status} answer has '{key}', which the check doesn't read.");
                }
            }
            var success = status.Length == 3 && status[0] == '2';
            foreach (var (mediaType, media) in response?["content"] as JsonObject ?? [])
            {
                if (success && mediaType != "application/json")
                {
                    problems.Add($"{name}: a player read's {status} answer comes as '{mediaType}', which the client doesn't read.");
                }
                var isProblem = media?["schema"] is JsonObject { Count: 1 } schema && (string?)schema["$ref"] is { } reference && ProblemBodies.Contains(reference);
                if (!success && !isProblem)
                {
                    problems.Add($"{name}: a player read's {status} body isn't ProblemDetails or HttpValidationProblemDetails.");
                }
            }
        }
    }

    private static void CheckPlayerReadAnswer(JsonObject contract, string name, JsonObject spec, string[] allowed, List<string> problems)
    {
        var fields = new SortedSet<string>(StringComparer.Ordinal);
        var unread = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, response) in spec["responses"] as JsonObject ?? [])
        {
            if (response?["$ref"] is not null)
            {
                continue;
            }
            foreach (var (_, media) in response?["content"] as JsonObject ?? [])
            {
                CollectFields(contract, media?["schema"], fields, unread, []);
            }
        }
        foreach (var what in unread)
        {
            problems.Add($"{name}: a player read's answer uses {what}, which the check doesn't read.");
        }
        var extra = fields.Where(f => !allowed.Contains(f, StringComparer.Ordinal)).ToList();
        if (extra.Count > 0)
        {
            problems.Add($"{name}: a player read answers fields outside its reviewed set ({string.Join(", ", extra)}).");
        }
    }

    // Every property name a body schema can carry, through component references, combinators, items and nesting.
    private static void CollectFields(JsonObject contract, JsonNode? schema, SortedSet<string> fields, SortedSet<string> unread, HashSet<string> seen)
    {
        if (schema is null)
        {
            return;
        }
        if (schema is not JsonObject obj)
        {
            unread.Add($"a schema written as '{schema.ToJsonString()}'");
            return;
        }
        foreach (var (keyword, _) in obj)
        {
            if (!KnownKeywords.Contains(keyword))
            {
                unread.Add($"'{keyword}'");
            }
        }
        if ((string?)obj["$ref"] is { } reference)
        {
            const string prefix = "#/components/schemas/";
            var component = reference.StartsWith(prefix, StringComparison.Ordinal) ? reference[prefix.Length..] : null;
            if (component is null || component.Contains('/') || contract["components"]?["schemas"]?[component] is not JsonNode target)
            {
                unread.Add($"the reference '{reference}'");
            }
            else if (seen.Add(component))
            {
                CollectFields(contract, target, fields, unread, seen);
            }
        }
        foreach (var key in new[] { "oneOf", "anyOf", "allOf" })
        {
            foreach (var part in obj[key] as JsonArray ?? [])
            {
                CollectFields(contract, part, fields, unread, seen);
            }
        }
        CollectFields(contract, obj["items"], fields, unread, seen);
        if (obj["additionalProperties"] is JsonNode extra && !(extra is JsonValue v && v.TryGetValue<bool>(out var open) && !open))
        {
            unread.Add("'additionalProperties' other than false");
        }
        foreach (var (field, sub) in obj["properties"] as JsonObject ?? [])
        {
            fields.Add(field);
            CollectFields(contract, sub, fields, unread, seen);
        }
    }

    // Each entry of `security` is one way in; the schemes inside an entry are all required together. An operation
    // without its own `security` takes the document's.
    private static List<HashSet<string>> Ways(JsonObject contract, JsonObject spec) =>
        (spec["security"] ?? contract["security"]) is JsonArray security
            ? security.OfType<JsonObject>().Select(o => o.Select(kv => kv.Key).ToHashSet()).ToList()
            : [];

    private static void CheckOperation(JsonObject contract, BackendOperation op, List<string> problems)
    {
        var name = $"{op.Method} {op.PathTemplate} ({op.Caller})";
        if (contract["paths"]?[op.PathTemplate]?[op.Method.ToLowerInvariant()] is not JsonObject spec)
        {
            problems.Add($"{name}: not in the contract.");
            return;
        }

        var ways = Ways(contract, spec);
        var anonymous = ways.Count == 0 || ways.Any(w => w.Count == 0);
        var shown = ways.Count == 0 ? "none" : string.Join(" | ", ways.Select(w => w.Count == 0 ? "{}" : string.Join("+", w.Order())));
        if (op.Scheme is null)
        {
            if (!anonymous)
            {
                problems.Add($"{name}: the client calls it anonymously, the contract needs {shown}.");
            }
        }
        else
        {
            if (!ways.Any(w => w.Count == 1 && w.Contains(op.Scheme)))
            {
                problems.Add($"{name}: the client sends {op.Scheme} alone, the contract takes {shown}.");
            }
            if (anonymous)
            {
                problems.Add($"{name}: the contract lets anyone call it (security: {shown}).");
            }
            // Clients never write progress: a game-server write must take nothing but the server key.
            if (op.Caller == Caller.GameServer && op.IsWrite && ways.Any(w => w.Count != 1 || !w.Contains("GameServer")))
            {
                problems.Add($"{name}: a server-only write takes more than the server key (security: {shown}).");
            }
        }

        var parameters = (contract["paths"]![op.PathTemplate]!["parameters"] as JsonArray ?? [])
            .Concat(spec["parameters"] as JsonArray ?? [])
            .OfType<JsonObject>();
        foreach (var p in parameters)
        {
            if (p["$ref"] is not null)
            {
                problems.Add($"{name}: a parameter by reference ({(string?)p["$ref"]}), which the check doesn't follow.");
            }
            var isId = (string?)p["name"] == "id" && (string?)p["in"] == "path";
            if (!isId && (bool?)p["required"] == true)
            {
                problems.Add($"{name}: the contract requires {(string?)p["in"]} parameter '{(string?)p["name"]}', which the client doesn't send.");
            }
        }

        if (op.PathTemplate.Contains("{id}", StringComparison.Ordinal))
        {
            var id = (spec["parameters"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(p => (string?)p["name"] == "id" && (string?)p["in"] == "path");
            if (id is null || (string?)id["schema"]?["type"] != "string" || (string?)id["schema"]?["format"] != "uuid")
            {
                problems.Add($"{name}: no uuid path parameter 'id'.");
            }
        }

        var requestSchema = spec["requestBody"]?["content"]?["application/json"]?["schema"];
        if (op.RequestBody is null && spec["requestBody"] is not null)
        {
            problems.Add($"{name}: the contract takes a body the client doesn't send.");
        }
        else if (op.RequestBody is not null)
        {
            if (requestSchema is null)
            {
                problems.Add($"{name}: the client sends a body the contract doesn't take as application/json.");
            }
            else
            {
                CheckType(contract, op.RequestBody, requestSchema, request: true, $"{name} request", problems);
            }
        }

        var success = spec["responses"]?[op.SuccessStatus.ToString()];
        if (success is null)
        {
            problems.Add($"{name}: the contract doesn't list the status {op.SuccessStatus} the client expects.");
            return;
        }
        var otherSuccesses = (spec["responses"] as JsonObject ?? [])
            .Select(kv => kv.Key)
            .Where(k => k.Length == 3 && k[0] is ('2' or '3') && k != op.SuccessStatus.ToString());
        foreach (var status in otherSuccesses)
        {
            problems.Add($"{name}: the contract may answer {status}, which the client reports as an unexpected status.");
        }
        var oddKeys = (spec["responses"] as JsonObject ?? [])
            .Select(kv => kv.Key)
            .Where(k => k.Length != 3 || k[0] is < '1' or > '5' || !(k[1..].All(char.IsAsciiDigit) || k[1..] == "XX"));
        foreach (var key in oddKeys)
        {
            problems.Add($"{name}: the contract has a response \"{key}\", which is no status the client can map.");
        }
        // The versioned writes' retry rules rest on these: a stale version is 409, a broken stored rule 422.
        if (op.RequestBody is { } request && request.GetProperty("Version") is not null)
        {
            var expected = RejectingWrites.Contains($"{op.Method} {op.PathTemplate}") ? new[] { "409", "422" } : ["409"];
            foreach (var status in expected.Where(s => spec["responses"]?[s] is null))
            {
                problems.Add($"{name}: the contract no longer answers {status}, which the client's retry rules rely on.");
            }
        }
        var unmapped = (spec["responses"] as JsonObject ?? [])
            .Select(kv => kv.Key)
            .Where(k => k.Length == 3 && k[0] is ('4' or '5') && !MappedFailures.Contains(k));
        foreach (var status in unmapped)
        {
            problems.Add($"{name}: the contract may answer {status}, which the client has no failure kind for.");
        }

        var responseSchema = success["content"]?["application/json"]?["schema"];
        if (op.ResponseBody is null && success["content"] is not null)
        {
            problems.Add($"{name}: the contract answers {op.SuccessStatus} with a body the client doesn't read.");
        }
        else if (op.ResponseBody is not null)
        {
            if (responseSchema is null)
            {
                problems.Add($"{name}: the client reads a body the contract's {op.SuccessStatus} doesn't have as application/json.");
            }
            else
            {
                CheckType(contract, op.ResponseBody, responseSchema, request: false, $"{name} response", problems);
            }
        }
    }

    private static void CheckType(JsonObject contract, Type type, JsonNode schema, bool request, string where, List<string> problems)
    {
        // The caller has already compared nullability; only the non-null shape is checked here.
        (schema, _) = Unwrap(schema);
        if ((string?)schema["$ref"] is { } reference)
        {
            var component = reference.Split('/')[^1];
            if (component != type.Name)
            {
                problems.Add($"{where}: the contract has {component}, the client {type.Name}.");
                return;
            }
            if (contract["components"]?["schemas"]?[component] is not JsonNode resolved)
            {
                problems.Add($"{where}: {reference} is missing from the contract's components.");
                return;
            }
            schema = resolved;
        }

        var (jsonType, _) = TypeOf(schema);
        if (ElementType(type) is { } element)
        {
            if (jsonType != "array" || schema["items"] is not JsonNode items)
            {
                problems.Add($"{where}: the client has a list, the contract '{jsonType}'.");
                return;
            }
            if (Unwrap(items).Nullable)
            {
                problems.Add($"{where}[]: the contract allows null items, the client refuses them.");
            }
            CheckType(contract, element, items, request, $"{where}[]", problems);
            return;
        }

        if (type.IsEnum)
        {
            CheckEnum(type, schema, where, problems);
            return;
        }

        if (Primitives.TryGetValue(type, out var primitive))
        {
            var format = (string?)schema["format"];
            if (jsonType != primitive.Type || format != primitive.Format)
            {
                problems.Add($"{where}: the client has {type.Name} ({primitive.Type}/{primitive.Format ?? "-"}), the contract {jsonType}/{format ?? "-"}.");
            }
            return;
        }

        if (jsonType != "object")
        {
            problems.Add($"{where}: the client has object {type.Name}, the contract '{jsonType}'.");
            return;
        }

        var info = BackendHttp.Json.GetTypeInfo(type);
        var properties = schema["properties"] as JsonObject ?? [];
        var required = (schema["required"] as JsonArray ?? []).Select(n => (string)n!).ToHashSet();

        foreach (var prop in info.Properties)
        {
            var at = $"{where}.{prop.Name}";
            if (properties[prop.Name] is not JsonNode propSchema)
            {
                problems.Add($"{at}: not in the contract's {type.Name}.");
                continue;
            }
            // Every field the client sends is always sent; every field it reads it requires.
            if (!required.Contains(prop.Name))
            {
                problems.Add(request
                    ? $"{at}: the client always sends it but the contract has it optional."
                    : $"{at}: the client requires it but the contract has it optional.");
            }
            CheckProperty(contract, prop, propSchema, request, at, problems);
        }
        foreach (var (key, _) in properties)
        {
            if (info.Properties.All(p => p.Name != key))
            {
                problems.Add($"{where}.{key}: in the contract's {type.Name} but not in the client's.");
            }
        }
        foreach (var key in required.Where(k => properties[k] is null))
        {
            problems.Add($"{where}.{key}: required by the contract but has no schema.");
        }
        if (!request)
        {
            foreach (var prop in info.Properties.Where(p => !IsRequiredOnRead(p)))
            {
                problems.Add($"{where}.{prop.Name}: the client would read a missing value as a default instead of refusing it.");
            }
        }
    }

    private static bool IsRequiredOnRead(JsonPropertyInfo prop) =>
        prop.IsRequired || prop.AssociatedParameter is { HasDefaultValue: false };

    private static void CheckProperty(JsonObject contract, JsonPropertyInfo prop, JsonNode schema, bool request, string at, List<string> problems)
    {
        var clientNullable = request ? prop.IsGetNullable : prop.IsSetNullable;
        var underlying = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        var (_, contractNullable) = Unwrap(schema);

        // Reading: the client must accept null exactly where the contract allows it. Sending: never null where the contract forbids it.
        if (request ? clientNullable && !contractNullable : clientNullable != contractNullable)
        {
            problems.Add($"{at}: the client {(clientNullable ? "allows" : "refuses")} null, the contract {(contractNullable ? "allows" : "refuses")} it.");
        }
        CheckType(contract, underlying, schema, request, at, problems);
    }

    private static void CheckEnum(Type type, JsonNode schema, string where, List<string> problems)
    {
        var (jsonType, _) = TypeOf(schema);
        // A nullable enum lists null among its values; nullability is compared on the property.
        var values = (schema["enum"] as JsonArray ?? []).Where(n => n is not null).Select(n => (string?)n).ToHashSet();
        var names = Enum.GetNames(type).Select(n => (string?)n).ToHashSet();
        if (jsonType != "string" || !values.SetEquals(names))
        {
            problems.Add($"{where}: the client's {type.Name} is [{string.Join(", ", names)}], the contract's [{string.Join(", ", values)}] ({jsonType}).");
        }
    }

    // OpenAPI 3.1 writes a nullable type as ["null", "x"], and a nullable reference as oneOf [{type: null}, {$ref}].
    private static (JsonNode Schema, bool Nullable) Unwrap(JsonNode schema)
    {
        if ((schema["oneOf"] ?? schema["anyOf"]) is JsonArray { Count: 2 } ways)
        {
            var others = ways.Where(w => (string?)w?["type"] != "null").ToList();
            if (others.Count == 1 && others[0] is JsonNode other)
            {
                return (other, true);
            }
        }
        return (schema, TypeOf(schema).Nullable);
    }

    private static (string? Type, bool Nullable) TypeOf(JsonNode schema) => schema["type"] switch
    {
        JsonValue v => ((string?)v, false),
        // Two non-null types (["integer", "string"]) show joined, so they never match a single client type.
        JsonArray a => (string.Join("|", a.Select(n => (string?)n).Where(t => t != "null")), a.Any(n => (string?)n == "null")),
        _ => (null, false),
    };

    private static Type? ElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() is var def
            && (def == typeof(IReadOnlyList<>) || def == typeof(IList<>) || def == typeof(List<>) || def == typeof(IEnumerable<>)))
        {
            return type.GetGenericArguments()[0];
        }
        return null;
    }

    // The statuses BackendHttp gives their own BackendFailure kind.
    private static readonly HashSet<string> MappedFailures = ["400", "401", "403", "404", "409", "422"];

    private static readonly Dictionary<Type, (string Type, string? Format)> Primitives = new()
    {
        [typeof(string)] = ("string", null),
        [typeof(Guid)] = ("string", "uuid"),
        [typeof(DateTimeOffset)] = ("string", "date-time"),
        [typeof(int)] = ("integer", "int32"),
        [typeof(long)] = ("integer", "int64"),
        [typeof(uint)] = ("integer", "uint32"),
        [typeof(ulong)] = ("integer", "uint64"),
    };
}
