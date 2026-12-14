using Sweeply.App.Services;
using Sweeply.Core.PcCare;

namespace Sweeply.App.ViewModels;

/// <summary>
/// 읽기만 하는 PC 관리 화면의 공통 바탕: 한 번 읽고(<see cref="EnsureLoaded"/>), '다시 보기'로 다시 읽는다.
/// 읽기는 백그라운드에서 하고, 결과는 <see cref="Report"/>에 둔다. 아무것도 바꾸지 않는다.
/// </summary>
public abstract class ReportViewModel<T> : Observable where T : class
{
    private PageState _state = PageState.Idle;
    private Task? _loading;

    public PageState State
    {
        get => _state;
        protected set => Set(ref _state, value);
    }

    public T? Report { get; private set; }
    public string? Error { get; private set; }

    protected abstract T Read();

    /// <summary>아직 안 읽었으면 읽는다(홈 · 화면이 처음 보일 때)</summary>
    public Task EnsureLoaded() => State == PageState.Idle ? LoadAsync() : _loading ?? Task.CompletedTask;

    public Task LoadAsync()
    {
        if (State == PageState.Scanning && _loading is not null) return _loading;
        return _loading = LoadCoreAsync();
    }

    private async Task LoadCoreAsync()
    {
        Error = null;
        State = PageState.Scanning;
        try
        {
            Report = await Task.Run(Read);
            State = PageState.Results;
        }
        catch (Exception e)
        {
            Error = e.Message;
            State = PageState.Failed;
        }
        RaiseAll();
    }

    /// <summary>시험 · 캡처 도구가 결과를 바로 넣는다</summary>
    internal void Load(T report)
    {
        Report = report;
        State = PageState.Results;
        RaiseAll();
    }
}

/// <summary>켬/끔 · 되돌리기 뒤 화면 위에 띄우는 안내 한 줄. UndoId가 있으면 '원래대로 되돌리기' 단추를 단다.</summary>
public sealed record ChangeNotice(string Title, string Message, string Kind, string? UndoId = null);

/// <summary>
/// 켬/끔 화면(시작 프로그램 · 예약 작업)의 공통 바탕. 스캔 결과를 들고 있고, 바꾸기는 그 결과와 항목 ID로만 엔진에 부탁한다.
/// 바꿀 수 없는 항목(<c>CanToggle == false</c>)은 엔진에 보내지 않는다. 바꾼 뒤에는 '원래대로 되돌리기' 안내를 띄우고 다시 스캔한다.
/// </summary>
public abstract class ToggleListViewModel<TScan, TEntry> : Observable where TScan : class where TEntry : ToggleEntry
{
    protected readonly IPcCareEngine Engine;
    private PageState _state = PageState.Idle;
    private Task? _loading;
    private ChangeNotice? _notice;
    private bool _busy;
    private IReadOnlyList<ChangeRecord> _undoable = [];

    protected ToggleListViewModel(IPcCareEngine engine) => Engine = engine;

    protected abstract ChangeKind Kind { get; }
    protected abstract TScan Scan();
    protected abstract IReadOnlyList<TEntry> Entries(TScan scan);
    protected abstract ChangeOutcome Change(TScan scan, TEntry entry, bool enable);
    protected abstract string? ScanError(TScan scan);

