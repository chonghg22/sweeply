using System.Text;
using System.Text.Json.Nodes;
using Sweeply.Connect;
using Sweeply.Connect.Wpf;
using Sweeply.Core.Tests;

namespace Sweeply.Mcp.Tests;

/// <summary>AI 연결: 설정 파일에 우리 항목만 넣고 빼는지, 백업 · 다른 서버 보존 · 깨진 파일 보호. 모두 임시 폴더의 가짜 사용자 폴더에서.</summary>
public class ConnectTests
{
    private sealed class Home : IDisposable
    {
        public TempArea Area { get; } = new();
        public ConnectPaths Paths { get; }
        public string Exe { get; }
        public DateTimeOffset Clock = new(2026, 12, 4, 9, 30, 0, TimeSpan.FromHours(9));

        public Home()
        {
            string profile = Area.Dir("Users", "홍 길동");
            Paths = new ConnectPaths(profile, Area.Dir("Users", "홍 길동", "AppData", "Roaming"), Area.Dir("Users", "홍 길동", "AppData", "Local"), []);
            Exe = McpConnector.DefaultServerExe(Paths);
        }

        public McpConnector Connector() => new(Paths, Exe, () => Clock);
        public string Classic => Path.Combine(Paths.RoamingAppData, "Claude", "claude_desktop_config.json");
        public string Store => Path.Combine(Paths.LocalAppData, "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude", "claude_desktop_config.json");
        public string Cursor => Path.Combine(Paths.Profile, ".cursor", "mcp.json");

        public string Write(string path, string text, bool bom = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [.. (bom ? new byte[] { 0xEF, 0xBB, 0xBF } : []), .. Encoding.UTF8.GetBytes(text)]);
            return path;
        }

