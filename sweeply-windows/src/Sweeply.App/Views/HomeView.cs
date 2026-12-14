using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using Sweeply.Connect;
using Sweeply.Ui.Uninstall;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>
/// 홈. 같은 <see cref="HomeViewModel"/>을 테마에 따라 두 레이아웃으로 그린다:
/// 라이트 = 초안 A(남색 히어로 + 디스크 고리 카드 + 파스텔 컬러 타일), 다크 = 초안 B(디스크 게이지 + 작은 게이지 카드 + 도구 카드).
/// '정리하기'는 스마트 스캔과 같은 길(확인 창)을 거친다.
/// </summary>
public static class HomeView
{
    public static FrameworkElement Create(AppServices s) => Theme.IsDark ? new HomeDark(s) : new HomeLight(s);

    /// <summary>타일 한 칸의 상태 글자와 종류(acc · ok · warn · muted). 초안 B 도구 카드 아래 줄.</summary>
    internal static (string Text, string Kind) Status(PageInfo p, AppServices s)
    {
        if (!p.Ready) return ("곧 나와요", "muted");
        switch (p.Key)
        {
            case "scan":
                var scan = s.SmartScan;
                return scan.State switch
                {
                    PageState.Results when scan.SelectedBytes > 0 => ($"{Sizes.Format(scan.SelectedBytes)} 비울 수 있어요", "acc"),
                    PageState.Results or PageState.Empty => ("비울 것이 없어요", "ok"),
                    PageState.Scanning or PageState.Idle => ("스캔하고 있어요", "muted"),
                    PageState.Working => ("정리하고 있어요", "muted"),
                    PageState.Done => ("방금 정리했어요", "ok"),
                    _ => ("스캔하지 못했어요", "warn"),
                };
            case "large":
                var large = s.LargeFiles;
                return large.State is PageState.Results or PageState.Empty
                    ? ($"{LargeFilesViewModel.Thresholds[large.ThresholdIndex].Label}인 파일 {large.Files.Count}개", "muted")
                    : large.State == PageState.Scanning ? ("찾고 있어요", "muted") : ("눌러서 찾아요", "muted");
            case "apps":
                var apps = s.AppRemoval;
                int n = apps.CountOf(AppFilter.All);
                return apps.Loading || n == 0 ? ("설치된 앱 보기", "muted") : ($"설치된 앱 {n}개", "muted");
            case "storage":
                var space = s.Storage;
                return space.Report is { } rep
                    ? (rep.Causes.FirstOrDefault() is { } top ? $"가장 큰 것: {top.Title}" : $"{Sizes.Format(rep.FreeBytes)} 남았어요", "muted")
                    : space.State == PageState.Scanning ? ("분석하고 있어요", "muted") : ("눌러서 분석해요", "muted");
            case "ai":
                try
                {
                    var connected = s.Connector.States().Where(c => c.Status == ConnectionStatus.Connected).Select(c => c.Name).ToList();
                    return connected.Count > 0 ? ($"{connected[0]}에 연결했어요", "ok") : ("아직 연결 안 했어요", "muted");
                }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
                {
                    return ("연결 상태를 읽지 못했어요", "muted");
                }
            case "startup":
                var st = s.Startup;
                return st.State switch
                {
                    PageState.Results when st.Total == 0 => ("시작 프로그램이 없어요", "ok"),
                    PageState.Results => ($"{st.Total}개 중 {st.OnCount}개 켜져 있어요", st.OnCount > 8 ? "warn" : "muted"),
                    PageState.Failed => ("읽지 못했어요", "warn"),
                    _ => ("읽고 있어요", "muted"),
                };
            case "tasks":
                var tk = s.Tasks;
                return tk.State switch
                {
                    PageState.Results => ($"앱 작업 {tk.AppCount}개 · 켜진 것 {tk.AppOnCount}개", "muted"),
                    PageState.Failed => ("읽지 못했어요", "warn"),
                    _ => ("읽고 있어요", "muted"),
                };
            case "health":
                var h = s.Health;
                if (h.State != PageState.Results) return h.State == PageState.Failed ? ("읽지 못했어요", "warn") : ("읽고 있어요", "muted");
                return h.Worst is { } w
                    ? ($"디스크 {w.Disk.Health}" + (h.MaxPowerOnHours is { } hrs ? $" · {hrs:N0}시간" : ""), w.HealthKind is "ok" ? "ok" : w.HealthKind is "muted" ? "muted" : "warn")
                    : ("디스크 정보 없음", "muted");
            case "bsod":
                var c = s.Crashes;
                if (c.State != PageState.Results) return c.State == PageState.Failed ? ("읽지 못했어요", "warn") : ("읽고 있어요", "muted");
                return c.Latest is { } last ? ($"{c.CrashCount}번 · 마지막 {last.Time.LocalDateTime:M월 d일}", "warn") : ("블루스크린 기록 없음", "ok");
            case "dns":
                var d = s.Dns;
                if (d.State != PageState.Results) return d.State == PageState.Failed ? ("읽지 못했어요", "warn") : ("점검하고 있어요", "muted");
                return (d.VerdictText, d.Verdict == "ok" ? "ok" : "warn");
            case "sysinfo":
                var si = s.SysInfo;
                return si.State == PageState.Results ? (si.Short, "muted") : si.State == PageState.Failed ? ("읽지 못했어요", "warn") : ("읽고 있어요", "muted");
            default:
                return ("", "muted");
        }
    }

