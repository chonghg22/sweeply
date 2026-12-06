using System.ComponentModel;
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

/// <summary>
/// 앱 제거 화면의 상태. 흐름: 목록 → (확인) 공식 제거 프로그램 실행 · 끝날 때까지 대기 → 사라졌으면 남은 흔적 찾기 →
/// 고르기(정확히 일치만 기본 선택) → 정리 전 확인 창(기본 단추 '정리하기') → 사용자 항목은 앱에서, 관리자 항목은 UAC 도우미로 → 완료.
/// 화면은 <see cref="Changed"/>를 듣고 다시 그린다.
/// </summary>
public sealed class UninstallViewModel : INotifyPropertyChanged
{
    private readonly IUninstallEngine _engine;
    private CancellationTokenSource? _stopWaiting;
    private LaunchedProcess? _process;

    public UninstallViewModel(IUninstallEngine engine) => _engine = engine;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>무엇이든 바뀌면(화면 전체를 다시 그릴 때)</summary>
    public event Action? Changed;

    private void Notify(string name = "")
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Changed?.Invoke();
    }

    // ---- 목록 ----

    public IReadOnlyList<AppEntry> Apps { get; private set; } = [];
    public bool Loading { get; private set; }
    public string? LoadError { get; private set; }
    public string Search { get; private set; } = "";
    public AppFilter Filter { get; private set; } = AppFilter.All;
    public AppEntry? Selected { get; private set; }
    public UninstallPlan? Plan { get; private set; }

    public IEnumerable<AppEntry> VisibleApps => Apps.Where(a =>
        (Filter == AppFilter.All || (Filter == AppFilter.Store) == (a.Source == AppSource.msix))
        && (Search.Length == 0 || a.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
            || (a.Publisher?.Contains(Search, StringComparison.CurrentCultureIgnoreCase) ?? false)));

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
        Select(Apps.FirstOrDefault(a => a.Id == keep) ?? VisibleApps.FirstOrDefault(a => a.IsRemovable));
    }

    public void SetSearch(string text) { Search = text; Notify(nameof(Search)); }
    public void SetFilter(AppFilter f) { Filter = f; Notify(nameof(Filter)); }

    public void Select(AppEntry? app)
    {
        Selected = app;
        Plan = app is null ? null : SafePlan(app);
        Notify(nameof(Selected));
    }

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

    // ---- 확인 창 ----

    public enum Dialog { None, ConfirmUninstall, ConfirmClean }
    public Dialog OpenDialog { get; private set; }
    public void AskUninstall() { if (Plan?.CanRun == true) { OpenDialog = Dialog.ConfirmUninstall; Notify(); } }
    public void AskClean() { if (Selection.Count > 0) { OpenDialog = Dialog.ConfirmClean; Notify(); } }
    public void CloseDialog() { OpenDialog = Dialog.None; Notify(); }

    // ---- ① 실행 ----

    public UninstallStage Stage { get; private set; } = UninstallStage.List;
    public DateTime? RunStartedAt { get; private set; }
    public UninstallResult? RunResult { get; private set; }
    /// <summary>제거한 앱(목록에서 사라진 뒤에도 화면에 쓰려고 붙잡아 둔다)</summary>
    public AppEntry? Target { get; private set; }
    public UninstallPlan? TargetPlan { get; private set; }
    public bool HasWindow => _process is not null;

    public async Task StartUninstallAsync()
    {
        if (OpenDialog != Dialog.ConfirmUninstall || Plan is not { CanRun: true } plan || Selected is null) return;
        OpenDialog = Dialog.None;
        Target = Selected;
        TargetPlan = plan;
        RunResult = null;
        Stage = UninstallStage.Running;
        RunStartedAt = DateTime.Now;
        _stopWaiting = new CancellationTokenSource();
        Notify();
        var result = await _engine.RunAsync(plan, p => _process = p, _stopWaiting.Token);
        _process = null;
        RunResult = result;
        if (result.Status == UninstallStatus.Removed) await ScanAsync();
        else Notify();
    }

    public void StopWaiting() => _stopWaiting?.Cancel();

    public bool BringToFront() => _process?.BringToFront() ?? false;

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

    // ---- ② 남은 흔적 ----

    public LeftoverScanResult? Scan { get; private set; }
    public HashSet<string> Selection { get; } = new(StringComparer.Ordinal);

    public async Task ScanAsync()
    {
        if (Target is null) return;
        Stage = UninstallStage.Scanning;
        Notify();
        Scan = await _engine.ScanAsync(Target);
        Selection.Clear();
        foreach (var id in Scan.DefaultSelection) Selection.Add(id);
        Stage = UninstallStage.Leftovers;
        Notify();
    }

    public void Toggle(string id, bool on)
    {
        if (on) Selection.Add(id); else Selection.Remove(id);
        Notify(nameof(Selection));
    }

    public IEnumerable<LeftoverItem> SelectedItems => Scan?.Items.Where(i => Selection.Contains(i.Id)) ?? [];
    public long SelectedBytes => SelectedItems.Where(i => !i.IsRegistry).Sum(i => i.Size);

    // ---- ③ 정리 · ④ 완료 ----

    public LeftoverCleanReport? UserReport { get; private set; }
    public AdminCleanResult? AdminResult { get; private set; }
    /// <summary>관리자 항목 중 UAC 거절 · 실패로 건너뛴 것</summary>
    public IReadOnlyList<LeftoverItem> AdminSkipped { get; private set; } = [];

    public async Task ConfirmCleanAsync()
    {
        if (OpenDialog != Dialog.ConfirmClean || Scan is null || Stage != UninstallStage.Leftovers) return;
        OpenDialog = Dialog.None;
        Stage = UninstallStage.Cleaning;
        Notify();
        var ids = Selection.ToHashSet(StringComparer.Ordinal);
        var user = ids.Where(id => Scan.Item(id) is { RequiresAdmin: false }).ToHashSet(StringComparer.Ordinal);
        var admin = ids.Where(id => Scan.Item(id) is { RequiresAdmin: true }).ToHashSet(StringComparer.Ordinal);
        UserReport = user.Count > 0 ? await _engine.CleanUserAsync(Scan, user) : new LeftoverCleanReport { Outcomes = [] };
        await CleanAdminAsync(admin);
        Stage = UninstallStage.Done;
        Notify();
    }

    private async Task CleanAdminAsync(HashSet<string> admin)
    {
        if (Scan is null) return;
        if (admin.Count == 0) { AdminResult = null; AdminSkipped = []; return; }
        AdminResult = await _engine.CleanAdminAsync(Scan, admin);
        AdminSkipped = AdminResult.Status == AdminCleanStatus.Done ? [] : Scan.Items.Where(i => admin.Contains(i.Id)).ToList();
    }

    /// <summary>완료 화면의 "관리자 항목만 다시 정리…"</summary>
    public async Task RetryAdminAsync()
    {
        var ids = AdminSkipped.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        Stage = UninstallStage.Cleaning;
        Notify();
        await CleanAdminAsync(ids);
        Stage = UninstallStage.Done;
        Notify();
    }

    /// <summary>모든 결과(사용자 + 관리자)</summary>
    public IEnumerable<LeftoverOutcome> Outcomes =>
        (UserReport?.Outcomes ?? []).Concat(AdminResult?.Report?.Outcomes ?? []);

    public IEnumerable<string> BackupPaths =>
        new[] { UserReport?.BackupPath, AdminResult?.Report?.BackupPath }.Where(p => p is not null).Select(p => p!);

    /// <summary>고르지 않아 그대로 둔 항목</summary>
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
        UserReport = null;
        AdminResult = null;
        AdminSkipped = [];
        Selection.Clear();
        Target = null;
        await RefreshAsync();
    }
}