    public PageState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public TScan? Result { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyList<TEntry> All { get; private set; } = [];

    /// <summary>켬/끔 · 되돌리기를 하는 중(그동안 다른 스위치는 막는다)</summary>
    public bool Busy
    {
        get => _busy;
        private set => Set(ref _busy, value);
    }

    public ChangeNotice? Notice
    {
        get => _notice;
        private set => Set(ref _notice, value);
    }

    public void DismissNotice() => Notice = null;

    /// <summary>이 화면 종류의 되돌릴 수 있는 바꾸기(새것이 앞)</summary>
    public IReadOnlyList<ChangeRecord> Undoable => _undoable;
    public bool CanUndo => _undoable.Count > 0 && !Busy;
    public string UndoHint => _undoable.Count == 0 ? "되돌릴 바꾸기가 없어요"
        : $"마지막으로 바꾼 것: {_undoable[0].Display} {(PcCareTexts.IsOnValue(_undoable[0].After) ? "켬" : "끔")} → 원래대로 {(PcCareTexts.IsOnValue(_undoable[0].Before) ? "켬" : "끔")}";


    public Task EnsureLoaded() => State == PageState.Idle ? LoadAsync() : _loading ?? Task.CompletedTask;

    public Task LoadAsync()
    {
        if (State == PageState.Scanning && _loading is not null) return _loading;
        return _loading = LoadCoreAsync(showProgress: true);
    }

    private async Task LoadCoreAsync(bool showProgress)
    {
        Error = null;
        if (showProgress || Result is null) State = PageState.Scanning;
        try
        {
            var (scan, undo) = await Task.Run(() => (Scan(), Engine.Undoable(Kind)));
            Apply(scan, undo);
        }
        catch (Exception e)
        {
            Error = e.Message;
            State = PageState.Failed;
        }
        RaiseAll();
    }

    /// <summary>시험 · 캡처 도구가 결과를 바로 넣는다</summary>
    internal void Load(TScan scan) => Apply(scan, Engine.Undoable(Kind));

    private void Apply(TScan scan, IReadOnlyList<ChangeRecord> undo)
    {
        Result = scan;
        All = Entries(scan);
        _undoable = undo;
        Error = ScanError(scan);
        State = Error is not null && All.Count == 0 ? PageState.Failed : PageState.Results;
        RaiseAll();
    }

    /// <summary>
    /// 스위치를 눌렀다. 바꿀 수 없는 항목이면 엔진에 보내지 않고 이유만 알린다. 바꾸면 true.
    /// </summary>
    public async Task<bool> SetEnabledAsync(TEntry entry, bool enable)
    {
        if (Result is not { } scan || Busy || State != PageState.Results) return false;
        if (!entry.CanToggle)
        {
            Notice = new ChangeNotice("바꿀 수 없어요.", entry.LockNote, "neutral");
            return false;
        }
        if (entry.IsOn == enable) return false;
        Busy = true;
        entry.Busy = true;
        ChangeOutcome outcome;
        try
        {
            outcome = await Task.Run(() => Change(scan, entry, enable));
        }
        catch (Exception e)
        {
            outcome = ChangeOutcome.Refused(e.Message);
        }
        Notice = outcome.Changed
            ? new ChangeNotice(enable ? $"{entry.Name} — 켰어요." : $"{entry.Name} — 껐어요.", AppliedText(enable), "info", outcome.ChangeId)
            : new ChangeNotice("바꾸지 않았어요.", outcome.Reason ?? "알 수 없는 이유", outcome.Reason?.StartsWith("이미", StringComparison.Ordinal) == true ? "neutral" : "caution");
        await RefreshAfterChangeAsync();
        entry.Busy = false;
        Busy = false;
        RaiseAll();
        return outcome.Changed;
    }

    protected abstract string AppliedText(bool enabled);

    /// <summary>기록 하나를 원래대로(안내줄의 '원래대로 되돌리기')</summary>
    public async Task<bool> UndoAsync(string changeId)
    {
        if (Busy) return false;
        var record = _undoable.FirstOrDefault(r => r.Id == changeId);
        Busy = true;
        ChangeOutcome outcome;
        try
        {
            outcome = await Task.Run(() => Engine.Undo(Kind, changeId));
        }
        catch (Exception e)
        {
            outcome = ChangeOutcome.Refused(e.Message);
        }
        string name = record?.Display ?? "항목";
        Notice = outcome.Changed
            ? new ChangeNotice($"{name} — 원래대로 되돌렸어요.", AppliedText(record is null || PcCareTexts.IsOnValue(record.Before)), "info")
            : new ChangeNotice("되돌리지 않았어요.", outcome.Reason ?? "알 수 없는 이유", "caution");
        await RefreshAfterChangeAsync();
        Busy = false;
        RaiseAll();
        return outcome.Changed;
    }

    /// <summary>머리의 '원래대로 되돌리기': 가장 최근 바꾸기를 되돌린다</summary>
    public Task<bool> UndoLatestAsync() => _undoable.Count == 0 ? Task.FromResult(false) : UndoAsync(_undoable[0].Id);

    private async Task RefreshAfterChangeAsync()
    {
        try
        {
            var (scan, undo) = await Task.Run(() => (Scan(), Engine.Undoable(Kind)));
            Result = scan;
            All = Entries(scan);
            _undoable = undo;
            State = PageState.Results;
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
    }
}

/// <summary>켬/끔 목록의 한 줄</summary>
public abstract class ToggleEntry : Observable
{
    private bool _busy;
    public abstract string Name { get; }
    public abstract bool IsOn { get; }
    /// <summary>엔진이 바꿀 수 있다고 한 항목만 true. 거짓이면 스위치를 막고 이유를 보인다.</summary>
    public abstract bool CanToggle { get; }
    /// <summary>스위치 옆 짧은 이유(관리자 필요 · 다른 사용자 · Windows 시스템 · 한 번만 실행)</summary>
    public abstract string? LockTag { get; }
    /// <summary>이유 전체(도움말 · 안내줄)</summary>
    public abstract string LockNote { get; }

    public bool Busy
    {
        get => _busy;
        set => Set(ref _busy, value);
    }

    /// <summary>앱 머리글자 칸(초안의 색 사각형)</summary>
    public string Initial => Name.Trim().Length > 0 ? char.ToUpper(Name.Trim()[0]).ToString() : "?";
}

// ---------------- 시작 프로그램 ----------------

public enum StartupFilter { All, On, Off, Locked }

public sealed class StartupEntry(StartupItem item) : ToggleEntry
{
    public StartupItem Item { get; } = item;
    public override string Name => DisplayName(Item);
    public override bool IsOn => Item.Enabled;
    public override bool CanToggle => Item.CanToggle && !Item.RequiresAdmin;
    public string Publisher => Item.Publisher ?? (Item.TargetExists ? "게시자 정보 없음" : "실행 파일 없음");

    public override string? LockTag => CanToggle ? null
        : Item.RequiresAdmin ? "관리자 필요"
        : Item.State == StartupState.notApplicable ? "한 번만 실행" : "바꿀 수 없음";

    public override string LockNote => CanToggle ? ""
        : Item.RequiresAdmin ? "모든 사용자에게 등록된 항목이라 관리자 권한이 있어야 바꿀 수 있어요. Sweeply는 관리자 권한 없이 돌아서 보여 주기만 해요."
        : Item.State == StartupState.notApplicable ? "한 번만 실행되는 항목(RunOnce)이라 켜고 끄는 방법이 없어요."
        : Item.Note ?? "Sweeply가 바꿀 수 없는 항목이에요.";

    /// <summary>등록된 곳(초안 B의 '시작 영향' 칸 대신 — 영향은 관리자 전용 기록이라 재지 않는다)</summary>
    public string Where => Item.Source switch
    {
        StartupSource.userRun => "내 계정 · 레지스트리",
        StartupSource.userStartupFolder => "내 계정 · 시작 폴더",
        StartupSource.userRunOnce => "내 계정 · 한 번만",
        StartupSource.commonStartupFolder => "모든 사용자 · 시작 폴더",
        StartupSource.machineRunOnce or StartupSource.machineRunOnce32 => "모든 사용자 · 한 번만",
        _ => "모든 사용자 · 레지스트리",
    };

    public bool Missing => Item.TargetPath is not null && !Item.TargetExists;

    /// <summary>바로 가기 이름은 확장자를 뗀다(예: "Slack.lnk" → "Slack")</summary>
    internal static string DisplayName(StartupItem i) =>
        i.Source is StartupSource.userStartupFolder or StartupSource.commonStartupFolder && i.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? i.Name[..^4] : i.Name;
}

/// <summary>
/// 시작 프로그램 관리(초안 A-startup · B-startup). 켬/끔은 작업 관리자와 같은 StartupApproved 값만 바꾸고(엔진),
/// 모든 사용자 항목 · RunOnce는 스위치를 막고 이유를 보인다.
/// </summary>
public sealed class StartupViewModel(IPcCareEngine engine) : ToggleListViewModel<StartupScanResult, StartupEntry>(engine), INavBadge
{
    private StartupFilter _filter;

    protected override ChangeKind Kind => ChangeKind.startup;
    protected override StartupScanResult Scan() => Engine.ScanStartup();
    protected override string? ScanError(StartupScanResult scan) => null;
    protected override ChangeOutcome Change(StartupScanResult scan, StartupEntry entry, bool enable) => Engine.SetStartupEnabled(scan, entry.Item.Id, enable);
    protected override string AppliedText(bool enabled) => enabled
        ? "다음에 PC를 켤 때부터 같이 실행돼요."
        : "다음에 PC를 켤 때부터 같이 실행되지 않아요. 앱은 그대로 쓸 수 있어요.";

    protected override IReadOnlyList<StartupEntry> Entries(StartupScanResult scan) =>
        scan.Items.Select(i => new StartupEntry(i))
            .OrderBy(e => e.CanToggle ? 0 : 1).ThenBy(e => e.IsOn ? 0 : 1).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public StartupFilter Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) Raise(nameof(Shown)); }
    }

    public IReadOnlyList<StartupEntry> Shown => Filter switch
    {
        StartupFilter.On => All.Where(e => e.IsOn).ToList(),
        StartupFilter.Off => All.Where(e => !e.IsOn).ToList(),
        StartupFilter.Locked => All.Where(e => !e.CanToggle).ToList(),
        _ => All,
    };

    public int Total => All.Count;
    public int OnCount => All.Count(e => e.IsOn);
    public int OffCount => All.Count(e => !e.IsOn);
    public int LockedCount => All.Count(e => !e.CanToggle);
    public int Count(StartupFilter f) => f switch { StartupFilter.On => OnCount, StartupFilter.Off => OffCount, StartupFilter.Locked => LockedCount, _ => Total };

    public string? Badge => State == PageState.Results && Total > 0 ? $"{OnCount}개 켜짐" : null;
}

