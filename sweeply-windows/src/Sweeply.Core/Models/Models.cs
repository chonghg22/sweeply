using System.Text.Json.Serialization;

namespace Sweeply.Core;

/// <summary>정크 분류(Windows). 화면 · 출력 순서대로 둔다.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JunkCategory>))]
public enum JunkCategory
{
    tempFiles,
    browserCaches,
    appCaches,
    webCache,
    thumbnailCache,
    shaderCache,
    crashDumps,
    developerCaches,
    recycleBin,
    systemItems,
    virtualDisks,
}

/// <summary>안전 등급(맥과 같다)</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Safety>))]
public enum Safety
{
    /// <summary>저절로 다시 만들어진다. 기본 선택.</summary>
    safe,
    /// <summary>다시 내려받거나 되돌릴 수 없다. 기본 해제.</summary>
    caution,
    /// <summary>보여 주기만 하고 지우지 않는다.</summary>
    infoOnly,
}

public static class JunkText
{
    public static string Title(this JunkCategory c) => c switch
    {
        JunkCategory.tempFiles => "사용자 임시 파일",
        JunkCategory.browserCaches => "브라우저 캐시",
        JunkCategory.appCaches => "앱 캐시",
        JunkCategory.webCache => "웹 캐시(레거시)",
        JunkCategory.thumbnailCache => "썸네일 캐시",
        JunkCategory.shaderCache => "셰이더 캐시",
        JunkCategory.crashDumps => "크래시 덤프",
        JunkCategory.developerCaches => "개발 도구 캐시",
        JunkCategory.recycleBin => "휴지통",
        JunkCategory.systemItems => "시스템 항목(관리자 필요)",
        JunkCategory.virtualDisks => "Docker · WSL 디스크",
        _ => c.ToString(),
    };

    public static string Summary(this JunkCategory c) => c switch
    {
        JunkCategory.tempFiles => "%TEMP%에서 마지막 수정이 7일 넘은 항목만. 사용 중인 파일은 건너뜁니다.",
        JunkCategory.browserCaches => "웹 페이지 캐시만 지웁니다. 방문 기록 · 쿠키 · 로그인 정보는 그대로입니다.",
        JunkCategory.appCaches => "알려진 앱(VS Code · Discord · Slack 등)의 캐시 폴더만. 실행 중인 앱은 끈 뒤 정리하면 좋습니다.",
        JunkCategory.webCache => "예전 Internet Explorer · WinINet 캐시입니다.",
        JunkCategory.thumbnailCache => "탐색기 미리보기 캐시입니다. 탐색기가 다시 만듭니다(아이콘 캐시는 건드리지 않음).",
        JunkCategory.shaderCache => "그래픽 셰이더 캐시입니다. 다음 게임 실행이 잠깐 느려질 수 있습니다.",
        JunkCategory.crashDumps => "앱이 멈출 때 남긴 덤프 · 오류 보고입니다.",
        JunkCategory.developerCaches => "패키지 관리자와 빌드 도구의 캐시입니다. 일부는 다시 내려받아야 합니다.",
        JunkCategory.recycleBin => "휴지통에 버린 파일입니다. 비우면 되돌릴 수 없습니다. 셸의 휴지통 비우기로만 비웁니다.",
        JunkCategory.systemItems => "관리자 권한이 필요해 용량만 보여 줍니다. 설정 › 저장소에서 정리하세요.",
        JunkCategory.virtualDisks => "용량만 보여 줍니다. 정리는 Docker · WSL에서 하세요.",
        _ => "",
    };

    public static string Title(this Safety s) => s switch
    {
        Safety.safe => "안전",
        Safety.caution => "주의",
        Safety.infoOnly => "안내",
        _ => s.ToString(),
    };
}

