using System.Text.Json.Serialization;

namespace Sweeply.Core.Storage;

/// <summary>
/// 폴더 트리의 한 칸(저장 공간 분석). 크기는 '디스크에서 차지하는 크기'(디렉터리 항목의 할당 크기)이고 하위 폴더를 모두 더한 값이다.
/// 작은 하위 폴더(기본 1 MB 미만)는 따로 두지 않고 <see cref="Bytes"/>에만 더해 둔다(캐시가 커지지 않게).
/// </summary>
public sealed class StorageNode
{
    public string Name { get; set; } = "";
    /// <summary>이 폴더 아래 전체(디스크에서 차지하는 크기)</summary>
    public long Bytes { get; set; }
    /// <summary>이 폴더 아래 파일 수</summary>
    public long Files { get; set; }
    /// <summary>이 폴더 아래에서 가장 최근에 바뀐 파일(UTC FILETIME, 없으면 0)</summary>
    public long LastWrite { get; set; }
    /// <summary>이 폴더 자체를 읽지 못함(접근 거부). 크기는 0으로 두고 '알 수 없음'에 들어간다.</summary>
    public bool Denied { get; set; }
    /// <summary>이 폴더 아래에서 읽지 못한 폴더 수(자신 포함)</summary>
    public int DeniedCount { get; set; }
    /// <summary>이 폴더 아래에서 따라가지 않은 정션 · 심볼릭 링크 · 마운트 지점 수</summary>
    public int LinkCount { get; set; }
    /// <summary>따로 둔 하위 폴더(큰 순서). 작은 것은 빠져 있다.</summary>
    public List<StorageNode>? Children { get; set; }

    [JsonIgnore] public long ChildBytes => Children?.Sum(c => c.Bytes) ?? 0;
    /// <summary>바로 아래 파일 + 따로 두지 않은 작은 하위 폴더</summary>
    [JsonIgnore] public long OwnBytes => Math.Max(0, Bytes - ChildBytes);
    [JsonIgnore] public DateTimeOffset? LastWriteTime => LastWrite > 0 ? DateTimeOffset.FromFileTime(LastWrite) : null;

    public StorageNode? Child(string name) =>
        Children?.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>따라가지 않은 링크 하나(표본)</summary>
public sealed record StorageLink(string Path, string Kind);

/// <summary>드라이브 바로 아래 파일(페이지 파일 · 최대 절전 파일 등을 구분하려고 따로 둔다)</summary>
public sealed record StorageRootFile(string Name, long Bytes, long Length);

/// <summary>폴더를 걸은 결과(분류 전). 캐시에 이대로 저장한다.</summary>
public sealed record StorageScan
{
    public const int CurrentFormat = 1;
    public int Format { get; init; } = CurrentFormat;
    /// <summary>드라이브 루트(예: <c>C:\</c>)</summary>
    public required string Root { get; init; }
    public string Label { get; init; } = "";
    public string FileSystem { get; init; } = "";
    public required long TotalBytes { get; init; }
    public required long FreeBytes { get; init; }
    [JsonIgnore] public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public required DateTimeOffset ScannedAt { get; init; }
    public required TimeSpan Elapsed { get; init; }
    /// <summary>취소 · 시간 한도로 끝까지 세지 못함</summary>
    public bool IsPartial { get; init; }
    public long FileCount { get; init; }
    public long DirectoryCount { get; init; }
    public required StorageNode Tree { get; init; }
    public IReadOnlyList<StorageRootFile> RootFiles { get; init; } = [];
    public int UnreadableCount { get; init; }
    /// <summary>읽지 못한 폴더(표본, 최대 200개)</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = [];
    public int LinkCount { get; init; }
    public IReadOnlyList<StorageLink> Links { get; init; } = [];
    /// <summary>하드 링크로 이미 센 파일을 다시 만난 크기(한 번만 셌다)</summary>
    public long HardLinkDuplicateBytes { get; init; }
    public int Threads { get; init; }
    /// <summary>목록은 못 읽었지만 안의 폴더를 따로 걸어 붙인 수(스토어 앱 패키지 폴더 등)</summary>
    public int RescuedCount { get; init; }
    /// <summary>HDD면 true(스레드 1개로 걷는다), SSD면 false, 모르면 null</summary>
    public bool? Hdd { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<StorageCategory>))]
public enum StorageCategory { apps, devTools, system, appData, userFiles, cleanable, unknown, free }

public static class StorageCategoryText
{
    public static string Title(this StorageCategory c) => c switch
    {
        StorageCategory.apps => "설치된 앱·게임",
        StorageCategory.devTools => "개발 도구",
        StorageCategory.system => "시스템·Windows",
        StorageCategory.appData => "앱 데이터",
        StorageCategory.userFiles => "내 파일·기타",
        StorageCategory.cleanable => "정리 가능",
        StorageCategory.unknown => "알 수 없음·시스템 예약",
        _ => "남은 공간",
    };

    /// <summary>막대 안의 짧은 이름</summary>
    public static string Short(this StorageCategory c) => c switch
    {
        StorageCategory.apps => "설치된 앱",
        StorageCategory.devTools => "개발 도구",
        StorageCategory.system => "시스템",
        StorageCategory.appData => "앱 데이터",
        StorageCategory.userFiles => "내 파일",
        StorageCategory.cleanable => "정리 가능",
        StorageCategory.unknown => "알 수 없음",
        _ => "여유",
    };
}

