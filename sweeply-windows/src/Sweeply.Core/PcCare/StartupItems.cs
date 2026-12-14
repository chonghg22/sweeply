using System.Diagnostics;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using Sweeply.Core.Native;

namespace Sweeply.Core.PcCare;

/// <summary>시작 프로그램이 등록된 곳</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StartupSource>))]
public enum StartupSource
{
    /// <summary>HKCU\…\Run</summary>
    userRun,
    /// <summary>HKCU\…\RunOnce(한 번만 실행 — 작업 관리자에 없고 켬/끔이 없다)</summary>
    userRunOnce,
    /// <summary>HKLM\…\Run(64비트)</summary>
    machineRun,
    /// <summary>HKLM\WOW6432Node\…\Run(32비트)</summary>
    machineRun32,
    machineRunOnce,
    machineRunOnce32,
    /// <summary>사용자 시작 폴더(<c>shell:startup</c>)</summary>
    userStartupFolder,
    /// <summary>공용 시작 폴더(<c>shell:common startup</c>)</summary>
    commonStartupFolder,
}

/// <summary>StartupApproved 값의 상태(작업 관리자의 '사용' · '사용 안 함')</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StartupState>))]
public enum StartupState
{
    /// <summary>StartupApproved 값이 없음 — Windows는 켜진 것으로 본다</summary>
    enabledByDefault,
    enabled,
    disabled,
    /// <summary>RunOnce: 켬/끔 방식이 없다</summary>
    notApplicable,
}

/// <summary>레지스트리 뿌리 하나(<c>…\Microsoft\Windows\CurrentVersion</c>에 해당하는 키)</summary>
public sealed record StartupRegRoot(RegistryHive Hive, string CurrentVersion)
{
    public string Display => (Hive == RegistryHive.CurrentUser ? "HKCU\\" : "HKLM\\") + CurrentVersion;
}

/// <summary>
/// 시작 프로그램을 읽고 바꾸는 뿌리. 실제 PC는 <see cref="Current"/>. 시험은 <c>HKCU\Software\SweeplyTests\&lt;id&gt;</c> 아래의
/// 가짜 뿌리와 임시 폴더를 넣는다 — 실제 Run 키를 건드리지 않는다.
/// </summary>
public sealed record StartupRoots
{
    /// <summary>사용자 Run · RunOnce · Explorer\StartupApproved\{Run, StartupFolder}</summary>
    public required StartupRegRoot User { get; init; }
    /// <summary>컴퓨터(64비트) Run · RunOnce · StartupApproved\{Run, Run32, StartupFolder}. 읽기만.</summary>
    public StartupRegRoot? Machine { get; init; }
    /// <summary>컴퓨터(32비트) Run · RunOnce. 켬/끔은 Machine의 StartupApproved\Run32. 읽기만.</summary>
    public StartupRegRoot? Machine32 { get; init; }
    public string? UserStartupFolder { get; init; }
    public string? CommonStartupFolder { get; init; }

    public const string CurrentVersionKey = @"Software\Microsoft\Windows\CurrentVersion";

