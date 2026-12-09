using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sweeply.Connect;

public enum AiClient { ClaudeDesktop, ClaudeCode, Cursor }

public enum ConnectionStatus
{
    /// <summary>이 sweeply-mcp가 등록돼 있다</summary>
    Connected,
    /// <summary>sweeply 항목이 있지만 다른 위치의 실행 파일을 가리킨다</summary>
    ConnectedElsewhere,
    NotConnected,
    /// <summary>앱을 찾지 못했다</summary>
    NotInstalled,
    /// <summary>설정 파일이 깨져 있어 손대지 않는다</summary>
    ConfigUnreadable,
}

/// <summary>사용자 폴더(실제 또는 시험용 가짜)</summary>
public sealed record ConnectPaths(string Profile, string RoamingAppData, string LocalAppData, IReadOnlyList<string> PathDirectories)
{
    public static ConnectPaths Current => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>표시용: 프로필 · AppData 아래면 환경변수 이름으로 줄인다</summary>
    public string Display(string path)
    {
        foreach (var (root, name) in new[] { (RoamingAppData, "%APPDATA%"), (LocalAppData, "%LOCALAPPDATA%"), (Profile, "%USERPROFILE%") })
        {
            string r = root.TrimEnd('\\');
            if (path.Equals(r, StringComparison.OrdinalIgnoreCase)) return name;
            if (path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)) return name + path[r.Length..];
        }
        return path;
    }
}

/// <summary>앱 하나의 연결 상태(화면 5-ai-connect의 카드 하나)</summary>
public sealed record ClientState
{
    public required AiClient Client { get; init; }
    public required string Name { get; init; }
    public required ConnectionStatus Status { get; init; }
    /// <summary>설정 파일(실제 경로)</summary>
    public IReadOnlyList<string> ConfigFiles { get; init; } = [];
    /// <summary>한 줄 설명(표시 경로 포함)</summary>
    public required string Detail { get; init; }
    /// <summary>문제가 있으면 그 내용(깨진 설정 등)</summary>
    public string? Problem { get; init; }
    /// <summary>앱 안의 '연결' 단추로 바로 등록할 수 있는지(설정 파일 방식). Claude Code는 명령을 안내한다.</summary>
    public bool CanConnectInApp { get; init; }
}

public sealed record ConnectResult(bool Ok, string Message, IReadOnlyList<string> ChangedFiles, IReadOnlyList<string> Backups);

