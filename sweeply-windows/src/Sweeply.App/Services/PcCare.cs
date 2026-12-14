using System.IO;
using Sweeply.Core.PcCare;

namespace Sweeply.App.Services;

/// <summary>
/// PC 관리 화면이 쓰는 엔진 입구(시작 프로그램 · 예약 작업 · PC 상태 · 블루스크린 · DNS · 시스템 정보).
/// 바꾸는 것은 켬/끔 두 가지와 그 되돌리기뿐이고, 입구는 "스캔 결과 + 항목 ID"(되돌리기는 기록 ID)다.
/// 실제 구현은 <see cref="CorePcCare"/> 하나이며, 엔진의 검사(StartupApproved 값만 · 정규 작업 경로 · 시스템 작업 · 실행 계정 소유권)를
/// 그대로 거친다. 화면은 <see cref="StartupItem.CanToggle"/> · <see cref="ScheduledTaskItem.CanToggle"/>이 거짓인 항목의 스위치를 막지만,
/// 막지 못해도 엔진이 다시 거부한다.
/// </summary>
public interface IPcCareEngine
{
    StartupScanResult ScanStartup();
    ChangeOutcome SetStartupEnabled(StartupScanResult scan, string itemId, bool enable);

    ScheduledTaskScanResult ScanTasks();
    ChangeOutcome SetTaskEnabled(ScheduledTaskScanResult scan, string taskId, bool enable);

    /// <summary>되돌릴 수 있는 바꾸기(새것이 앞)</summary>
    IReadOnlyList<ChangeRecord> Undoable(ChangeKind kind);
    /// <summary>기록 하나를 원래대로. 엔진이 지금 값이 기록과 같은지 · 항목이 여전히 바꿀 수 있는지 다시 본다.</summary>
    ChangeOutcome Undo(ChangeKind kind, string changeId);

    DiskHealthReport ReadDiskHealth();
    UsageHistory ReadUsage(int days);
    CrashHistory ReadCrashes();
    DnsReport ReadDns();
    SystemInfo ReadSystemInfo();
}

/// <summary>Sweeply.Core.PcCare를 그대로 부르는 구현. 시험은 가짜 시작 프로그램 뿌리 · 시험 작업 폴더 · 임시 기록 파일을 넣는다.</summary>
public sealed class CorePcCare : IPcCareEngine
{
    private readonly StartupRoots _roots;
    private readonly string _taskRoot;
    private readonly string? _systemPrefix;
    private readonly ChangeJournal _journal;

    public CorePcCare(StartupRoots? roots = null, string taskRoot = "\\", string? systemPrefix = null, ChangeJournal? journal = null)
    {
        _roots = roots ?? StartupRoots.Current;
        _taskRoot = taskRoot;
        _systemPrefix = systemPrefix;
        _journal = journal ?? ChangeJournal.Default;
    }

    public StartupScanResult ScanStartup() => new StartupScanner(_roots).Scan();

    public ChangeOutcome SetStartupEnabled(StartupScanResult scan, string itemId, bool enable) =>
        new StartupManager(_journal).SetEnabled(scan, itemId, enable);

    public ScheduledTaskScanResult ScanTasks() => new ScheduledTaskScanner(_taskRoot, _systemPrefix).Scan();

    public ChangeOutcome SetTaskEnabled(ScheduledTaskScanResult scan, string taskId, bool enable) =>
        new ScheduledTaskManager(_journal).SetEnabled(scan, taskId, enable);

    public IReadOnlyList<ChangeRecord> Undoable(ChangeKind kind)
    {
        try { return _journal.Undoable().Where(r => r.Kind == kind).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public ChangeOutcome Undo(ChangeKind kind, string changeId) => kind switch
    {
        ChangeKind.startup => new StartupManager(_journal).Undo(changeId, _roots),
        ChangeKind.scheduledTask => new ScheduledTaskManager(_journal).Undo(changeId, _systemPrefix),
        _ => ChangeOutcome.Refused("알 수 없는 기록"),
    };

    public DiskHealthReport ReadDiskHealth() => DiskHealthReader.Read();
    public UsageHistory ReadUsage(int days) => UsageHistoryReader.Read(days);
    public CrashHistory ReadCrashes() => CrashHistoryReader.Read();
    public DnsReport ReadDns() => DnsChecker.Read();
    public SystemInfo ReadSystemInfo() => SystemInfoReader.Read();
}
