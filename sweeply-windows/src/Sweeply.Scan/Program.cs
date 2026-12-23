using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sweeply.Core;
using Sweeply.Core.PcCare;

namespace Sweeply.Scan;

/// <summary>
/// sweeply-scan — 읽기 전용 스캔 CLI. 무엇도 지우거나 옮기지 않는다(Cleaner를 부르지 않는다. 시험 SafetyRulesTests가 확인).
/// <code>
/// sweeply-scan junk  [--json]
/// sweeply-scan large [--json] [--min-mb 100] [--root &lt;프로필 안 폴더&gt;] [--limit 50]
/// sweeply-scan apps  [--json] [--no-msix]
/// sweeply-scan leftovers --app <앱 이름 또는 ID> [--json]
/// sweeply-scan startup|tasks|health|sysinfo|bsod|uptime|dns [--json]
/// sweeply-scan storage [--json] [--drive C] [--no-junk] [--time-limit 초] [--save-cache]
/// </code>
/// </summary>
public static class Program
{
    public const string Usage = """
        sweeply-scan — Sweeply 읽기 전용 스캔(아무것도 지우지 않음)

        사용법:
          sweeply-scan junk  [--json]
          sweeply-scan large [--json] [--min-mb 100] [--root <프로필 안 폴더>] [--limit 50] [--video]
              --video: 동영상 확장자(.mp4 · .mkv · .mov …)만
          sweeply-scan apps  [--json] [--no-msix]
          sweeply-scan leftovers --app <앱 이름 또는 ID> [--json]
              앱의 남은 흔적을 찾기만 한다. 설치된 앱이면 "아직 설치됨"과 함께 지금 그 앱이 쓰는 곳을 보여 준다.
          sweeply-scan storage [--json] [--drive C] [--no-junk] [--time-limit 초] [--save-cache] [--normal-priority]
              저장 공간 분석: 드라이브 사용량을 분류(앱 · 개발 도구 · 시스템 · 앱 데이터 · 내 파일 · 정리 가능 · 알 수 없음).
              정션 · 링크 · 다른 볼륨은 따라가지 않고, 읽지 못한 폴더는 '알 수 없음'에 들어간다.
              --no-junk: 스마트 스캔(정리 가능)을 같이 돌리지 않음 · --time-limit: 그 시간이 지나면 부분 결과
              --normal-priority: 백그라운드 I/O 우선순위를 쓰지 않음(더 빠르지만 다른 작업과 디스크를 다툼)
              --save-cache: 앱이 먼저 보여 줄 캐시(%LOCALAPPDATA%\Sweeply\storage)에 저장

        PC 관리(읽기만 — 켜기 · 끄기는 앱에서):
          sweeply-scan startup [--json]        시작 프로그램(Run · RunOnce · 시작 폴더, 켬/끔 상태)
          sweeply-scan tasks   [--json] [--all] 예약 작업(--all: Windows 시스템 작업도 보여 줌)
          sweeply-scan health  [--json]        디스크 건강 · 전원 켜진 시간
          sweeply-scan sysinfo [--json]        OS · CPU · RAM · GPU · 메인보드
          sweeply-scan bsod    [--json]        블루스크린 기록 · 덤프 목록
          sweeply-scan uptime  [--json] [--days 30]  컴퓨터 사용 시간(부팅 · 종료 · 절전)
          sweeply-scan dns     [--json]        DNS 서버 · hosts 점검
          sweeply-scan --version
        """;

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            return Run(args, Console.Out, Console.Error);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine($"오류: {e.Message}");
            return 2;
        }
    }

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            stdout.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        if (args[0] is "--version" or "-v")
        {
            stdout.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");
            return 0;
        }
        var opts = Options.Parse(args.Skip(1));
        if (opts.Error is not null)
        {
            stderr.WriteLine($"오류: {opts.Error}");
            stderr.WriteLine(Usage);
            return 2;
        }
        var loc = UserLocations.Current;
        switch (args[0])
        {
            case "junk":
            {
                var result = new JunkScanner(loc).Scan();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(JunkReport.From(result), ScanJson.Relaxed.JunkReport));
                else WriteJunk(result, stdout);
                return 0;
            }
            case "large":
            {
                string? root = opts.Root;
                var result = new LargeFileScanner(loc, root, opts.MinMb * 1000L * 1000L).Scan();
                if (opts.Video) result = result with { Files = result.Files.Where(f => f.IsVideo).ToList() };
                if (opts.Limit > 0 && result.Files.Count > opts.Limit) result = result with { Files = result.Files.Take(opts.Limit).ToList() };
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.LargeFileScanResult));
                else WriteLarge(result, stdout);
                return 0;
            }
            case "apps":
            {
                var result = AppInventory.Scan(includeMsix: !opts.NoMsix);
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.AppInventoryResult));
                else WriteApps(result, stdout);
                return 0;
            }
            case "leftovers":
            {
                if (opts.App is null) { stderr.WriteLine("오류: --app <앱 이름 또는 ID>가 필요함"); return 2; }
                var apps = AppInventory.Scan(includeMsix: true).Apps;
                var matches = apps.Where(a => a.Id.Equals(opts.App, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0) matches = apps.Where(a => a.Name.Equals(opts.App, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0) matches = apps.Where(a => a.Name.Contains(opts.App, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1)
                {
                    stderr.WriteLine(matches.Count == 0 ? $"오류: '{opts.App}' 앱을 찾지 못함" : $"오류: '{opts.App}'에 맞는 앱이 {matches.Count}개 — ID로 고르세요:");
                    foreach (var m in matches.Take(20)) stderr.WriteLine($"  {m.Id}  {m.Name}");
                    return 2;
                }
                var result = new LeftoverScanner(LeftoverEnvironment.Current).Scan(AppIdentity.From(matches[0]),
                    new LeftoverScanner.Options { IncludeAdmin = false });
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.LeftoverScanResult));
                else WriteLeftovers(result, stdout);
                return 0;
            }
            case "startup":
            {
                var result = new StartupScanner().Scan();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.StartupScanResult));
                else PcCareText.Startup(result, stdout);
                return 0;
            }
            case "tasks":
            {
                var result = new ScheduledTaskScanner().Scan();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.ScheduledTaskScanResult));
                else PcCareText.Tasks(result, opts.All, stdout);
                return result.Error is null ? 0 : 1;
            }
            case "health":
            {
                var result = DiskHealthReader.Read();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.DiskHealthReport));
                else PcCareText.Health(result, stdout);
                return result.Error is null ? 0 : 1;
            }
            case "sysinfo":
            {
                var result = SystemInfoReader.Read();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.SystemInfo));
                else PcCareText.SysInfo(result, stdout);
                return 0;
            }
            case "bsod":
            {
                var result = CrashHistoryReader.Read();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.CrashHistory));
                else PcCareText.Crashes(result, stdout);
                return result.Error is null ? 0 : 1;
            }
            case "uptime":
            {
                var result = UsageHistoryReader.Read(opts.Days);
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.UsageHistory));
                else PcCareText.Usage(result, stdout);
                return result.Error is null ? 0 : 1;
            }
            case "dns":
            {
                var result = DnsChecker.Read();
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(result, ScanJson.Relaxed.DnsReport));
                else PcCareText.Dns(result, stdout);
                return 0;
            }
            case "storage":
            {
                string root = opts.Drive is { } d ? char.ToUpperInvariant(d[0]) + @":\" : Sweeply.Core.Storage.StorageAnalyzer.SystemRoot;
                if (opts.Drive is { } dd && !(dd.Length is 1 or 2 && char.IsAsciiLetter(dd[0]) && (dd.Length == 1 || dd[1] == ':')))
                {
                    stderr.WriteLine("오류: --drive는 드라이브 문자(예: C)");
                    return 2;
                }
                var walkOptions = new Sweeply.Core.Storage.StorageWalker.Options
                {
                    TimeLimit = opts.TimeLimit > 0 ? TimeSpan.FromSeconds(opts.TimeLimit) : null,
                    LowPriority = !opts.NormalPriority,
                    RescuePaths = Sweeply.Core.Storage.StorageAnalyzer.PackageFolders(),
                };
                var scan = Sweeply.Core.Storage.StorageAnalyzer.Walk(root, walkOptions);
                if (opts.SaveCache) new Sweeply.Core.Storage.StorageCache().Save(scan);
                var junk = opts.NoJunk ? null : new JunkScanner(loc).Scan();
                var apps = AppInventory.Scan(includeMsix: false).Apps;
                var report = Sweeply.Core.Storage.StorageAnalyzer.Classify(scan, apps, junk);
                if (opts.Json) stdout.WriteLine(JsonSerializer.Serialize(report, ScanJson.Relaxed.StorageReport));
                else WriteStorage(report, stdout);
                return 0;
            }
            default:
                stderr.WriteLine($"오류: 모르는 명령 '{args[0]}'");
                stderr.WriteLine(Usage);
                return 2;
        }
    }

    internal sealed record Options(bool Json, long MinMb, string? Root, int Limit, bool NoMsix, string? Error, string? App = null,
        bool Video = false, bool All = false, int Days = 30, string? Drive = null, bool NoJunk = false, int TimeLimit = 0, bool SaveCache = false, bool NormalPriority = false)
    {
        public static Options Parse(IEnumerable<string> args)
        {
            bool json = false, noMsix = false, video = false, all = false, noJunk = false, saveCache = false, normalPriority = false;
            int days = 30, timeLimit = 0;
            string? drive = null;
            long minMb = 100;
            int limit = 50;
            string? root = null, app = null;
            var list = args.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                switch (list[i])
                {
                    case "--json": json = true; break;
                    case "--no-msix": noMsix = true; break;
                    case "--video": video = true; break;
                    case "--all": all = true; break;
                    case "--no-junk": noJunk = true; break;
                    case "--save-cache": saveCache = true; break;
                    case "--normal-priority": normalPriority = true; break;
                    case "--drive" when i + 1 < list.Count: drive = list[++i]; break;
                    case "--time-limit" when i + 1 < list.Count && int.TryParse(list[i + 1], out var tl) && tl is > 0 and <= 86400: timeLimit = tl; i++; break;
                    case "--days" when i + 1 < list.Count && int.TryParse(list[i + 1], out var d) && d is > 0 and <= 365: days = d; i++; break;
                    case "--min-mb" when i + 1 < list.Count && long.TryParse(list[i + 1], out var m) && m > 0: minMb = m; i++; break;
                    case "--limit" when i + 1 < list.Count && int.TryParse(list[i + 1], out var l) && l >= 0: limit = l; i++; break;
                    case "--root" when i + 1 < list.Count: root = list[++i]; break;
                    case "--app" when i + 1 < list.Count: app = list[++i]; break;
                    default: return new(json, minMb, root, limit, noMsix, $"모르는 옵션 또는 값이 없음: {list[i]}");
                }
            }
            return new(json, minMb, root, limit, noMsix, null, app, video, all, days, drive, noJunk, timeLimit, saveCache, normalPriority);
        }
    }

    private static void WriteJunk(JunkScanResult r, TextWriter o)
    {
        var report = JunkReport.From(r);
        o.WriteLine($"정크 스캔 {r.ScannedAt:yyyy-MM-dd HH:mm} (읽기 전용)");
        o.WriteLine();
        o.WriteLine($"{"분류",-24} {"합계",10} {"지울 수 있음",12} {"기본 선택",10}  항목");
        foreach (var c in report.Categories)
            o.WriteLine($"{c.Title,-24} {Format.Bytes(c.TotalBytes),10} {Format.Bytes(c.RemovableBytes),12} {Format.Bytes(c.DefaultSelectedBytes),10}  {c.ItemCount}");
        o.WriteLine();
        o.WriteLine($"지울 수 있음 합계 {Format.Bytes(report.RemovableBytes)} · 기본 선택(안전) {Format.Bytes(report.DefaultSelectedBytes)}");
        foreach (var item in r.Items.OrderByDescending(i => i.Size).Take(15))
            o.WriteLine($"  {item.Safety.Title(),-3} {Format.Bytes(item.Size),10}  {item.Category.Title()} · {item.Name}  ({item.DisplayPath})");
        if (r.Unreadable.Count > 0) o.WriteLine($"읽지 못한 곳 {r.Unreadable.Count}개(관리자 권한 필요 등)");
        if (r.SkippedRoots.Count > 0) o.WriteLine($"정션 · 링크라 쓰지 않은 폴더 {r.SkippedRoots.Count}개");
    }

    private static void WriteLarge(LargeFileScanResult r, TextWriter o)
    {
        o.WriteLine($"큰 파일({Format.Bytes(r.MinimumSize)} 이상) · {r.Root} (읽기 전용)");
        foreach (var f in r.Files) o.WriteLine($"{Format.Bytes(f.Size),10}  {f.Id}");
        o.WriteLine($"{r.Files.Count}개 · 건너뛴 정션 · 링크 · OneDrive {r.Skipped.Count}개");
    }

    private static void WriteLeftovers(LeftoverScanResult r, TextWriter o)
    {
        o.WriteLine($"남은 흔적 찾기 · {r.App.Name} ({r.App.Publisher}) · {r.Elapsed.TotalSeconds:0.0}초 (읽기 전용)");
        if (r.Verdict == RemovalVerdict.stillInstalled)
            o.WriteLine("앱이 아직 설치돼 있습니다 — 아래는 지금 이 앱이 쓰는 곳이고, Sweeply는 제거 전에는 정리하지 않습니다.");
        foreach (var g in r.Items.GroupBy(i => (i.RequiresAdmin, i.Confidence)))
        {
            o.WriteLine();
            o.WriteLine($"[{(g.Key.RequiresAdmin ? "관리자 필요 · " : "")}{g.Key.Confidence switch { LeftoverConfidence.exact => "정확히 일치", LeftoverConfidence.nameOnly => "이름만 비슷", _ => "함께 쓰는 곳" }}]");
            foreach (var i in g)
                o.WriteLine($"  {(r.DefaultSelection.Contains(i.Id) ? "[v]" : "[ ]")} {(i.IsRegistry ? "" : Format.Bytes(i.Size)),9}  {i.Display}  — {i.Reason}{(i.Warning is null ? "" : " ⚠ " + i.Warning)}");
        }
        if (r.Skipped.Count > 0)
        {
            o.WriteLine();
            o.WriteLine("[건너뜀]");
            foreach (var s in r.Skipped) o.WriteLine($"  {s.Display} — {s.Reason}");
        }
        o.WriteLine();
        o.WriteLine($"{r.Items.Count}개 · 기본 선택 {r.DefaultSelection.Count}개");
    }

    private static void WriteStorage(Sweeply.Core.Storage.StorageReport r, TextWriter o)
    {
        string S(long b) => Sweeply.Core.Storage.StorageText.Size(b);
        o.WriteLine($"저장 공간 분석 {r.Root} · {r.ScannedAt:yyyy-MM-dd HH:mm} · {r.Elapsed.TotalSeconds:0.0}초{(r.IsPartial ? " · 부분 결과" : "")} (읽기 전용)");
        o.WriteLine($"사용 {S(r.UsedBytes)} / 전체 {S(r.TotalBytes)} · 남은 공간 {S(r.FreeBytes)} · 잰 폴더 합계 {S(r.MeasuredBytes)} · 파일 {r.FileCount:N0}개 · 폴더 {r.DirectoryCount:N0}개");
        o.WriteLine();
        foreach (var c in r.Categories)
        {
            o.WriteLine($"{c.Title,-16} {S(c.Bytes),10}  {c.Summary}");
            foreach (var g in c.Groups)
                o.WriteLine($"    {S(g.Bytes),10}  {g.Name}{(g.IsEstimate ? " (추정)" : "")}{(g.Note is null ? "" : "  — " + g.Note)}");
        }
        o.WriteLine();
        o.WriteLine("여유가 적은 이유:");
        foreach (var c in r.Causes) o.WriteLine($"  · {c.Title} — {c.Detail}");
        o.WriteLine();
        o.WriteLine("드라이브 바로 아래 폴더:");
        foreach (var f in r.RootFolders) o.WriteLine($"  {S(f.Bytes),10}  {f.Name}{(f.Denied ? " (읽지 못함)" : f.DeniedInside > 0 ? $" (안에서 읽지 못한 폴더 {f.DeniedInside:N0}개)" : "")}");
        o.WriteLine($"읽지 못한 폴더 {r.UnreadableCount:N0}개 · 따라가지 않은 링크 {r.LinkCount:N0}개 · 하드 링크로 한 번만 센 크기 {S(r.HardLinkDuplicateBytes)}");
        foreach (var n in r.Notes) o.WriteLine($"참고: {n}");
    }

    private static void WriteApps(AppInventoryResult r, TextWriter o)
    {
        foreach (var a in r.Apps)
            o.WriteLine($"{a.Source,-15} {a.UninstallKind,-12} {a.Name} {a.Version}");
        o.WriteLine($"{r.Apps.Count}개 (Win32 {r.Apps.Count(a => a.Source != AppSource.msix)}, MSIX {r.Apps.Count(a => a.Source == AppSource.msix)})");
    }
}

