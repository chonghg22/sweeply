using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sweeply.Core;

namespace Sweeply.Mcp.Tests;

/// <summary>
/// <c>shared/contract/*.json</c>(맥 · Windows가 같이 지키는 약속)과 C# 정의가 같은지 본다(맥 <c>ContractTests</c>의 Windows판).
/// 어긋나면 한쪽만 바뀐 것이다. 일부러 바꿨다면 JSON과 C#을 같이 고친다(실패 메시지에 C# 쪽 값이 나온다).
/// </summary>
public class McpContractTests
{
    internal static string ContractDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "shared", "contract"))) dir = dir.Parent;
        return dir is null ? throw new InvalidOperationException("shared/contract를 찾지 못함") : Path.Combine(dir.FullName, "shared", "contract");
    }

    internal static JsonNode Load(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(ContractDir(), name)))!;

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>숫자 표현(1 · 1.0)과 키 순서를 맞춰 비교한다.</summary>
    private static bool Same(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(JsonNode.Parse(a?.ToJsonString() ?? "null"), JsonNode.Parse(b?.ToJsonString() ?? "null"));

    private static string[] Strings(JsonNode? n) => n?.AsArray().Select(x => x!.GetValue<string>()).ToArray() ?? [];

    private static List<JsonObject> WindowsCategories() => Load("junk-categories.json")["categories"]!.AsArray()
        .Select(c => c!.AsObject()).Where(c => Strings(c["platforms"]).Contains("windows")).ToList();

    [Fact]
    public void ToolDefinitionsMatchTheSharedContract()
    {
        var mcp = Load("mcp.json");
        var windows = Load("platforms/windows.json");
        var shared = mcp["tools"]!.AsArray();
        var actual = ToolDefinitions.All();
        Assert.Equal(shared.Select(t => t!["name"]!.GetValue<string>()), actual.Select(t => t!["name"]!.GetValue<string>()));

        var categoryIds = WindowsCategories().Select(c => c["id"]!.GetValue<string>()).ToArray();
        for (int i = 0; i < shared.Count; i++)
        {
            var expected = shared[i]!.DeepClone().AsObject();
            string name = expected["name"]!.GetValue<string>();
            // 공통 부분 + Windows 글(description) + Windows 분류 목록(scan_junk의 category enum)
            expected["description"] = windows["toolDescriptions"]![name]?.DeepClone() ?? throw new Xunit.Sdk.XunitException($"{name} 설명이 windows.json에 없음");
            if (name == "scan_junk")
            {
                var category = expected["inputSchema"]!["properties"]!["category"]!.AsObject();
                Assert.False(category.ContainsKey("enum"), "category 목록은 junk-categories.json에서 온다");
                category["enum"] = new JsonArray(categoryIds.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
            }
            Assert.True(Same(actual[i], expected), $"{name}이 약속과 다릅니다. C# 쪽:\n{actual[i]!.ToJsonString(Pretty)}");
        }
        Assert.Equal(ToolDefinitions.AllNames.Order(), windows["toolDescriptions"]!.AsObject().Select(kv => kv.Key).Order());
        Assert.Equal(ToolDefinitions.ReadOnlyNames, Strings(mcp["toolGroups"]!["readOnly"]));
        Assert.Equal(ToolDefinitions.RemovalNames, Strings(mcp["toolGroups"]!["removal"]));
        // 맥 · Windows 설명은 같은 도구 이름을 다룬다
        Assert.Equal(Load("platforms/macos.json")["toolDescriptions"]!.AsObject().Select(kv => kv.Key).Order(),
            windows["toolDescriptions"]!.AsObject().Select(kv => kv.Key).Order());
    }

    [Fact]
    public void ServerOutputMatchesTheSharedContract()
    {
        var mcp = Load("mcp.json");
        var windows = Load("platforms/windows.json");
        Assert.Equal(ToolDefinitions.Instructions, windows["instructions"]!.GetValue<string>());

        using var h = new McpHarness();
        var init = h.Request("initialize", new JsonObject { ["protocolVersion"] = "2025-11-25" })["result"]!;
        Assert.Equal(windows["instructions"]!.GetValue<string>(), init["instructions"]!.GetValue<string>());
        Assert.Equal(mcp["server"]!["name"]!.GetValue<string>(), init["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Equal(mcp["server"]!["title"]!.GetValue<string>(), init["serverInfo"]!["title"]!.GetValue<string>());
        Assert.True(Same(h.Request("tools/list")["result"]!["tools"], ToolDefinitions.All()));

        Assert.Equal(Strings(mcp["protocolVersions"]!["modern"]), McpServer.ModernVersions);
        Assert.Equal(Strings(mcp["protocolVersions"]!["legacy"]), McpServer.LegacyVersions);

        var limits = mcp["limits"]!;
        Assert.Equal(limits["scanLifetimeSeconds"]!.GetValue<int>(), (int)McpEnvironment.DefaultScanLifetime.TotalSeconds);
        Assert.Equal(limits["tokenLifetimeSeconds"]!.GetValue<int>(), (int)McpEnvironment.DefaultTokenLifetime.TotalSeconds);
        Assert.Equal(limits["confirmationTimeoutSeconds"]!.GetValue<int>(), (int)McpEnvironment.DefaultConfirmationTimeout.TotalSeconds);
        Assert.Equal(limits["cancelCooldownSeconds"]!.GetValue<int>(), (int)McpEnvironment.DefaultCancelCooldown.TotalSeconds);
        // 실제 환경도 같은 한도를 쓴다
        var real = McpEnvironment.Real();
        Assert.Equal(McpEnvironment.DefaultConfirmationTimeout, real.ConfirmationTimeout);
        Assert.Equal(McpEnvironment.DefaultTokenLifetime, real.TokenLifetime);
    }

    [Fact]
    public void JunkCategoriesMatchTheSharedContract()
    {
        var all = Load("junk-categories.json")["categories"]!.AsArray();
        var ids = all.Select(c => c!["id"]!.GetValue<string>()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        var shared = WindowsCategories();
        Assert.Equal(Enum.GetNames<JunkCategory>(), shared.Select(c => c["id"]!.GetValue<string>()));
        foreach (var c in Enum.GetValues<JunkCategory>())
        {
            var entry = shared.Single(e => e["id"]!.GetValue<string>() == c.ToString());
            Assert.Equal(entry["title"]!.GetValue<string>(), c.Title());
            Assert.Equal(entry["description"]!.GetValue<string>(), c.Summary());
        }
    }

    [Fact]
    public void SafetyGradesMatchTheSharedContract()
    {
        var grades = Load("safety-grades.json")["grades"]!.AsArray();
        Safety[] all = [Safety.safe, Safety.caution, Safety.infoOnly];
        Assert.Equal(grades.Select(g => g!["id"]!.GetValue<string>()), all.Select(ToolKit.Grade));
        foreach (var s in all)
        {
            var entry = grades.Single(g => g!["id"]!.GetValue<string>() == ToolKit.Grade(s))!;
            Assert.Equal(entry["title"]!.GetValue<string>(), s.Title());
            var item = new JunkItem { Id = "x", Category = JunkCategory.crashDumps, Name = "x", DisplayPath = "x", Safety = s, Targets = [@"C:\x"], Root = @"C:\" };
            Assert.Equal(entry["selectedByDefault"]!.GetValue<bool>(), item.IsSelectedByDefault);
            Assert.Equal(entry["removable"]!.GetValue<bool>(), item.IsRemovable);
            Assert.Equal(ToolKit.Grade(s), ToolKit.JunkGrade(item));
            Assert.Equal("info_only", ToolKit.JunkGrade(item with { Targets = [] }));
        }
    }

    /// <summary>MCP 결과(scan_junk · clean_junk)가 등급 · 분류 약속대로 나오는지(맥 시험과 같은 시나리오).</summary>
    [Fact]
    public void ScanResultGradeRulesMatchTheSharedContract()
    {
        var grades = Load("safety-grades.json")["grades"]!.AsArray();
        var categories = WindowsCategories();
        using var h = new McpHarness();
        h.MakeJunk();
        h.Fp.Write(h.Fp.Local(@"pnpm\store\v3\files\00\abc"), new string('p', 3000)); // 안내만
        var scan = h.ScanJunk();
        var seen = new HashSet<string>();
        foreach (var item in scan["items"]!.AsArray().Select(i => i!.AsObject()))
        {
            string gradeId = item["grade"]!.GetValue<string>();
            var grade = grades.Single(g => g!["id"]!.GetValue<string>() == gradeId)!;
            string name = item["name"]!.GetValue<string>();
            Assert.True(item["selected_by_default"]!.GetValue<bool>() == grade["selectedByDefault"]!.GetValue<bool>(), name);
            Assert.True(item["removable"]!.GetValue<bool>() == grade["removable"]!.GetValue<bool>(), name);
            var category = categories.Single(c => c["id"]!.GetValue<string>() == item["category"]!.GetValue<string>());
            Assert.Equal(category["title"]!.GetValue<string>(), item["category_title"]!.GetValue<string>());
            if (!seen.Add(gradeId)) continue;
            // allow_caution 없이 미리보기를 청하면 주의 등급만 거절된다(안내만은 따로 거절). 미리보기는 아무것도 지우지 않는다.
            var result = h.Call("clean_junk", new JsonObject { ["scan_id"] = scan["scan_id"]!.GetValue<string>(), ["item_ids"] = McpHarness.Ids(item["id"]!.GetValue<string>()) });
            bool refusedForCaution = McpHarness.IsError(result) && McpHarness.Text(result).Contains("allow_caution: true");
            Assert.True(refusedForCaution == grade["requiresAllowCaution"]!.GetValue<bool>(), $"{name}: {result.ToJsonString()}");
        }
        Assert.Equal(["caution", "info_only", "safe"], seen.Order());
        Assert.Empty(h.Confirmer.Requests);
    }

    /// <summary>
    /// windows.json을 C# 정의로 다시 쓴다(일부러 바꿀 때만): <c>SWEEPLY_WRITE_CONTRACT=1 dotnet test --filter WriteWindowsContract</c>.
    /// 평소에는 아무것도 하지 않는다.
    /// </summary>
    [Fact]
    public void WriteWindowsContract()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_WRITE_CONTRACT") != "1") return;
        var o = new JsonObject
        {
            ["$comment"] = "Windows MCP 서버(sweeply-mcp.exe)의 플랫폼별 글. instructions는 initialize · server/discover 결과, toolDescriptions는 tools/list의 description. C# 정의(sweeply-windows/src/Sweeply.Mcp/ToolDefinitions.cs)와 같아야 한다(McpContractTests).",
            ["instructions"] = ToolDefinitions.Instructions,
            ["toolDescriptions"] = new JsonObject(ToolDefinitions.AllNames.Select(n => KeyValuePair.Create(n, (JsonNode?)JsonValue.Create(ToolDefinitions.Descriptions[n])))),
        };
        File.WriteAllText(Path.Combine(ContractDir(), "platforms", "windows.json"), o.ToJsonString(Pretty).Replace("\r\n", "\n") + "\n");
    }
}