    /// <summary>라이트 타일 오른쪽 위 꼬리표(값이 있을 때만). kind: acc · ok · warn · bad · muted</summary>
    internal static (string Text, string Kind)? TileBadge(PageInfo p, AppServices s) => p.Key switch
    {
        "startup" when s.Startup.State == PageState.Results && s.Startup.Total > 0 => ($"{s.Startup.OnCount}개 켜짐", s.Startup.OnCount > 8 ? "warn" : "muted"),
        "tasks" when s.Tasks.State == PageState.Results => ($"앱 작업 {s.Tasks.AppCount}", "muted"),
        "health" when s.Health.State == PageState.Results && s.Health.Worst is { } w => (w.Disk.Health, w.HealthKind is "ok" ? "ok" : w.HealthKind is "muted" ? "muted" : "warn"),
        "bsod" when s.Crashes.State == PageState.Results => s.Crashes.CrashCount > 0 ? ($"{s.Crashes.CrashCount}번", "bad") : ("없음", "ok"),
        "dns" when s.Dns.State == PageState.Results => s.Dns.Verdict == "ok" ? ("정상", "ok") : ("확인", "warn"),
        "sysinfo" when s.SysInfo.State == PageState.Results && s.SysInfo.Report?.RamBytes is { } ram => ($"RAM {Math.Round(ram / (double)Sizes.GiB)} GB", "muted"),
        _ => null,
    };

    internal static string KindBrush(string kind) => kind switch { "acc" => "Sw.Accent", "ok" => "Sw.Ok", "warn" => "Sw.Warn", _ => "Sw.Muted" };

    /// <summary>열 개수: 칸이 <paramref name="min"/>보다 좁아지지 않게 3~5칸</summary>
    internal static int Columns(double width, double min, double gap) =>
        width <= 0 ? 5 : Math.Clamp((int)((width + gap) / (min + gap)), 3, 5);