/// <summary>
/// AI 앱에 sweeply-mcp를 등록 · 해제한다.
/// <list type="bullet">
/// <item>Claude Desktop — 일반 설치판 <c>%APPDATA%\Claude\claude_desktop_config.json</c>, 스토어(MSIX)판이 가상화한
/// <c>%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\claude_desktop_config.json</c>. 있는 곳 모두에 같이 쓴다
/// (스토어판은 가상 사본이 있으면 그것을, 없으면 실제 %APPDATA%를 읽는다).</item>
/// <item>Cursor — <c>%USERPROFILE%\.cursor\mcp.json</c>.</item>
/// <item>Claude Code — 설정(<c>%USERPROFILE%\.claude.json</c>)은 Claude Code가 계속 고쳐 쓰는 큰 파일이라 직접 쓰지 않는다.
/// 상태는 읽기만 하고, 등록 · 해제는 <c>claude mcp add/remove --scope user</c> 명령을 안내한다.</item>
/// </list>
/// </summary>
public sealed class McpConnector(ConnectPaths paths, string serverExePath, Func<DateTimeOffset>? now = null)
{
    public ConnectPaths Paths { get; } = paths;
    public string ServerExePath { get; } = serverExePath;
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);

    /// <summary>설치 위치(관리자 권한 없이 설치): <c>%LOCALAPPDATA%\Programs\Sweeply\sweeply-mcp.exe</c></summary>
    public static string DefaultServerExe(ConnectPaths p) => Path.Combine(p.LocalAppData, "Programs", "Sweeply", "sweeply-mcp.exe");

    public const string ClaudeStorePackagePrefix = "Claude_";

    // ---- 위치 ----

    public string ClaudeDesktopClassicFolder => Path.Combine(Paths.RoamingAppData, "Claude");
    public string ClaudeDesktopClassicConfig => Path.Combine(ClaudeDesktopClassicFolder, "claude_desktop_config.json");

    /// <summary>스토어판 Claude 패키지 폴더들(<c>%LOCALAPPDATA%\Packages\Claude_*</c>)</summary>
    public IReadOnlyList<string> ClaudeStorePackages()
    {
        string packages = Path.Combine(Paths.LocalAppData, "Packages");
        try
        {
            return Directory.Exists(packages)
                ? Directory.EnumerateDirectories(packages, ClaudeStorePackagePrefix + "*").Order(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>스토어판이 가상화한 설정 폴더 중 실제로 있는 것</summary>
    public IReadOnlyList<string> ClaudeStoreVirtualFolders() => ClaudeStorePackages()
        .Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude")).Where(Directory.Exists).ToList();

    public bool ClaudeDesktopInstalled =>
        Directory.Exists(ClaudeDesktopClassicFolder)
        || Directory.Exists(Path.Combine(Paths.LocalAppData, "AnthropicClaude"))
        || ClaudeStorePackages().Count > 0;

    /// <summary>
    /// 등록할 Claude Desktop 설정 파일들: 실제 %APPDATA%\Claude가 있으면 그곳, 스토어판 가상 폴더가 있으면 그곳도.
    /// 둘 다 없는데 앱이 있으면 %APPDATA%\Claude(만든다).
    /// </summary>
    public IReadOnlyList<string> ClaudeDesktopConfigFiles()
    {
        var list = new List<string>();
        if (Directory.Exists(ClaudeDesktopClassicFolder)) list.Add(ClaudeDesktopClassicConfig);
        list.AddRange(ClaudeStoreVirtualFolders().Select(f => Path.Combine(f, "claude_desktop_config.json")));
        if (list.Count == 0 && ClaudeDesktopInstalled) list.Add(ClaudeDesktopClassicConfig);
        return list;
    }

    public string CursorConfig => Path.Combine(Paths.Profile, ".cursor", "mcp.json");

    public bool CursorInstalled =>
        Directory.Exists(Path.Combine(Paths.Profile, ".cursor"))
        || File.Exists(Path.Combine(Paths.LocalAppData, "Programs", "cursor", "Cursor.exe"));

    public string ClaudeCodeConfig => Path.Combine(Paths.Profile, ".claude.json");

    /// <summary>claude 명령을 찾는다(npm 전역 · 네이티브 설치 · PATH). 실행하지는 않는다.</summary>
    public string? FindClaudeCli()
    {
        var candidates = new List<string>
        {
            Path.Combine(Paths.Profile, ".local", "bin", "claude.exe"),
            Path.Combine(Paths.RoamingAppData, "npm", "claude.cmd"),
        };
        foreach (var dir in Paths.PathDirectories)
        {
            candidates.Add(Path.Combine(dir, "claude.exe"));
            candidates.Add(Path.Combine(dir, "claude.cmd"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    /// <summary>Claude Code 등록 명령(터미널에서 한 번)</summary>
    public string ClaudeCodeAddCommand => $"claude mcp add --scope user {McpConfigFile.ServerKey} -- {Quote(ServerExePath)}";
    public string ClaudeCodeRemoveCommand => $"claude mcp remove --scope user {McpConfigFile.ServerKey}";

    // ---- 상태 ----

    public IReadOnlyList<ClientState> States() => [State(AiClient.ClaudeDesktop), State(AiClient.ClaudeCode), State(AiClient.Cursor)];

    /// <summary>앱 하나의 상태. 무엇이 잘못돼도 그 앱만 "설정을 읽을 수 없음"으로 보이고 나머지는 그대로다.</summary>
    public ClientState State(AiClient client)
    {
        try { return StateCore(client); }
        catch (Exception e)
        {
            return new()
            {
                Client = client, Name = DisplayName(client), Status = ConnectionStatus.ConfigUnreadable,
                Detail = "설정을 확인할 수 없어 손대지 않아요", Problem = $"설정을 확인하는 중 오류({e.GetType().Name})",
            };
        }
    }

    private static string DisplayName(AiClient c) => c switch { AiClient.ClaudeDesktop => "Claude Desktop", AiClient.ClaudeCode => "Claude Code", _ => "Cursor" };

    private ClientState StateCore(AiClient client) => client switch
    {
        AiClient.ClaudeDesktop => FileClientState(client, "Claude Desktop", ClaudeDesktopInstalled, ClaudeDesktopConfigFiles(), "Claude를 찾지 못했어요"),
        AiClient.Cursor => FileClientState(client, "Cursor", CursorInstalled, [CursorConfig], "이 PC에서 Cursor를 찾지 못했어요"),
        _ => ClaudeCodeState(),
    };

    private ClientState FileClientState(AiClient client, string name, bool installed, IReadOnlyList<string> files, string missingText)
    {
        string where = string.Join(" · ", files.Select(Paths.Display));
        if (!installed)
            return new() { Client = client, Name = name, Status = ConnectionStatus.NotInstalled, ConfigFiles = files, Detail = $"{missingText} · {where}" };
        var snaps = files.Select(McpConfigFile.Read).ToList();
        if (snaps.FirstOrDefault(s => s.State == McpConfigFile.ReadState.Invalid) is { } bad)
            return new()
            {
                Client = client, Name = name, Status = ConnectionStatus.ConfigUnreadable, ConfigFiles = files,
                Detail = $"설정 파일을 읽을 수 없어 손대지 않아요 · {Paths.Display(bad.Path)}", Problem = bad.Problem,
            };
        var status = Combine(snaps.Select(s => s.Command));
        string detail = status switch
        {
            ConnectionStatus.Connected => $"Sweeply가 등록돼 있어요 · {where}",
            ConnectionStatus.ConnectedElsewhere => $"다른 위치의 Sweeply가 등록돼 있어요. ‘연결’을 누르면 이 Sweeply로 바꿔요 · {where}",
            _ => $"‘연결’을 누르면 등록해요 · {where}",
        };
        return new() { Client = client, Name = name, Status = status, ConfigFiles = files, Detail = detail, CanConnectInApp = true };
    }

    /// <summary>모든 파일에 이 실행 파일이 있으면 Connected, 하나라도 다른 sweeply면 ConnectedElsewhere, 아니면 NotConnected.</summary>
    private ConnectionStatus Combine(IEnumerable<string?> commands)
    {
        var list = commands.ToList();
        if (list.Count > 0 && list.All(c => McpConfigFile.SameExe(c, ServerExePath))) return ConnectionStatus.Connected;
        if (list.Any(c => c is not null && !McpConfigFile.SameExe(c, ServerExePath))) return ConnectionStatus.ConnectedElsewhere;
        return ConnectionStatus.NotConnected;
    }

    private ClientState ClaudeCodeState()
    {
        string where = $"claude mcp · {Paths.Display(ClaudeCodeConfig)}";
        string? cli = FindClaudeCli();
        var snap = McpConfigFile.Read(ClaudeCodeConfig);
        if (cli is null && snap.State == McpConfigFile.ReadState.Missing)
            return new() { Client = AiClient.ClaudeCode, Name = "Claude Code", Status = ConnectionStatus.NotInstalled, ConfigFiles = [ClaudeCodeConfig], Detail = $"이 PC에서 Claude Code를 찾지 못했어요 · {where}" };
        if (snap.State == McpConfigFile.ReadState.Invalid)
            return new()
            {
                Client = AiClient.ClaudeCode, Name = "Claude Code", Status = ConnectionStatus.ConfigUnreadable, ConfigFiles = [ClaudeCodeConfig],
                Detail = $"설정 파일을 읽을 수 없어요 · {where}", Problem = snap.Problem,
            };
        // 사용자 범위(--scope user) 등록은 .claude.json 맨 위 mcpServers에 있다
        var status = snap.Command is null ? ConnectionStatus.NotConnected
            : McpConfigFile.SameExe(snap.Command, ServerExePath) ? ConnectionStatus.Connected : ConnectionStatus.ConnectedElsewhere;
        string detail = status switch
        {
            ConnectionStatus.Connected => $"Sweeply가 등록돼 있어요 · {where}",
            ConnectionStatus.ConnectedElsewhere => $"다른 위치의 Sweeply가 등록돼 있어요 · {where}",
            _ => $"터미널에서 아래 명령을 한 번 실행하면 등록돼요 · {where}",
        };
        return new() { Client = AiClient.ClaudeCode, Name = "Claude Code", Status = status, ConfigFiles = [ClaudeCodeConfig], Detail = detail, CanConnectInApp = false };
    }

    // ---- 등록 · 해제(설정 파일 방식만) ----

    public ConnectResult Connect(AiClient client) => SafeApply(client, register: true);

    public ConnectResult Disconnect(AiClient client) => SafeApply(client, register: false);

    private ConnectResult SafeApply(AiClient client, bool register)
    {
        try { return Apply(client, register); }
        catch (Exception e)
        {
            return new(false, $"{DisplayName(client)}: 설정을 바꾸지 못했어요({e.GetType().Name}).", [], []);
        }
    }

    private ConnectResult Apply(AiClient client, bool register)
    {
        if (client == AiClient.ClaudeCode)
            return new(false, $"Claude Code는 터미널에서 실행해 주세요: {(register ? ClaudeCodeAddCommand : ClaudeCodeRemoveCommand)}", [], []);
        var state = State(client);
        if (register && state.Status == ConnectionStatus.NotInstalled) return new(false, $"{state.Name} 앱을 찾지 못했어요.", [], []);
        var files = client == AiClient.ClaudeDesktop ? ClaudeDesktopConfigFiles() : [CursorConfig];
        // 하나라도 깨진 파일이 있으면 아무 파일도 고치지 않는다
        if (files.Select(McpConfigFile.Read).FirstOrDefault(s => s.State == McpConfigFile.ReadState.Invalid) is { } bad)
            return new(false, $"{Paths.Display(bad.Path)}: {bad.Problem} — 손대지 않았어요.", [], []);
        var changed = new List<string>();
        var backups = new List<string>();
        foreach (var file in files)
        {
            var r = register
                ? McpConfigFile.Register(file, ServerExePath, _now, createFolder: client == AiClient.Cursor || file == ClaudeDesktopClassicConfig)
                : McpConfigFile.Unregister(file, _now);
            if (r.Backup is not null) backups.Add(r.Backup);
            if (!r.Ok) return new(false, $"{Paths.Display(file)}: {r.Problem}", changed, backups);
            if (r.Changed) changed.Add(file);
        }
        string message = (register, changed.Count) switch
        {
            (true, 0) => $"{state.Name}에 이미 연결돼 있어요.",
            (true, _) => client == AiClient.ClaudeDesktop
                ? "연결했어요. Claude를 다시 켜야 적용돼요."
                : $"{state.Name}에 연결했어요. {state.Name}를 다시 켜면 적용돼요.",
            (false, 0) => $"{state.Name}에 등록된 Sweeply가 없어요.",
            (false, _) => $"{state.Name}에서 연결을 해제했어요. 다시 켜면 적용돼요.",
        };
        return new(true, message, changed, backups);
    }
}
