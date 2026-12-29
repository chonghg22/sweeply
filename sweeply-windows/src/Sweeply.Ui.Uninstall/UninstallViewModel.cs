using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using Sweeply.Core;
using Sweeply.Core.Elevation;

namespace Sweeply.Ui.Uninstall;

public enum UninstallStage
{
    /// <summary>앱 목록 + 오른쪽 상세</summary>
    List,
    /// <summary>① 공식 제거 프로그램 실행 · 대기(또는 그 결과가 "제거 안 됨"일 때 안내)</summary>
    Running,
    /// <summary>② 남은 흔적 찾는 중</summary>
    Scanning,
    /// <summary>② 남은 흔적 목록(고르기)</summary>
    Leftovers,
    /// <summary>③ 정리 중</summary>
    Cleaning,
    /// <summary>④ 완료</summary>
    Done,
}

public enum AppFilter { All, Desktop, Store }

/// <summary>앱 목록 정렬 기준. 값이 없는 앱(크기 모름 · 날짜 없음 · 게시자 없음)은 순서와 상관없이 맨 뒤.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<AppSortKey>))]
public enum AppSortKey { Name, Size, InstallDate, Publisher }

/// <summary>정리 확인 창을 띄운 순간의 정리 대상. 확인 창은 이것만 보여 주고, 확인하면 이것만 정리한다.</summary>
public sealed record PendingClean(LeftoverScanResult Scan, IReadOnlyList<LeftoverItem> Items)
{
    public IEnumerable<LeftoverItem> UserItems => Items.Where(i => !i.RequiresAdmin);
    public IEnumerable<LeftoverItem> AdminItems => Items.Where(i => i.RequiresAdmin);
    public long Bytes => LeftoverSizes.Total(Items);
}

/// <summary>
/// 앱 제거 화면의 상태. 흐름: 목록 → (확인) 공식 제거 프로그램 실행 · 끝날 때까지 대기 → 사라졌으면 남은 흔적 찾기 →
/// 고르기(정확히 일치만 기본 선택, 관리자 영역은 처음엔 꺼 둠) → 정리 전 확인 창(기본 단추 '취소', 창을 띄울 때의 목록으로 고정) → 사용자 항목 정리
/// (+ 고른 관리자 항목은 도우미, UAC 1번) → 완료. 모든 사용자 설치 앱은 관리자 도우미가 제거한다(UAC 1번).
/// 화면은 <see cref="Changed"/>를 듣고 다시 그린다.
/// </summary>
public sealed class UninstallViewModel : INotifyPropertyChanged
{
    private readonly IUninstallEngine _engine;
    private CancellationTokenSource? _stopWaiting;
    private CancellationTokenSource? _measuring;
    private LaunchedProcess? _process;
    private static readonly CompareInfo Korean = CultureInfo.GetCultureInfo("ko-KR").CompareInfo;

    public UninstallViewModel(IUninstallEngine engine) => _engine = engine;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>무엇이든 바뀌면(화면 전체를 다시 그릴 때)</summary>
    public event Action? Changed;

