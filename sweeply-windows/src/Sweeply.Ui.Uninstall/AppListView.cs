using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Sweeply.Core;
using static Sweeply.Ui.Uninstall.Ui;

namespace Sweeply.Ui.Uninstall;

/// <summary>
/// 앱 목록(왼쪽) + 고른 앱의 제거 방법(오른쪽). 데스크톱 앱은 공식 제거 프로그램(모든 사용자 앱은 관리자 도우미로), 스토어 앱은 Windows에 맡긴다.
/// 정렬: 이름 · 크기 · 설치 날짜 · 게시자 × 오름 · 내림(값이 없는 앱은 맨 뒤 + 구분선).
/// </summary>
internal sealed class AppListView : UserControl
{
    internal const string ShieldGlyph = "";
    private readonly UninstallViewModel _vm;
    private readonly AppRowList _list = new();
    /// <summary>지금 그려 둔 줄들의 내용. 같으면 줄을 다시 만들지 않고 고른 표시만 바꾼다(키보드 초점 · 화면 읽기 위치 유지).</summary>
    private string? _drawn;
    private readonly ContentControl _detail = new();
    private readonly ComboBox _filter;
    private readonly TextBlock _subtitle;
    private readonly Button _sortButton;
    private readonly TextBlock _sortLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Popup _sortPopup;
    private readonly TextBlock _sortHint;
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
        _filter = new ComboBox { Width = 150, HorizontalAlignment = HorizontalAlignment.Left };
        _filter.SelectionChanged += (_, _) => { if (!_updatingFilter && _filter.SelectedIndex >= 0) _vm.SetFilter((AppFilter)_filter.SelectedIndex); };
        System.Windows.Automation.AutomationProperties.SetName(_filter, "앱 종류");

