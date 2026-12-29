using System.Text.Json.Serialization;

namespace Sweeply.Core;

[JsonConverter(typeof(JsonStringEnumConverter<LeftoverKind>))]
public enum LeftoverKind { folder, file, shortcut, registryKey }

/// <summary>남은 흔적의 확신도</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LeftoverConfidence>))]
public enum LeftoverConfidence
{
    /// <summary>게시자 · 앱 이름 · 설치 경로 · 제품 코드가 정확히 맞음. 기본 선택(관리자 항목 제외).</summary>
    exact,
    /// <summary>이름만 비슷함. 다른 앱의 것일 수 있어 기본 해제.</summary>
    nameOnly,
    /// <summary>같은 게시자의 공용 폴더 · 키처럼 다른 앱과 함께 쓸 수 있는 곳. 기본 해제 + 경고.</summary>
    shared,
}

/// <summary>남은 흔적을 찾은 앱(스캔 질의). 앱이 이미 지워졌으므로 레지스트리가 아니라 이 값으로 찾는다.</summary>
public sealed record AppIdentity
{
    public required string Name { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    /// <summary>원래 설치 위치(힌트). 그대로 믿지 않고, 앱 이름과 맞는 정해진 꼴일 때만 후보로 쓴다.</summary>
    public string? InstallLocation { get; init; }
    public string? ProductCode { get; init; }
    public AppSource Source { get; init; }
    public string? KeyName { get; init; }
    public string? PackageFamilyName { get; init; }

    public static AppIdentity From(AppEntry a) => new()
    {
        Name = a.Name,
        Publisher = a.Publisher,
        Version = a.Version,
        InstallLocation = a.InstallLocation,
        ProductCode = a.ProductCode,
        Source = a.Source,
        KeyName = a.Source == AppSource.msix ? null : a.KeyName,
        PackageFamilyName = a.PackageFamilyName,
    };
}

/// <summary>남은 흔적 하나. <see cref="Id"/>는 위치에서 정해지는 값이라(같은 위치 → 같은 ID) 다시 찾아도 같다.</summary>
public sealed record LeftoverItem
{
    public required string Id { get; init; }
    public required LeftoverKind Kind { get; init; }
    /// <summary>실제 위치: 파일은 절대 경로, 레지스트리는 <c>HKCU\…</c> · <c>HKLM\…</c></summary>
    public required string Location { get; init; }
    /// <summary>표시용 위치(<c>%APPDATA%\…</c>, <c>시작 메뉴\프로그램\…</c>, <c>HKCU\Software\…</c>)</summary>
    public required string Display { get; init; }
    public required LeftoverConfidence Confidence { get; init; }
    /// <summary>Program Files · ProgramData · 모든 사용자 시작 메뉴 · HKLM — 정리하려면 UAC 도우미가 필요</summary>
    public bool RequiresAdmin { get; init; }
    /// <summary>왜 이 앱의 것으로 보는지(한국어 한 줄)</summary>
    public required string Reason { get; init; }
    /// <summary>다른 앱과 함께 쓸 수 있다는 경고 등</summary>
    public string? Warning { get; init; }
    public long Size { get; init; }
    public int FileCount { get; init; }
    /// <summary>레지스트리: 값 수 + 하위 키 수</summary>
    public int ValueCount { get; init; }
    /// <summary>
    /// 함께 쓰는 폴더 · 키의 내용 표시(안에 든 이름들의 해시). 확인한 뒤 새 것이 들어왔는지 정리 직전에 견준다. 그 밖의 항목은 null.
    /// </summary>
    [JsonIgnore] public string? Contents { get; init; }
    /// <summary>안을 다 읽지 못함 — 무엇이 함께 옮겨지는지 모르므로 통째로 정리하지 않는다</summary>
    internal const string UnreadableContents = "?";