// ---------------- 예약 작업 ----------------

public enum TaskFilter { Apps, On, Off, Windows }

public sealed class TaskEntry(ScheduledTaskItem task) : ToggleEntry
{
    public ScheduledTaskItem Task { get; } = task;
    public override string Name => Task.Name;
    public override bool IsOn => Task.Enabled;
    public override bool CanToggle => Task.CanToggle && !Task.IsSystem && Task.OwnedByCurrentUser;

    public override string? LockTag => CanToggle ? null
        : Task.IsSystem ? "Windows 시스템"
        : Task.Note?.Contains("다른 사용자", StringComparison.Ordinal) == true ? "다른 사용자"
        : Task.Note?.Contains("관리자", StringComparison.Ordinal) == true ? "관리자 필요"
        : "바꿀 수 없음";

    public override string LockNote => CanToggle ? ""
        : Task.IsSystem ? "Windows가 쓰는 시스템 작업이라 끄지 않아요."
        : Task.Note?.Contains("다른 사용자", StringComparison.Ordinal) == true ? "다른 사용자 계정으로 실행되는 작업이라 바꾸지 않아요."
        : Task.Note?.Contains("관리자", StringComparison.Ordinal) == true
            ? "관리자 권한으로(또는 시스템 · 서비스 계정으로) 실행되는 작업이라 관리자 권한이 있어야 바꿀 수 있어요. Sweeply는 보여 주기만 해요."
        : Task.Note ?? "Sweeply가 바꿀 수 없는 작업이에요.";