        public string[] Backups(string path) => Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".sweeply-backup-*");
        public void Dispose() => Area.Dispose();
    }

    private const string OtherServers = """
        {
          "globalShortcut": "Ctrl+Space",
          "mcpServers": {
            "filesystem": { "command": "npx", "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\Users\\홍 길동\\문서"] },
            "zzz": { "command": "node", "args": [], "env": { "KEY": "값" } }
          },
          "preferences": { "theme": "dark" }
        }
        """;

    private static JsonObject Json(string path) => (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;

    [Fact]
    public void RegisterKeepsEverythingElseAndBacksUpTheOriginal()
    {
        using var h = new Home();
        h.Write(h.Classic, OtherServers);
        byte[] original = File.ReadAllBytes(h.Classic);
        var c = h.Connector();
        Assert.Equal(ConnectionStatus.NotConnected, c.State(AiClient.ClaudeDesktop).Status);

        var r = c.Connect(AiClient.ClaudeDesktop);
        Assert.True(r.Ok, r.Message);
        Assert.Equal([h.Classic], r.ChangedFiles);
        var backup = Assert.Single(h.Backups(h.Classic));
        Assert.Equal(original, File.ReadAllBytes(backup));
        Assert.EndsWith(".sweeply-backup-20261204-093000", backup);

        var json = Json(h.Classic);
        Assert.Equal(["globalShortcut", "mcpServers", "preferences"], json.Select(kv => kv.Key));
        var servers = json["mcpServers"]!.AsObject();
        Assert.Equal(["filesystem", "zzz", "sweeply"], servers.Select(kv => kv.Key));
        Assert.Equal(h.Exe, servers["sweeply"]!["command"]!.GetValue<string>());
        Assert.Empty(servers["sweeply"]!["args"]!.AsArray());
        Assert.Equal(JsonNode.Parse(OtherServers)!["mcpServers"]!["filesystem"]!.ToJsonString(), servers["filesystem"]!.ToJsonString());
        Assert.Equal("값", servers["zzz"]!["env"]!["KEY"]!.GetValue<string>());
        Assert.Contains("홍 길동", File.ReadAllText(h.Classic)); // 한글을 \uXXXX로 바꾸지 않는다
        Assert.Equal(ConnectionStatus.Connected, c.State(AiClient.ClaudeDesktop).Status);

        // 두 번 눌러도 다시 쓰지 않는다(백업도 늘지 않는다)
        var again = c.Connect(AiClient.ClaudeDesktop);
        Assert.True(again.Ok);
        Assert.Empty(again.ChangedFiles);
        Assert.Single(h.Backups(h.Classic));

        // 해제는 우리 항목만 뺀다
        h.Clock = h.Clock.AddMinutes(1);
        var off = c.Disconnect(AiClient.ClaudeDesktop);
        Assert.True(off.Ok, off.Message);
        Assert.Equal(2, h.Backups(h.Classic).Length);
        var after = Json(h.Classic);
        Assert.Equal(["filesystem", "zzz"], after["mcpServers"]!.AsObject().Select(kv => kv.Key));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(OtherServers), after));
        Assert.Equal(ConnectionStatus.NotConnected, c.State(AiClient.ClaudeDesktop).Status);
    }

    [Theory]
    [InlineData("{ \"mcpServers\": { } // 주석\n}")]
    [InlineData("{ \"mcpServers\": { \"a\": {}, }, }")]
    [InlineData("{ \"mcpServers\": [] }")]
    [InlineData("[1, 2]")]
    [InlineData("{ \"mcpServers\": ")]
    public void BrokenConfigIsNeverTouched(string text)
    {
        using var h = new Home();
        h.Write(h.Classic, text);
        byte[] before = File.ReadAllBytes(h.Classic);
        var c = h.Connector();
        Assert.Equal(ConnectionStatus.ConfigUnreadable, c.State(AiClient.ClaudeDesktop).Status);
        Assert.False(c.Connect(AiClient.ClaudeDesktop).Ok);
        Assert.False(c.Disconnect(AiClient.ClaudeDesktop).Ok);
        Assert.Equal(before, File.ReadAllBytes(h.Classic));
        Assert.Empty(h.Backups(h.Classic));
    }

    [Fact]
    public void StoreAppVirtualizedConfigIsWrittenTooAndABrokenOneBlocksBoth()
    {
        using var h = new Home();
        h.Write(h.Classic, "{}");
        h.Write(h.Store, "{\r\n  \"mcpServers\": {\r\n    \"other\": { \"command\": \"x\" }\r\n  }\r\n}\r\n", bom: true);
        var c = h.Connector();
        Assert.Equal([h.Classic, h.Store], c.ClaudeDesktopConfigFiles());
        var r = c.Connect(AiClient.ClaudeDesktop);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(2, r.ChangedFiles.Count);
        byte[] store = File.ReadAllBytes(h.Store);
        Assert.True(store is [0xEF, 0xBB, 0xBF, ..], "BOM 유지");
        string text = Encoding.UTF8.GetString(store[3..]);
        Assert.Contains("\r\n", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
        Assert.Equal(h.Exe, Json(h.Store)["mcpServers"]!["sweeply"]!["command"]!.GetValue<string>());
        Assert.Equal("x", Json(h.Store)["mcpServers"]!["other"]!["command"]!.GetValue<string>());

        // 한쪽이 깨지면 아무 쪽도 고치지 않는다
        h.Write(h.Store, "{ broken");
        byte[] classic = File.ReadAllBytes(h.Classic);
        Assert.False(c.Disconnect(AiClient.ClaudeDesktop).Ok);
        Assert.Equal(classic, File.ReadAllBytes(h.Classic));
    }

    [Fact]
    public void StoreOnlyInstallWritesOnlyTheVirtualizedConfig()
    {
        using var h = new Home();
        Directory.CreateDirectory(Path.GetDirectoryName(h.Store)!);
        var c = h.Connector();
        Assert.True(c.ClaudeDesktopInstalled);
        Assert.Equal([h.Store], c.ClaudeDesktopConfigFiles());
        Assert.True(c.Connect(AiClient.ClaudeDesktop).Ok);
        Assert.True(File.Exists(h.Store));
        Assert.False(File.Exists(h.Classic));
    }

    [Fact]
    public void StorePackageWithoutVirtualCopyUsesTheRealAppData()
    {
        using var h = new Home();
        Directory.CreateDirectory(Path.Combine(h.Paths.LocalAppData, "Packages", "Claude_pzs8sxrjxfjjc", "LocalState"));
        var c = h.Connector();
        Assert.Equal([h.Classic], c.ClaudeDesktopConfigFiles());
        Assert.True(c.Connect(AiClient.ClaudeDesktop).Ok);
        Assert.True(File.Exists(h.Classic));
    }

    [Fact]
    public void NotInstalledAppsAreNotTouched()
    {
        using var h = new Home();
        var c = h.Connector();
        Assert.All(c.States(), s => Assert.Equal(ConnectionStatus.NotInstalled, s.Status));
        Assert.False(c.Connect(AiClient.Cursor).Ok);
        Assert.False(c.Connect(AiClient.ClaudeDesktop).Ok);
        Assert.False(File.Exists(h.Cursor));
        Assert.False(File.Exists(h.Classic));
    }

    [Fact]
    public void CursorAndAnotherSweeplyLocation()
    {
        using var h = new Home();
        h.Write(h.Cursor, "{ \"mcpServers\": { \"sweeply\": { \"command\": \"D:\\\\old\\\\sweeply-mcp.exe\", \"args\": [] }, \"x\": {} } }");
        var c = h.Connector();
        Assert.Equal(ConnectionStatus.ConnectedElsewhere, c.State(AiClient.Cursor).Status);
        Assert.True(c.Connect(AiClient.Cursor).Ok);
        Assert.Equal(h.Exe, Json(h.Cursor)["mcpServers"]!["sweeply"]!["command"]!.GetValue<string>());
        Assert.True(Json(h.Cursor)["mcpServers"]!.AsObject().ContainsKey("x"));
        Assert.Equal(ConnectionStatus.Connected, c.State(AiClient.Cursor).Status);
    }

    [Fact]
    public void ClaudeCodeIsReadOnlyAndGuidedByCommand()
    {
        using var h = new Home();
        string config = h.Write(Path.Combine(h.Paths.Profile, ".claude.json"), "{ \"numStartups\": 3, \"mcpServers\": {} }");
        byte[] before = File.ReadAllBytes(config);
        var c = h.Connector();
        Assert.Equal(ConnectionStatus.NotConnected, c.State(AiClient.ClaudeCode).Status);
        Assert.Equal($"claude mcp add --scope user sweeply -- \"{h.Exe}\"", c.ClaudeCodeAddCommand);
        Assert.Equal("claude mcp remove --scope user sweeply", c.ClaudeCodeRemoveCommand);
        var r = c.Connect(AiClient.ClaudeCode);
        Assert.False(r.Ok);
        Assert.Contains("claude mcp add", r.Message);
        Assert.Equal(before, File.ReadAllBytes(config)); // 직접 쓰지 않는다

        // claude mcp add가 쓴 모양(user 범위)을 읽는다
        h.Write(config, $"{{ \"mcpServers\": {{ \"sweeply\": {{ \"type\": \"stdio\", \"command\": {JsonValue.Create(h.Exe).ToJsonString()}, \"args\": [], \"env\": {{}} }} }} }}");
        Assert.Equal(ConnectionStatus.Connected, c.State(AiClient.ClaudeCode).Status);
    }

    [Fact]
    public void ConfigChangedByTheAppMeanwhileIsNotOverwritten()
    {
        using var h = new Home();
        h.Write(h.Classic, "{}");
        var snap = McpConfigFile.Read(h.Classic);
        h.Write(h.Classic, "{ \"changed\": true }");
        // 처음 읽은 내용(snap)과 지금 파일이 다르다: 쓰기 직전 확인에서 멈춘다
        var parsed = McpConfigFile.Parse(h.Classic, snap.Bytes!);
        Assert.NotEqual(snap.Bytes, File.ReadAllBytes(h.Classic));
        Assert.Equal(McpConfigFile.ReadState.Ok, parsed.State);
        // 실제 등록은 새로 읽고 쓰므로 바뀐 내용을 보존한다
        Assert.True(McpConfigFile.Register(h.Classic, h.Exe, () => h.Clock, false).Ok);
        Assert.True(Json(h.Classic)["changed"]!.GetValue<bool>());
    }

    // ---- 페이지(WPF) ----

    private static void OnSta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void PageConnectsDisconnectsAndCopiesTheClaudeCodeCommand()
    {
        using var h = new Home();
        h.Write(h.Classic, OtherServers);
        h.Write(Path.Combine(h.Paths.Profile, ".claude.json"), "{}");
        OnSta(() =>
        {
            string? copied = null;
            var view = new AiConnectView(h.Connector()) { CopyToClipboard = s => copied = s };
            Assert.Equal(3, view.CurrentStates.Count);
            Assert.Equal(ConnectionStatus.NotInstalled, view.CurrentStates.Single(s => s.Client == AiClient.Cursor).Status);

            var buttons = Buttons(view);
            var connect = buttons.Where(b => Label(b) == "연결").ToList();
            Assert.Equal(2, connect.Count); // Claude Desktop(켜짐) · Cursor(꺼짐)
            Assert.Single(connect, b => !b.IsEnabled);
            connect.Single(b => b.IsEnabled).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(h.Exe, Json(h.Classic)["mcpServers"]!["sweeply"]!["command"]!.GetValue<string>());
            Assert.Contains("다시 켜야", view.MessageFor(AiClient.ClaudeDesktop));

            Buttons(view).Single(b => Label(b) == "복사").RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(h.Connector().ClaudeCodeAddCommand, copied);

            Buttons(view).Single(b => Label(b) == "연결 해제").RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.False(Json(h.Classic)["mcpServers"]!.AsObject().ContainsKey("sweeply"));
        });
    }

    private static List<System.Windows.Controls.Button> Buttons(System.Windows.DependencyObject root)
    {
        var list = new List<System.Windows.Controls.Button>();
        void Walk(object node)
        {
            if (node is System.Windows.Controls.Button b) list.Add(b);
            if (node is System.Windows.DependencyObject d)
                foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        Walk(root);
        return list;
    }

    private static string Label(System.Windows.Controls.Button b) => b.Content switch
    {
        string s => s,
        System.Windows.Controls.StackPanel p => string.Concat(p.Children.OfType<System.Windows.Controls.TextBlock>().Skip(1).Select(t => t.Text)),
        _ => "",
    };
}