    /// <summary>같은 너비 칸으로 채운 격자(칸 사이 <paramref name="gap"/>)</summary>
    internal static Grid TileGrid(IReadOnlyList<FrameworkElement> tiles, int columns, double gap)
    {
        var g = new Grid();
        for (int c = 0; c < columns; c++)
        {
            if (c > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        int rows = (tiles.Count + columns - 1) / columns;
        for (int r = 0; r < rows; r++)
        {
            if (r > 0) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (int i = 0; i < tiles.Count; i++)
        {
            Grid.SetColumn(tiles[i], (i % columns) * 2);
            Grid.SetRow(tiles[i], (i / columns) * 2);
            g.Children.Add(tiles[i]);
        }
        return g;
    }

    internal static Button Clickable(FrameworkElement content, string name, Action click)
    {
        var b = new Button { Style = S("PlainButton"), Content = content }.Named(name);
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>홈 화면의 공통 틀: 뷰모델이 바뀌면(보일 때만) 다시 그리고, 너비가 바뀌어 칸 수가 바뀌면 다시 그린다.</summary>
public abstract class HomeBase : UserControl, IDetachable
{
    protected readonly AppServices S;
    protected HomeViewModel Vm => S.Home;
    private bool _dirty;
    private bool _queued;
    private int _layoutKey = -1;

    private readonly INotifyPropertyChanged[] _pcCare;

    protected HomeBase(AppServices services)
    {
        S = services;
        Vm.PropertyChanged += OnChanged;
        // 홈 타일 · 게이지 카드가 쓰는 PC 관리 값(모두 읽기만 한 결과)
        _pcCare = [S.Startup, S.Tasks, S.Health, S.Crashes, S.Dns, S.SysInfo];
        foreach (var src in _pcCare) src.PropertyChanged += OnChanged;
        IsVisibleChanged += (_, _) => { if (IsVisible && _dirty) Render(); };
        SizeChanged += (_, e) =>
        {
            if (LayoutKey(e.NewSize.Width) != _layoutKey) Render();
        };
        Render();
    }

    public void Detach()
    {
        Vm.PropertyChanged -= OnChanged;
        foreach (var src in _pcCare) src.PropertyChanged -= OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnChanged(sender, e));
            return;
        }
        if (!IsVisible) { _dirty = true; return; }
        // 여러 값이 한꺼번에 바뀌어도 한 번만 다시 그린다
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() => { _queued = false; Render(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    protected void Render()
    {
        _dirty = false;
        _layoutKey = LayoutKey(ActualWidth);
        Content = new ScrollViewer
        {
            Content = Build(ActualWidth),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    /// <summary>너비 구간(바뀌면 다시 그린다)</summary>
    protected abstract int LayoutKey(double width);
    protected abstract FrameworkElement Build(double width);

    protected Button CleanButton(Func<Button> make)
    {
        var b = make().Named("정리하기");
        b.IsEnabled = Vm.CanClean;
        b.Click += async (_, _) => await S.SmartScan.RequestCleanAsync();
        return b;
    }

    protected IReadOnlyList<PageInfo> Tools => Pages.All.Where(p => p.OnHome).ToList();
}

/// <summary>초안 A 홈</summary>
public sealed class HomeLight(AppServices services) : HomeBase(services)
{
    private const double SideAndPadding = 64;

    protected override int LayoutKey(double width) => (width - SideAndPadding < 860 ? 100 : 0) + HomeView.Columns(width - SideAndPadding, 168, 14);

    protected override FrameworkElement Build(double width)
    {
        double inner = width - SideAndPadding;
        bool narrow = inner > 0 && inner < 860;
        var page = PagePanel();
        page.Children.Add(T(Vm.Headline, "PageTitle"));
        page.Children.Add(T(Vm.ScanLine, "Secondary", 13).M(0, 4, 0, 0));

        var top = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        var hero = Hero();
        // 디스크 카드를 누르면 저장 공간 분석(무엇이 차지하는지)으로
        var disk = HomeView.Clickable(DiskCard(), "저장 공간 분석", () => S.Navigate("storage")).Tip("무엇이 공간을 차지하는지 보기");
        if (narrow)
        {
            top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            top.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
            top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(disk, 2);
        }
        else
        {
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.75, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
            Grid.SetColumn(disk, 2);
        }
        top.Children.Add(hero);
        top.Children.Add(disk);
        page.Children.Add(top);

        var heading = H(T("무엇을 해 볼까요?", "BodyStrong", 18).Also(t => t.FontWeight = FontWeights.Bold).VCenter(),
            T("필요한 기능을 골라 보세요", "Secondary", 13).VCenter().M(10, 2, 0, 0));
        heading.Margin = new Thickness(0, 26, 0, 14);
        page.Children.Add(heading);
        var tiles = Tools.Select(Tile).ToList();
        page.Children.Add(HomeView.TileGrid(tiles, HomeView.Columns(inner, 168, 14), 14));
        return page;
    }

    private Border Hero()
    {
        var white = Brushes.White;
        var stack = new StackPanel { Margin = new Thickness(28, 26, 28, 26) };
        stack.Children.Add(new TextBlock { Text = Vm.HeroLabel, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = white, Opacity = 0.9 });
        stack.Children.Add(new TextBlock { Text = Vm.HeroValue, FontSize = 58, FontWeight = FontWeights.ExtraBold, Foreground = white, Margin = new Thickness(0, 2, 0, 4) });
        stack.Children.Add(new TextBlock { Text = KeepAll(Vm.HeroDetail), FontSize = 13, Foreground = white, Opacity = 0.88, TextWrapping = TextWrapping.Wrap });
        var buttons = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
        if (Vm.State == PageState.Results)
        {
            buttons.Children.Add(CleanButton(() => HeroButton("정리하기", "", primary: true)).M(0, 0, 10, 0));
            buttons.Children.Add(HeroButton("무엇을 지우는지 보기", "", primary: false, glyphAfter: true).Also(b => b.Click += (_, _) => S.Navigate("scan")));
        }
        else if (Vm.State is PageState.Empty or PageState.Done or PageState.Failed)
        {
            var again = HeroButton("다시 스캔", "", primary: true);
            again.Click += async (_, _) => await S.SmartScan.ScanAsync();
            buttons.Children.Add(again.M(0, 0, 10, 0));
            buttons.Children.Add(HeroButton("스마트 스캔 보기", "", primary: false, glyphAfter: true).Also(b => b.Click += (_, _) => S.Navigate("scan")));
        }
        else
        {
            var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Foreground = white, Background = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), BorderThickness = new Thickness(0) };
            buttons.Children.Add(bar.M(0, 16, 0, 12));
        }
        stack.Children.Add(buttons);

        var circles = new Grid { IsHitTestVisible = false };
        var soft = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        circles.Children.Add(new System.Windows.Shapes.Ellipse { Width = 260, Height = 260, Fill = soft, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -80, -60, 0) });
        circles.Children.Add(new System.Windows.Shapes.Ellipse { Width = 150, Height = 150, Fill = soft, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 120, -90) });
        var grid = new Grid();
        grid.Children.Add(circles);
        grid.Children.Add(stack);
        var hero = new Border { CornerRadius = new CornerRadius(22), MinHeight = 214, Child = grid }.Bg("Sw.Accent");
        hero.SizeChanged += (_, e) => grid.Clip = new RectangleGeometry(new Rect(e.NewSize), 22, 22);
        return hero;
    }

    private static Button HeroButton(string text, string glyph, bool primary, bool glyphAfter = false)
    {
        var fg = primary ? (Brush?)null : Brushes.White;
        var g = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = primary ? 15 : 12, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = text, FontSize = primary ? 15 : 14, FontWeight = primary ? FontWeights.ExtraBold : FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        if (primary) { g.Fg("Sw.AccentText"); label.Fg("Sw.AccentText"); }
        else { g.Foreground = fg; label.Foreground = fg; }
        var row = glyphAfter ? H(label, g.M(8, 1, 0, 0)) : H(g.M(0, 0, 8, 0), label);
        var box = new Border
        {
            Height = 44, CornerRadius = new CornerRadius(14), Padding = new Thickness(primary ? 22 : 18, 0, primary ? 22 : 18, 0),
            Background = primary ? Brushes.White : new SolidColorBrush(Color.FromArgb(41, 255, 255, 255)),
            Child = row.VCenter(),
        };
        return new Button { Style = S("PlainButton"), Content = box }.Named(text);
    }

    private Border DiskCard()
    {
        var card = new Border { Style = S("Card"), Margin = new Thickness(0), Padding = new Thickness(24, 22, 24, 22), MinHeight = 214 };
        card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        if (Vm.Disk is not { } d)
        {
            card.Child = V(T("로컬 디스크", "BodyStrong"), T("디스크 정보를 읽지 못했어요", "Secondary", 13).M(0, 8, 0, 0));
            return card;
        }
        var badge = new Border { Style = S("TagBase"), Child = T(Vm.DiskLevel, "TagText") };
        badge.SetResourceReference(Border.BackgroundProperty, Vm.DiskTight ? "Sw.WarnSoft" : "Sw.SuccessBg");
        badge.SetResourceReference(TextElement.ForegroundProperty, Vm.DiskTight ? "Sw.WarnText" : "Sw.SuccessText");
        var head = Row(Glyph("", 14, Vm.DiskTight ? "Sw.Warn" : "Sw.Accent"),
            T(d.Name, "BodyStrong").Also(t => t.FontWeight = FontWeights.Bold).VCenter(), badge, 8);
        var center = V(T($"{d.UsedPercent:0}%", "BodyStrong", 24).Also(t => { t.FontWeight = FontWeights.Bold; t.HorizontalAlignment = HorizontalAlignment.Center; }),
            T("사용 중", "Secondary", 11.5).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        center.VerticalAlignment = VerticalAlignment.Center;
        var ring = Charts.Gauge(124, 14, d.UsedPercent / 100, Vm.DiskTight ? "Sw.Gauge" : "Sw.Accent", "Sw.RingTrack", center);
        var info = V(T("남은 공간", "Secondary", 12),
            T(Sizes.Format(d.FreeBytes), "BodyStrong", 24).Also(t => t.FontWeight = FontWeights.ExtraBold).M(0, 2, 0, 8),
            T($"전체 {Sizes.Format(d.TotalBytes)}", "Secondary", 12));
        if (Vm.FreeAfterClean is { } after)
        {
            var line = T("", "Secondary", 12).M(0, 3, 0, 0);
            line.Inlines.Add(new System.Windows.Documents.Run("정리하면 "));
            line.Inlines.Add(new System.Windows.Documents.Run(Sizes.Format(after)) { FontWeight = FontWeights.Bold }.Also(r => r.SetResourceReference(TextElement.ForegroundProperty, "Sw.Accent")));
            info.Children.Add(line);
        }
        info.VerticalAlignment = VerticalAlignment.Center;
        var body = Row(ring, info, null, 18);
        body.Margin = new Thickness(0, 16, 0, 0);
        card.Child = V(head, body);
        return card;
    }

    private FrameworkElement Tile(PageInfo p)
    {
        var square = new Border
        {
            Width = 50, Height = 50, CornerRadius = new CornerRadius(15), HorizontalAlignment = HorizontalAlignment.Left, Background = Hex(p.Color),
            Child = new TextBlock { Text = p.Glyph, Style = S("Glyph"), FontSize = 23, Foreground = Brushes.White },
        };
        var title = T(p.TileTitle ?? p.Title, "BodyStrong", 15).Also(t => t.FontWeight = FontWeights.Bold).M(0, 16, 0, 0);
        var desc = T(p.Description, "Body", 12.5).Fg("Sw.Muted2").M(0, 5, 0, 0);
        desc.LineHeight = 18;
        var grid = new Grid();
        grid.Children.Add(V(square, title, desc));
        if (Badge(p) is { } badge)
        {
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.Margin = new Thickness(0, -4, -4, 0);
            grid.Children.Add(badge);
        }
        var tile = new Border
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 18, 16, 16), MinHeight = 168,
            Background = Hex(p.Color, 0x14 / 255.0), Child = grid,
        };
        return HomeView.Clickable(tile, p.TileTitle ?? p.Title, () => S.Navigate(p.Key));
    }

    private Brush BadgeBg(string kind) => (Brush)FindResource(kind switch { "ok" => "Sw.SuccessBg", "warn" => "Sw.CautionBg", "bad" => "Sw.CriticalBg", _ => "Sw.NeutralBg" });
    private Brush BadgeFg(string kind) => (Brush)FindResource(kind switch { "ok" => "Sw.SuccessText", "warn" => "Sw.CautionText", "bad" => "Sw.CriticalText", _ => "Sw.NeutralText" });

    private Border? Badge(PageInfo p)
    {
        (string text, Brush bg, Brush fg)? b = p.Key switch
        {
            "scan" when Vm.HasResults && Vm.CleanableBytes > 0 => (Sizes.Format(Vm.CleanableBytes), Hex(p.Color), Brushes.White),
            "ai" when HomeView.Status(p, S).Kind != "ok" => ("새로", Hex("#F59F00"), Brushes.White),
            _ when !p.Ready => ("준비 중", (Brush)FindResource("Sw.NeutralBg"), (Brush)FindResource("Sw.NeutralText")),
            _ when HomeView.TileBadge(p, S) is { } tb => (tb.Text, BadgeBg(tb.Kind), BadgeFg(tb.Kind)),
            _ => null,
        };
        if (b is not { } x) return null;
        return new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 3), Background = x.bg,
            Child = new TextBlock { Text = x.text, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = x.fg },
        };
    }
}

/// <summary>초안 B 홈</summary>
public sealed class HomeDark(AppServices services) : HomeBase(services)
{
    private const double Padding2 = 56;