/// <summary>정크 항목 하나. <c>Id</c>는 스캔 결과 안에서 유일하다.</summary>
public sealed record JunkItem
{
    public required string Id { get; init; }
    public required JunkCategory Category { get; init; }
    public required string Name { get; init; }
    /// <summary>프로필 기준 표시 경로(<c>%USERPROFILE%\…</c>), 프로필 밖이면 절대 경로</summary>
    public required string DisplayPath { get; init; }
    public required Safety Safety { get; init; }
    public string? Note { get; init; }
    public long Size { get; init; }
    public int FileCount { get; init; }
    /// <summary>실제로 지울 경로(폴더 자체가 아니라 그 안의 항목). 정리 때 하나하나 다시 검사한다.</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];
    /// <summary>이 항목을 지울 때 쓰는 허용 루트(targets의 부모)</summary>
    public string? Root { get; init; }

    /// <summary>지울 수 있는 항목. 휴지통은 목표 경로 없이 셸의 휴지통 비우기로만 비운다.</summary>
    [JsonIgnore] public bool IsRemovable => Safety != Safety.infoOnly && (Targets.Count > 0 || Category == JunkCategory.recycleBin);
    [JsonIgnore] public bool IsSelectedByDefault => Safety == Safety.safe && IsRemovable;
}

public sealed record JunkScanResult
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required IReadOnlyList<JunkItem> Items { get; init; }
    /// <summary>권한이 없어 읽지 못한 폴더(관리자 권한이 필요한 곳 등)</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = [];
    /// <summary>정션 · 링크라 쓰지 않은 폴더 등 건너뛴 루트와 이유</summary>
    public IReadOnlyList<SkippedRoot> SkippedRoots { get; init; } = [];

    public JunkItem? Item(string id) => Items.FirstOrDefault(i => i.Id == id);
    public IEnumerable<JunkItem> ItemsIn(JunkCategory c) => Items.Where(i => i.Category == c);
    public IReadOnlySet<string> DefaultSelection => Items.Where(i => i.IsSelectedByDefault).Select(i => i.Id).ToHashSet();
    /// <summary>지울 수 있는 모든 항목 루트(정리 때 PathGuard의 허용 루트)</summary>
    public IEnumerable<string> DeleteRoots => Items.Where(i => i.IsRemovable && i.Root is not null).Select(i => i.Root!).Distinct(StringComparer.OrdinalIgnoreCase);
}

public sealed record SkippedRoot(string Path, string Reason);

/// <summary>정리 · 휴지통 이동 결과</summary>
public sealed class CleanReport
{
    public sealed record Skipped(string Path, string Reason);

    /// <summary>지우거나 옮긴 경로 수</summary>
    public int ProcessedCount { get; set; }
    /// <summary>지워서 확보한 바이트(휴지통 이동은 0)</summary>
    public long FreedBytes { get; set; }
    /// <summary>휴지통으로 옮긴 바이트</summary>
    public long TrashedBytes { get; set; }
    public List<Skipped> SkippedItems { get; } = [];
    public List<string> Notes { get; } = [];
    /// <summary>휴지통으로 가지 않고 영구 삭제된 항목(조용한 영구 삭제 감지)</summary>
    public List<string> PermanentlyDeleted { get; } = [];

    public void Merge(CleanReport other)
    {
        ProcessedCount += other.ProcessedCount;
        FreedBytes += other.FreedBytes;
        TrashedBytes += other.TrashedBytes;
        SkippedItems.AddRange(other.SkippedItems);
        Notes.AddRange(other.Notes);
        PermanentlyDeleted.AddRange(other.PermanentlyDeleted);
    }
}

public sealed record LargeFile
{
    /// <summary>스캔 결과 안에서 유일(프로필 기준 경로)</summary>
    public required string Id { get; init; }
    public required string Path { get; init; }
    public required string Name { get; init; }
    public required long Size { get; init; }
    public DateTimeOffset? Modified { get; init; }
    /// <summary>동영상 확장자인지(<see cref="MediaTypes.VideoExtensions"/>) — 큰 파일 찾기의 '동영상' 필터</summary>
    public bool IsVideo => MediaTypes.IsVideo(Name);
}