    public string FolderText => Task.Folder is "\\" or "" ? "작업 스케줄러 라이브러리" : Task.Folder.TrimStart('\\');
    public string WhenText => Task.Triggers.Count == 0 ? "트리거 없음(직접 실행할 때만)" : string.Join(" · ", Task.Triggers.Take(2)) + (Task.Triggers.Count > 2 ? $" 외 {Task.Triggers.Count - 2}개" : "");
    public string Publisher => Task.Publisher ?? Task.Author ?? "만든 곳 정보 없음";
    public string? ProgramName => Task.Executable is { } e ? System.IO.Path.GetFileName(e) : Task.Actions.FirstOrDefault()?.Kind == "comHandler" ? "COM 처리기" : null;
    public string LastRunText => Task.LastRun is { } t ? $"마지막 실행 {t.LocalDateTime:yyyy-MM-dd HH:mm}" : "실행한 적 없음";
    public string? NextRunText => Task.NextRun is { } t && Task.Enabled ? $"다음 {t.LocalDateTime:M월 d일 HH:mm}" : null;
}

/// <summary>
/// 예약 작업. 사용 / 사용 안 함만 바꾸고(지우지 않음), Windows 시스템 작업과 현재 사용자 소유가 아닌 작업
/// (다른 사용자 · 그룹 · 최고 권한 · 서비스 계정)은 스위치를 막고 이유를 보인다.
/// </summary>
public sealed class ScheduledTasksViewModel(IPcCareEngine engine) : ToggleListViewModel<ScheduledTaskScanResult, TaskEntry>(engine)
{
    private TaskFilter _filter;