    public static StartupRoots Current => new()
    {
        User = new(RegistryHive.CurrentUser, CurrentVersionKey),
        Machine = new(RegistryHive.LocalMachine, CurrentVersionKey),
        Machine32 = new(RegistryHive.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion"),
        UserStartupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        CommonStartupFolder = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
    };

    /// <summary>이 출처의 켬/끔 값이 있는 곳(뿌리, StartupApproved 하위 키). RunOnce는 null.</summary>
    internal (StartupRegRoot Root, string ApprovedKey)? ApprovedFor(StartupSource s) => s switch
    {
        StartupSource.userRun => (User, Approved(User, "Run")),
        StartupSource.userStartupFolder => (User, Approved(User, "StartupFolder")),
        StartupSource.machineRun when Machine is not null => (Machine, Approved(Machine, "Run")),
        StartupSource.machineRun32 when Machine is not null => (Machine, Approved(Machine, "Run32")),
        StartupSource.commonStartupFolder when Machine is not null => (Machine, Approved(Machine, "StartupFolder")),
        _ => null,
    };

    private static string Approved(StartupRegRoot r, string leaf) => r.CurrentVersion + @"\Explorer\StartupApproved\" + leaf;
}

/// <summary>시작 프로그램 하나</summary>
public sealed record StartupItem
{
    /// <summary>스캔 결과 안에서 유일: <c>&lt;출처&gt;:&lt;값 이름 또는 파일 이름&gt;</c></summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required StartupSource Source { get; init; }
    /// <summary>등록된 곳(키 경로 또는 폴더)</summary>
    public required string Location { get; init; }
    /// <summary>레지스트리에 적힌 명령, 또는 시작 폴더 파일의 경로</summary>
    public required string Command { get; init; }
    /// <summary>명령에서 뽑은 실행 파일(바로 가기는 대상). 못 뽑으면 null.</summary>
    public string? TargetPath { get; init; }
    public bool TargetExists { get; init; }
    /// <summary>실행 파일의 회사 이름(파일 버전 정보). 없으면 null.</summary>
    public string? Publisher { get; init; }
    public required StartupState State { get; init; }
    public bool Enabled => State is StartupState.enabledByDefault or StartupState.enabled or StartupState.notApplicable;
    /// <summary>끈 시각(StartupApproved 값의 FILETIME). 켜져 있으면 null.</summary>
    public DateTimeOffset? DisabledAt { get; init; }
    /// <summary>모든 사용자 항목(HKLM · 공용 시작 폴더) — 바꾸려면 관리자 권한이 필요하다. 이번 버전은 표시만.</summary>
    public required bool RequiresAdmin { get; init; }
    /// <summary>Sweeply가 켜고 끌 수 있는지(사용자 Run · 사용자 시작 폴더만)</summary>
    public required bool CanToggle { get; init; }
    public string? Note { get; init; }
    /// <summary>
    /// 시작 영향(높음 · 중간 · 낮음). 작업 관리자는 부팅 성능 진단 기록(<c>System32\wdi\LogFiles\StartupInfo</c>)으로 재는데
    /// 그 폴더는 관리자 전용이라 일반 사용자로는 읽을 수 없다 — 이번 버전은 항상 null(측정 안 함).
    /// </summary>
    public string? Impact { get; init; }

    /// <summary>바꾸기 전 확인용 StartupApproved 원래 바이트(없으면 null)</summary>
    [JsonIgnore] internal byte[]? ApprovedRaw { get; init; }
}

public sealed record StartupScanResult
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required IReadOnlyList<StartupItem> Items { get; init; }
    /// <summary>읽지 못한 곳(권한 · 링크 등)</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = [];
    public string ImpactNote => "시작 영향은 작업 관리자가 쓰는 부팅 진단 기록이 관리자 전용이라 측정하지 않습니다.";
    [JsonIgnore] internal StartupRoots Roots { get; init; } = null!;
    public StartupItem? Item(string id) => Items.FirstOrDefault(i => i.Id == id);
}

/// <summary>시작 프로그램 읽기(읽기 전용). 레지스트리는 링크를 따라가지 않고 읽는다.</summary>
public sealed class StartupScanner
{
    public StartupRoots Roots { get; }

    public StartupScanner(StartupRoots? roots = null) { Roots = roots ?? StartupRoots.Current; }