        // 정렬 드롭다운: 기준 4개 + 순서 2개를 한 팝업에
        var sortContent = H(Glyph("", 13, "TextFillColorSecondaryBrush").M(0, 0, 8, 0), _sortLabel,
            Glyph("", 10, "TextFillColorSecondaryBrush").M(10, 0, 0, 0));
        _sortButton = new Button { Content = sortContent, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 5, 10, 6) };
        System.Windows.Automation.AutomationProperties.SetName(_sortButton, "정렬");
        _sortPopup = new Popup
        {
            PlacementTarget = _sortButton, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = false,
            VerticalOffset = 4, PopupAnimation = PopupAnimation.Fade,
        };
        _sortButton.Click += (_, _) => OpenSortMenu();
        AppsUninstallPage.OpenSortMenuForPreview = OpenSortMenu;
        _sortHint = T("크기 모르는 앱은 맨 뒤", "Secondary", 12).VCenter();
        var tools = Row(H(_filter, _sortButton), new Grid(), _sortHint, 8).M(0, 0, 0, 10);

        var left = new DockPanel { Width = 380 };
        DockPanel.SetDock(searchBox, Dock.Top); left.Children.Add(searchBox);
        DockPanel.SetDock(tools, Dock.Top); left.Children.Add(tools);
        left.Children.Add(Scroll(_list));
        DockPanel.SetDock(left, Dock.Left);
        page.Children.Add(left);
        page.Children.Add(Scroll(_detail).M(20, 0, 0, 0));
        // 창이 좁으면 목록을 줄여 오른쪽 설명이 읽을 만한 폭을 갖게 한다(최소 창 900에서도)
        page.SizeChanged += (_, e) => left.Width = Math.Clamp(e.NewSize.Width * 0.45, 300, 400);
        Content = new Grid { Children = { page, _sortPopup } };
        Update();
    }

    internal void OpenSortMenu() { _sortPopup.Child = SortMenu(); _sortPopup.IsOpen = true; }

    /// <summary>정렬 팝업 내용(열 때마다 새로 그려 체크 표시를 맞춘다)</summary>
    private Border SortMenu()
    {
        var p = new StackPanel { Width = 230, Margin = new Thickness(6, 8, 6, 8) };
        p.Children.Add(T("정렬 기준", "Secondary", 12).M(10, 0, 0, 4));
        foreach (var (key, glyph, text) in new[]
                 {
                     (AppSortKey.Name, "", "이름"), (AppSortKey.Size, "", "크기"),
                     (AppSortKey.InstallDate, "", "설치 날짜"), (AppSortKey.Publisher, "", "게시자"),
                 })
            p.Children.Add(MenuItem(glyph, text, _vm.SortKey == key, () => _vm.SetSort(key, _vm.SortDescending)));
        p.Children.Add(Divider().M(4, 6, 4, 6));
        p.Children.Add(T("순서", "Secondary", 12).M(10, 0, 0, 4));
        var (down, up) = _vm.SortKey switch
        {
            AppSortKey.Size => ("큰 것부터 (내림)", "작은 것부터 (오름)"),
            AppSortKey.InstallDate => ("최근 것부터 (내림)", "오래된 것부터 (오름)"),
            _ => ("하 → 가 (내림)", "가 → 하 (오름)"),
        };
        p.Children.Add(MenuItem("", down, _vm.SortDescending, () => _vm.SetSort(_vm.SortKey, true)));
        p.Children.Add(MenuItem("", up, !_vm.SortDescending, () => _vm.SetSort(_vm.SortKey, false)));
        p.Children.Add(Divider().M(4, 6, 4, 6));
        p.Children.Add(T("크기 · 날짜 · 게시자를 모르는 앱은 어느 순서든 맨 뒤에 둬요", "Secondary", 12)
            .Also(t => t.TextWrapping = TextWrapping.Wrap).M(10, 0, 8, 2));
        return new Border
        {
            Child = p, BorderThickness = new Thickness(1),
        }.Bg("Sw.Surface").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "Sw.CardBorder"));
    }

    private Border MenuItem(string glyph, string text, bool on, Action pick)
    {
        var row = Row(Glyph(glyph, 14, on ? "Sw.AccentText" : "TextFillColorSecondaryBrush").Also(g => g.Width = 18),
            T(text, on ? "BodyStrong" : "Body").Fg(on ? "Sw.AccentText" : "TextFillColorPrimaryBrush").VCenter(),
            on ? Glyph("", 12, "Sw.AccentText") : null, 10);
        var item = new Border { Child = row, Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand };
        if (on) item.Bg("Sw.AccentSoft"); else item.Background = System.Windows.Media.Brushes.Transparent;
        item.MouseLeftButtonUp += (_, _) => { _sortPopup.IsOpen = false; pick(); };
        System.Windows.Automation.AutomationProperties.SetName(item, text);
        return item;
    }

    public void Update()
    {
        _updatingFilter = true;
        _filter.ItemsSource = new[] { $"모든 앱 ({_vm.CountOf(AppFilter.All)})", $"데스크톱 앱 ({_vm.CountOf(AppFilter.Desktop)})", $"스토어 앱 ({_vm.CountOf(AppFilter.Store)})" };
        _filter.SelectedIndex = (int)_vm.Filter;
        _updatingFilter = false;
        _sortLabel.Text = UninstallViewModel.SortLabel(_vm.SortKey, _vm.SortDescending);
        _sortHint.Text = _vm.SortKey switch
        {
            AppSortKey.Size => _vm.Measuring ? "폴더 재는 중…" : "모르면 맨 뒤",
            AppSortKey.InstallDate => "모르면 맨 뒤",
            AppSortKey.Publisher => "없으면 맨 뒤",
            _ => "",
        };
        _subtitle.Text = _vm.Loading ? "설치된 앱을 읽는 중…" : _vm.LoadError is { } err ? "앱 목록을 읽지 못했어요: " + err
            : "공식 제거 프로그램으로 지운 뒤, 남은 설정 · 캐시 · 바로가기 · 레지스트리까지 찾아 정리해요";

        UpdateList();
        _detail.Content = _vm.Selected is { } sel && _vm.Plan is { } plan ? Detail(sel, plan) : null;
    }

    private void UpdateList()
    {
        var apps = _vm.VisibleApps.ToList();
        string drawn = string.Join('\n', apps.Select(a => $"{a}|{_vm.SizeOf(a)}").Prepend($"{_vm.SortKey}|{_vm.Search.Length > 0}|{_vm.Loading}"));
        if (drawn == _drawn) { _list.ShowSelected(_vm.Selected?.Id); return; }
        _drawn = drawn;
        // 줄을 새로 만들면 초점이 있던 줄도 사라지므로 기억했다가 돌려준다
        var focused = _list.Rows.FirstOrDefault(r => r.IsKeyboardFocused)?.Id;
        _list.Children.Clear();
        long max = Math.Max(1, _vm.MaxVisibleSize);
        bool dividerShown = false;
        foreach (var a in apps)
        {
            if (!dividerShown && _vm.SortKey != AppSortKey.Name && !_vm.HasSortValue(a))
            {
                dividerShown = true;
                _list.Children.Add(Row(Divider().VCenter().Also(d => d.Width = 40), T(_vm.UnknownLabel, "Secondary", 12).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center),
                    Divider().VCenter().Also(d => d.Width = 40), 10).M(12, 10, 12, 10));
            }
            _list.Children.Add(Item(a, max));
        }
        if (_list.Children.Count == 0 && !_vm.Loading)
            _list.Children.Add(T(_vm.Search.Length > 0 ? "검색에 맞는 앱이 없어요" : "앱이 없어요", "Secondary").M(12, 8, 0, 0));
        _list.ShowSelected(_vm.Selected?.Id);
        if (focused is not null) (_list.Rows.FirstOrDefault(r => r.Id == focused) ?? _list.Rows.FirstOrDefault(r => r.IsSelected))?.Focus();
    }

    private AppRow Item(AppEntry a, long max)
    {
        var name = H(T(a.Name, "BodyStrong").Also(t => { t.MaxWidth = 200; t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        if (a.IsMachineWide) name.Children.Add(Glyph(ShieldGlyph, 11, "TextFillColorSecondaryBrush").M(6, 1, 0, 0).Also(g =>
            g.ToolTip = "컴퓨터 전체에 설치된 앱 · 제거할 때 관리자 확인"));
        if (a.Source == AppSource.msix && a.IsRemovable) name.Children.Add(Tag("스토어", "neutral").M(6, 0, 0, 0));
        if (!a.IsRemovable)
            name.Children.Add(Tag(a.BrokenUninstaller ? "제거 프로그램 없음" : a.UninstallKind == UninstallKind.manual ? "안내만" : "제거 불가", "neutral").M(6, 0, 0, 0));
        string kind = a.Source == AppSource.msix ? "스토어" : a.Source == AppSource.win32User ? "데스크톱 · 이 사용자" : "데스크톱 · 모든 사용자";
        var sub = T($"{a.Publisher ?? "게시자 없음"} · {kind}", "Secondary").Also(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; });

        long? size = _vm.SizeOf(a);
        FrameworkElement right;
        if (size is { } s)
        {
            var bar = new Grid { Width = 76, Height = 4, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2) }.Bg("Sw.Track"));
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(3, 76.0 * s / max) }.Bg("Sw.Accent"));
            right = V(T(Bytes(s), "BodyStrong", 13).Also(t => t.HorizontalAlignment = HorizontalAlignment.Right), bar).Also(v => v.MinWidth = 76);
        }
        else right = T("—", "Secondary", 13).Also(t => { t.MinWidth = 76; t.TextAlignment = TextAlignment.Right; });

        var row = Row(Initial(a.Name, 32, 14), V(name, sub).VCenter(), right, 12);
        var item = new AppRow(a.Id, () => _vm.Select(a)) { Child = row, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand };
        if (a.UninstallKind == UninstallKind.none) item.Opacity = 0.55;
        System.Windows.Automation.AutomationProperties.SetName(item, a.Name);
        return item;
    }

    private UIElement Detail(AppEntry a, UninstallPlan plan)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 10, 0) }; // 세로 스크롤 막대가 카드 가장자리를 덮지 않게
        long? size = _vm.SizeOf(a);
        string meta = $"{a.Publisher ?? "게시자 없음"}{(a.Version is { Length: > 0 } v ? " · 버전 " + v : "")} · {AppsUninstallPage.KindText(a)}"
                      + (a.InstallDate is { } d ? $" · 설치 {d:yyyy-MM-dd}" : "") + (size is { } s ? " · 약 " + Bytes(s) : "");
        p.Children.Add(Row(Initial(a.Name, 56, 24), V(T(a.Name, "Subtitle"), T(meta, "Secondary", 13).Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 4, 0, 0)).VCenter(), null).M(0, 0, 0, 16));
        if (_vm.Notice is { } notice)
            p.Children.Add(InfoBar("", notice, "neutral", Btn("닫기", click: _vm.DismissNotice)).M(0, 0, 0, 10));

        bool admin = plan.RequiresAdmin && plan.CanRun;
        if (!admin && size is not null && plan.Kind != UninstallKind.msixPackage) p.Children.Add(SizeCard(a, size.Value));

        switch (plan.Kind)
        {
            case UninstallKind.msixPackage:
                p.Children.Add(Card(V(
                    T("Windows에 제거를 맡겨요", "BodyStrong"),
                    T($"이 사용자 계정에서 {Short(a)}을(를) 제거해요. 앱 데이터(설정 · 캐시)도 Windows가 함께 지우고, 휴지통에는 남지 않아요. 다시 쓰려면 Microsoft Store에서 받으면 돼요.", "Body")
                        .Fg("TextFillColorSecondaryBrush").M(0, 4, 0, 0)), new Thickness(18, 16, 18, 16)));
                p.Children.Add(Card(V(
                    Step("", $"다른 사용자 계정의 {Short(a)}은(는) 그대로 있어요."),
                    Step("", "관리자 권한이 필요 없어요."),
                    Step("", "제거한 뒤 남은 흔적(LocalLow · 바로가기 등)도 찾아 보여 드려요.")), new Thickness(18, 12, 18, 12)));
                break;
            case UninstallKind.executable or UninstallKind.msiexec when admin:
                p.Children.Add(AdminCard(a, plan));
                break;
            case UninstallKind.executable:
                p.Children.Add(Card(V(
                    T("제거하면", "BodyStrong").M(0, 0, 0, 6),
                    Numbered(1, $"{Short(a)}이(가) 설치할 때 넣어 둔 공식 제거 프로그램이 열려요. 앱 본체는 그 프로그램이 지워요."),
                    Numbered(2, "끝나면 Sweeply가 남은 흔적(설정 · 캐시 · 바로가기 · 레지스트리)을 찾아 보여 드려요."),
                    T("실행할 명령", "Secondary").M(0, 10, 0, 0),
                    Code(plan.DisplayCommand)), new Thickness(18, 16, 18, 16)));
                break;
            default:
                if (a.BrokenUninstaller) { p.Children.Add(BrokenCard(a, plan)); break; }
                p.Children.Add(Card(V(
                    T(plan.Kind == UninstallKind.none ? "제거할 수 없는 앱이에요" : "Sweeply가 직접 실행하지 않아요(안내만)", "BodyStrong"),
                    T(plan.Note ?? a.UninstallNote ?? "", "Body").Fg("TextFillColorSecondaryBrush").Also(t => t.TextWrapping = TextWrapping.Wrap)
                        .M(0, 4, 0, plan.DisplayCommand.Length > 0 ? 12 : 0),
                    plan.DisplayCommand.Length > 0 && plan.Kind != UninstallKind.none ? V(T("레지스트리에 적힌 명령", "Secondary"), Code(plan.DisplayCommand)) : new StackPanel()),
                    new Thickness(18, 16, 18, 16)));
                break;
        }
        if (plan.RunningProcesses.Count > 0)
            p.Children.Add(InfoBar($"{string.Join(", ", plan.RunningProcesses.Take(3))}이(가) 실행 중이에요.", "먼저 앱을 종료하면 제거 프로그램이 깔끔하게 끝나요.", "caution",
                Btn("다시 확인", click: _vm.Recheck)).M(0, 4, 0, 4));

        var buttons = H();
        if (admin)
        {
            buttons.Children.Add(Btn("관리자 권한으로 제거", ShieldGlyph, accent: true, click: _vm.AskUninstall));
        }
        else if (_vm.CanCleanBroken)
        {
            buttons.Children.Add(Btn("남은 흔적만 정리…", "", accent: true, click: _vm.AskCleanBroken));
        }
        else
        {
            buttons.Children.Add(Btn("제거 시작", "", accent: true, enabled: plan.CanRun, click: _vm.AskUninstall));
        }
        if (a.InstallLocation is { } il && System.IO.Directory.Exists(il) && plan.Kind != UninstallKind.msixPackage)
            buttons.Children.Add(Btn("설치 폴더 열기", "", click: () => _vm.OpenFolder(il)).M(8, 0, 0, 0));
        buttons.Margin = new Thickness(0, 12, 0, 0);
        p.Children.Add(buttons);
        if (admin)
        {
            p.Children.Add(T("Windows 확인 창에서 '아니요'를 누르면 아무것도 바뀌지 않아요. 관리자 계정이 아니면 확인 창에서 관리자 암호를 물어요. 회사 PC처럼 막혀 있으면 설정 › 앱으로 안내해요.", "Secondary", 12)
                .Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 10, 0, 0));
            if (size is not null) p.Children.Add(SizeCard(a, size.Value).M(0, 14, 0, 0));
        }
        return p;
    }

    private Border SizeCard(AppEntry a, long size)
    {
        bool measured = _vm.IsMeasured(a);
        var body = V(T("이 앱이 차지하는 공간", "BodyStrong"),
            H(T(Bytes(size), "PageTitle").VCenter(), T(measured ? "  설치 폴더를 직접 잰 크기" : "  앱이 레지스트리에 적어 둔 추정 크기", "Secondary", 13).VCenter()).M(0, 6, 0, 4));
        if (a.InstallLocation is { } il) body.Children.Add(T(il, "Secondary", 12).Also(t => t.FontFamily = Mono));
        if (measured)
            body.Children.Add(T("레지스트리의 추정 크기(EstimatedSize)가 없어서 설치 폴더를 직접 재었어요(정션 · 링크는 따라가지 않아요).", "Secondary", 12)
                .Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 2, 0, 0));
        return Card(body, new Thickness(18, 14, 18, 14)).M(0, 0, 0, 0);
    }

    /// <summary>모든 사용자 설치 앱: 관리자 확인 안내 3단계 + 다시 읽을 명령</summary>
    private static UIElement AdminCard(AppEntry a, UninstallPlan plan)
    {
        var tile = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Child = Glyph(ShieldGlyph, 16, "Sw.AccentText") }.Bg("Sw.AccentSoft");
        var head = Row(tile, V(T("컴퓨터 전체에 설치된 앱이라 관리자 확인이 필요해요", "BodyStrong"),
            T("이 PC의 모든 사용자에게서 지워져요", "Secondary", 13).M(0, 2, 0, 0)).VCenter(), null, 12).M(0, 0, 0, 12);
        var body = V(head,
            Numbered(1, "Windows 확인 창(UAC)이 떠요. " + UacGuide.HowToCheck),
            Numbered(2, plan.Kind == UninstallKind.msiexec
                ? "Windows Installer가 이 앱을 제거해요(msiexec /x 제품 코드). Sweeply는 앱 파일을 직접 지우지 않아요."
                : $"{a.Publisher ?? "앱"}이(가) 넣어 둔 공식 제거 프로그램이 열려요. Sweeply는 그 프로그램만 실행하고, 앱 파일을 직접 지우지 않아요."),
            Numbered(3, "끝나면 남은 흔적 찾기로 이어져요. 관리자 영역 흔적은 고를 때만 한 번 더 확인해요."),
            T("실행할 명령 · 누르는 순간 레지스트리에서 다시 읽어요", "Secondary").M(0, 12, 0, 0),
            Code(plan.DisplayCommand));
        if (plan.Quiet)
            body.Children.Add(InfoBar("창 없이 진행돼요.", "이 앱은 조용한 제거 명령(QuietUninstallString)만 남겨 두어 제거 창이 따로 보이지 않아요.", "neutral").M(0, 10, 0, 0));
        return Card(body, new Thickness(18, 16, 18, 16));
    }

    /// <summary>제거 프로그램이 없거나 고장 난 앱: 강제 삭제 없이 흔적 정리만</summary>
    private static UIElement BrokenCard(AppEntry a, UninstallPlan plan) => Card(V(
        T("제거 프로그램이 없거나 고장 났어요", "BodyStrong"),
        T($"레지스트리에 적힌 제거 프로그램 파일이 없어 {Short(a)}을(를) 공식 방법으로 지울 수 없어요. Sweeply는 앱을 강제로 지우지 않고, 남은 흔적(설치 폴더 · 설정 · 레지스트리 등)만 찾아 고른 것만 정리해요.", "Body")
            .Fg("TextFillColorSecondaryBrush").Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 4, 0, 10),
        Numbered(1, "남은 흔적을 찾아요(아무것도 지우지 않아요). 앱이 아직 목록에 있는 상태로 찾아요."),
        Numbered(2, "고른 것만 정리해요. 파일은 휴지통으로, 레지스트리는 .reg로 백업한 뒤 지워요."),
        Numbered(3, "서비스 · 드라이버가 남은 앱은 폴더를 정리하지 않아요(부팅 오류 방지)."),
        plan.DisplayCommand.Length > 0 ? V(T("레지스트리에 적힌 명령", "Secondary").M(0, 8, 0, 0), Code(plan.DisplayCommand)) : new StackPanel()),
        new Thickness(18, 16, 18, 16));

    internal static UIElement Numbered(int n, string text)
    {
        var dot = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0),
            Child = T(n.ToString(), "BodyStrong", 11).Fg("Sw.AccentText").Also(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }) }
            .Bg("Sw.AccentSoft");
        return Row(dot, T(text, "Body").Also(t => t.TextWrapping = TextWrapping.Wrap), null, 10).M(0, 4, 0, 4);
    }

    private static string Short(AppEntry a) => AppNames.CleanName(a.Name);

    private static UIElement Step(string glyph, string text) =>
        Row(Glyph(glyph, 16, "TextFillColorSecondaryBrush"), T(text, "Body").VCenter(), null, 12).M(0, 4, 0, 4);
}