    protected override ChangeKind Kind => ChangeKind.scheduledTask;
    protected override ScheduledTaskScanResult Scan() => Engine.ScanTasks();
    protected override string? ScanError(ScheduledTaskScanResult scan) => scan.Error;
    protected override ChangeOutcome Change(ScheduledTaskScanResult scan, TaskEntry entry, bool enable) => Engine.SetTaskEnabled(scan, entry.Task.Id, enable);
    protected override string AppliedText(bool enabled) => enabled
        ? "정해진 때가 되면 다시 실행돼요."
        : "작업은 지우지 않고 멈춰만 뒀어요. 정해진 때가 와도 실행되지 않아요.";

    protected override IReadOnlyList<TaskEntry> Entries(ScheduledTaskScanResult scan) =>
        scan.Tasks.Select(t => new TaskEntry(t))
            .OrderBy(e => e.Task.IsSystem ? 1 : 0).ThenBy(e => e.CanToggle ? 0 : 1).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public TaskFilter Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) Raise(nameof(Shown)); }
    }

    private IEnumerable<TaskEntry> Apps => All.Where(e => !e.Task.IsSystem);

    public IReadOnlyList<TaskEntry> Shown => Filter switch
    {
        TaskFilter.On => Apps.Where(e => e.IsOn).ToList(),
        TaskFilter.Off => Apps.Where(e => !e.IsOn).ToList(),
        TaskFilter.Windows => All.Where(e => e.Task.IsSystem).ToList(),
        _ => Apps.ToList(),
    };

    public int AppCount => Apps.Count();
    public int AppOnCount => Apps.Count(e => e.IsOn);
    public int AppOffCount => Apps.Count(e => !e.IsOn);
    public int ToggleableCount => All.Count(e => e.CanToggle);
    public int SystemCount => All.Count(e => e.Task.IsSystem);
    public int HiddenAppCount => Apps.Count(e => e.Task.Hidden);
    public int Count(TaskFilter f) => f switch { TaskFilter.On => AppOnCount, TaskFilter.Off => AppOffCount, TaskFilter.Windows => SystemCount, _ => AppCount };
}

// ---------------- PC 상태(디스크 건강 · 사용 시간) ----------------

public sealed record PcHealthReport(DiskHealthReport Disks, UsageHistory Usage);

