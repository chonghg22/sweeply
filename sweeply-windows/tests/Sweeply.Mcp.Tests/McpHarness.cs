using System.Text.Json.Nodes;
using Sweeply.Core;
using Sweeply.Core.Tests;

namespace Sweeply.Mcp.Tests;

/// <summary>시험용 확인자: 정해 둔 답을 하고 받은 요청을 적어 둔다. 실행 파일(Sweeply.Mcp)에는 이런 확인자가 없다.</summary>
internal sealed class FakeConfirmer(ConfirmationOutcome outcome, string? reason = null) : IConfirmer
{
    public ConfirmationOutcome Outcome { get; set; } = outcome;
    public List<ConfirmationRequest> Requests { get; } = [];
    public Action? During { get; set; }

    public ConfirmationResult Confirm(ConfirmationRequest request)
    {
        Requests.Add(request);
        During?.Invoke();
        return new(Outcome, reason);
    }
}

/// <summary>가짜 프로필 위의 MCP 서버(가짜 휴지통 · 가짜 확인자 · 바꿀 수 있는 시계).</summary>
internal sealed class McpHarness : IDisposable
{
    public FakeProfile Fp { get; } = new();
    public FakeConfirmer Confirmer { get; }
    public FakeTrasher Trasher { get; }
    public McpServer Server { get; }
    public DateTimeOffset Clock { get; set; } = DateTimeOffset.Now;
    private int _nextId = 1;

    public McpHarness(ConfirmationOutcome outcome = ConfirmationOutcome.Approved, Func<AppInventoryResult>? apps = null)
    {
        Confirmer = new FakeConfirmer(outcome);
        Trasher = new FakeTrasher(Fp.Area.Dir("fake-recycle-bin"));
        var env = new McpEnvironment
        {
            Locations = Fp.Locations,
            Cleaner = new Cleaner(Fp.Locations, Trasher),
            Confirmer = Confirmer,
            Now = () => Clock,
            Apps = apps ?? (() => new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = [] }),
        };
        Server = new McpServer(env);
        Request("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["clientInfo"] = new JsonObject { ["name"] = "시험 클라이언트" } });
    }

    public JsonObject Request(string method, JsonObject? parameters = null)
    {
        var msg = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = _nextId++, ["method"] = method };
        if (parameters is not null) msg["params"] = parameters;
        string? line = Server.HandleLine(msg.ToJsonString());
        return (JsonObject)JsonNode.Parse(line!)!;
    }

    /// <summary>도구를 불러 결과(result)를 돌려준다.</summary>
    public JsonObject Call(string tool, JsonObject? args = null)
    {
        var r = Request("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() });
        return (JsonObject)r["result"]!;
    }

    public static bool IsError(JsonObject result) => result["isError"]?.GetValue<bool>() == true;
    public static string Text(JsonObject result) => result["content"]![0]!["text"]!.GetValue<string>();
    public static JsonObject S(JsonObject result) => (JsonObject)result["structuredContent"]!;

    // ---- 가짜 정크 ----

    /// <summary>안전(크래시 덤프) · 주의(npm) 정크와 바깥 표식 파일을 만든다.</summary>
    public (string SafeFile, string CautionFile, string Outside) MakeJunk()
    {
        string dump = Fp.Write(Fp.Local(@"CrashDumps\app.dmp"), new string('d', 5000));
        string npm = Fp.Write(Fp.Local(@"npm-cache\_cacache\index-v5\aa"), new string('n', 7000));
        string outside = Fp.Write(Path.Combine(Fp.Outside, "keep.txt"), "keep");
        Fp.Write(Fp.P(@"Documents\보고서.docx"), "doc");
        return (dump, npm, outside);
    }

    public JsonObject ScanJunk() => S(Call("scan_junk", new JsonObject { ["limit"] = 1000 }));

    public static JsonArray Ids(params string[] ids) => new(ids.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());

    public static string IdOf(JsonObject scan, string category) =>
        scan["items"]!.AsArray().First(i => i!["category"]!.GetValue<string>() == category)!["id"]!.GetValue<string>();

    public void Dispose() => Fp.Dispose();
}
