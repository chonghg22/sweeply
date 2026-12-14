using Sweeply.Core;
using Sweeply.Core.PcCare;

namespace Sweeply.Scan;

/// <summary>PC 관리 읽기 결과의 사람용 출력</summary>
internal static class PcCareText
{
    private static string D(DateTimeOffset? t) => t is { } v ? v.LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "-";

    public static void Startup(StartupScanResult r, TextWriter o)
    {
        o.WriteLine($"시작 프로그램 {r.ScannedAt:yyyy-MM-dd HH:mm} (읽기 전용)");
        foreach (var g in r.Items.GroupBy(i => i.Source))
        {
            o.WriteLine();
            o.WriteLine($"[{g.Key}] {g.First().Location}");
            foreach (var i in g)
            {
                string state = i.State switch
                {
                    StartupState.disabled => $"끔({D(i.DisabledAt)})",
                    StartupState.notApplicable => "한 번",
                    _ => "켬",
                };
                string flags = (i.RequiresAdmin ? " · 관리자 필요" : "") + (i.CanToggle ? "" : " · 바꿀 수 없음");
                o.WriteLine($"  {state,-20} {i.Name}  — {i.Publisher ?? "게시자 모름"}{flags}");
                o.WriteLine($"      {i.Command}");
                if (i.Note is not null) o.WriteLine($"      ※ {i.Note}");
            }
        }
        foreach (var u in r.Unreadable) o.WriteLine($"읽지 못함: {u}");
        o.WriteLine();
        o.WriteLine($"{r.Items.Count}개 · 켬 {r.Items.Count(i => i.Enabled)} · 끔 {r.Items.Count(i => !i.Enabled)} · 바꿀 수 있음 {r.Items.Count(i => i.CanToggle)}");
        o.WriteLine(r.ImpactNote);
    }

