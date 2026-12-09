using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Sweeply.Connect;
using Sweeply.Connect.Wpf;
using Sweeply.Core.Tests;

namespace Sweeply.Mcp.Tests;

/// <summary>
/// 리뷰(pr8-mcp-리뷰) 반영 회귀 시험: 중복 키로 서버 · 페이지가 죽지 않음, 설정 파일 원자적 쓰기, 확인 창의 파일 이름 전체 표시.
/// </summary>
public class RobustnessTests
{
    // ---- 중복 키: 그 요청만 오류, 서버는 계속 ----

    [Fact]
    public void DuplicateKeysAreRejectedPerMessageAndTheServerKeepsRunning()
    {
        using var h = new McpHarness();
        foreach (var line in new[]
                 {
                     """{"jsonrpc":"2.0","id":1,"id":2,"method":"ping"}""",
                     """{"jsonrpc":"2.0","id":4,"method":"ping","params":{"x":1,"x":2}}""",
                     """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_disk_status","arguments":{"a":1,"a":2}}}""",
                     """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"clean_junk","arguments":{"scan_id":"x","scan_id":"y","item_ids":["a"]}}}""",
                 })
        {
            var r = (JsonObject)JsonNode.Parse(h.Server.HandleLine(line)!)!;
            Assert.Equal(-32700, r["error"]!["code"]!.GetValue<int>());
        }
        Assert.True(h.Request("ping")["result"] is JsonObject);
        Assert.Empty(h.Confirmer.Requests);
    }

