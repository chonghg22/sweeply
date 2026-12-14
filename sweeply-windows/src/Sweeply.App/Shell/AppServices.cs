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
    private HomeViewModel? _home;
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
        get => _uninstall ??= UninstallEngine.Current;
        init => _uninstall = value;
    }
    public McpConnector Connector
    {
        get => _connector ??= new McpConnector(ConnectPaths.Current, Path.Combine(AppContext.BaseDirectory, "sweeply-mcp.exe"));
        init => _connector = value;
    }

    /// <summary>시스템 드라이브 공간(홈 · 사이드바 디스크 카드)</summary>
    public IDiskInfo Disk { get; init; } = new SystemDisk();

    /// <summary>다른 페이지로 가기(창이 채운다. 홈 타일 · 단추가 쓴다)</summary>
    public Action<string> Navigate { get; set; } = _ => { };

    public HomeViewModel Home => _home ??= new HomeViewModel(SmartScan, Disk);

    /// <summary>스마트 스캔을 아직 안 했으면 시작한다(읽기만 한다)</summary>
    public void StartScanOnce()
    {
        if (SmartScan.State == PageState.Idle) _ = SmartScan.ScanAsync();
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
