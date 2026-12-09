using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sweeply.Mcp;

/// <summary>
/// MCP 서버(JSON-RPC 2.0, 맥 <c>MCPServer</c>와 같은 동작). 전송과 상관없이 메시지 하나를 받아 답 하나(또는 없음)를 만든다.
/// 지금 규격(2026-07-28, 요청마다 <c>_meta</c>, <c>server/discover</c>)과 이전 규격(2025-11-25 이하, <c>initialize</c>)을 함께 받는다.
/// </summary>
public sealed class McpServer
{
    /// <summary>공통 약속(<c>shared/contract/mcp.json</c> protocolVersions)과 같다 — 시험이 비교한다.</summary>
    public static readonly string[] ModernVersions = ["2026-07-28"];
    public static readonly string[] LegacyVersions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    public static IEnumerable<string> SupportedVersions => ModernVersions.Concat(LegacyVersions);

    public const string ServerName = "sweeply";
    public const string ServerTitle = "Sweeply";
    public static string ServerVersion => typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private const string MetaVersion = "io.modelcontextprotocol/protocolVersion";
    private const string MetaClientInfo = "io.modelcontextprotocol/clientInfo";
    private const string MetaClientCapabilities = "io.modelcontextprotocol/clientCapabilities";
    private const string MetaServerInfo = "io.modelcontextprotocol/serverInfo";