    /// <summary>실제 sweeply-mcp.exe에 중복 키 줄을 보내도 프로세스가 살아 있고 다음 요청에 답한다.</summary>
    [Fact]
    public void RealServerProcessSurvivesDuplicateKeys()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "sweeply-mcp.exe");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
        };
        using var p = Process.Start(psi)!;
        try
        {
            p.StandardInput.WriteLine("""{"jsonrpc":"2.0","id":1,"id":2,"method":"ping"}""");
            p.StandardInput.WriteLine("""{"jsonrpc":"2.0","id":3,"method":"initialize","params":{"protocolVersion":"2025-06-18","x":1,"x":1}}""");
            p.StandardInput.WriteLine("""{"jsonrpc":"2.0","id":4,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
            p.StandardInput.Flush();
            Assert.Contains("-32700", p.StandardOutput.ReadLine());
            Assert.Contains("-32700", p.StandardOutput.ReadLine());
            Assert.Contains("\"id\":4", p.StandardOutput.ReadLine());
            Assert.False(p.HasExited);
        }
        finally
        {
            p.StandardInput.Close();
            if (!p.WaitForExit(10_000)) p.Kill();
        }
    }

    // ---- 중복 키가 있는 AI 설정 파일: 그 앱만 "읽을 수 없음", 페이지는 계속 ----

    private sealed class Home : IDisposable
    {
        public TempArea Area { get; } = new();
        public ConnectPaths Paths { get; }
        public Home()
        {
            string profile = Area.Dir("Users", "u");
            Paths = new ConnectPaths(profile, Area.Dir("Users", "u", "AppData", "Roaming"), Area.Dir("Users", "u", "AppData", "Local"), []);
        }
        public string Classic => Path.Combine(Paths.RoamingAppData, "Claude", "claude_desktop_config.json");
        public string Cursor => Path.Combine(Paths.Profile, ".cursor", "mcp.json");
        public McpConnector Connector() => new(Paths, McpConnector.DefaultServerExe(Paths));
        public string Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
        public string[] Siblings(string path) => Directory.GetFiles(Path.GetDirectoryName(path)!);
        public void Dispose() => Area.Dispose();
    }

    [Theory]
    [InlineData("""{ "mcpServers": { "a": {} }, "mcpServers": {} }""")]
    [InlineData("""{ "mcpServers": { "a": { "command": "x", "command": "y" } } }""")]
    [InlineData("""{ "mcpServers": { "sweeply": {}, "sweeply": {} } }""")]
    public void DuplicateKeyConfigIsUnreadableNotACrash(string text)
    {
        using var h = new Home();
        h.Write(h.Classic, text);
        h.Write(h.Cursor, """{ "mcpServers": {} }""");
        byte[] before = File.ReadAllBytes(h.Classic);
        var c = h.Connector();
        var state = c.State(AiClient.ClaudeDesktop);
        Assert.Equal(ConnectionStatus.ConfigUnreadable, state.Status);
        Assert.Contains("같은 키", state.Problem);
        Assert.False(c.Connect(AiClient.ClaudeDesktop).Ok);
        Assert.False(c.Disconnect(AiClient.ClaudeDesktop).Ok);
        Assert.Equal(before, File.ReadAllBytes(h.Classic));
        // 다른 앱은 영향 없이 연결된다
        Assert.True(c.Connect(AiClient.Cursor).Ok);
        Assert.Equal(ConnectionStatus.Connected, c.State(AiClient.Cursor).Status);

        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var view = new AiConnectView(c) { CopyToClipboard = _ => throw new System.Runtime.InteropServices.COMException("CLIPBRD_E_CANT_OPEN") };
                Assert.Equal(ConnectionStatus.ConfigUnreadable, view.CurrentStates.Single(s => s.Client == AiClient.ClaudeDesktop).Status);
                Assert.False(view.Press(AiClient.ClaudeDesktop, connect: true).Ok);
                view.Refresh();
            }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    // ---- 원자적 쓰기 ----

    [Fact]
    public void FailedSwapLeavesTheOriginalIntactAndNoTempFile()
    {
        using var h = new Home();
        h.Write(h.Classic, """{ "mcpServers": { "other": { "command": "x" } } }""");
        byte[] before = File.ReadAllBytes(h.Classic);
        AtomicConfigWrite.BeforeSwap = path =>
        {
            // 바꾸기 직전, 다른 프로그램이 파일을 독점으로 쥐고 있다(ReplaceFile 실패를 흉내)
            _held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        };
        try
        {
            var r = h.Connector().Connect(AiClient.ClaudeDesktop);
            Assert.False(r.Ok, r.Message);
            Assert.Contains("백업", r.Message);
        }
        finally
        {
            AtomicConfigWrite.BeforeSwap = null;
            _held?.Dispose();
            _held = null;
        }
        Assert.Equal(before, File.ReadAllBytes(h.Classic));
        var files = h.Siblings(h.Classic).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(files, f => f!.Contains(AtomicConfigWrite.TempMarker));
        // 백업은 남는다(원본과 같은 내용)
        var backup = Assert.Single(files, f => f!.Contains(".sweeply-backup-"));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(h.Classic)!, backup!)));
    }

    [ThreadStatic] private static FileStream? _held;

    [Fact]
    public void ChangeMadeJustBeforeTheSwapIsNotOverwritten()
    {
        using var h = new Home();
        h.Write(h.Classic, "{}");
        AtomicConfigWrite.BeforeSwap = path => File.WriteAllText(path, """{ "changedByClaude": true }""");
        try { Assert.False(h.Connector().Connect(AiClient.ClaudeDesktop).Ok); }
        finally { AtomicConfigWrite.BeforeSwap = null; }
        Assert.Equal("""{ "changedByClaude": true }""", File.ReadAllText(h.Classic));
        Assert.DoesNotContain(h.Siblings(h.Classic), f => f.Contains(AtomicConfigWrite.TempMarker));
    }

    [Fact]
    public void SuccessfulWriteReplacesInOneStepAndKeepsTheBackup()
    {
        using var h = new Home();
        h.Write(h.Classic, """{ "mcpServers": { "other": { "command": "x" } } }""");
        string? seenDuringSwap = null;
        AtomicConfigWrite.BeforeSwap = path => seenDuringSwap = File.ReadAllText(path); // 바꾸기 직전 원본은 아직 그대로
        try { Assert.True(h.Connector().Connect(AiClient.ClaudeDesktop).Ok); }
        finally { AtomicConfigWrite.BeforeSwap = null; }
        Assert.Equal("""{ "mcpServers": { "other": { "command": "x" } } }""", seenDuringSwap);
        var json = JsonNode.Parse(File.ReadAllText(h.Classic))!;
        Assert.NotNull(json["mcpServers"]!["sweeply"]);
        Assert.Equal("x", json["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        var files = h.Siblings(h.Classic).Select(Path.GetFileName).ToList();
        Assert.Single(files, f => f!.Contains(".sweeply-backup-"));
        Assert.DoesNotContain(files, f => f!.Contains(AtomicConfigWrite.TempMarker));
    }

    [Fact]
    public void NewFileIsNotCreatedOverOneThatAppearedMeanwhile()
    {
        using var h = new Home();
        Directory.CreateDirectory(Path.Combine(h.Paths.Profile, ".cursor"));
        AtomicConfigWrite.BeforeSwap = path => File.WriteAllText(path, """{ "byCursor": 1 }""");
        try { Assert.False(h.Connector().Connect(AiClient.Cursor).Ok); }
        finally { AtomicConfigWrite.BeforeSwap = null; }
        Assert.Equal("""{ "byCursor": 1 }""", File.ReadAllText(h.Cursor));
        Assert.DoesNotContain(h.Siblings(h.Cursor), f => f.Contains(AtomicConfigWrite.TempMarker));
    }

    [Fact]
    public void ReplacingAnotherSweeplyEntryKeepsItsOtherKeys()
    {
        using var h = new Home();
        h.Write(h.Cursor, """{ "mcpServers": { "sweeply": { "command": "D:\\old\\sweeply-mcp.exe", "args": ["--x"], "env": { "K": "v" } } } }""");
        Assert.True(h.Connector().Connect(AiClient.Cursor).Ok);
        var e = JsonNode.Parse(File.ReadAllText(h.Cursor))!["mcpServers"]!["sweeply"]!;
        Assert.Equal(McpConnector.DefaultServerExe(h.Paths), e["command"]!.GetValue<string>());
        Assert.Empty(e["args"]!.AsArray());
        Assert.Equal("v", e["env"]!["K"]!.GetValue<string>());
    }

    // ---- 확인 창의 파일 경로: 이름은 자르지 않는다 ----

    [Fact]
    public void ConfirmationPathLinesKeepTheWholeFileName()
    {
        string name = "final-cut-2024 아주 긴 영상 파일 이름 (마스터 원본 무압축).mp4";
        string path = @"%USERPROFILE%\Documents\Projects\Client A\2024\Season 2\Episode 07\Exports\Masters\" + name;
        string line = ConfirmationRequest.PathLine(path);
        Assert.EndsWith(@"\" + name, line);
        Assert.StartsWith(@"%USERPROFILE%\…\", line);
        Assert.Equal(@"%USERPROFILE%\Downloads\a.mp4", ConfirmationRequest.PathLine(@"%USERPROFILE%\Downloads\a.mp4"));
        string longName = new string('가', 150) + ".iso";
        Assert.EndsWith(longName, ConfirmationRequest.PathLine(@"%USERPROFILE%\Downloads\" + longName));
        Assert.Equal(@"C:\x\evil.mp4", ConfirmationRequest.PathLine("C:\\x\\evil\u202E.mp4"));
    }

    [Fact]
    public void LargeFileDialogShowsTheFullFileName()
    {
        using var h = new McpHarness();
        string name = "아주 긴 이름의 영상 파일 — 마지막 편집본 최종의 최종 v12 (진짜 최종).mp4";
        h.Fp.Write(h.Fp.P(@"Videos\프로젝트\2024 겨울 촬영\원본 소스 모음\카메라 A\내보내기\" + name), new string('v', 1_500_000));
        var scan = McpHarness.S(h.Call("find_large_files", new JsonObject { ["min_size_mb"] = 1 }));
        var args = new JsonObject { ["scan_id"] = scan["scan_id"]!.GetValue<string>(), ["file_ids"] = McpHarness.Ids(scan["files"]![0]!["id"]!.GetValue<string>()) };
        args["confirm_token"] = McpHarness.S(h.Call("move_files_to_trash", args.DeepClone().AsObject()))["confirm_token"]!.GetValue<string>();
        h.Call("move_files_to_trash", args);
        var request = Assert.Single(h.Confirmer.Requests);
        Assert.EndsWith(name, Assert.Single(request.Lines).Name);
        Assert.Contains(name, request.Body);
    }
}
