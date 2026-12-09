using System.Windows;
using Sweeply.App.ViewModels;
using Sweeply.App.Views;

namespace Sweeply.App.Shell;

public enum NavPlacement { Top, Footer }

/// <summary>
/// 왼쪽 탐색의 페이지 하나.
/// <list type="bullet">
/// <item><c>Key</c>: 고유 이름(시험 · 스크린샷 도구가 씀)</item>
/// <item><c>Glyph</c>: Segoe Fluent Icons 코드(예: <c>"\uE71D"</c>)</item>
/// <item><c>Create</c>: 처음 열 때 한 번 부른다. 만든 페이지는 앱이 끝날 때까지 다시 쓴다(상태 유지).</item>
/// <item><c>Badge</c>: 탐색 항목 오른쪽 작은 글자(선택)</item>
/// <item><c>OnShown</c>: 페이지가 보일 때마다 부른다(선택, 예: 처음 열 때 스캔 시작)</item>
/// </list>
/// </summary>
public sealed record PageInfo(
    string Key,
    string Glyph,
    string Title,
    Func<AppServices, FrameworkElement> Create,
    NavPlacement Placement = NavPlacement.Top,
    Func<AppServices, INavBadge?>? Badge = null,
    Action<AppServices>? OnShown = null);

/// <summary>
/// 페이지 등록부. <b>새 페이지를 끼우려면 아래 목록의 한 줄만 바꾼다.</b>
/// 예: 앱 제거 페이지를 만들었으면 <c>Placeholder</c> 줄을 <c>s =&gt; new AppsPage(s)</c>로 바꾼다.
/// 페이지는 <see cref="AppServices"/>에서 엔진 · 확인 창 · 링크 열기를 받아 쓴다.
/// </summary>
public static class Pages
{
    public static IReadOnlyList<PageInfo> All { get; } =
    [
        new("scan", "\uE945", "스마트 스캔", s => new SmartScanPage(s.SmartScan, s.Links),
            Badge: s => s.SmartScan, OnShown: s => { if (s.SmartScan.State == PageState.Idle) _ = s.SmartScan.ScanAsync(); }),
        new("large", "\uE721", "큰 파일 찾기", s => new LargeFilesPage(s.LargeFiles),
            OnShown: s => { if (s.LargeFiles.State == PageState.Idle) _ = s.LargeFiles.ScanAsync(); }),
        // 앱 제거 · AI 연결은 다른 작업에서 채운다(자리만).
        new("apps", "\uE71D", "앱 제거", _ => new PlaceholderPage("앱 제거", "설치한 앱을 공식 제거 프로그램으로 지우는 화면이 여기에 들어와요.")),
        new("ai", "\uE71B", "AI 연결", _ => new PlaceholderPage("AI 연결", "Claude · Cursor 같은 AI 앱에 Sweeply를 연결하는 화면이 여기에 들어와요.")),
        new("settings", "\uE713", "설정", s => new SettingsPage(s.Settings, s.Links), NavPlacement.Footer, Badge: s => s.Settings),
    ];

    public static PageInfo Get(string key) => All.First(p => p.Key == key);
}