    public static class ErrorCode
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int UnsupportedProtocolVersion = -32022;
    }

    internal ToolKit Tools { get; }
    private readonly Lock _lock = new();
    private string? _legacyVersion;
    private string? _legacyClientName;
    /// <summary>기록(표준 오류). 표준 출력에는 프로토콜 메시지만 쓴다.</summary>
    public Action<string> Log { get; set; } = _ => { };

    public McpServer(McpEnvironment environment) => Tools = new ToolKit(environment);

    /// <summary>JSON-RPC 입력 파싱: 중복 키 금지, 깊이 제한.</summary>
    internal static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false, MaxDepth = 64 };

    public abstract record Incoming;
    public sealed record Request(JsonNode Id, string Method, JsonNode? Params) : Incoming;
    public sealed record Notification(string Method, JsonNode? Params) : Incoming;
    public sealed record Invalid(JsonObject Response) : Incoming;
    public sealed record Ignore : Incoming;

    private static bool IsValidId(JsonNode? id) => id is JsonValue v && v.GetValueKind() switch
    {
        JsonValueKind.String => true,
        JsonValueKind.Number => double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && Math.Floor(d) == d,
        _ => false,
    };

    /// <summary>한 줄을 읽어 요청 · 알림으로 나눈다.</summary>
    public Incoming Classify(string line)
    {
        JsonNode? message;
        // 중복 키는 파싱 단계에서 거부한다(받아들이면 나중에 속성을 읽을 때 ArgumentException이 난다)
        try { message = JsonNode.Parse(line, documentOptions: StrictJson); }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return new Invalid(Error(null, ErrorCode.ParseError, "Parse error: not valid JSON (duplicate keys are not allowed)"));
        }
        if (message is JsonArray) return new Invalid(Error(null, ErrorCode.InvalidRequest, "Invalid Request: JSON-RPC batches are not supported"));
        if (message is not JsonObject obj) return new Invalid(Error(null, ErrorCode.InvalidRequest, "Invalid Request: expected a JSON object"));
        obj.TryGetPropertyValue("id", out var id);
        bool hasId = obj.ContainsKey("id");
        bool idValid = IsValidId(id);
        if (obj["method"] is not JsonValue mv || mv.GetValueKind() != JsonValueKind.String)
        {
            if (obj.ContainsKey("result") || obj.ContainsKey("error")) return new Ignore();
            return new Invalid(Error(idValid ? id : null, ErrorCode.InvalidRequest, "Invalid Request: missing method"));
        }
        string method = mv.GetValue<string>();
        var parameters = obj["params"];
        if (obj["jsonrpc"] is not JsonValue jv || jv.GetValueKind() != JsonValueKind.String || jv.GetValue<string>() != "2.0")
        {
            if (!hasId) return new Ignore();
            return new Invalid(Error(idValid ? id : null, ErrorCode.InvalidRequest, "Invalid Request: jsonrpc must be \"2.0\""));
        }
        if (!hasId) return new Notification(method, parameters);
        if (!idValid) return new Invalid(Error(null, ErrorCode.InvalidRequest, "Invalid Request: id must be a string or an integer"));
        return new Request(id!, method, parameters);
    }

    public void HandleNotification(string method, JsonNode? _)
    {
        if (method is not ("notifications/initialized" or "notifications/cancelled" or "notifications/progress" or "notifications/roots/list_changed"))
            Log($"모르는 알림(무시): {method}");
    }

    /// <summary>요청 하나를 처리한다. 무엇이 잘못돼도 그 요청만 오류(-32603)로 답하고 서버는 계속 돈다.</summary>
    public JsonObject HandleRequest(JsonNode id, string method, JsonNode? parameters, Func<bool>? isCancelled = null)
    {
        try { return HandleRequestCore(id, method, parameters, isCancelled); }
        catch (Exception e)
        {
            Log($"요청 처리 오류({method}): {e.GetType().Name}");
            return Error(id, -32603, $"Internal error: {e.GetType().Name}");
        }
    }

    private JsonObject HandleRequestCore(JsonNode id, string method, JsonNode? parameters, Func<bool>? isCancelled)
    {
        if (parameters is not null && parameters is not JsonObject && parameters.GetValueKind() != JsonValueKind.Null)
            return Error(id, ErrorCode.InvalidParams, "Invalid params: params must be an object");
        var meta = (parameters as JsonObject)?["_meta"] as JsonObject;
        if (method == "initialize") return Initialize(id, parameters as JsonObject);

        if (meta is not null && meta.ContainsKey(MetaVersion))
        {
            if (meta[MetaVersion] is not JsonValue vv || vv.GetValueKind() != JsonValueKind.String)
                return Error(id, ErrorCode.InvalidParams, $"Invalid params: _meta {MetaVersion} must be a string");
            string version = vv.GetValue<string>();
            if (!ModernVersions.Contains(version))
                return Error(id, ErrorCode.UnsupportedProtocolVersion, "Unsupported protocol version",
                    new JsonObject { ["supported"] = Strings(SupportedVersions), ["requested"] = version });
            if (meta[MetaClientCapabilities] is not JsonObject)
                return Error(id, ErrorCode.InvalidParams, $"Invalid params: missing required _meta {MetaClientCapabilities}");
            var info = meta[MetaClientInfo] as JsonObject;
            return Dispatch(id, method, parameters as JsonObject, modern: true, ClientName(info), isCancelled);
        }

        if (method == "ping") return Result(id, new JsonObject());
        string? legacy, client;
        lock (_lock) { legacy = _legacyVersion; client = _legacyClientName; }
        if (legacy is null)
            return Error(id, ErrorCode.InvalidParams,
                $"Invalid params: missing _meta {MetaVersion}. Send initialize first, or include per-request _meta (protocol {ModernVersions[0]}).",
                new JsonObject { ["supported"] = Strings(SupportedVersions) });
        return Dispatch(id, method, parameters as JsonObject, modern: false, client, isCancelled);
    }

    /// <summary>한 줄 받아 한 줄 돌려준다(알림 · 무시할 메시지는 null). 시험과 간단한 실행용.</summary>
    public string? HandleLine(string line) => Classify(line) switch
    {
        Invalid i => i.Response.Text(),
        Notification n => Notify(n),
        Request r => HandleRequest(r.Id, r.Method, r.Params).Text(),
        _ => null,
    };

    private string? Notify(Notification n)
    {
        HandleNotification(n.Method, n.Params);
        return null;
    }

    private static string? ClientName(JsonObject? info)
    {
        foreach (var key in new[] { "title", "name" })
            if (info?[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String) return v.GetValue<string>();
        return null;
    }

    private JsonObject Initialize(JsonNode id, JsonObject? parameters)
    {
        if (parameters?["protocolVersion"] is not JsonValue pv || pv.GetValueKind() != JsonValueKind.String)
            return Error(id, ErrorCode.InvalidParams, "Invalid params: protocolVersion is required",
                new JsonObject { ["supported"] = Strings(LegacyVersions) });
        string requested = pv.GetValue<string>();
        string version = LegacyVersions.Contains(requested) ? requested : LegacyVersions[0];
        string? client = ClientName(parameters["clientInfo"] as JsonObject);
        lock (_lock)
        {
            _legacyVersion = version;
            _legacyClientName = client;
        }
        Log($"initialize: {ConfirmationRequest.DisplayName(client)} · 버전 {version}(요청 {requested})");
        return Result(id, new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            ["serverInfo"] = ServerInfo(),
            ["instructions"] = ToolDefinitions.Instructions,
        });
    }

    public static JsonObject ServerInfo() => new() { ["name"] = ServerName, ["title"] = ServerTitle, ["version"] = ServerVersion };

    private JsonObject Dispatch(JsonNode id, string method, JsonObject? parameters, bool modern, string? clientName, Func<bool>? isCancelled)
    {
        JsonObject Ok(JsonObject result)
        {
            if (!modern) return Result(id, result);
            var o = new JsonObject { ["resultType"] = "complete" };
            foreach (var (k, v) in result.ToList())
            {
                result.Remove(k);
                o[k] = v;
            }
            o["_meta"] = new JsonObject { [MetaServerInfo] = ServerInfo() };
            return Result(id, o);
        }

        switch (method)
        {
            case "ping":
                return Ok([]);
            case "server/discover":
                return Ok(new JsonObject
                {
                    ["supportedVersions"] = Strings(SupportedVersions),
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["instructions"] = ToolDefinitions.Instructions,
                    ["ttlMs"] = 3_600_000,
                    ["cacheScope"] = "public",
                });
            case "tools/list":
                if (parameters?["cursor"] is { } cursor && cursor.GetValueKind() != JsonValueKind.Null)
                    return Error(id, ErrorCode.InvalidParams, "Invalid params: unknown cursor");
                var list = new JsonObject { ["tools"] = ToolDefinitions.All() };
                if (modern)
                {
                    list["ttlMs"] = 3_600_000;
                    list["cacheScope"] = "public";
                }
                return Ok(list);
            case "tools/call":
                if (parameters?["name"] is not JsonValue nv || nv.GetValueKind() != JsonValueKind.String)
                    return Error(id, ErrorCode.InvalidParams, "Invalid params: name is required");
                string name = nv.GetValue<string>();
                var arguments = parameters["arguments"];
                if (arguments is not null && arguments is not JsonObject && arguments.GetValueKind() != JsonValueKind.Null)
                    return Error(id, ErrorCode.InvalidParams, "Invalid params: arguments must be an object");
                if (!ToolDefinitions.AllNames.Contains(name)) return Error(id, ErrorCode.InvalidParams, $"Unknown tool: {name}");
                var context = new CallContext { ClientName = clientName, IsCancelled = isCancelled ?? (() => false) };
                var output = Tools.Call(name, arguments is JsonObject ? arguments.DeepClone() : null, context);
                return Ok(ToolResult(output));
            default:
                return Error(id, ErrorCode.MethodNotFound, $"Method not found: {method}");
        }
    }

    /// <summary>도구 결과: 구조화 결과(structuredContent)와 그것을 직렬화한 글(content). 오류(<c>error</c>만 있음)는 글만.</summary>
    internal static JsonObject ToolResult(ToolOutput output)
    {
        if (output.IsError && output.Structured.Count == 1 && output.Structured["error"] is JsonValue ev)
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = ev.GetValue<string>() }),
                ["isError"] = true,
            };
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = output.Structured.Text() }),
            ["structuredContent"] = output.Structured,
            ["isError"] = output.IsError,
        };
    }

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    public static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };

    public static JsonObject Error(JsonNode? id, int code, string message, JsonObject? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data;
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = error };
    }
}
