using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sweeply.Connect;

/// <summary>
/// AI 앱의 MCP 설정 파일(<c>{"mcpServers": {...}}</c>) 하나를 읽고 우리 항목(<c>sweeply</c>)만 넣거나 뺀다.
/// <list type="bullet">
/// <item>JSON이 깨졌거나(주석 · 끝 쉼표 포함) 맨 위가 객체가 아니거나 <c>mcpServers</c>가 객체가 아니면 <b>손대지 않는다</b>.</item>
/// <item>쓰기 전에 원본을 같은 폴더에 백업한다(<c>…json.sweeply-backup-날짜</c>, 덮어쓰지 않음).</item>
/// <item>다른 서버 항목 · 다른 설정 · 키 순서는 그대로 둔다. 원본의 BOM · 줄바꿈(CRLF/LF)을 따른다.</item>
/// <item>원자적으로 쓴다(<see cref="AtomicConfigWrite"/>): 같은 폴더의 임시 파일에 다 쓴 뒤 <c>ReplaceFileW</c>로 한 번에 바꾼다.
/// 바꾸기 직전 내용이 처음 읽은 것과 같은지 확인한다(그사이 앱이 바꿨으면 쓰지 않는다). 실패하면 원래 파일은 그대로다.</item>
/// </list>
/// </summary>
public static class McpConfigFile
{
    public const string ServerKey = "sweeply";

    public enum ReadState { Missing, Invalid, Ok }

    public sealed record Snapshot(string Path, ReadState State, JsonObject? Root, byte[]? Bytes, string? Problem)
    {
        public JsonObject? Servers => Root?["mcpServers"] as JsonObject;
        public JsonObject? Entry => Servers?[ServerKey] as JsonObject;
        /// <summary>우리 항목의 command</summary>
        public string? Command => Entry?["command"] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
    }

    /// <summary>주석 · 끝 쉼표 · 중복 키는 "깨진 파일"로 본다(손대지 않는다).</summary>
    private static readonly JsonDocumentOptions Strict = new()
    {
        CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false, AllowDuplicateProperties = false, MaxDepth = 64,
    };

    public static Snapshot Read(string path)
    {
        byte[] bytes;
        try
        {
            if (!File.Exists(path)) return new(path, ReadState.Missing, null, null, null);
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            return new(path, ReadState.Invalid, null, null, $"설정 파일을 읽을 수 없음({e.GetType().Name})");
        }
        return Parse(path, bytes);
    }

