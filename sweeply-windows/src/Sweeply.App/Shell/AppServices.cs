using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.Connect;
using Sweeply.Core;
using Sweeply.Ui.Uninstall;
using System.IO;

namespace Sweeply.App.Shell;

/// <summary>페이지들이 함께 쓰는 것. 뷰모델은 처음 쓸 때 만든다.</summary>
public sealed class AppServices
{
    private SmartScanViewModel? _scan;
    private LargeFilesViewModel? _large;
    private SettingsViewModel? _settings;
    private UninstallViewModel? _appRemoval;
    private Task? _loadApps;
    private IUninstallEngine? _uninstall;
    private McpConnector? _connector;

    public required ISweeplyEngine Engine { get; init; }
    public required IConfirmService Confirm { get; init; }
    public required ISystemLinks Links { get; init; }
    public required ISettingsStore SettingsStore { get; init; }
    public required IUpdateSource Updates { get; init; }
    public IUninstallEngine Uninstall
    {
        get => _uninstall ??= UninstallEngine.CreateUserPreview(LeftoverEnvironment.Current);
        init => _uninstall = value;
    }
    public McpConnector Connector
    {
        get => _connector ??= new McpConnector(ConnectPaths.Current, Path.Combine(AppContext.BaseDirectory, "sweeply-mcp.exe"));
        init => _connector = value;
    }

    public UninstallViewModel AppRemoval => _appRemoval ??= new UninstallViewModel(Uninstall);
    public void LoadAppsOnce() => _ = _loadApps ??= AppRemoval.RefreshAsync();

    public SmartScanViewModel SmartScan => _scan ??= new SmartScanViewModel(Engine, Confirm);
    public LargeFilesViewModel LargeFiles => _large ??= CreateLargeFiles();

    private LargeFilesViewModel CreateLargeFiles()
    {
        var vm = new LargeFilesViewModel(Engine, Confirm);
        // 큰 파일을 휴지통으로 옮기면 스마트 스캔이 잰 휴지통 크기는 더 맞지 않는다(Cleaner도 비우기 직전에 다시 재서 막는다)
        vm.Trashed += () => SmartScan.MarkRecycleBinChanged();
        return vm;
    }
    public SettingsViewModel Settings => _settings ??= new SettingsViewModel(SettingsStore, Updates);

    /// <summary>실제 앱: 지금 사용자의 프로필을 보는 엔진(CoreEngine), 앱 안 확인 창</summary>
    public static AppServices CreateReal(IConfirmService confirm) => new()
    {
        Engine = new CoreEngine(UserLocations.Current),
        Confirm = confirm,
        Links = new SystemLinks(),
        SettingsStore = new JsonSettingsStore(),
        Updates = new GitHubReleases(),
    };
}