    [JsonIgnore] public bool IsRegistry => Kind == LeftoverKind.registryKey;
    /// <summary><paramref name="other"/>가 이 폴더 · 키 안에 있는지(자기 자신은 아님). 이 항목을 정리하면 함께 사라진다.</summary>
    public bool Holds(LeftoverItem other) => other.IsRegistry == IsRegistry && other.Location.Length > Location.Length
        && other.Location.StartsWith(Location.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    /// <summary>정확히 일치 · 경고 없음 · 관리자 불필요일 때만 기본 선택</summary>
    /// <summary>
    /// 고를 수 없는 이유(있으면 정리하지 않는다). 예: 이 앱의 서비스 · 드라이버가 아직 등록돼 있어 폴더를 지우면 부팅 · 실행 오류가 날 수 있다.
    /// </summary>
    public string? Blocked { get; init; }

    /// <summary>정확히 일치 · 경고 없음 · 관리자 불필요 · 막히지 않음일 때만 기본 선택</summary>
    [JsonIgnore] public bool SelectedByDefault => Confidence == LeftoverConfidence.exact && Warning is null && !RequiresAdmin && Blocked is null;
}

public sealed record LeftoverSkip(string Display, string Reason);

[JsonConverter(typeof(JsonStringEnumConverter<RemovalVerdict>))]
public enum RemovalVerdict
{
    /// <summary>앱이 목록에서 사라졌다(또는 Uninstall 키만 남고 제거 프로그램 · 설치 폴더가 없다)</summary>
    removed,
    /// <summary>아직 설치돼 있다 — 남은 흔적은 정리하지 않는다(찾기만은 미리보기로 가능)</summary>
    stillInstalled,
}

public sealed record LeftoverScanResult
{
    public required AppIdentity App { get; init; }
    public required DateTimeOffset ScannedAt { get; init; }
    public required RemovalVerdict Verdict { get; init; }
    public required IReadOnlyList<LeftoverItem> Items { get; init; }
    public IReadOnlyList<LeftoverSkip> Skipped { get; init; } = [];
    public TimeSpan Elapsed { get; init; }
    /// <summary>
    /// 앱은 아직 목록에 있지만 제거 프로그램 파일이 없어(고장) 흔적 정리만 하는 경우 — 스캐너가 레지스트리를 다시 읽어 확인했을 때만 true.
    /// 정리(<see cref="Cleaner.CleanLeftovers"/>)와 관리자 도우미는 이 값을 믿지 않고 다시 찾아 확인한다.
    /// </summary>
    [JsonIgnore] public bool CleanableAsBroken { get; init; }
    /// <summary>앱의 서비스 · 드라이버가 아직 등록돼 있음(폴더 항목은 막힘). 화면 안내용 서비스 이름.</summary>
    public IReadOnlyList<string> RegisteredServices { get; init; } = [];

    /// <summary>정리해도 되는 상태인지(제거됨, 또는 고장 난 앱의 흔적 정리)</summary>
    [JsonIgnore] public bool CanClean => Verdict == RemovalVerdict.removed || CleanableAsBroken;

    public LeftoverItem? Item(string id) => Items.FirstOrDefault(i => i.Id == id);
    /// <summary>기본 선택. 기본으로 고르지 않는 항목을 품은 폴더 · 키는 통째로 옮기면 그것까지 사라지므로 뺀다.</summary>
    public IReadOnlySet<string> DefaultSelection => Items
        .Where(i => i.SelectedByDefault && !Items.Any(o => !o.SelectedByDefault && i.Holds(o))).Select(i => i.Id).ToHashSet();
}

/// <summary>
/// 고른 흔적의 용량. <see cref="Cleaner.CleanLeftovers"/>처럼 위 폴더를 먼저 옮기고 그 안의 항목은 함께 간 것으로 보므로,
/// 고른 폴더 안에 든 항목은 다시 더하지 않는다. 고를 수 없는(막힌) 상위 폴더는 넘기지 않아야 한다 — 그 안의 항목은 따로 센다.
/// </summary>
public static class LeftoverSizes
{
    /// <summary>실제로 따로 옮겨지는 파일 · 폴더(고른 다른 폴더 안에 든 것과 레지스트리는 뺌)</summary>
    public static IReadOnlyList<LeftoverItem> Outermost(IEnumerable<LeftoverItem> selected)
    {
        var roots = new List<LeftoverItem>();
        foreach (var item in selected.Where(i => !i.IsRegistry && i.Blocked is null).OrderBy(i => i.Location.Length))
            if (!roots.Any(r => PathSyntax.IsSameOrUnder(item.Location, r.Location))) roots.Add(item);
        return roots;
    }

    public static long Total(IEnumerable<LeftoverItem> selected) => Outermost(selected).Sum(i => i.Size);
}

/// <summary>남은 흔적 정리 결과(항목마다)</summary>
public sealed record LeftoverOutcome(string Id, string Display, LeftoverKind Kind, bool RequiresAdmin, bool Done, string? Reason, long Bytes);

public sealed record LeftoverCleanReport
{
    public required IReadOnlyList<LeftoverOutcome> Outcomes { get; init; }
    /// <summary>레지스트리 백업(.reg) 경로. 지운 키가 없으면 null.</summary>
    public string? BackupPath { get; init; }
    public IReadOnlyList<string> PermanentlyDeleted { get; init; } = [];

    [JsonIgnore] public long TrashedBytes => Outcomes.Where(o => o.Done && o.Kind != LeftoverKind.registryKey).Sum(o => o.Bytes);
    [JsonIgnore] public int TrashedCount => Outcomes.Count(o => o.Done && o.Kind != LeftoverKind.registryKey);
    [JsonIgnore] public int RegistryDeleted => Outcomes.Count(o => o.Done && o.Kind == LeftoverKind.registryKey);
    [JsonIgnore] public int SkippedCount => Outcomes.Count(o => !o.Done);
}
