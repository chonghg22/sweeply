using System.Text.RegularExpressions;

namespace Sweeply.Core.Elevation;

/// <summary>
/// UAC 도우미(<c>sweeply-elevate.exe</c>) 안에서 요청 하나를 처리한다. 요청을 믿지 않는다:
/// <list type="number">
/// <item>세션 값이 이 연결의 인사와 같아야 한다(다른 연결 · 예전 요청을 다시 보내기 거부).</item>
/// <item>앱 정보는 길이 · 꼴만 받는다(이름 · 게시자는 제어 문자 없는 짧은 글, 제품 코드는 GUID, 키 이름에 <c>\</c> 없음).
///   설치 위치는 경로가 아니라 "힌트"다 — 스캐너가 앱 이름과 맞는 정해진 꼴(<c>Program Files\&lt;게시자&gt;\&lt;앱&gt;</c> …)일 때만 후보로 쓴다.</item>
/// <item>항목 ID는 <c>[frs]:[0-9a-f]{16}</c> 꼴만, 최대 500개. 경로는 받지 않는다. 항목마다 화면에서 본 판정(<see cref="SeenItem"/>)이 있어야 한다.</item>
/// <item>도우미가 관리자 영역을 <b>다시 찾고</b>(이 PC의 실제 위치 · 실제 앱 목록), 앱이 아직 설치돼 있으면 거부한다.</item>
/// <item>다시 찾은 결과에 같은 ID로 있고 확신도 · 경고가 화면에서 본 것과 같은 관리자 항목만 <see cref="Cleaner.CleanLeftovers"/>(같은 PathGuard · .reg 백업 · 휴지통 규칙)로 정리한다.</item>
/// <item>제거(<c>op: uninstall</c>): 앱 정보만 받고, HKLM Uninstall 키를 다시 읽어 명령을 직접 만든다(<see cref="MachineUninstallCommand"/>).</item>
/// </list>
/// </summary>
public sealed partial class ElevatedService
{
    private readonly LeftoverEnvironment _env;
    private readonly Func<AppInventoryResult>? _inventory;
    private readonly ITrasher? _trasher;
    private readonly MachineUninstallPolicy _policy;

    public ElevatedService(LeftoverEnvironment env) : this(env, null, null) { }

    internal ElevatedService(LeftoverEnvironment env, Func<AppInventoryResult>? inventory, ITrasher? trasher, MachineUninstallPolicy? policy = null)
    {
        _env = env;
        _inventory = inventory;
        _trasher = trasher;
        _policy = policy ?? MachineUninstallPolicy.Machine;
    }

    public const int MaxItems = 500;

    /// <summary>요청 공통 검사(버전 · 세션 · 앱 정보 꼴 · 할 일 종류). 문제없으면 null.</summary>
    private static string? CheckCommon(ElevationRequest? request, string expectedSession, string op)
    {
        if (request is null) return "요청을 읽을 수 없음";
        if (request.Version != ElevationWire.Version) return "요청 버전이 다름";
        if (!string.Equals(request.Session, expectedSession, StringComparison.Ordinal)) return "세션 값이 맞지 않음(다른 연결의 요청)";
        if (!string.Equals(request.Op, op, StringComparison.Ordinal)) return "요청 종류가 올바르지 않음";
        return Validate(request.App);
    }

    /// <summary>요청 종류에 따라 처리한다(도우미 본체가 부른다). 제거는 <paramref name="started"/>로 실행 직후 답을 한 번 더 보낸다.</summary>
    public ElevationReply Dispatch(ElevationRequest? request, string expectedSession, Action<ElevationReply>? started = null,
        CancellationToken stopWaiting = default) =>
        request?.Op == ElevationOps.Uninstall ? Uninstall(request, expectedSession, started, stopWaiting) : Handle(request, expectedSession);