/// <summary>큰 파일 찾기 필터용 파일 종류(확장자만 본다 — 파일 내용은 열지 않는다).</summary>
public static class MediaTypes
{
    /// <summary>동영상 확장자(소문자, 점 포함)</summary>
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".flv", ".f4v", ".mpg", ".mpeg", ".mpe", ".m2v",
        ".ts", ".m2ts", ".mts", ".vob", ".3gp", ".3g2", ".ogv", ".asf", ".rm", ".rmvb", ".divx", ".dv", ".mxf",
    };

    public static bool IsVideo(string name) => VideoExtensions.Contains(Path.GetExtension(name));
}

public sealed record LargeFileScanResult
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required string Root { get; init; }
    public required long MinimumSize { get; init; }
    public required IReadOnlyList<LargeFile> Files { get; init; }
    public IReadOnlyList<string> Unreadable { get; init; } = [];
    /// <summary>들어가지 않은 정션 · 링크 · OneDrive 폴더 등</summary>
    public IReadOnlyList<SkippedRoot> Skipped { get; init; } = [];
    public LargeFile? File(string id) => Files.FirstOrDefault(f => f.Id == id);
}

[JsonConverter(typeof(JsonStringEnumConverter<AppSource>))]
public enum AppSource { win32Machine64, win32Machine32, win32User, msix }

[JsonConverter(typeof(JsonStringEnumConverter<UninstallKind>))]
public enum UninstallKind
{
    /// <summary>실행 파일(.exe)을 셸 없이 직접 실행할 수 있다</summary>
    executable,
    /// <summary>msiexec.exe</summary>
    msiexec,
    /// <summary>MSIX 현재 사용자 제거</summary>
    msixPackage,
    /// <summary>해석이 필요한 형식(cmd · rundll32 · .bat …) 또는 실행 파일이 없음 → 직접 제거 안내만</summary>
    manual,
    /// <summary>제거할 수 없음(NonRemovable 등)</summary>
    none,
}

public sealed record AppEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public required AppSource Source { get; init; }
    public string? InstallLocation { get; init; }
    /// <summary>레지스트리 EstimatedSize(KB → 바이트). 앱이 적어 둔 값이라 정확하지 않을 수 있다.</summary>
    public long? EstimatedSize { get; init; }
    public required UninstallKind UninstallKind { get; init; }
    /// <summary>manual · none일 때 이유</summary>
    public string? UninstallNote { get; init; }
    /// <summary>같은 이름이 64/32비트 양쪽에 있어 묶은 경우 나머지 출처</summary>
    public IReadOnlyList<AppSource> AlsoIn { get; init; } = [];
    /// <summary>Uninstall 키 이름(Win32). MSI 앱이면 보통 제품 코드(<c>{GUID}</c>)다.</summary>
    public string? KeyName { get; init; }
    /// <summary>제품 코드(<c>{GUID}</c>): 키 이름이 GUID이거나 msiexec 명령에 든 GUID. 없으면 null.</summary>
    public string? ProductCode { get; init; }
    /// <summary>레지스트리에 적힌 제거 명령(표시용). 실행할 때는 레지스트리에서 다시 읽는다.</summary>
    public string? UninstallCommand { get; init; }
    /// <summary>MSIX 패키지 전체 이름 · 패밀리 이름</summary>
    public string? PackageFullName { get; init; }
    public string? PackageFamilyName { get; init; }
    /// <summary>레지스트리 InstallDate(없으면 null)</summary>
    public DateOnly? InstallDate { get; init; }
    /// <summary>제거 프로그램 파일이 없음(고장 난 설치) — 강제 삭제 없이 흔적 정리만 제안한다</summary>
    public bool BrokenUninstaller { get; init; }

    /// <summary>모든 사용자용 설치(HKLM)인지</summary>
    [JsonIgnore] public bool IsMachineWide => Source is AppSource.win32Machine64 or AppSource.win32Machine32;
    [JsonIgnore] public bool IsRemovable => UninstallKind is UninstallKind.executable or UninstallKind.msiexec or UninstallKind.msixPackage;
}

public sealed record AppInventoryResult
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required IReadOnlyList<AppEntry> Apps { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
    internal IReadOnlyList<UninstallRecord> UninstallRecords { get; init; } = [];
}