    public StartupScanResult Scan()
    {
        var items = new List<StartupItem>();
        var unreadable = new List<string>();
        ReadRun(Roots.User, "Run", StartupSource.userRun, items, unreadable);
        ReadRun(Roots.User, "RunOnce", StartupSource.userRunOnce, items, unreadable);
        if (Roots.Machine is { } m)
        {
            ReadRun(m, "Run", StartupSource.machineRun, items, unreadable);
            ReadRun(m, "RunOnce", StartupSource.machineRunOnce, items, unreadable);
        }
        if (Roots.Machine32 is { } m32)
        {
            ReadRun(m32, "Run", StartupSource.machineRun32, items, unreadable);
            ReadRun(m32, "RunOnce", StartupSource.machineRunOnce32, items, unreadable);
        }
        ReadFolder(Roots.UserStartupFolder, StartupSource.userStartupFolder, items, unreadable);
        ReadFolder(Roots.CommonStartupFolder, StartupSource.commonStartupFolder, items, unreadable);
        return new StartupScanResult { ScannedAt = DateTimeOffset.Now, Items = items, Unreadable = unreadable, Roots = Roots };
    }

    internal static bool IsMachine(StartupSource s) => s is StartupSource.machineRun or StartupSource.machineRun32
        or StartupSource.machineRunOnce or StartupSource.machineRunOnce32 or StartupSource.commonStartupFolder;

    internal static bool IsRunOnce(StartupSource s) => s is StartupSource.userRunOnce or StartupSource.machineRunOnce or StartupSource.machineRunOnce32;

    private void ReadRun(StartupRegRoot root, string leaf, StartupSource source, List<StartupItem> items, List<string> unreadable)
    {
        string key = root.CurrentVersion + "\\" + leaf;
        string display = (root.Hive == RegistryHive.CurrentUser ? "HKCU\\" : "HKLM\\") + key;
        if (RegistryNative.CheckPath(root.Hive, key) is { } bad)
        {
            if (bad != "키가 없음") unreadable.Add($"{display} — {bad}");
            return;
        }
        using var h = RegistryNative.OpenNoFollow(root.Hive, key, out _);
        if (h is null || RegistryNative.Values(h) is not { } values) { unreadable.Add($"{display} — 값을 읽을 수 없음"); return; }
        var approved = ApprovedValues(source, unreadable);
        foreach (var v in values)
        {
            if (v.Name.Length == 0) continue; // (기본값)은 시작 항목이 아니다
            if (v.Type is not (1 or 2)) continue; // REG_SZ · REG_EXPAND_SZ만 실행된다
            string command = DecodeString(v.Data);
            if (command.Length == 0) continue;
            string? target = CommandLine.ExecutablePath(command, expand: v.Type == 2 || command.Contains('%'));
            items.Add(Make(source, v.Name, display, command, target, approved));
        }
    }

    private void ReadFolder(string? folder, StartupSource source, List<StartupItem> items, List<string> unreadable)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        var approved = ApprovedValues(source, unreadable);
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
            {
                if (f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string? target = f.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? SafeShortcut(f.FullName) : f.FullName;
                items.Add(Make(source, f.Name, folder, f.FullName, target, approved));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unreadable.Add($"{folder} — {e.Message}");
        }
    }