    /// <summary>clean: 관리자 영역 남은 흔적을 다시 찾고, 다시 찾은 결과에 같은 ID로 있는 관리자 항목만 정리한다.</summary>
    public ElevationReply Handle(ElevationRequest? request, string expectedSession)
    {
        if (CheckCommon(request, expectedSession, ElevationOps.Clean) is { } bad) return Reject(bad);
        if (request!.ItemIds is null || request.ItemIds.Count == 0) return Reject("고른 항목이 없음");
        if (request.ItemIds.Count > MaxItems) return Reject("고른 항목이 너무 많음");
        foreach (var id in request.ItemIds)
            if (id is null || !LeftoverScanner.IdPattern().IsMatch(id)) return Reject("항목 ID가 아닌 값이 들어 있음(경로 등은 받지 않음)");
        if (ReadSeen(request) is not { } seen) return Reject("확인할 때 본 판정이 항목과 맞지 않음");

        // Win32 앱은 키 이름이 있어야 "사라졌는지" 판정할 수 있다(없으면 무조건 '제거됨'이 되는 길을 막는다)
        if (request.App.Source != AppSource.msix && request.App.KeyName is null) return Reject("앱의 레지스트리 키 이름이 없음");
        if (request.App.Source == AppSource.msix && request.App.PackageFamilyName is null) return Reject("스토어 앱의 패키지 이름이 없음");
        var inventory = (_inventory ?? (() => AppInventory.Scan(_env.Registry, includeMsix: _env.Registry.IsReal)))();
        // 요청한 키를 뺀 나머지 기록 가운데 이름이 같고 지금 살아 있는(제거 프로그램이 있는) 설치가 있으면 거부한다.
        // BrokenApp · 게시자 같은 요청 값은 보지 않는다(바꾸면 우회되므로). 요청한 키 자신의 고장 여부는 Presence · IsBroken이 다시 판정하고,
        // 이름을 조금 바꾼 요청은 스캐너가 살아 있는 다른 설치의 폴더 · 키를 Blocked로 막는다.
        var scanner = new LeftoverScanner(_env, () => inventory);
        if (scanner.LiveOtherInstalls(request.App, inventory).FirstOrDefault(l => string.Equals(l.Display, request.App.Name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } alive)
            return Reject($"같은 이름의 앱({alive.Display})이 아직 설치돼 있어 정리하지 않음");
        var fresh = scanner.Scan(request.App, new LeftoverScanner.Options
        {
            IncludeUser = false, IncludeAdmin = true, Measure = false, BrokenApp = request.BrokenApp,
        });
        // 고장 난 앱의 예외는 도우미가 그 앱 키의 제거 프로그램 파일이 없음을 다시 확인한 경우에만(CleanableAsBroken)
        if (!fresh.CanClean) return Reject("앱이 아직 설치돼 있어 정리하지 않음");
        var ids = request.ItemIds.ToHashSet(StringComparer.Ordinal);
        if (!ids.Any(id => fresh.Item(id) is { RequiresAdmin: true }))
            return Reject("다시 찾은 관리자 항목 중에 고른 ID가 없음");

        var cleaner = new Cleaner(_env, _trasher) { InventoryForLeftovers = _inventory };
        // 비교 기준은 방금 찾은 결과가 아니라 사용자가 확인할 때 본 판정이다 — 그 사이에 다른 앱의 데이터가 들어온 폴더는 건너뛴다
        var confirmed = fresh with
        {
            Items = fresh.Items.Where(i => seen.ContainsKey(i.Id))
                .Select(i => i with
                {
                    Kind = seen[i.Id].Kind, Confidence = seen[i.Id].Confidence, Warning = seen[i.Id].Warning, Contents = seen[i.Id].Contents,
                }).ToList(),
        };
        var report = cleaner.CleanLeftovers(ids, confirmed, admin: true);
        return new ElevationReply
        {
            Accepted = true,
            Outcomes = report.Outcomes.ToList(),
            BackupPath = report.BackupPath,
            PermanentlyDeleted = report.PermanentlyDeleted.ToList(),
        };
    }

    /// <summary>고른 ID마다 판정이 꼭 하나씩 있으면 그 목록, 아니면 null.</summary>
    private static Dictionary<string, SeenItem>? ReadSeen(ElevationRequest request)
    {
        var map = new Dictionary<string, SeenItem>(StringComparer.Ordinal);
        foreach (var s in request.Seen ?? [])
            if (s?.Id is null || !Enum.IsDefined(s.Kind) || !Enum.IsDefined(s.Confidence) || !map.TryAdd(s.Id, s)) return null;
        var ids = request.ItemIds!.ToHashSet(StringComparer.Ordinal);
        return map.Count == ids.Count && ids.All(map.ContainsKey) ? map : null;
    }

    /// <summary>
    /// uninstall: 모든 사용자 설치 앱의 Uninstall 키를 그 자리에서 다시 읽고, 요청의 이름 · 게시자와 같을 때만
    /// <see cref="MachineUninstallCommand.Build"/>로 명령을 만들어 셸 없이(<see cref="LaunchedProcess"/>, Job) 실행하고 자식까지 기다린다.
    /// </summary>
    public ElevationReply Uninstall(ElevationRequest? request, string expectedSession, Action<ElevationReply>? started = null,
        CancellationToken stopWaiting = default)
    {
        var (command, bad) = Prepare(request, expectedSession);
        if (command is null) return Reject(bad ?? "제거 명령을 만들 수 없음");
        // 실행할 exe와 경로의 모든 상위 폴더를 핸들로 고정하고(이름 바꾸기 · 쓰기 · 지우기 불가) 그 핸들로 권한을 다시 검사한 뒤,
        // 핸들의 최종 경로로 실행한다. 환경은 최소 · 고정 블록(시스템 PATH · 관리자 전용 TEMP), 현재 디렉터리는 고정한 exe 폴더.
        var (pin, pinError) = _policy.Pin(command.Executable);
        if (pin is null) return Reject(pinError ?? "제거 프로그램을 고정할 수 없음");
        LaunchedProcess process;
        using (pin)
        {
            if (_policy.ChildTemp() is not { } temp) return Reject("제거 프로그램에 줄 관리자 전용 임시 폴더를 만들 수 없음");
            try
            {
                process = LaunchedProcess.Start(pin.FinalPath, command.Arguments, ChildEnvironment.ToBlock(ChildEnvironment.Build(temp)), pin.Directory);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException or ArgumentException)
            {
                return Reject($"제거 프로그램을 실행하지 못함: {e.Message}");
            }
        }
        using (process)
        {
            try
            {
                started?.Invoke(new ElevationReply
                {
                    Accepted = true, Stage = "started", Pid = process.ProcessId, Display = command.Display, Quiet = command.Quiet,
                });
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // 앱이 기다리기를 그만뒀다 — 제거 프로그램은 그대로 둔다(끝내지 않는다)
            }
            try { process.WaitAsync(stopWaiting).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            return new ElevationReply
            {
                Accepted = true, Stage = "finished", Pid = process.ProcessId, Display = command.Display, Quiet = command.Quiet,
                ExitCode = process.HasExited ? process.ExitCode : null,
            };
        }
    }

    /// <summary>제거 요청을 검사하고 실행할 명령을 만든다(실행하지 않는다 — 시험이 그대로 쓴다).</summary>
    internal (MachineUninstallCommand? Command, string? Error) Prepare(ElevationRequest? request, string expectedSession)
    {
        if (CheckCommon(request, expectedSession, ElevationOps.Uninstall) is { } bad) return (null, bad);
        var app = request!.App;
        if (request.ItemIds is { Count: > 0 } || request.Seen is { Count: > 0 }) return (null, "제거 요청에는 항목 ID를 받지 않음");
        if (request.BrokenApp) return (null, "제거 요청에 고장 난 앱 표시는 쓰지 않음");
        if (app.Source is not (AppSource.win32Machine64 or AppSource.win32Machine32))
            return (null, "모든 사용자 설치 앱만 관리자 권한으로 제거함(이 사용자 앱 · 스토어 앱은 관리자가 필요 없음)");
        if (app.KeyName is not { Length: > 0 } key) return (null, "앱의 레지스트리 키 이름이 없음");
        var rec = AppInventory.ReadOne(_env.Registry, app.Source, key);
        if (rec is null) return (null, "레지스트리에 그 앱이 없음(이미 제거되었을 수 있음)");
        if (!string.Equals(rec.DisplayName?.Trim(), app.Name, StringComparison.Ordinal))
            return (null, "레지스트리의 앱 이름이 요청과 다름(다른 키는 실행하지 않음)");
        if (!string.Equals(rec.Publisher?.Trim() ?? "", app.Publisher ?? "", StringComparison.Ordinal))
            return (null, "레지스트리의 게시자가 요청과 다름(다른 키는 실행하지 않음)");
        if (rec.SystemComponent == 1 || !string.IsNullOrEmpty(rec.ParentKeyName))
            return (null, "시스템 구성 요소 · 업데이트 키는 제거하지 않음");
        return MachineUninstallCommand.Build(rec, _policy);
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
