using Sweeply.Core;
using Sweeply.Core.Elevation;

namespace Sweeply.Ui.Uninstall;

/// <summary>화면이 쓰는 엔진 동작. 실제는 <see cref="UninstallEngine"/>, 미리보기 · 시험은 가짜 앱 환경으로 만든다.</summary>
public interface IUninstallEngine
{
    Task<AppInventoryResult> ListAppsAsync();
    UninstallPlan Plan(AppEntry app);
    Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stopWaiting);
    RemovalVerdict Check(AppEntry app);
    Task<LeftoverScanResult> ScanAsync(AppEntry app);
    /// <summary>사용자 항목만, 앱 본체에서(관리자 권한 없음)</summary>
    Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids);
    void OpenRecycleBin();
    void OpenFolder(string path);

    // ---- 관리자 도우미(UAC 1번) · 크기 재기 · 고장 난 앱 ----

    /// <summary>관리자 도우미가 있는지(없으면 모든 사용자 앱은 Windows 설정으로 안내)</summary>
    bool AdminAvailable => false;

    /// <summary>모든 사용자 설치 앱 제거: 앱 정보만 도우미에 넘긴다(도우미가 HKLM을 다시 읽어 명령을 만든다).</summary>
    Task<UninstallResult> RunAdminAsync(UninstallPlan plan, Action<AdminUninstallStarted>? started, CancellationToken stopWaiting) =>
        Task.FromResult(new UninstallResult(UninstallStatus.RequiresAdministrator, Uninstaller.WindowsRemovalGuide));

    /// <summary>사용자 · 관리자 영역을 모두 찾는다(관리자 항목은 처음엔 꺼 둔다). <paramref name="broken"/>: 제거 프로그램이 없는 앱의 흔적 찾기.</summary>
    Task<LeftoverScanResult> ScanAllAsync(AppEntry app, bool broken) => ScanAsync(app);

    /// <summary>관리자 항목: 항목 ID만 도우미에 넘긴다(도우미가 다시 찾은 것만 정리)</summary>
    Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
        Task.FromResult(new AdminCleanResult(AdminCleanStatus.Failed, null, "관리자 도우미가 없어요"));

    /// <summary>EstimatedSize가 없는 앱의 설치 폴더를 직접 잰다(안전할 때만, 정션은 따라가지 않음)</summary>
    long? MeasureInstallFolder(AppEntry app, Func<bool> isCancelled) => null;

    /// <summary>관리자 도우미가 띄운 제거 프로그램 창을 앞으로</summary>
    bool BringToFront(int pid) => LaunchedProcess.BringToFront(pid);
}

/// <summary>실제 엔진: 현재 사용자 범위 앱 제거 + 관리자 도우미(모든 사용자 앱 제거 · 관리자 영역 흔적 정리).</summary>
public sealed class UninstallEngine : IUninstallEngine
{
    private readonly LeftoverEnvironment _env;
    private readonly Func<AppInventoryResult> _list;
    private readonly IAdminHelper? _admin;
    private readonly MachineUninstallPolicy? _policy;

    public static UninstallEngine Current { get; } = new(LeftoverEnvironment.Current,
        () => AppInventory.Scan(LeftoverEnvironment.Current.Registry, includeMsix: true),
        ElevationClient.HelperAvailable ? ElevationClient.Installed : null);

    /// <summary>사용자 범위만(관리자 도우미 없음): 미리보기 · 시험</summary>
    public static UninstallEngine CreateForUser(LeftoverEnvironment env) =>
        new(env, () => AppInventory.Scan(env.Registry, includeMsix: env.Registry.IsReal));

    public UninstallEngine(LeftoverEnvironment env, Func<AppInventoryResult> list) : this(env, list, null) { }

    internal UninstallEngine(LeftoverEnvironment env, Func<AppInventoryResult> list, IAdminHelper? admin, MachineUninstallPolicy? policy = null)
    {
        _env = env;
        _list = list;
        _admin = admin;
        _policy = policy;
    }

    /// <summary>시험 · 미리보기: 관리자 도우미 대신 같은 서비스를 이 프로세스에서 부르는 엔진</summary>
    internal static UninstallEngine CreateWithHelper(LeftoverEnvironment env, IAdminHelper admin, MachineUninstallPolicy policy) =>
        new(env, () => AppInventory.Scan(env.Registry, includeMsix: env.Registry.IsReal), admin, policy);

    private Uninstaller Uninstaller() => new(_env, _policy);

    public bool AdminAvailable => _admin is not null;
    public Task<AppInventoryResult> ListAppsAsync() => Task.Run(_list);

    public UninstallPlan Plan(AppEntry app)
    {
        var plan = Uninstaller().Plan(app);
        // 도우미가 없으면(개발 빌드 등) 모든 사용자 앱은 예전처럼 Windows 설정으로 안내
        return plan.RequiresAdmin && _admin is null
            ? plan with { Kind = UninstallKind.manual, Executable = null, Arguments = "", RequiresAdmin = false, Note = Core.Uninstaller.WindowsRemovalGuide }
            : plan;
    }

    public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stopWaiting) =>
        Task.Run(() => Uninstaller().RunAsync(plan, started, stopWaiting));

    public Task<UninstallResult> RunAdminAsync(UninstallPlan plan, Action<AdminUninstallStarted>? started, CancellationToken stopWaiting) =>
        _admin is null
            ? Task.FromResult(new UninstallResult(UninstallStatus.RequiresAdministrator, Core.Uninstaller.WindowsRemovalGuide))
            : Task.Run(() => Uninstaller().RunAdminAsync(plan, _admin, started, stopWaiting));

    public RemovalVerdict Check(AppEntry app) => Uninstaller().Check(app);

    public Task<LeftoverScanResult> ScanAsync(AppEntry app) => Task.Run(() => new LeftoverScanner(_env).Scan(AppIdentity.From(app),
            new LeftoverScanner.Options { IncludeAdmin = false }));

    public Task<LeftoverScanResult> ScanAllAsync(AppEntry app, bool broken) => Task.Run(() => new LeftoverScanner(_env).Scan(AppIdentity.From(app),
            new LeftoverScanner.Options { IncludeAdmin = _admin is not null, BrokenApp = broken }));

    public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
        Task.Run(() => new Cleaner(_env).CleanLeftovers(ids, scan, admin: false));

    public Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
        _admin is null
            ? Task.FromResult(new AdminCleanResult(AdminCleanStatus.Failed, null, "관리자 도우미가 없어요"))
            : _admin.CleanAsync(scan, ids);

    public long? MeasureInstallFolder(AppEntry app, Func<bool> isCancelled) =>
        app.Source == AppSource.msix ? null : InstallFolderSize.Measure(app.InstallLocation, isCancelled);

    public void OpenRecycleBin() => LaunchedProcess.OpenRecycleBin();
    public void OpenFolder(string path) => LaunchedProcess.OpenFolderInExplorer(path);
}