    internal static Snapshot Parse(string path, byte[] bytes)
    {
        if (bytes.Length > 16 * 1024 * 1024) return new(path, ReadState.Invalid, null, bytes, "설정 파일이 너무 큼");
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(StripBom(bytes)); }
        catch (DecoderFallbackException) { return new(path, ReadState.Invalid, null, bytes, "UTF-8이 아닌 설정 파일"); }
        if (string.IsNullOrWhiteSpace(text)) return new(path, ReadState.Ok, new JsonObject(), bytes, null);
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: Strict);
            if (root is not JsonObject obj) return new(path, ReadState.Invalid, null, bytes, "맨 위가 JSON 객체가 아님");
            if (obj.ContainsKey("mcpServers") && obj["mcpServers"] is not JsonObject)
                return new(path, ReadState.Invalid, null, bytes, "mcpServers가 객체가 아님");
            // 우리 항목까지 한 번 읽어 본다(이상한 모양이면 여기서 걸린다)
            if (obj["mcpServers"] is JsonObject servers) foreach (var kv in servers) _ = kv.Value?.GetValueKind();
            return new(path, ReadState.Ok, obj, bytes, null);
        }
        catch (JsonException e)
        {
            string what = e.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ? "같은 키가 두 번 있음" : "JSON 형식이 올바르지 않음";
            return new(path, ReadState.Invalid, null, bytes, $"{what}(줄 {e.LineNumber + 1})");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException)
        {
            return new(path, ReadState.Invalid, null, bytes, $"JSON을 읽을 수 없음({e.GetType().Name})");
        }
    }

    /// <summary>같은 실행 파일을 가리키는지(경로 대소문자 · 슬래시 무시)</summary>
    public static bool SameExe(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string p)
    {
        string s = p.Trim().Trim('"').Replace('/', '\\');
        try { return Path.GetFullPath(s); } catch (Exception) { return s; }
    }

    public sealed record WriteResult(bool Changed, string? Backup, string? Problem)
    {
        public bool Ok => Problem is null;
    }

    /// <summary>우리 항목을 넣는다(같은 내용이면 쓰지 않는다). 다른 위치의 sweeply 항목이 있으면 이 실행 파일로 바꾼다.</summary>
    public static WriteResult Register(string path, string exePath, Func<DateTimeOffset> now, bool createFolder)
    {
        var snap = Read(path);
        if (snap.State == ReadState.Invalid) return new(false, null, (snap.Problem ?? "설정 파일을 읽을 수 없음") + " — 손대지 않았어요");
        if (snap.State == ReadState.Ok && SameExe(snap.Command, exePath) && snap.Entry!["args"] is JsonArray { Count: 0 })
            return new(false, null, null);
        var root = snap.Root ?? new JsonObject();
        if (root["mcpServers"] is not JsonObject servers)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }
        // 다른 위치의 sweeply 항목이면 command · args만 바꾸고 사용자가 넣은 다른 키(env 등)는 둔다
        if (servers[ServerKey] is JsonObject existing)
        {
            existing["command"] = exePath;
            existing["args"] = new JsonArray();
        }
        else servers[ServerKey] = new JsonObject { ["command"] = exePath, ["args"] = new JsonArray() };
        string? folder = Path.GetDirectoryName(path);
        if (folder is null) return new(false, null, "설정 파일 위치가 올바르지 않음");
        if (!Directory.Exists(folder))
        {
            if (!createFolder) return new(false, null, "설정 폴더가 없음");
            try { Directory.CreateDirectory(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(false, null, $"설정 폴더를 만들 수 없음({e.GetType().Name})"); }
        }
        return Write(snap, root, now);
    }

    /// <summary>우리 항목만 뺀다(없으면 쓰지 않는다). 다른 서버 항목은 그대로다.</summary>
    public static WriteResult Unregister(string path, Func<DateTimeOffset> now)
    {
        var snap = Read(path);
        if (snap.State == ReadState.Missing) return new(false, null, null);
        if (snap.State == ReadState.Invalid) return new(false, null, (snap.Problem ?? "설정 파일을 읽을 수 없음") + " — 손대지 않았어요");
        if (snap.Servers is not { } servers || !servers.ContainsKey(ServerKey)) return new(false, null, null);
        servers.Remove(ServerKey);
        return Write(snap, snap.Root!, now);
    }

    private static WriteResult Write(Snapshot snap, JsonObject root, Func<DateTimeOffset> now)
    {
        bool bom = snap.Bytes is { Length: >= 3 } b && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        bool crlf = snap.Bytes is { } old && Encoding.UTF8.GetString(old).Contains("\r\n", StringComparison.Ordinal);
        byte[] data = Serialize(root, bom, crlf);
        if (snap.State == ReadState.Missing) return WriteNew(snap.Path, data);
        string backup;
        try
        {
            // 원본 백업(덮어쓰지 않는 복사). 바꾸기에 실패해도 남긴다.
            backup = BackupPath(snap.Path, now());
            File.Copy(snap.Path, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(false, null, $"원본을 백업할 수 없어 쓰지 않았어요({e.GetType().Name})");
        }
        // 임시 파일에 다 쓰고 한 번에 바꾼다(원자적). 그사이 바뀌었으면 쓰지 않는다.
        string? problem = AtomicConfigWrite.Write(snap.Path, data, snap.Bytes!);
        return problem is null ? new(true, backup, null) : new(false, backup, $"{problem} (백업: {backup})");
    }

    private static WriteResult WriteNew(string path, byte[] data)
    {
        string? problem = AtomicConfigWrite.Write(path, data, expected: null);
        return new(problem is null, null, problem);
    }

    /// <summary>같은 폴더의 백업 이름(이미 있으면 번호를 붙인다)</summary>
    internal static string BackupPath(string path, DateTimeOffset when)
    {
        string stem = $"{path}.sweeply-backup-{when:yyyyMMdd-HHmmss}";
        string candidate = stem;
        for (int i = 2; File.Exists(candidate); i++) candidate = $"{stem}-{i}";
        return candidate;
    }

    internal static byte[] Serialize(JsonObject root, bool bom, bool crlf)
    {
        using var ms = new MemoryStream();
        if (bom) ms.Write([0xEF, 0xBB, 0xBF]);
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions
               {
                   Indented = true, IndentSize = 2, NewLine = crlf ? "\r\n" : "\n",
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            root.WriteTo(w);
        }
        ms.Write(crlf ? "\r\n"u8 : "\n"u8);
        return ms.ToArray();
    }

    private static byte[] StripBom(byte[] b) => b is [0xEF, 0xBB, 0xBF, ..] ? b[3..] : b;
}
