using System.Windows;
using Sweeply.App.ViewModels;
using Sweeply.App.Views;
using Sweeply.Connect.Wpf;
using Sweeply.Ui.Uninstall;

namespace Sweeply.App.Shell;

public enum NavPlacement { Top, Footer }

/// <summary>
/// 왼쪽 탐색의 페이지 하나.
/// <list type="bullet">
/// <item><c>Key</c>: 고유 이름(시험 · 스크린샷 도구가 씀)</item>
/// <item><c>Glyph</c>: Segoe Fluent Icons 코드(예: <c>""</c>)</item>
/// <item><c>Create</c>: 처음 열 때 한 번 부른다. 테마를 바꾸면 다시 부른다(상태는 뷰모델에 있다).</item>
/// <item><c>Badge</c>: 탐색 항목 오른쪽 작은 글자(선택)</item>
/// <item><c>OnShown</c>: 페이지가 보일 때마다 부른다(선택, 예: 처음 열 때 스캔 시작)</item>
/// </list>
/// 아래 init 속성은 사이드바 · 홈 타일 모양이다: 묶음(정리 · 관리 · 점검 · 연결), 레일의 짧은 이름, 초안 A의 기능 색, 설명.
/// </summary>
public sealed record PageInfo(
    string Key,
    string Glyph,
    string Title,
    Func<AppServices, FrameworkElement> Create,
    NavPlacement Placement = NavPlacement.Top,
    Func<AppServices, INavBadge?>? Badge = null,
    Action<AppServices>? OnShown = null)
{
    /// <summary>사이드바 묶음 이름(홈 · 설정은 없음)</summary>
    public string? Group { get; init; }
    /// <summary>다크(B) 아이콘 레일 아래 짧은 이름</summary>
    public string Rail { get; init; } = "";
    /// <summary>라이트(A) 타일 · 사이드바 아이콘 색</summary>
    public string Color { get; init; } = "#4C6EF5";
    /// <summary>홈 타일 · 빈 화면 설명</summary>
    public string Description { get; init; } = "";
    /// <summary>홈 타일 이름(없으면 Title)</summary>
    public string? TileTitle { get; init; }
    /// <summary>false면 아직 엔진이 없는 기능: '곧 나와요' 빈 화면</summary>
    public bool Ready { get; init; } = true;
    /// <summary>홈 타일에 나오는가</summary>
    public bool OnHome => Group is not null;
}

/// <summary>
/// 페이지 등록부. <b>새 페이지를 끼우려면 아래 목록의 한 줄만 바꾼다.</b>
/// 페이지는 <see cref="AppServices"/>에서 엔진 · 확인 창 · 링크 열기를 받아 쓴다.
/// </summary>
public static class Pages
{
    public static IReadOnlyList<PageInfo> All { get; } =
    [
        new("home", "", "홈", s => HomeView.Create(s), OnShown: s => { s.StartScanOnce(); s.Home.Refresh(); _ = s.WarmUpPcCareOnce(); }) { Rail = "홈" },
        new("scan", "", "스마트 스캔", s => new SmartScanPage(s.SmartScan, s.Links),
            Badge: s => s.SmartScan, OnShown: s => s.StartScanOnce())
            { Group = "정리", Rail = "스캔", Color = "#4C6EF5", Description = "안전하게 비울 것만 골라요" },
        new("storage", "", "저장 공간 분석", s => new StoragePage(s.Storage), Badge: s => s.Storage, OnShown: s => _ = s.Storage.OpenAsync())
            { Group = "정리", Rail = "공간", Color = "#0CA678", Description = "무엇이 공간을 차지하는지 봐요" },
        new("large", "", "큰 파일 찾기", s => new LargeFilesPage(s.LargeFiles),
            OnShown: s => { if (s.LargeFiles.State == PageState.Idle) _ = s.LargeFiles.ScanAsync(); })
            { Group = "정리", Rail = "큰 파일", Color = "#F76707", Description = "자리 차지하는 파일을 찾아요" },
        new("apps", "", "앱 제거", s => new AppsUninstallPage(s.AppRemoval), OnShown: s => s.LoadAppsOnce())
            { Group = "정리", Rail = "앱 제거", Color = "#D6336C", Description = "안 쓰는 앱을 깔끔하게 지워요" },
        new("startup", "", "시작 프로그램", s => new StartupPage(s.Startup), Badge: s => s.Startup, OnShown: s => _ = s.Startup.EnsureLoaded())
            { Group = "관리", Rail = "시작", Color = "#2F9E44", Description = "부팅을 늦추는 앱을 꺼요", TileTitle = "시작 프로그램 관리" },
        new("tasks", "", "예약 작업", s => new TasksPage(s.Tasks), OnShown: s => _ = s.Tasks.EnsureLoaded())
            { Group = "관리", Rail = "예약", Color = "#1C7ED6", Description = "몰래 도는 작업을 살펴봐요" },
        new("health", "", "PC 상태", s => new HealthPage(s.Health), OnShown: s => _ = s.Health.EnsureLoaded())
            { Group = "점검", Rail = "PC 상태", Color = "#E03131", Description = "디스크 건강 · 사용시간" },
        new("bsod", "", "블루스크린 기록", s => new CrashPage(s.Crashes), OnShown: s => _ = s.Crashes.EnsureLoaded())
            { Group = "점검", Rail = "블루스크린", Color = "#AE3EC9", Description = "언제 왜 멈췄는지 알려 줘요" },
        new("dns", "", "DNS·hosts 점검", s => new DnsPage(s.Dns), OnShown: s => _ = s.Dns.EnsureLoaded())
            { Group = "점검", Rail = "DNS", Color = "#1098AD", Description = "인터넷 설정이 바뀌었는지 봐요" },
        new("sysinfo", "", "시스템 정보", s => new SysInfoPage(s.SysInfo), OnShown: s => _ = s.SysInfo.EnsureLoaded())
            { Group = "점검", Rail = "시스템", Color = "#495057", Description = "CPU · 메모리 · 그래픽카드" },
        new("ai", "", "AI 연결", s => new AiConnectView(s.Connector))
            { Group = "연결", Rail = "AI", Color = "#F59F00", Description = "Claude에게 PC 관리를 맡겨요" },
        new("settings", "", "설정", s => new SettingsPage(s.Settings, s.Links), NavPlacement.Footer, Badge: s => s.Settings) { Rail = "설정", Color = "#495057" },
    ];

    /// <summary>사이드바 묶음 순서</summary>
    public static IReadOnlyList<string> Groups { get; } = ["정리", "관리", "점검", "연결"];

    public static PageInfo Get(string key) => All.First(p => p.Key == key);

    public static bool Exists(string key) => All.Any(p => p.Key == key);

}