/// <summary>디스크 한 개의 표시용 값</summary>
public sealed record DiskView(DiskHealth Disk)
{
    public string Name => Disk.Name;
    public string Kind => string.Join(" · ", new[] { Disk.MediaType == "알 수 없음" ? null : Disk.MediaType, Disk.BusType == "알 수 없음" ? null : Disk.BusType, Disk.SizeBytes is { } s ? Sizes.Format(s) : null }.Where(x => x is not null));
    /// <summary>ok · warn · bad · muted</summary>
    public string HealthKind => Disk.Health switch { "정상" => "ok", "경고" => "warn", "비정상" => "bad", _ => "muted" };
    public string HealthText => Disk.Health switch { "정상" => "건강해요", "경고" => "점검이 필요해요", "비정상" => "문제가 있어요", _ => "알 수 없음" };
    public bool PowerOnKnown => Disk.PowerOnHours is not null;
    public string PowerOnText => Disk.PowerOnHours is { } h ? PcCareTexts.Hours(h) : "알 수 없음";
    public string? PowerOnNote => Disk.PowerOnHours is not null ? null : PcCareTexts.FriendlyCounterNote(Disk.CountersNote);
    public string? WearText => Disk.WearPercent is { } w ? $"{w}% 닳았어요" : null;
    public string? ErrorsText => Disk.ReadErrorsTotal is null && Disk.WriteErrorsTotal is null ? null : $"읽기 오류 {Disk.ReadErrorsTotal ?? 0:N0} · 쓰기 오류 {Disk.WriteErrorsTotal ?? 0:N0}";
}

/// <summary>PC 상태: 디스크 건강(전원 켜진 시간 · 마모는 관리자 권한이 없으면 '알 수 없음')과 켜져 있던 시간(이벤트 기록 어림값). 읽기만.</summary>
public sealed class PcHealthViewModel(IPcCareEngine engine) : ReportViewModel<PcHealthReport>
{
    public const int Days = 30;
    protected override PcHealthReport Read() => new(engine.ReadDiskHealth(), engine.ReadUsage(Days));

    public IReadOnlyList<DiskView> Disks => Report?.Disks.Disks.Select(d => new DiskView(d)).ToList() ?? [];

    /// <summary>가장 나쁜 건강 상태(홈 카드)</summary>
    public DiskView? Worst => Disks.OrderBy(d => d.HealthKind switch { "bad" => 0, "warn" => 1, "muted" => 2, _ => 3 }).FirstOrDefault();

    /// <summary>가장 오래 켜진 디스크의 전원 켜진 시간(모두 모르면 null)</summary>
    public long? MaxPowerOnHours => Disks.Select(d => d.Disk.PowerOnHours).Where(h => h is not null).Max();

    public UsageHistory? Usage => Report?.Usage;
    public string SinceBootText => Usage is { } u ? PcCareTexts.Duration(u.SinceBoot) : "—";
    public TimeSpan Total(int days) => Usage?.Daily.Take(days).Aggregate(TimeSpan.Zero, (a, d) => a + d.OnTime) ?? TimeSpan.Zero;
    /// <summary>최근 7일(오래된 날이 앞)</summary>
    public IReadOnlyList<DailyUsage> Week => Usage?.Daily.Take(7).Reverse().ToList() ?? [];
}

// ---------------- 블루스크린 ----------------

/// <summary>블루스크린 기록(System 로그 · Minidump 목록). 읽기만.</summary>
public sealed class CrashHistoryViewModel(IPcCareEngine engine) : ReportViewModel<CrashHistory>
{
    protected override CrashHistory Read() => engine.ReadCrashes();

    public int CrashCount => Report?.Crashes.Count ?? 0;
    public int RecentCrashCount(int days, DateTimeOffset now) => Report?.Crashes.Count(c => now - c.Time <= TimeSpan.FromDays(days)) ?? 0;
    public int UnexpectedCount => Report?.UnexpectedRestarts.Count ?? 0;
    public CrashRecord? Latest => Report?.Crashes.FirstOrDefault();
}

// ---------------- DNS · hosts ----------------

/// <summary>DNS · hosts 점검. 읽기만 하고 고치는 단추는 없다.</summary>
public sealed class DnsViewModel(IPcCareEngine engine) : ReportViewModel<DnsReport>
{
    protected override DnsReport Read() => engine.ReadDns();

    public IEnumerable<DnsServerCheck> Servers => Report?.Adapters.SelectMany(a => a.Servers).DistinctBy(s => s.Address) ?? [];
    public int UnknownServerCount => Servers.Count(s => s.Kind.StartsWith("알 수 없는", StringComparison.Ordinal));
    public int HostsCount => Report?.HostsEntries.Count ?? 0;
    public int RedirectCount => Report?.HostsEntries.Count(e => e.Note == "다른 주소로 연결") ?? 0;

