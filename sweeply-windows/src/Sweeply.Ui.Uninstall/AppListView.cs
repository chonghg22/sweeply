using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sweeply.Core;
using static Sweeply.Ui.Uninstall.Ui;

namespace Sweeply.Ui.Uninstall;

/// <summary>앱 목록(왼쪽) + 고른 앱의 제거 방법(오른쪽). 데스크톱 앱은 공식 제거 프로그램, 스토어 앱은 Windows에 맡긴다.</summary>
internal sealed class AppListView : UserControl
{
    private readonly UninstallViewModel _vm;
    private readonly StackPanel _list = new();
    private readonly ContentControl _detail = new();
    private readonly ComboBox _filter;
    private readonly TextBlock _subtitle;
    private bool _updatingFilter;

    public AppListView(UninstallViewModel vm)
    {
        _vm = vm;
        var page = new DockPanel().PageMargin();
        var header = Header("앱 제거", "공식 제거 프로그램으로 지운 뒤, 남은 설정 · 캐시 · 바로가기 · 레지스트리까지 찾아 정리해요",
            Btn("새로 고침", "", click: () => _ = _vm.RefreshAsync()));
        _subtitle = (TextBlock)((StackPanel)((Grid)header).Children[0]).Children[1];
        DockPanel.SetDock(header, Dock.Top);
        page.Children.Add(header);

        var search = new TextBox { Text = vm.Search, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(10, 6, 10, 6) };
        var hint = T("앱 검색", "Body").Fg("TextFillColorTertiaryBrush").VCenter().M(12, 0, 0, 8).Also(t => t.IsHitTestVisible = false);
        hint.Visibility = vm.Search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        search.TextChanged += (_, _) => { hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; _vm.SetSearch(search.Text); };
        var searchBox = new Grid { Children = { search, hint } };
        _filter = new ComboBox { Width = 170, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        _filter.SelectionChanged += (_, _) => { if (!_updatingFilter && _filter.SelectedIndex >= 0) _vm.SetFilter((AppFilter)_filter.SelectedIndex); };
        var left = new DockPanel { Width = 380 };
        DockPanel.SetDock(searchBox, Dock.Top); left.Children.Add(searchBox);
        DockPanel.SetDock(_filter, Dock.Top); left.Children.Add(_filter);
        left.Children.Add(Scroll(_list));
        DockPanel.SetDock(left, Dock.Left);
        page.Children.Add(left);
        page.Children.Add(Scroll(_detail).M(20, 0, 0, 0));
        // 창이 좁으면 목록을 줄여 오른쪽 설명이 읽을 만한 폭을 갖게 한다(최소 창 900에서도)
        page.SizeChanged += (_, e) => left.Width = Math.Clamp(e.NewSize.Width * 0.45, 280, 380);
        Content = page;
        Update();
    }

    public void Update()
    {
        _updatingFilter = true;
        _filter.ItemsSource = new[] { $"모든 앱 ({_vm.CountOf(AppFilter.All)})", $"데스크톱 앱 ({_vm.CountOf(AppFilter.Desktop)})", $"스토어 앱 ({_vm.CountOf(AppFilter.Store)})" };
        _filter.SelectedIndex = (int)_vm.Filter;
        _updatingFilter = false;
        _subtitle.Text = _vm.Loading ? "설치된 앱을 읽는 중…" : _vm.LoadError is { } err ? "앱 목록을 읽지 못했어요: " + err
            : "공식 제거 프로그램으로 지운 뒤, 남은 설정 · 캐시 · 바로가기 · 레지스트리까지 찾아 정리해요";

        _list.Children.Clear();
        foreach (var a in _vm.VisibleApps)
        {
            var name = H(T(a.Name, "BodyStrong").Also(t => t.MaxWidth = 230));
            if (a.Source == AppSource.msix && a.IsRemovable) name.Children.Add(Tag("스토어", "neutral"));
            if (!a.IsRemovable) name.Children.Add(Tag(a.UninstallKind == UninstallKind.manual ? "안내만" : "제거 불가", "neutral"));
            string kind = a.Source == AppSource.msix ? "스토어" : a.Source == AppSource.win32User ? "데스크톱 · 이 사용자" : "데스크톱 · 모든 사용자";
            var row = Row(Initial(a.Name, 32, 14), V(name, T($"{a.Publisher ?? "게시자 없음"} · {kind}", "Secondary")).VCenter(),
                T(a.EstimatedSize is { } s ? Bytes(s) : "—", "Secondary", 13), 12);
            var item = new Border { Child = row, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand };
            item.Background = System.Windows.Media.Brushes.Transparent;
            if (a.Id == _vm.Selected?.Id)
            {
                item.Bg("SubtleFillColorSecondaryBrush");
                item.Loaded += (_, _) => item.BringIntoView();
            }
            if (a.UninstallKind == UninstallKind.none) item.Opacity = 0.55;
            var captured = a;
            item.MouseLeftButtonUp += (_, _) => _vm.Select(captured);
            _list.Children.Add(item);
        }
        if (_list.Children.Count == 0 && !_vm.Loading)
            _list.Children.Add(T(_vm.Search.Length > 0 ? "검색에 맞는 앱이 없어요" : "앱이 없어요", "Secondary").M(12, 8, 0, 0));
        _detail.Content = _vm.Selected is { } sel && _vm.Plan is { } plan ? Detail(sel, plan) : null;
    }

    private UIElement Detail(AppEntry a, UninstallPlan plan)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 10, 0) }; // 세로 스크롤 막대가 카드 가장자리를 덮지 않게
        string meta = $"{a.Publisher ?? "게시자 없음"}{(a.Version is { Length: > 0 } v ? " · 버전 " + v : "")} · {AppsUninstallPage.KindText(a)}{(a.EstimatedSize is { } s ? " · 약 " + Bytes(s) : "")}";
        p.Children.Add(Row(Initial(a.Name, 56, 24), V(T(a.Name, "Subtitle"), T(meta, "Secondary", 13).Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 4, 0, 0)).VCenter(), null).M(0, 0, 0, 16));

        switch (plan.Kind)
        {
            case UninstallKind.msixPackage:
                p.Children.Add(Card(V(
                    T("Windows에 제거를 맡겨요", "BodyStrong"),
                    T($"이 사용자 계정에서 {Short(a)}을(를) 제거해요. 앱 데이터(설정 · 캐시)도 Windows가 함께 지우고, 휴지통에는 남지 않아요. 다시 쓰려면 Microsoft Store에서 받으면 돼요.", "Body")
                        .Fg("TextFillColorSecondaryBrush").M(0, 4, 0, 0)), new Thickness(18, 16, 18, 16)));
                p.Children.Add(Card(V(
                    Step("", $"다른 사용자 계정의 {Short(a)}은(는) 그대로 있어요."),
                    Step("", "관리자 권한이 필요 없어요."),
                    Step("", "제거한 뒤 남은 흔적(LocalLow · 바로가기 등)도 찾아 보여 드려요.")), new Thickness(18, 12, 18, 12)));
                break;
            case UninstallKind.executable:
                p.Children.Add(Card(V(
                    T("공식 제거 프로그램으로 지워요", "BodyStrong"),
                    T($"먼저 {Short(a)}이(가) 설치할 때 함께 넣어 둔 제거 프로그램을 열어요. 앱 본체는 그 프로그램이 지우고, Sweeply는 그 뒤에 남은 흔적만 정리해요.", "Body")
                        .Fg("TextFillColorSecondaryBrush").M(0, 4, 0, 12),
                    T("실행할 명령", "Secondary"),
                    Code(plan.DisplayCommand)), new Thickness(18, 16, 18, 16)));
                p.Children.Add(Card(V(
                    Step("", "관리자 권한이 필요한 제거는 Windows 설정에서 진행해요."),
                    Step("", "제거 프로그램이 끝나면 남은 흔적(설정 · 캐시 · 바로가기 · 레지스트리)을 찾아 보여 드려요."),
                    Step("", "남은 파일은 휴지통으로, 레지스트리는 .reg로 백업한 뒤 지워요 — 모두 되돌릴 수 있어요.")), new Thickness(18, 12, 18, 12)));
                break;
            default:
                p.Children.Add(Card(V(
                    T(plan.Kind == UninstallKind.none ? "제거할 수 없는 앱이에요" : "Sweeply가 직접 실행하지 않아요(안내만)", "BodyStrong"),
                    T(plan.Note ?? a.UninstallNote ?? "", "Body").Fg("TextFillColorSecondaryBrush").M(0, 4, 0, plan.DisplayCommand.Length > 0 ? 12 : 0),
                    plan.DisplayCommand.Length > 0 && plan.Kind != UninstallKind.none ? V(T("레지스트리에 적힌 명령", "Secondary"), Code(plan.DisplayCommand)) : new StackPanel()),
                    new Thickness(18, 16, 18, 16)));
                break;
        }
        if (plan.RunningProcesses.Count > 0)
            p.Children.Add(InfoBar($"{string.Join(", ", plan.RunningProcesses.Take(3))}이(가) 실행 중이에요.", "먼저 앱을 종료하면 제거 프로그램이 깔끔하게 끝나요.", "caution",
                Btn("다시 확인", click: _vm.Recheck)).M(0, 4, 0, 4));
        var buttons = H(Btn("제거 시작…", plan.Kind == UninstallKind.msixPackage ? "" : "", accent: true, enabled: plan.CanRun, click: _vm.AskUninstall));
        if (a.InstallLocation is { } il && System.IO.Directory.Exists(il) && plan.Kind != UninstallKind.msixPackage)
            buttons.Children.Add(Btn("설치 폴더 열기", "", click: () => _vm.OpenFolder(il)).M(8, 0, 0, 0));
        buttons.Margin = new Thickness(0, 12, 0, 0);
        p.Children.Add(buttons);
        return p;
    }

    private static string Short(AppEntry a) => AppNames.CleanName(a.Name);

    private static UIElement Step(string glyph, string text) =>
        Row(Glyph(glyph, 16, "TextFillColorSecondaryBrush"), T(text, "Body").VCenter(), null, 12).M(0, 4, 0, 4);
}
