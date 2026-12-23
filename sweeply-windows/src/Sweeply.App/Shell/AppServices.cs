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
    private StartupViewModel? _startup;
    private ScheduledTasksViewModel? _tasks;
    private PcHealthViewModel? _health;
    private CrashHistoryViewModel? _crashes;
    private DnsViewModel? _dns;
    private SystemInfoViewModel? _sysinfo;
    private Task? _warmUp;
    private StorageViewModel? _storage;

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

    /// <summary>PC 관리 엔진(시작 프로그램 · 예약 작업 켬/끔과 읽기 전용 점검). 시험 · 캡처 도구는 가짜를 넣는다.</summary>
    public IPcCareEngine PcCare { get; init; } = new CorePcCare();

    public StartupViewModel Startup => _startup ??= new StartupViewModel(PcCare);
    public ScheduledTasksViewModel Tasks => _tasks ??= new ScheduledTasksViewModel(PcCare);
    public PcHealthViewModel Health => _health ??= new PcHealthViewModel(PcCare);
    public CrashHistoryViewModel Crashes => _crashes ??= new CrashHistoryViewModel(PcCare);
    public DnsViewModel Dns => _dns ??= new DnsViewModel(PcCare);
    public SystemInfoViewModel SysInfo => _sysinfo ??= new SystemInfoViewModel(PcCare);

    /// <summary>홈 타일 · 게이지 카드에 쓸 값을 한 번 읽는다(모두 읽기만 한다). 하나씩 차례로 읽어 PC에 부담을 덜 준다.</summary>
    public Task WarmUpPcCareOnce() => _warmUp ??= WarmUpAsync();

    private async Task WarmUpAsync()
    {
        await Startup.EnsureLoaded();
        await Health.EnsureLoaded();
        await SysInfo.EnsureLoaded();
        await Crashes.EnsureLoaded();
        await Dns.EnsureLoaded();
        await Tasks.EnsureLoaded();
    }

    /// <summary>저장 공간 분석 엔진(읽기 전용). 시험 · 캡처 도구는 가짜를 넣는다.</summary>
    public IStorageEngine StorageEngine { get; init; } = new CoreStorageEngine();

    /// <summary>저장 공간 분석(읽기만 한다). 정리 가능은 스마트 스캔 결과를 쓰고, 지우기는 다른 기능으로 넘긴다.</summary>
    public StorageViewModel Storage => _storage ??= new StorageViewModel(StorageEngine, SmartScan)
    {
        Navigate = key => Navigate(key),
        ShowApp = ShowAppInUninstall,
        CopyText = text =>
        {
            try { System.Windows.Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        },
    };

    /// <summary>앱 제거 화면을 열어 그 앱을 찾아 고른다(제거는 앱 제거 화면의 확인을 거친다)</summary>
    private void ShowAppInUninstall(string name)
    {
        var vm = AppRemoval;
        vm.SetFilter(AppFilter.All);
        vm.SetSearch(name);
        void Pick()
        {
            var app = vm.Apps.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (app is not null) vm.Select(app);
        }
        if (vm.Apps.Count > 0) Pick();
        else _ = (_loadApps ??= vm.RefreshAsync()).ContinueWith(_ => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Pick),
            TaskScheduler.Default);
        Navigate("apps");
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

    public UninstallViewModel AppRemoval => _appRemoval ??= CreateAppRemoval();

    /// <summary>앱 제거 화면: 마지막 정렬을 settings.json에서 되살리고, 바꾸면 저장한다(다른 설정은 그대로).</summary>
    private UninstallViewModel CreateAppRemoval()
    {
        var vm = new UninstallViewModel(Uninstall);
        var saved = SettingsStore.Load();
        vm.RestoreSort(saved.AppSort, saved.AppSortDescending);
        vm.SortChanged += (key, descending) => SettingsStore.Save(SettingsStore.Load() with { AppSort = key, AppSortDescending = descending });
        return vm;
    }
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