[JsonConverter(typeof(JsonStringEnumConverter<StorageGroupKind>))]
public enum StorageGroupKind
{
    /// <summary>앱 목록의 설치 폴더(앱 제거로 갈 수 있음)</summary>
    app,
    /// <summary>Program Files 같은 여러 앱이 든 폴더</summary>
    appFolder,
    folder,
    /// <summary>페이지 파일 같은 시스템 파일(디렉터리 항목 크기 또는 추정)</summary>
    systemFile,
    /// <summary>설명하지 못한 나머지(사용량 − 잰 합계)</summary>
    remainder,
    /// <summary>스마트 스캔이 고른 항목</summary>
    cleanable,
    /// <summary>작은 것을 묶은 줄</summary>
    others,
}

/// <summary>분류 안의 한 줄(펼치면 보이는 큰 폴더 · 앱)</summary>
public sealed record StorageGroup
{
    public required string Name { get; init; }
    public required long Bytes { get; init; }
    public required StorageGroupKind Kind { get; init; }
    /// <summary>탐색기로 열 수 있는 폴더(있을 때만)</summary>
    public string? Path { get; init; }
    public string? Note { get; init; }
    /// <summary>앱 목록의 앱 ID(앱 제거에서 보기)</summary>
    public string? AppId { get; init; }
    public int? AppCount { get; init; }
    /// <summary>추정값(디렉터리 항목이 아니라 설정 · 메모리 크기로 셈)</summary>
    public bool IsEstimate { get; init; }
    /// <summary>스마트 스캔이 고른 항목이 이 줄에서 빠진 크기</summary>
    public long CleanableBytes { get; init; }
    /// <summary>묶은 줄이면 묶인 개수</summary>
    public int MergedCount { get; init; }
}

public sealed record StorageCategorySummary
{
    public required StorageCategory Id { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required long Bytes { get; init; }
    public IReadOnlyList<StorageGroup> Groups { get; init; } = [];
    /// <summary>이 분류에서 '정리 가능'으로 옮겨 간 크기</summary>
    public long MovedToCleanable { get; init; }
}

/// <summary>"여유가 왜 적을까요?"의 한 줄</summary>
public sealed record StorageCause(string Title, string Detail, long Bytes, StorageCategory Category, bool IsEstimate = false);

/// <summary>시스템 파일 크기(관리자 없이 읽은 값 또는 추정)</summary>
public sealed record SystemFileSize(string Name, string Title, long? Bytes, string Method, bool IsEstimate);

/// <summary>분류한 결과(화면 · <c>sweeply-scan storage --json</c>)</summary>
public sealed record StorageReport
{
    public bool ReadOnly => true;
    public required string Root { get; init; }
    public string Label { get; init; } = "";
    public required long TotalBytes { get; init; }
    public required long FreeBytes { get; init; }
    public required long UsedBytes { get; init; }
    /// <summary>폴더를 걸어서 잰 합계(+ 디렉터리 항목으로 읽은 시스템 파일)</summary>
    public required long MeasuredBytes { get; init; }
    public required DateTimeOffset ScannedAt { get; init; }
    public required TimeSpan Elapsed { get; init; }
    public bool IsPartial { get; init; }
    public long FileCount { get; init; }
    public long DirectoryCount { get; init; }
    /// <summary>분류(큰 순서, 남은 공간 제외). 합계는 <see cref="UsedBytes"/>와 같다.</summary>
    public required IReadOnlyList<StorageCategorySummary> Categories { get; init; }
    public required IReadOnlyList<StorageCause> Causes { get; init; }
    public IReadOnlyList<SystemFileSize> SystemFiles { get; init; } = [];
    public int UnreadableCount { get; init; }
    public IReadOnlyList<string> Unreadable { get; init; } = [];
    public int LinkCount { get; init; }
    public long HardLinkDuplicateBytes { get; init; }
    /// <summary>스마트 스캔 결과를 반영했는가</summary>
    public bool HasCleanable { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    public int Threads { get; init; }
    public bool? Hdd { get; init; }
    /// <summary>분류에 쓴 위치들(드릴 화면이 폴더의 분류를 다시 구한다)</summary>
    [JsonIgnore] public StorageContext? Context { get; init; }
    /// <summary>드라이브 바로 아래 폴더를 빠짐없이(큰 순서)</summary>
    public IReadOnlyList<StorageRootFolder> RootFolders { get; init; } = [];

    public StorageCategorySummary? Category(StorageCategory id) => Categories.FirstOrDefault(c => c.Id == id);
}

/// <summary>폴더 하나의 크기(루트 폴더 목록)</summary>
public sealed record StorageRootFolder(string Name, string Path, long Bytes, long Files, bool Denied, int DeniedInside, int Links);

/// <summary>걷는 중 진행 상황</summary>
public sealed record StorageProgress(string CurrentPath, long Files, long Directories, long Bytes, TimeSpan Elapsed);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    MaxDepth = 4096)]
[JsonSerializable(typeof(StorageScan))]
[JsonSerializable(typeof(StorageReport))]
internal sealed partial class StorageJson : JsonSerializerContext;