    private static string? SafeShortcut(string lnk)
    {
        try { return ShortcutTarget.Read(lnk); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private StartupItem Make(StartupSource source, string name, string location, string command, string? target,
        Dictionary<string, byte[]>? approved)
    {
        bool machine = IsMachine(source), runOnce = IsRunOnce(source);
        byte[]? raw = null;
        approved?.TryGetValue(name, out raw);
        var (state, disabledAt) = runOnce ? (StartupState.notApplicable, (DateTimeOffset?)null) : StartupApprovedValue.Parse(raw);
        bool exists = target is not null && File.Exists(target);
        string? note = runOnce ? "한 번만 실행되는 항목이라 켜고 끄지 않습니다."
            : machine ? "모든 사용자 항목 — 바꾸려면 관리자 권한이 필요합니다(이번 버전은 표시만)."
            : target is not null && !exists ? "실행 파일이 없습니다(이미 지운 앱의 흔적일 수 있음)." : null;
        return new StartupItem
        {
            Id = $"{source}:{name}",
            Name = name,
            Source = source,
            Location = location,
            Command = command,
            TargetPath = target,
            TargetExists = exists,
            Publisher = exists ? Publisher(target!) : null,
            State = state,
            DisabledAt = disabledAt,
            RequiresAdmin = machine,
            CanToggle = !machine && !runOnce,
            Note = note,
            ApprovedRaw = raw,
        };
    }

    private Dictionary<string, byte[]>? ApprovedValues(StartupSource source, List<string> unreadable)
    {
        if (Roots.ApprovedFor(source) is not { } a) return null;
        var dict = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (RegistryNative.CheckPath(a.Root.Hive, a.ApprovedKey) is { } bad)
        {
            if (bad != "키가 없음") unreadable.Add($"{a.ApprovedKey} — {bad}");
            return dict;
        }
        using var h = RegistryNative.OpenNoFollow(a.Root.Hive, a.ApprovedKey, out _);
        if (h is not null && RegistryNative.Values(h) is { } values)
            foreach (var v in values.Where(v => v.Type == 3)) dict[v.Name] = v.Data;
        return dict;
    }

    internal static string DecodeString(byte[] data)
    {
        var s = System.Text.Encoding.Unicode.GetString(data, 0, data.Length & ~1);
        int nul = s.IndexOf('\0');
        return (nul >= 0 ? s[..nul] : s).Trim();
    }

    internal static string? Publisher(string path)
    {
        try
        {
            var company = FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim();
            return string.IsNullOrEmpty(company) ? null : company;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}

/// <summary>
/// StartupApproved 값(REG_BINARY 12바이트): 첫 바이트의 맨 아래 비트가 1이면 꺼짐(<c>03</c> · <c>07</c>), 0이면 켜짐(<c>02</c> · <c>06</c>).
/// 4~11바이트는 끈 시각(FILETIME). 작업 관리자와 설정 › 앱 › 시작 프로그램이 같은 값을 쓴다.
/// </summary>
public static class StartupApprovedValue
{
    public static byte[] Enabled() => [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static byte[] Disabled(DateTimeOffset at)
    {
        var b = new byte[12];
        b[0] = 0x03;
        BitConverter.GetBytes(at.UtcDateTime.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    public static (StartupState State, DateTimeOffset? DisabledAt) Parse(byte[]? raw)
    {
        if (raw is null || raw.Length == 0) return (StartupState.enabledByDefault, null);
        if ((raw[0] & 1) == 0) return (StartupState.enabled, null);
        DateTimeOffset? at = null;
        if (raw.Length >= 12)
        {
            long ft = BitConverter.ToInt64(raw, 4);
            if (ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc()) at = DateTimeOffset.FromFileTime(ft);
        }
        return (StartupState.disabled, at);
    }

    public static string ToHex(byte[]? raw) => raw is null ? "absent" : Convert.ToHexString(raw);

    public static byte[]? FromHex(string s) => s == "absent" ? null : Convert.FromHexString(s);
}

/// <summary>명령줄에서 실행 파일 경로 뽑기(실행하지 않는다)</summary>
public static class CommandLine
{
    public static string? ExecutablePath(string command, bool expand = true)
    {
        string c = expand ? Environment.ExpandEnvironmentVariables(command.Trim()) : command.Trim();
        if (c.Length == 0) return null;
        string path;
        if (c[0] == '"')
        {
            int end = c.IndexOf('"', 1);
            if (end < 0) return null;
            path = c[1..end];
        }
        else
        {
            int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0 && (exe + 4 == c.Length || c[exe + 4] is ' ' or '\t' or ','))
                path = c[..(exe + 4)];
            else
            {
                int sp = c.IndexOfAny([' ', '\t']);
                path = sp < 0 ? c : c[..sp];
            }
        }
        if (path.Length == 0) return null;
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                // rundll32.exe 같은 시스템 실행 파일
                var sys = Path.Combine(Environment.SystemDirectory, path);
                if (File.Exists(sys)) return sys;
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(sys + ".exe")) return sys + ".exe";
                return null;
            }
            return Path.GetFullPath(path);
        }
        catch (ArgumentException) { return null; }
    }
}