    protected override int LayoutKey(double width) => (width - Padding2 < 980 ? 100 : 0) + HomeView.Columns(width - Padding2, 170, 12);

    protected override FrameworkElement Build(double width)
    {
        double inner = width - Padding2;
        bool narrow = inner > 0 && inner < 980;
        var page = PagePanel();
        var rescan = Btn("다시 스캔", "");
        rescan.IsEnabled = Vm.State is not (PageState.Scanning or PageState.Working);
        rescan.Click += async (_, _) => await S.SmartScan.ScanAsync();
        page.Children.Add(Header("PC 상태 한눈에", Vm.ScanLineShort, rescan));

        var top = new Grid();
        var big = BigPanel(narrow && inner < 700);
        var minis = new Grid();
        var cards = new[]
        {
            HealthMini(),
            HoursMini(),
            StartupMini(),
        };
        if (narrow)
        {
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) minis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                minis.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(cards[i], i * 2);
                minis.Children.Add(cards[i]);
            }
            top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            top.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(minis, 2);
        }
        else
        {
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) minis.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
                minis.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(cards[i], i * 2);
                minis.Children.Add(cards[i]);
            }
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
            Grid.SetColumn(minis, 2);
        }
        top.Children.Add(big);
        top.Children.Add(minis);
        page.Children.Add(top);

        var label = Row(null, T("도구", "Secondary", 13).Also(t => t.FontWeight = FontWeights.SemiBold).VCenter(), T("눌러서 바로 시작해요", "Secondary", 12), 0);
        label.Margin = new Thickness(0, 22, 0, 12);
        page.Children.Add(label);
        var tiles = Tools.Select(Tile).ToList();
        page.Children.Add(HomeView.TileGrid(tiles, HomeView.Columns(inner, 170, 12), 12));
        return page;
    }

    private Border BigPanel(bool compact)
    {
        var d = Vm.Disk;
        double size = compact ? 150 : 208;
        var center = V(
            T(d is null ? "디스크" : $"{d.Name.Split(' ').Last().Trim('(', ')')} 사용 중", "Secondary", 12).Also(t => { t.FontWeight = FontWeights.SemiBold; t.HorizontalAlignment = HorizontalAlignment.Center; }),
            T(d is null ? "—" : $"{d.UsedPercent:0}%", "BodyStrong", compact ? 34 : 44).Also(t => { t.FontWeight = FontWeights.Bold; t.HorizontalAlignment = HorizontalAlignment.Center; }),
            T(d is null ? "" : $"{Sizes.Format(d.FreeBytes)} 남았어요", "Secondary", 12.5).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        center.VerticalAlignment = VerticalAlignment.Center;
        var gauge = Charts.Gauge(size, compact ? 12 : 16, (d?.UsedPercent ?? 0) / 100, Vm.DiskTight ? "Sw.Gauge" : "Sw.Accent", "Sw.RingTrack", center);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(T(Vm.HeroLabel, "Secondary", 12).Also(t => t.FontWeight = FontWeights.SemiBold));
        right.Children.Add(T(Vm.HeroValue, "BodyStrong", compact ? 44 : 56).Fg("Sw.Accent").Also(t => t.FontWeight = FontWeights.Bold).M(0, 2, 0, 2));
        right.Children.Add(T(Vm.HeroDetail, "Body", 13).Fg("Sw.Muted"));
        var buttons = new WrapPanel { Margin = new Thickness(0, 22, 0, 0) };
        if (Vm.State == PageState.Results)
        {
            buttons.Children.Add(CleanButton(() => Btn("정리하기", "", accent: true).Also(b => { b.MinHeight = 46; b.FontSize = 15; b.Padding = new Thickness(26, 0, 26, 0); })).M(0, 0, 10, 6));
            var more = Btn("자세히 보기").Also(b => b.MinHeight = 46);
            more.Click += (_, _) => S.Navigate("scan");
            buttons.Children.Add(more.M(0, 0, 0, 6));
        }
        else if (Vm.State is PageState.Scanning or PageState.Idle or PageState.Working)
        {
            buttons.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Width = 220 }.M(0, 8, 0, 8));
        }
        else
        {
            var more = Btn("스마트 스캔 보기").Also(b => b.MinHeight = 46);
            more.Click += (_, _) => S.Navigate("scan");
            buttons.Children.Add(more);
        }
        right.Children.Add(buttons);
        if (Vm.FreeAfterClean is { } after && d is not null)
        {
            var line = T("정리하면 남는 공간 ", "Secondary", 12.5).M(0, 8, 0, 0);
            line.Inlines.Add(new System.Windows.Documents.Run($"{Sizes.Format(d.FreeBytes)} → {Sizes.Format(after)}") { FontWeight = FontWeights.Bold }
                .Also(r => r.SetResourceReference(TextElement.ForegroundProperty, "Sw.Ink")));
            right.Children.Add(line);
        }
        var gaugeButton = HomeView.Clickable(gauge, "저장 공간 분석", () => S.Navigate("storage")).Tip("무엇이 공간을 차지하는지 보기");
        var body = Row(gaugeButton, right, null, compact ? 20 : 32);
        var card = new Border { Style = S("Card"), Margin = new Thickness(0), Padding = new Thickness(28, 24, 28, 24), MinHeight = 280, Child = body };
        return card;
    }

    private Button HealthMini()
    {
        var h = S.Health;
        if (h.State != PageState.Results || h.Worst is not { } w)
            return Mini("health", "디스크 건강", "\uE95E", "Sw.Muted", 0, h.State == PageState.Failed ? "읽지 못했어요" : "읽고 있어요", muted: true);
        string brush = w.HealthKind switch { "ok" => "Sw.Ok", "warn" => "Sw.Warn", "bad" => "Sw.Bad", _ => "Sw.Muted" };
        return Mini("health", "디스크 건강", "\uE95E", brush, w.HealthKind == "ok" ? 1 : 0.5, w.Disk.Health, w.HealthKind == "muted");
    }

    private Button HoursMini()
    {
        var h = S.Health;
        if (h.State != PageState.Results)
            return Mini("health", "디스크 사용시간", "\uE823", "Sw.Muted", 0, h.State == PageState.Failed ? "읽지 못했어요" : "읽고 있어요", muted: true);
        // 관리자 권한이 없으면 드라이브가 알려 주지 않는다: '알 수 없음' + 이유
        if (h.MaxPowerOnHours is not { } hours)
            return Mini("health", "디스크 사용시간", "\uE823", "Sw.Muted", 0, "알 수 없음", muted: true, note: "관리자 권한 필요");
        return Mini("health", "디스크 사용시간", "\uE823", "Sw.Info", Math.Min(1, hours / 26280.0), $"{hours:N0}시간");
    }

    private Button StartupMini()
    {
        var st = S.Startup;
        if (st.State != PageState.Results)
            return Mini("startup", "시작 프로그램", "\uE7E8", "Sw.Muted", 0, st.State == PageState.Failed ? "읽지 못했어요" : "읽고 있어요", muted: true);
        return Mini("startup", "시작 프로그램", "\uE7E8", st.OnCount > 8 ? "Sw.Warn" : "Sw.Accent", st.Total == 0 ? 0 : (double)st.OnCount / st.Total,
            $"{st.OnCount}개 켜짐", note: $"전체 {st.Total}개");
    }

    private Button Mini(string target, string label, string glyph, string brush, double fraction, string value, bool muted = false, string? note = null)
    {
        var icon = Glyph(glyph, 15, brush);
        var ring = Charts.Ring(52, 6, fraction > 0 ? [(fraction, (Brush)FindResource(brush))] : [], "Sw.RingTrack", 0, icon);
        var big = H(T(value, "BodyStrong", 18).Fg(muted ? "Sw.Muted" : "Sw.Ink").Also(t => t.FontWeight = FontWeights.Bold));
        if (note is not null) big.Children.Add(T(note, "Secondary", 11.5).VCenter().M(8, 3, 0, 0));
        var text = V(T(label, "Secondary", 12).Also(t => t.FontWeight = FontWeights.SemiBold), big);
        text.VerticalAlignment = VerticalAlignment.Center;
        var card = new Border { Style = S("Card"), Margin = new Thickness(0), Padding = new Thickness(16, 14, 16, 14), MinHeight = 84, Child = Row(ring, text, null, 14) };
        return HomeView.Clickable(card, label, () => S.Navigate(target));
    }

    private FrameworkElement Tile(PageInfo p)
    {
        var square = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Left,
            Child = Glyph(p.Glyph, 18, p.Key == "scan" ? "Sw.Accent" : "Sw.Muted2"),
        }.Bg("Sw.GlyphTile");
        var title = T(p.TileTitle ?? p.Title, "BodyStrong", 14.5).M(0, 12, 0, 0);
        var (status, kind) = HomeView.Status(p, S);
        var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, HomeView.KindBrush(kind));
        var statusText = T(status, "Secondary", 12).Fg(HomeView.KindBrush(kind)).VCenter();
        var st = H(dot, statusText);
        var dock = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(square, Dock.Top);
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(st, Dock.Bottom);
        dock.Children.Add(square);
        dock.Children.Add(title);
        dock.Children.Add(st);
        var tile = new Border { Style = S("Card"), Margin = new Thickness(0), Padding = new Thickness(16), Height = 140, Child = dock };
        tile.CornerRadius = new CornerRadius(12);
        return HomeView.Clickable(tile, p.TileTitle ?? p.Title, () => S.Navigate(p.Key));
    }
}

/// <summary>엔진이 아직 없는 기능의 빈 화면('곧 나와요'). 아무것도 읽거나 바꾸지 않는다.</summary>
public sealed class ComingSoonPage : UserControl
{
    public ComingSoonPage(PageInfo info)
    {
        var page = PagePanel();
        page.Children.Add(Header(info.Title, info.Description));
        var square = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(18), Background = Hex(info.Color, Theme.IsDark ? 0.18 : 0.12),
            Child = new TextBlock { Text = info.Glyph, Style = S("Glyph"), FontSize = 28, Foreground = Theme.IsDark ? Hex("#B8C4D2") : Hex(info.Color) },
        };
        var text = V(
            T("곧 나와요", "Subtitle", 22),
            T($"{info.TileTitle ?? info.Title} 기능은 다음 업데이트에서 들어와요. 지금 이 화면은 PC에서 아무것도 읽거나 바꾸지 않아요.", "Body").Fg("Sw.Muted").M(0, 6, 0, 0));
        text.VerticalAlignment = VerticalAlignment.Center;
        var card = Card(Row(square, text, null, 20), new Thickness(28, 26, 28, 26));
        card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        page.Children.Add(card);
        Content = Scroll(page);
    }
}