    private void Notify(string name = "")
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Changed?.Invoke();
    }

    public bool AdminAvailable => _engine.AdminAvailable;

    // ---- 목록 ----

    public IReadOnlyList<AppEntry> Apps { get; private set; } = [];
    public bool Loading { get; private set; }
    public string? LoadError { get; private set; }
    public string Search { get; private set; } = "";
    public AppFilter Filter { get; private set; } = AppFilter.All;
    public AppEntry? Selected { get; private set; }
    public UninstallPlan? Plan { get; private set; }
    /// <summary>목록 위에 한 번 보여 줄 안내(예: UAC에서 '아니요')</summary>
    public string? Notice { get; private set; }

    // ---- 정렬 ----

    public AppSortKey SortKey { get; private set; } = AppSortKey.Name;
    public bool SortDescending { get; private set; }
    /// <summary>사용자가 정렬을 바꿨을 때(앱이 settings.json에 저장한다)</summary>
    public event Action<AppSortKey, bool>? SortChanged;

    public void SetSort(AppSortKey key, bool descending)
    {
        if (key == SortKey && descending == SortDescending) return;
        SortKey = key;
        SortDescending = descending;
        Notify(nameof(SortKey));
        SortChanged?.Invoke(key, descending);
    }

    /// <summary>저장된 정렬을 되살린다(저장 이벤트 없음)</summary>
    public void RestoreSort(AppSortKey key, bool descending)
    {
        SortKey = Enum.IsDefined(key) ? key : AppSortKey.Name;
        SortDescending = descending;
        Notify(nameof(SortKey));
    }

    public static string SortLabel(AppSortKey key, bool descending) => (key, descending) switch
    {
        (AppSortKey.Name, false) => "이름순",
        (AppSortKey.Name, true) => "이름 역순",
        (AppSortKey.Size, true) => "크기 큰 순",
        (AppSortKey.Size, false) => "크기 작은 순",
        (AppSortKey.InstallDate, true) => "최근 설치 순",
        (AppSortKey.InstallDate, false) => "오래된 설치 순",
        (AppSortKey.Publisher, false) => "게시자순",
        _ => "게시자 역순",
    };

    /// <summary>설치 폴더를 직접 잰 크기(EstimatedSize가 없는 앱)</summary>
    private readonly ConcurrentDictionary<string, long> _measured = new(StringComparer.Ordinal);
    public bool Measuring { get; private set; }

    /// <summary>앱 크기: 레지스트리 EstimatedSize, 없으면 설치 폴더를 직접 잰 값, 그것도 없으면 null</summary>
    public long? SizeOf(AppEntry a) => a.EstimatedSize ?? (_measured.TryGetValue(a.Id, out var m) ? m : null);
    public bool IsMeasured(AppEntry a) => a.EstimatedSize is null && _measured.ContainsKey(a.Id);

    /// <summary>이 정렬 기준의 값이 있는지(없으면 맨 뒤)</summary>
    public bool HasSortValue(AppEntry a) => SortKey switch
    {
        AppSortKey.Size => SizeOf(a) is not null,
        AppSortKey.InstallDate => a.InstallDate is not null,
        AppSortKey.Publisher => !string.IsNullOrWhiteSpace(a.Publisher),
        _ => true,
    };

    private IEnumerable<AppEntry> Filtered => Apps.Where(a =>
        (Filter == AppFilter.All || (Filter == AppFilter.Store) == (a.Source == AppSource.msix))
        && (Search.Length == 0 || a.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
            || (a.Publisher?.Contains(Search, StringComparison.CurrentCultureIgnoreCase) ?? false)));

    /// <summary>필터 · 검색을 거친 뒤 정렬한 목록. 값이 없는 앱은 순서와 상관없이 맨 뒤(그 안은 이름순).</summary>
    public IEnumerable<AppEntry> VisibleApps
    {
        get
        {
            var list = Filtered.ToList();
            var known = list.Where(HasSortValue).ToList();
            var unknown = list.Where(a => !HasSortValue(a)).ToList();
            known.Sort(Compare);
            unknown.Sort((a, b) => ByName(a, b));
            return known.Concat(unknown);
        }
    }

    /// <summary>값이 없어 맨 뒤로 보낸 앱 수(구분선 문구)</summary>
    public int UnknownCount => SortKey == AppSortKey.Name ? 0 : Filtered.Count(a => !HasSortValue(a));

    public string UnknownLabel => SortKey switch
    {
        AppSortKey.Size => $"크기를 모르는 앱 {UnknownCount}개 · 맨 뒤에 모았어요",
        AppSortKey.InstallDate => $"설치 날짜를 모르는 앱 {UnknownCount}개 · 맨 뒤에 모았어요",
        _ => $"게시자가 없는 앱 {UnknownCount}개 · 맨 뒤에 모았어요",
    };

    /// <summary>크기 막대의 기준(보이는 앱 중 가장 큰 크기)</summary>
    public long MaxVisibleSize => Filtered.Select(SizeOf).Max() ?? 0;

    private static int ByName(AppEntry a, AppEntry b) => Korean.Compare(a.Name, b.Name, CompareOptions.IgnoreCase);

    private int Compare(AppEntry a, AppEntry b)
    {
        int c = SortKey switch
        {
            AppSortKey.Size => Nullable.Compare(SizeOf(a), SizeOf(b)),
            AppSortKey.InstallDate => Nullable.Compare(a.InstallDate, b.InstallDate),
            AppSortKey.Publisher => Korean.Compare(a.Publisher?.Trim() ?? "", b.Publisher?.Trim() ?? "", CompareOptions.IgnoreCase),
            _ => ByName(a, b),
        };
        if (SortDescending) c = -c;
        return c != 0 ? c : ByName(a, b); // 2차 정렬은 이름(오름)
    }

    public int CountOf(AppFilter f) => Apps.Count(a => f == AppFilter.All || (f == AppFilter.Store) == (a.Source == AppSource.msix));

    public async Task RefreshAsync(string? selectId = null)
    {
        Loading = true;
        Notify();
        try
        {
            var r = await _engine.ListAppsAsync();
            Apps = r.Apps;
            LoadError = null;
        }
        catch (Exception e)
        {
            LoadError = e.Message;
        }
        Loading = false;
        var keep = selectId ?? Selected?.Id;
        Select(Filtered.FirstOrDefault(a => a.Id == keep) ?? FirstVisible());
        _ = MeasureMissingAsync();
    }

    /// <summary>크기를 모르는 앱의 설치 폴더를 백그라운드(낮은 우선순위)에서 하나씩 잰다. 목록을 다시 읽으면 처음부터.</summary>
    public Task MeasureMissingAsync()
    {
        _measuring?.Cancel();
        var cts = _measuring = new CancellationTokenSource();
        var todo = Apps.Where(a => a.EstimatedSize is null && a.Source != AppSource.msix && a.InstallLocation is not null
                                   && !_measured.ContainsKey(a.Id)).ToList();
        if (todo.Count == 0) return Task.CompletedTask;
        Measuring = true;
        return Task.Factory.StartNew(() =>
        {
            var thread = Thread.CurrentThread;
            var old = thread.Priority;
            thread.Priority = ThreadPriority.Lowest;
            try
            {
                var last = DateTime.UtcNow;
                foreach (var app in todo)
                {
                    if (cts.IsCancellationRequested) return;
                    long? size;
                    try { size = _engine.MeasureInstallFolder(app, () => cts.IsCancellationRequested); }
                    catch (Exception) { size = null; }
                    if (size is > 0 && !cts.IsCancellationRequested) _measured[app.Id] = size.Value;
                    if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(600)) { last = DateTime.UtcNow; Notify(nameof(VisibleApps)); }
                }
            }
            finally
            {
                thread.Priority = old;
                if (!cts.IsCancellationRequested) { Measuring = false; Notify(nameof(VisibleApps)); }
            }
        }, cts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void SetSearch(string text) { Search = text; KeepSelectionVisible(); Notify(nameof(Search)); }
    public void SetFilter(AppFilter f) { Filter = f; KeepSelectionVisible(); Notify(nameof(Filter)); }

    private AppEntry? FirstVisible() => VisibleApps.FirstOrDefault(a => a.IsRemovable);

    /// <summary>고른 앱이 검색 · 종류에서 빠지면 보이는 첫 앱을 고른다(없으면 해제). 목록에 없는 앱의 제거 단추가 남지 않게.</summary>
    private void KeepSelectionVisible()
    {
        if (Selected is { } s && Filtered.Any(a => a.Id == s.Id)) return;
        var next = FirstVisible();
        if (next is null && Selected is null) return;
        // 이전 앱을 묻던 확인 창을 다른 앱의 것으로 바꾸지 않는다
        if (OpenDialog is Dialog.ConfirmUninstall or Dialog.ConfirmBroken) OpenDialog = Dialog.None;
        Select(next);
    }

    public void Select(AppEntry? app)
    {
        var asked = Plan;
        Selected = app;
        Plan = app is null ? null : SafePlan(app);
        // 확인 창이 묻던 앱이나 실행할 명령이 바뀌면 그 확인 창은 닫는다(다른 것을 승인하지 않게)
        if (OpenDialog is Dialog.ConfirmUninstall or Dialog.ConfirmBroken
            && (asked?.App.Id != Plan?.App.Id || asked?.DisplayCommand != Plan?.DisplayCommand || asked?.RequiresAdmin != Plan?.RequiresAdmin))
            OpenDialog = Dialog.None;
        Notify(nameof(Selected));
    }

    public void DismissNotice() { Notice = null; Notify(); }

    private UninstallPlan SafePlan(AppEntry app)
    {
        try { return _engine.Plan(app); }
        catch (Exception e)
        {
            return new UninstallPlan { App = app, Kind = UninstallKind.manual, DisplayCommand = app.UninstallCommand ?? "", Note = "제거 방법을 확인하지 못함: " + e.Message };
        }
    }

    /// <summary>"다시 확인"(실행 중 프로그램 안내 갱신)</summary>
    public void Recheck() { if (Selected is not null) Select(Selected); }

    /// <summary>제거 프로그램이 없거나 고장 난 앱: 강제 삭제 없이 흔적 정리만 할 수 있다</summary>
    public bool CanCleanBroken => Selected is { BrokenUninstaller: true } && Plan is { CanRun: false };

    // ---- 확인 창 ----

    public enum Dialog { None, ConfirmUninstall, ConfirmClean, ConfirmBroken }
    public Dialog OpenDialog { get; private set; }
    /// <summary>열려 있는 정리 확인 창의 대상(창을 띄울 때 고정)</summary>
    public PendingClean? Pending { get; private set; }
    public void AskUninstall() { if (Plan?.CanRun == true) { OpenDialog = Dialog.ConfirmUninstall; Notify(); } }
    public void AskClean()
    {
        if (OpenDialog != Dialog.None || Stage != UninstallStage.Leftovers || Scan is null || !SelectedItems.Any()) return;
        Pending = new PendingClean(Scan, SelectedItems.ToList());
        OpenDialog = Dialog.ConfirmClean;
        Notify();
    }
    public void AskCleanBroken() { if (CanCleanBroken) { OpenDialog = Dialog.ConfirmBroken; Notify(); } }
    public void CloseDialog() { OpenDialog = Dialog.None; Notify(); }

    // ---- ① 실행 ----

    public UninstallStage Stage { get; private set; } = UninstallStage.List;
    public DateTime? RunStartedAt { get; private set; }
    public UninstallResult? RunResult { get; private set; }
    /// <summary>제거한 앱(목록에서 사라진 뒤에도 화면에 쓰려고 붙잡아 둔다)</summary>
    public AppEntry? Target { get; private set; }
    public UninstallPlan? TargetPlan { get; private set; }
    /// <summary>제거 프로그램이 없는 앱의 흔적 정리(제거 단계 없음)</summary>
    public bool Broken { get; private set; }
    /// <summary>관리자 제거: 도우미가 제거 프로그램을 띄운 뒤 알려 준 것(UAC 승인 전에는 null)</summary>
    public AdminUninstallStarted? AdminStarted { get; private set; }
    /// <summary>제거 프로그램을 띄우기 전에 멈췄다(도우미 거부 · 실행 실패). 끝난 것처럼 말하지 않으려고 구분한다.</summary>
    public bool NeverStarted { get; private set; }
    public string RunHeader => NeverStarted ? "제거를 시작하지 못했어요" : "제거 프로그램이 끝났어요";
    public string RunCommandLabel => NeverStarted ? "실행하려던 명령" : "실행한 명령";
    public string RunExplanation
    {
        get
        {
            string why = (RunResult?.Message ?? "").Trim();
            if (why.Length > 0 && !".!?".Contains(why[^1])) why += ".";
            return (why + (NeverStarted ? " 남은 흔적은 앱이 사라진 뒤에만 찾아요."
                : " 제거가 끝났다면 ‘다시 확인’을 누르세요. 남은 흔적은 앱이 사라진 뒤에만 찾아요.")).Trim();
        }
    }
    public bool IsAdminRun => TargetPlan?.RequiresAdmin == true;
    public bool HasWindow => _process is not null || AdminStarted is { Quiet: false };

    public async Task StartUninstallAsync()
    {
        if (OpenDialog != Dialog.ConfirmUninstall || Plan is not { CanRun: true } plan || Selected is null) return;
        OpenDialog = Dialog.None;
        Target = Selected;
        TargetPlan = plan;
        Broken = false;
        RunResult = null;
        AdminStarted = null;
        NeverStarted = false;
        Notice = null;
        Stage = UninstallStage.Running;
        RunStartedAt = DateTime.Now;
        _stopWaiting = new CancellationTokenSource();
        Notify();
        bool launched = false;
        var result = plan.RequiresAdmin
            ? await _engine.RunAdminAsync(plan, s => { launched = true; AdminStarted = s; RunStartedAt = DateTime.Now; Notify(); }, _stopWaiting.Token)
            : await _engine.RunAsync(plan, p => { launched = true; _process = p; }, _stopWaiting.Token);
        _process = null;
        RunResult = result;
        // 스토어 앱은 Windows가 제거하므로 '띄웠다'는 신호가 없다 — 실패해도 시작 전이라고 단정하지 않는다
        NeverStarted = !launched && plan.Kind != UninstallKind.msixPackage
            && result.Status is UninstallStatus.Failed or UninstallStatus.RequiresAdministrator;
        if (result.Status == UninstallStatus.Declined)
        {
            // UAC에서 '아니요': 아무것도 바뀌지 않았다고 알리고 목록으로
            Stage = UninstallStage.List;
            Notice = "권한 요청에서 '아니요'를 눌러 아무것도 바뀌지 않았어요.";
            Target = null;
            TargetPlan = null;
            Notify();
            return;
        }
        if (result.Status == UninstallStatus.Removed) await ScanAsync();
        else Notify();
    }

    public void StopWaiting() => _stopWaiting?.Cancel();

    public bool BringToFront() =>
        _process?.BringToFront() ?? (AdminStarted is { Pid: > 0 } s && _engine.BringToFront(s.Pid));

    /// <summary>"다시 확인": 제거 프로그램이 끝난 뒤 앱이 사라졌는지 다시 본다.</summary>
    public async Task CheckAgainAsync()
    {
        if (Target is null) return;
        if (_engine.Check(Target) == RemovalVerdict.removed)
        {
            RunResult = new UninstallResult(UninstallStatus.Removed);
            await ScanAsync();
        }
        else
        {
            RunResult = new UninstallResult(UninstallStatus.StillInstalled, "아직 앱이 목록에 있어요");
            Notify();
        }
    }

    /// <summary>제거 프로그램이 없는 앱: 확인 뒤 흔적 찾기로 바로 간다(앱을 강제로 지우지 않는다)</summary>
    public async Task StartBrokenCleanupAsync()
    {
        if (OpenDialog != Dialog.ConfirmBroken || !CanCleanBroken || Selected is null) return;
        OpenDialog = Dialog.None;
        Target = Selected;
        TargetPlan = Plan;
        Broken = true;
        RunResult = null;
        AdminStarted = null;
        Notice = null;
        await ScanAsync();
    }

    // ---- ② 남은 흔적 ----

    public LeftoverScanResult? Scan { get; private set; }
    public HashSet<string> Selection { get; } = new(StringComparer.Ordinal);

    public async Task ScanAsync()
    {
        if (Target is null || Stage == UninstallStage.Cleaning) return;
        OpenDialog = Dialog.None; // 다시 찾으면 확인 창이 묻던 목록은 더는 맞지 않는다
        Stage = UninstallStage.Scanning;
        Notify();
        Scan = await _engine.ScanAllAsync(Target, Broken);
        Selection.Clear();
        foreach (var id in Scan.DefaultSelection) Selection.Add(id);
        Stage = UninstallStage.Leftovers;
        Notify();
    }

    /// <summary>고를 수 있는 항목인지: 막힌 항목(서비스 · 드라이버)은 안 되고, 관리자 항목은 도우미가 있을 때만</summary>
    public bool CanSelect(LeftoverItem item) => item.Blocked is null && (!item.RequiresAdmin || _engine.AdminAvailable);

    /// <summary>
    /// 폴더 · 키는 통째로 정리되므로 그 안의 항목과 함께 움직인다: 안의 항목을 빼면 그것을 품은 상위도 빠지고(나머지 고른 항목은 따로 정리),
    /// 상위를 고르면 안의 항목도 함께 골라진다. 그래서 체크를 뺀 항목이 상위와 함께 사라지지 않는다.
    /// </summary>
    public void Toggle(string id, bool on)
    {
        if (OpenDialog != Dialog.None) { Notify(nameof(Selection)); return; } // 확인 창이 떠 있는 동안은 고른 것을 바꾸지 않는다
        if (Scan?.Item(id) is not { } item) Selection.Remove(id);
        else if (on && CanSelect(item) && Scan.Items.Where(item.Holds).All(CanSelect))
        {
            Selection.Add(id);
            foreach (var inner in Scan.Items.Where(item.Holds)) Selection.Add(inner.Id);
        }
        else
        {
            Selection.Remove(id);
            foreach (var outer in Scan.Items.Where(i => i.Holds(item))) Selection.Remove(outer.Id);
        }
        Notify(nameof(Selection));
    }

    /// <summary>
    /// '관리자 영역 모두 고르기'로 켜지는 항목: 이 앱 것이 확실하고(정확히 일치) 경고가 없는 것만.
    /// 함께 쓰는 곳 · 이름만 비슷한 곳은 하나씩 직접 골라야 한다. 그런 항목을 품은 상위도 뺀다(통째로 정리되므로).
    /// </summary>
    public bool InAdminGroup(LeftoverItem item) => IsCertain(item) && !Scan!.Items.Any(o => item.Holds(o) && !IsCertain(o));

    private bool IsCertain(LeftoverItem i) => i.RequiresAdmin && CanSelect(i) && i.Confidence == LeftoverConfidence.exact && i.Warning is null;

    /// <summary>관리자 영역 묶음을 한꺼번에 켜고(확실한 것만) 끈다(모두)</summary>
    public void ToggleAdminGroup(bool on)
    {
        if (OpenDialog != Dialog.None) { Notify(nameof(Selection)); return; }
        foreach (var i in Scan?.Items.Where(i => i.RequiresAdmin) ?? [])
            if (!on) Selection.Remove(i.Id);
            else if (InAdminGroup(i)) Selection.Add(i.Id);
        Notify(nameof(Selection));
    }

    public IEnumerable<LeftoverItem> SelectedItems => Scan?.Items.Where(i => Selection.Contains(i.Id) && CanSelect(i)) ?? [];
    public IEnumerable<LeftoverItem> SelectedUserItems => SelectedItems.Where(i => !i.RequiresAdmin);
    public IEnumerable<LeftoverItem> SelectedAdminItems => SelectedItems.Where(i => i.RequiresAdmin);
    public long SelectedBytes => LeftoverSizes.Total(SelectedItems);

    // ---- ③ 정리 · ④ 완료 ----

    /// <summary>정리 결과(사용자 + 관리자 항목을 합친 것)</summary>
    public LeftoverCleanReport? UserReport { get; private set; }
    /// <summary>관리자 항목 정리의 .reg 백업(도우미가 만든 것)</summary>
    public string? AdminBackupPath { get; private set; }
    /// <summary>관리자 항목을 정리하지 못한 이유(UAC 거절 · 도우미 거부)</summary>
    public string? AdminNotice { get; private set; }

    public async Task ConfirmCleanAsync()
    {
        if (OpenDialog != Dialog.ConfirmClean || Pending is not { } pending || Stage != UninstallStage.Leftovers) return;
        // 지금 고른 것이 아니라 확인 창에 보인 것만 정리한다
        var userIds = pending.UserItems.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var adminIds = pending.AdminItems.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        if (userIds.Count == 0 && adminIds.Count == 0) { CloseDialog(); return; }
        OpenDialog = Dialog.None;
        Stage = UninstallStage.Cleaning;
        AdminNotice = null;
        AdminBackupPath = null;
        Notify();
        var outcomes = new List<LeftoverOutcome>();
        var permanently = new List<string>();
        string? backup = null;
        if (userIds.Count > 0)
        {
            var user = await _engine.CleanUserAsync(pending.Scan, userIds);
            outcomes.AddRange(user.Outcomes);
            permanently.AddRange(user.PermanentlyDeleted);
            backup = user.BackupPath;
        }
        if (adminIds.Count > 0)
        {
            var admin = await _engine.CleanAdminAsync(pending.Scan, adminIds);
            if (admin.Status == AdminCleanStatus.Done && admin.Report is { } r)
            {
                outcomes.AddRange(r.Outcomes);
                permanently.AddRange(r.PermanentlyDeleted);
                AdminBackupPath = r.BackupPath;
            }
            else
            {
                AdminNotice = admin.Message ?? "관리자 항목은 정리하지 못했어요";
                foreach (var i in pending.AdminItems)
                    outcomes.Add(new LeftoverOutcome(i.Id, i.Display, i.Kind, true, false, AdminNotice, 0));
            }
        }
        UserReport = new LeftoverCleanReport { Outcomes = outcomes, BackupPath = backup ?? AdminBackupPath, PermanentlyDeleted = permanently };
        Stage = UninstallStage.Done;
        Notify();
    }

    public IEnumerable<LeftoverOutcome> Outcomes => UserReport?.Outcomes ?? [];

    public IEnumerable<LeftoverItem> Untouched => Scan?.Items.Where(i => !Selection.Contains(i.Id)) ?? [];

    public void OpenRecycleBin() => Try(_engine.OpenRecycleBin);
    public void OpenFolder(string path) => Try(() => _engine.OpenFolder(path));

    private static void Try(Action a)
    {
        try { a(); }
        catch (Exception) { /* 탐색기를 못 열어도 정리 결과에는 영향 없음 */ }
    }

    /// <summary>"건너뛰기" · "앱 목록으로": 처음으로 돌아가 목록을 새로 읽는다.</summary>
    public async Task BackToListAsync()
    {
        Stage = UninstallStage.List;
        OpenDialog = Dialog.None;
        Scan = null;
        Pending = null;
        UserReport = null;
        AdminNotice = null;
        AdminBackupPath = null;
        AdminStarted = null;
        Broken = false;
        Selection.Clear();
        Target = null;
        await RefreshAsync();
    }
}