/// <summary>junk --json 출력: 분류별 합계 + 항목.</summary>
public sealed record JunkReport
{
    public sealed record CategorySummary(JunkCategory Id, string Title, string Summary, long TotalBytes, long RemovableBytes,
        long DefaultSelectedBytes, int ItemCount);

    public required DateTimeOffset ScannedAt { get; init; }
    public required string Version { get; init; }
    public bool ReadOnly => true;
    public required long RemovableBytes { get; init; }
    public required long DefaultSelectedBytes { get; init; }
    public required IReadOnlyList<CategorySummary> Categories { get; init; }
    public required IReadOnlyList<JunkItemView> Items { get; init; }
    public required IReadOnlyList<string> Unreadable { get; init; }
    public required IReadOnlyList<SkippedRoot> SkippedRoots { get; init; }

    /// <summary>출력용 항목(지울 경로 목록은 개수만 — 출력이 커지지 않게)</summary>
    public sealed record JunkItemView(string Id, JunkCategory Category, string Name, string DisplayPath, Safety Safety,
        string? Note, long Size, int FileCount, int TargetCount, bool Removable, bool SelectedByDefault);

    public static JunkReport From(JunkScanResult r) => new()
    {
        ScannedAt = r.ScannedAt,
        Version = typeof(JunkReport).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
        RemovableBytes = r.Items.Where(i => i.IsRemovable).Sum(i => i.Size),
        DefaultSelectedBytes = r.Items.Where(i => i.IsSelectedByDefault).Sum(i => i.Size),
        Categories = Enum.GetValues<JunkCategory>().Select(c =>
        {
            var items = r.ItemsIn(c).ToList();
            return new CategorySummary(c, c.Title(), c.Summary(), items.Sum(i => i.Size),
                items.Where(i => i.IsRemovable).Sum(i => i.Size), items.Where(i => i.IsSelectedByDefault).Sum(i => i.Size), items.Count);
        }).Where(c => c.ItemCount > 0).ToList(),
        Items = r.Items.Select(i => new JunkItemView(i.Id, i.Category, i.Name, i.DisplayPath, i.Safety, i.Note, i.Size, i.FileCount,
            i.Targets.Count, i.IsRemovable, i.IsSelectedByDefault)).ToList(),
        Unreadable = r.Unreadable,
        SkippedRoots = r.SkippedRoots,
    };
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JunkReport))]
[JsonSerializable(typeof(LargeFileScanResult))]
[JsonSerializable(typeof(AppInventoryResult))]
[JsonSerializable(typeof(LeftoverScanResult))]
[JsonSerializable(typeof(StartupScanResult))]
[JsonSerializable(typeof(ScheduledTaskScanResult))]
[JsonSerializable(typeof(DiskHealthReport))]
[JsonSerializable(typeof(SystemInfo))]
[JsonSerializable(typeof(CrashHistory))]
[JsonSerializable(typeof(UsageHistory))]
[JsonSerializable(typeof(DnsReport))]
[JsonSerializable(typeof(Sweeply.Core.Storage.StorageReport))]
internal sealed partial class ScanJson : JsonSerializerContext
{
    /// <summary>한글을 이스케이프하지 않는 출력용</summary>
    public static ScanJson Relaxed { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