    /// <summary>ok · warn</summary>
    public string Verdict => UnknownServerCount > 0 || RedirectCount > 0 ? "warn" : "ok";
    public string VerdictText => Verdict == "ok"
        ? (HostsCount > 0 ? "평소와 같아요 · hosts에 차단 항목이 있어요" : "평소와 같아요")
        : RedirectCount > 0 ? $"hosts가 주소 {RedirectCount}개를 다른 곳으로 보내요" : "처음 보는 DNS 서버가 있어요";
}

// ---------------- 시스템 정보 ----------------

/// <summary>시스템 정보(레지스트리 · 메모리 상태). 읽기만.</summary>
public sealed class SystemInfoViewModel(IPcCareEngine engine) : ReportViewModel<SystemInfo>
{
    protected override SystemInfo Read() => engine.ReadSystemInfo();

    /// <summary>(묶음, [(이름, 값)]) — 값이 없는 줄은 뺀다</summary>
    public IReadOnlyList<(string Group, IReadOnlyList<(string Label, string Value)> Rows)> Groups
    {
        get
        {
            if (Report is not { } s) return [];
            static IReadOnlyList<(string, string)> Rows(params (string, string?)[] rows) => rows.Where(r => !string.IsNullOrWhiteSpace(r.Item2)).Select(r => (r.Item1, r.Item2!)).ToList();
            var list = new List<(string, IReadOnlyList<(string, string)>)>
            {
                ("Windows", Rows(("이름", s.OsName), ("버전", s.OsVersion), ("빌드", s.OsBuild), ("에디션", s.OsEdition),
                    ("설치한 날", s.InstalledAt?.ToString("yyyy-MM-dd")), ("아키텍처", s.Architecture), ("컴퓨터 이름", s.ComputerName))),
                ("프로세서", Rows(("CPU", s.Cpu), ("논리 프로세서", $"{s.LogicalProcessors}개"), ("기본 속도", s.CpuMhz is { } m ? $"{m / 1000.0:0.00} GHz" : null))),
                ("메모리", Rows(("전체", s.RamBytes is { } r ? Sizes.Format(r) : null), ("지금 남은 것", s.RamAvailableBytes is { } a ? Sizes.Format(a) : null))),
            };
            int i = 0;
            foreach (var g in s.Gpus)
                list.Add((s.Gpus.Count > 1 ? $"그래픽카드 {++i}" : "그래픽카드",
                    Rows(("이름", g.Name), ("드라이버", g.DriverVersion), ("드라이버 날짜", g.DriverDate), ("전용 메모리", g.MemoryBytes is { } gm ? Sizes.Format(gm) : null))));
            list.Add(("메인보드 · BIOS", Rows(("제조사", s.SystemManufacturer), ("모델", s.SystemModel), ("메인보드", Join(s.BoardManufacturer, s.BoardProduct)),
                ("BIOS", Join(s.BiosVendor, s.BiosVersion)), ("BIOS 날짜", s.BiosDate))));
            return list.Where(g => g.Item2.Count > 0).ToList();
        }
    }

    /// <summary>요약 한 줄(홈)</summary>
    public string Short => Report is { } s
        ? string.Join(" · ", new[] { s.OsName.Replace(" Home", "").Replace(" Pro", ""), s.RamBytes is { } r ? $"RAM {Math.Round(r / (double)Sizes.GiB)} GB" : null }.Where(x => x is not null))
        : "";

    /// <summary>복사용 글</summary>
    public string AsText => string.Join(Environment.NewLine, Groups.SelectMany(g => new[] { $"[{g.Group}]" }.Concat(g.Rows.Select(r => $"{r.Label}: {r.Value}")).Append("")));

    private static string? Join(string? a, string? b) => string.Join(" ", new[] { a, b }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } s ? s : null;
}