    public static void Tasks(ScheduledTaskScanResult r, bool all, TextWriter o)
    {
        o.WriteLine($"예약 작업 {r.ScannedAt:yyyy-MM-dd HH:mm} (읽기 전용)");
        if (r.Error is not null) { o.WriteLine($"오류: {r.Error}"); return; }
        foreach (var t in r.Tasks.Where(t => all || !t.IsSystem).OrderBy(t => t.IsSystem).ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
        {
            o.WriteLine($"{(t.Enabled ? "사용" : "사용 안 함"),-6} {(t.IsSystem ? "[시스템] " : "")}{t.Path}");
            o.WriteLine($"       트리거: {(t.Triggers.Count == 0 ? "-" : string.Join(" / ", t.Triggers))}");
            o.WriteLine($"       실행: {t.Executable ?? string.Join(", ", t.Actions.Select(a => a.Path ?? a.ClassId ?? a.Kind))}  · 게시자 {t.Publisher ?? t.Author ?? "모름"}");
            o.WriteLine($"       계정: {t.RunAs ?? t.RunAsGroup ?? "모름"}{(t.RunLevel is null ? "" : " · " + t.RunLevel)} · {(t.CanToggle ? "켜고 끌 수 있음" : t.Note)}");
        }
        o.WriteLine();
        o.WriteLine($"{r.Tasks.Count}개 · 사용자 작업 {r.Tasks.Count(t => !t.IsSystem)} · Windows 시스템 작업 {r.Tasks.Count(t => t.IsSystem)}(끄지 않음{(all ? "" : ", --all로 보기")})");
        if (r.Unreadable.Count > 0) o.WriteLine($"읽지 못한 폴더 {r.Unreadable.Count}개(관리자 권한 필요 등)");
    }

    public static void Health(DiskHealthReport r, TextWriter o)
    {
        o.WriteLine($"디스크 건강 {r.ScannedAt:yyyy-MM-dd HH:mm} (읽기 전용)");
        if (r.Error is not null) o.WriteLine($"오류: {r.Error}");
        foreach (var d in r.Disks)
        {
            o.WriteLine($"  {d.Name} ({d.MediaType} · {d.BusType} · {(d.SizeBytes is { } s ? Format.Bytes(s) : "?")}) — {d.Health} [{string.Join(", ", d.OperationalStatus)}]");
            o.WriteLine($"      전원 켜진 시간: {(d.PowerOnHours is { } h ? $"{h:N0}시간" : "알 수 없음")} · 마모: {(d.WearPercent is { } w ? w + "%" : "알 수 없음")}"
                        + (d.CountersNote is null ? "" : $"  ({d.CountersNote})"));
        }
    }

    public static void SysInfo(SystemInfo s, TextWriter o)
    {
        o.WriteLine($"OS      {s.OsName} {s.OsVersion} (빌드 {s.OsBuild}, {s.Architecture})");
        o.WriteLine($"설치일  {D(s.InstalledAt)}");
        o.WriteLine($"CPU     {s.Cpu} · 논리 프로세서 {s.LogicalProcessors}개");
        o.WriteLine($"RAM     {(s.RamBytes is { } t ? Format.Bytes(t) : "?")} (사용 가능 {(s.RamAvailableBytes is { } a ? Format.Bytes(a) : "?")})");
        foreach (var g in s.Gpus) o.WriteLine($"GPU     {g.Name} · 드라이버 {g.DriverVersion} ({g.DriverDate}){(g.MemoryBytes is { } m ? " · " + Format.Bytes(m) : "")}");
        o.WriteLine($"메인보드 {s.BoardManufacturer} {s.BoardProduct} · 시스템 {s.SystemManufacturer} {s.SystemModel}");
        o.WriteLine($"BIOS    {s.BiosVendor} {s.BiosVersion} ({s.BiosDate})");
    }

    public static void Crashes(CrashHistory r, TextWriter o)
    {
        o.WriteLine($"블루스크린 기록 {r.ScannedAt:yyyy-MM-dd HH:mm} (읽기 전용)");
        if (r.Error is not null) o.WriteLine($"오류: {r.Error}");
        if (r.Crashes.Count == 0) o.WriteLine("  이벤트 로그에 남은 블루스크린이 없습니다.");
        foreach (var c in r.Crashes)
            o.WriteLine($"  {D(c.Time)}  {c.Code} {c.CodeName}  [{c.Source}]{(c.DumpPath is null ? "" : "  덤프 " + c.DumpPath)}");
        if (r.UnexpectedRestarts.Count > 0)
            o.WriteLine($"원인 코드 없이 갑자기 꺼짐(전원 끊김 등) {r.UnexpectedRestarts.Count}번, 최근 {D(r.UnexpectedRestarts[0])}");
        foreach (var d in r.Minidumps) o.WriteLine($"  덤프 {d.Path} · {Format.Bytes(d.Size)} · {D(d.Modified)}");
        if (r.MinidumpNote is not null) o.WriteLine(r.MinidumpNote);
        if (r.MemoryDump is { } m) o.WriteLine($"전체 메모리 덤프 {m.Path} · {Format.Bytes(m.Size)} · {D(m.Modified)}");
    }

    public static void Usage(UsageHistory r, TextWriter o)
    {
        o.WriteLine($"컴퓨터 사용 시간 — 최근 {r.Days}일 (읽기 전용)");
        if (r.Error is not null) o.WriteLine($"오류: {r.Error}");
        o.WriteLine($"마지막 부팅 이후 {(int)r.SinceBoot.TotalHours}시간 {r.SinceBoot.Minutes}분");
        foreach (var d in r.Daily.Where(d => d.OnTime > TimeSpan.Zero).Take(14))
            o.WriteLine($"  {d.Date:yyyy-MM-dd}  {(int)d.OnTime.TotalHours,2}시간 {d.OnTime.Minutes,2}분");
        o.WriteLine("최근 이벤트:");
        foreach (var e in r.Events.Take(15)) o.WriteLine($"  {D(e.Time)}  {e.Kind,-18} {e.Source}");
        o.WriteLine(r.Note);
    }

    public static void Dns(DnsReport r, TextWriter o)
    {
        o.WriteLine($"DNS · hosts 점검 {r.ScannedAt:yyyy-MM-dd HH:mm} (읽기 전용 — 고치지 않음)");
        foreach (var a in r.Adapters)
        {
            o.WriteLine($"  {a.Name} ({a.Description}) · 게이트웨이 {string.Join(", ", a.Gateways)}");
            foreach (var s in a.Servers) o.WriteLine($"      DNS {s.Address,-28} {s.Kind}{(s.Provider is null ? "" : " · " + s.Provider)}");
        }
        o.WriteLine($"hosts ({r.HostsPath}): 기본 외 항목 {r.HostsEntries.Count}개{(r.HostsError is null ? "" : " — " + r.HostsError)}");
        foreach (var h in r.HostsEntries) o.WriteLine($"  {h.Line,4}줄  {h.Address,-16} {string.Join(' ', h.Names)}  — {h.Note}");
    }
}
