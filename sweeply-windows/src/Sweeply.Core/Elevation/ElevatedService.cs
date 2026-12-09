using System.Text.RegularExpressions;

namespace Sweeply.Core.Elevation;

/// <summary>
/// UAC 도우미(<c>sweeply-elevate.exe</c>) 안에서 요청 하나를 처리한다. 요청을 믿지 않는다:
/// <list type="number">
/// <item>세션 값이 이 연결의 인사와 같아야 한다(다른 연결 · 예전 요청을 다시 보내기 거부).</item>
/// <item>앱 정보는 길이 · 꼴만 받는다(이름 · 게시자는 제어 문자 없는 짧은 글, 제품 코드는 GUID, 키 이름에 <c>\</c> 없음).
///   설치 위치는 경로가 아니라 "힌트"다 — 스캐너가 앱 이름과 맞는 정해진 꼴(<c>Program Files\&lt;게시자&gt;\&lt;앱&gt;</c> …)일 때만 후보로 쓴다.</item>
/// <item>항목 ID는 <c>[frs]:[0-9a-f]{16}</c> 꼴만, 최대 500개. 경로는 받지 않는다.</item>
/// <item>도우미가 관리자 영역을 <b>다시 찾고</b>(이 PC의 실제 위치 · 실제 앱 목록), 앱이 아직 설치돼 있으면 거부한다.</item>
/// <item>다시 찾은 결과에 같은 ID로 있는 관리자 항목만 <see cref="Cleaner.CleanLeftovers"/>(같은 PathGuard · .reg 백업 · 휴지통 규칙)로 정리한다.</item>
/// </list>
/// </summary>
public sealed partial class ElevatedService
{
    private readonly LeftoverEnvironment _env;
    private readonly Func<AppInventoryResult>? _inventory;
    private readonly ITrasher? _trasher;

    public ElevatedService(LeftoverEnvironment env) : this(env, null, null) { }

    internal ElevatedService(LeftoverEnvironment env, Func<AppInventoryResult>? inventory, ITrasher? trasher)
    {
        _env = env;
        _inventory = inventory;
        _trasher = trasher;
    }

    public const int MaxItems = 500;

    public ElevationReply Handle(ElevationRequest? request, string expectedSession)
    {
        if (request is null) return Reject("요청을 읽을 수 없음");
        if (request.Version != ElevationWire.Version) return Reject("요청 버전이 다름");
        if (!string.Equals(request.Session, expectedSession, StringComparison.Ordinal)) return Reject("세션 값이 맞지 않음(다른 연결의 요청)");
        if (Validate(request.App) is { } bad) return Reject(bad);
        if (request.ItemIds is null || request.ItemIds.Count == 0) return Reject("고른 항목이 없음");
        if (request.ItemIds.Count > MaxItems) return Reject("고른 항목이 너무 많음");
        foreach (var id in request.ItemIds)
            if (id is null || !LeftoverScanner.IdPattern().IsMatch(id)) return Reject("항목 ID가 아닌 값이 들어 있음(경로 등은 받지 않음)");

        var scanner = new LeftoverScanner(_env, _inventory);
        var fresh = scanner.Scan(request.App, new LeftoverScanner.Options { IncludeUser = false, IncludeAdmin = true, Measure = false });
        if (fresh.Verdict != RemovalVerdict.removed) return Reject("앱이 아직 설치돼 있어 정리하지 않음");
        var ids = request.ItemIds.ToHashSet(StringComparer.Ordinal);
        if (!ids.Any(id => fresh.Item(id) is { RequiresAdmin: true }))
            return Reject("다시 찾은 관리자 항목 중에 고른 ID가 없음");

        var cleaner = new Cleaner(_env, _trasher) { InventoryForLeftovers = _inventory };
        var report = cleaner.CleanLeftovers(ids, fresh, admin: true);
        return new ElevationReply
        {
            Accepted = true,
            Outcomes = report.Outcomes.ToList(),
            BackupPath = report.BackupPath,
            PermanentlyDeleted = report.PermanentlyDeleted.ToList(),
        };
    }

    private static ElevationReply Reject(string why) => new() { Accepted = false, Error = why };

    /// <summary>앱 정보의 꼴 검사. 문제없으면 null.</summary>
    internal static string? Validate(AppIdentity? app)
    {
        if (app is null) return "앱 정보가 없음";
        if (!ShortText(app.Name, 256, required: true)) return "앱 이름이 올바르지 않음";
        if (!ShortText(app.Publisher, 256)) return "게시자가 올바르지 않음";
        if (!ShortText(app.Version, 64)) return "버전이 올바르지 않음";
        if (app.ProductCode is not null && !GuidPattern().IsMatch(app.ProductCode)) return "제품 코드가 GUID가 아님";
        if (app.KeyName is not null && (!ShortText(app.KeyName, 256, required: true) || app.KeyName.Contains('\\'))) return "키 이름이 올바르지 않음";
        if (app.PackageFamilyName is not null && (!ShortText(app.PackageFamilyName, 256, required: true)
                                                  || app.PackageFamilyName.IndexOfAny(['\\', '/', ':']) >= 0)) return "패키지 이름이 올바르지 않음";
        if (app.InstallLocation is not null)
        {
            if (!ShortText(app.InstallLocation, PathSyntax.MaxPathLength)) return "설치 위치 힌트가 올바르지 않음";
            if (!PathSyntax.TryNormalize(app.InstallLocation.Trim().Trim('"'), out _, out var rej)) return "설치 위치 힌트가 올바르지 않음: " + rej.Describe();
        }
        if (!Enum.IsDefined(app.Source)) return "출처가 올바르지 않음";
        return null;
    }

    private static bool ShortText(string? s, int max, bool required = false)
    {
        if (s is null) return !required;
        if (s.Length == 0) return !required;
        return s.Length <= max && !s.Any(char.IsControl);
    }

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex GuidPattern();
}