/// <summary>PC 관리 화면 문구</summary>
public static class PcCareTexts
{
    /// <summary>기록의 값이 켜짐인가: 예약 작업 enabled, 시작 프로그램 absent(값 없음 = 켜짐) 또는 첫 바이트 맨 아래 비트가 0</summary>
    public static bool IsOnValue(string value) =>
        value is "enabled" or "absent"
        || (value.Length >= 2 && value != "disabled" && byte.TryParse(value.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var b) && (b & 1) == 0);

    public static string Hours(long hours) => hours < 48 ? $"{hours:N0}시간" : $"{hours:N0}시간 · 약 {Days(hours)}";

    private static string Days(long hours) => hours >= 24 * 365 ? $"{hours / (24.0 * 365):0.0}년" : $"{hours / 24:N0}일";

    public static string Duration(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays}일 {t.Hours}시간" : t.TotalHours >= 1 ? $"{(int)t.TotalHours}시간 {t.Minutes}분" : $"{Math.Max(0, t.Minutes)}분";

    public static string ShortDuration(TimeSpan t) => t.TotalHours >= 1 ? $"{t.TotalHours:0.#}시간" : $"{t.TotalMinutes:0}분";

    /// <summary>엔진의 "알 수 없음 — …" 이유를 화면 말투로</summary>
    public static string FriendlyCounterNote(string? note)
    {
        if (note is null) return "드라이브가 알려 주지 않았어요.";
        if (note.Contains("관리자", StringComparison.Ordinal))
            return "관리자 권한이 있어야 읽을 수 있어요. Sweeply는 관리자 권한 없이 돌아서 비워 둬요. 건강 상태는 그대로 볼 수 있어요.";
        if (note.Contains("알려 주지 않음", StringComparison.Ordinal)) return "이 드라이브는 전원 켜진 시간을 알려 주지 않아요.";
        if (note.Contains("카운터가 없음", StringComparison.Ordinal)) return "이 드라이브는 사용 기록(신뢰성 카운터)을 내주지 않아요.";
        return note.StartsWith("알 수 없음 — ", StringComparison.Ordinal) ? note["알 수 없음 — ".Length..] : note;
    }

    /// <summary>자주 보는 블루스크린 원인 코드의 쉬운 설명</summary>
    public static string? CrashHint(string? code) => code?.ToUpperInvariant() switch
    {
        "0X00000116" or "0X00000113" or "0X00000119" => "그래픽 드라이버가 응답하지 않았어요. 그래픽 드라이버를 최신으로 바꿔 보세요.",
        "0X0000009F" => "절전 · 깨어남 중에 드라이버가 멈췄어요. 장치 드라이버를 업데이트해 보세요.",
        "0X00000133" => "드라이버가 너무 오래 응답하지 않았어요(SSD 펌웨어 · 저장 장치 드라이버가 흔한 원인).",
        "0X00000124" or "0X0000009C" => "하드웨어가 오류를 알렸어요(CPU · 메모리 · 전원 · 과열). 오버클럭을 쓰면 꺼 보세요.",
        "0X0000001A" or "0X00000050" => "메모리 관리 오류예요. 메모리 진단(mdsched)을 돌려 보세요.",
        "0X000000D1" or "0X0000000A" => "드라이버가 잘못된 메모리에 접근했어요. 최근에 설치한 드라이버를 확인해 보세요.",
        "0X0000003B" or "0X0000007E" or "0X0000001E" or "0X0000007F" => "드라이버 · 시스템 파일 예외예요. Windows 업데이트와 드라이버 업데이트를 확인해 보세요.",
        "0X000000EF" or "0X000000F4" => "Windows의 중요한 프로세스가 멈췄어요. 저장 장치 상태를 확인해 보세요.",
        "0X00000139" => "커널 보안 검사에 걸렸어요. 드라이버 · 보안 프로그램 충돌이 흔한 원인이에요.",
        "0X0000007A" or "0X00000077" or "0X00000024" => "디스크에서 읽어 오다 실패했어요. 디스크 건강을 확인해 보세요.",
        "0X00000101" => "CPU 코어가 응답하지 않았어요(오버클럭 · 전원 · BIOS).",
        "0X000001A1" => "화면 관련 Windows 구성 요소가 멈췄어요.",
        _ => null,
    };
}
