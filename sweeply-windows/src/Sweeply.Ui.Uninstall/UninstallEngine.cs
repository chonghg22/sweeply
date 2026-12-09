using Sweeply.Core;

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
}

/// <summary>실제 엔진: 현재 사용자 범위의 앱 제거와 남은 흔적 정리.</summary>
public sealed class UninstallEngine : IUninstallEngine
{
    private readonly LeftoverEnvironment _env;
    private readonly Func<AppInventoryResult> _list;
    public static UninstallEngine Current { get; } = CreateForUser(LeftoverEnvironment.Current);

    public static UninstallEngine CreateForUser(LeftoverEnvironment env) =>
        new(env, () => AppInventory.Scan(env.Registry, includeMsix: env.Registry.IsReal));

    public UninstallEngine(LeftoverEnvironment env, Func<AppInventoryResult> list)
    {
        _env = env;
        _list = list;
    }

    public Task<AppInventoryResult> ListAppsAsync() => Task.Run(_list);
    public UninstallPlan Plan(AppEntry app) => new Uninstaller(_env).Plan(app);
    public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stopWaiting) =>
        Task.Run(() => new Uninstaller(_env).RunAsync(plan, started, stopWaiting));
    public RemovalVerdict Check(AppEntry app) => new Uninstaller(_env).Check(app);
    public Task<LeftoverScanResult> ScanAsync(AppEntry app) => Task.Run(() => new LeftoverScanner(_env).Scan(AppIdentity.From(app),
            new LeftoverScanner.Options { IncludeAdmin = false }));
    public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
        Task.Run(() => new Cleaner(_env).CleanLeftovers(ids, scan, admin: false));
    public void OpenRecycleBin() => LaunchedProcess.OpenRecycleBin();
    public void OpenFolder(string path) => LaunchedProcess.OpenFolderInExplorer(path);
}
