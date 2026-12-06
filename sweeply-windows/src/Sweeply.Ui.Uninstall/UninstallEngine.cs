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
    /// <summary>관리자 항목만, UAC 도우미로</summary>
    Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids);
    void OpenRecycleBin();
    void OpenFolder(string path);
}

/// <summary>실제 엔진: 이 PC의 앱 목록 · 실제 위치 · 실제 UAC 도우미.</summary>
public sealed class UninstallEngine : IUninstallEngine
{
    private readonly LeftoverEnvironment _env;
    private readonly Func<AppInventoryResult> _list;
    private readonly ElevationClient? _elevation;

    public static UninstallEngine Current { get; } = new(LeftoverEnvironment.Current, () => AppInventory.Scan(includeMsix: true), new ElevationClient());

    public static UninstallEngine CreateUserPreview(LeftoverEnvironment env) =>
        new(env, () => AppInventory.Scan(env.Registry, includeMsix: env.Registry.IsReal), null);

    public UninstallEngine(LeftoverEnvironment env, Func<AppInventoryResult> list, ElevationClient? elevation)
    {
        _env = env;
        _list = list;
        _elevation = elevation;
    }

    public Task<AppInventoryResult> ListAppsAsync() => Task.Run(_list);
    public UninstallPlan Plan(AppEntry app)
    {
        var plan = new Uninstaller(_env).Plan(app);
        if (_elevation is null && plan.CanRun && !CanRunWithoutAdmin(plan))
            return plan with { Kind = UninstallKind.manual, Note = "설정 › 앱 › 설치된 앱에서 직접 제거하세요." };
        return plan;
    }

    private static bool CanRunWithoutAdmin(UninstallPlan plan) =>
        (plan.App.Source is AppSource.win32User or AppSource.msix) && plan.Kind != UninstallKind.msiexec;
    public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stopWaiting) =>
        _elevation is null && !CanRunWithoutAdmin(plan)
            ? Task.FromResult(new UninstallResult(UninstallStatus.Failed, "이 제거는 미리보기에서 실행할 수 없어요."))
            : Task.Run(() => new Uninstaller(_env).RunAsync(plan, started, stopWaiting, allowElevation: _elevation is not null));
    public RemovalVerdict Check(AppEntry app) => new Uninstaller(_env).Check(app);
    public Task<LeftoverScanResult> ScanAsync(AppEntry app) => Task.Run(() => new LeftoverScanner(_env).Scan(AppIdentity.From(app),
            new LeftoverScanner.Options { IncludeAdmin = _elevation is not null }));
    public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
        Task.Run(() => new Cleaner(_env).CleanLeftovers(ids, scan, admin: false));
    public Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
        _elevation?.CleanAsync(scan, ids)
        ?? Task.FromResult(new AdminCleanResult(AdminCleanStatus.Failed, null, "이 미리보기에서는 사용자 항목만 정리할 수 있어요."));
    public void OpenRecycleBin() => LaunchedProcess.OpenRecycleBin();
    public void OpenFolder(string path) => LaunchedProcess.OpenFolderInExplorer(path);
}
