using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>
/// 스마트 스캔. 결과 화면은 테마마다 레이아웃이 다르다:
/// 라이트 = 초안 A-scan(요약 카드 + 분류별 색 막대 + 2열 분류 카드), 다크 = 초안 B-scan(왼쪽 도넛 + 오른쪽 분류 줄).
/// 분류 카드 · 줄을 누르면 항목별 고르기가 펼쳐진다. 정리는 '정리하기' → 확인 창으로만 한다.
/// </summary>
public sealed class SmartScanPage : UserControl, IDetachable
{
    private readonly SmartScanViewModel _vm;
    private readonly ISystemLinks _links;
    private readonly bool _dark = Shell.Theme.IsDark;
    private PageState _rendered = (PageState)(-1);
    private ScrollViewer? _scroll;
    private bool _narrow;

    // 요약(고를 때마다 바뀌는 부분)
    private ContentControl _summary = new();
    private Button? _headerCta;

    public SmartScanPage(SmartScanViewModel vm, ISystemLinks links)
    {
        _vm = vm;
        _links = links;
        _vm.PropertyChanged += OnChanged;
        SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < (_dark ? 1060 : 760);
            if (narrow != _narrow && _vm.State == PageState.Results)
            {
                _narrow = narrow;
                Render();
            }
            _narrow = narrow;
        };
        Render();
    }

    public void Detach()
    {
        _vm.PropertyChanged -= OnChanged;
        foreach (var c in _watched) c.PropertyChanged -= OnCategoryExpanded;
        _watched.Clear();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnChanged(sender, e));
            return;
        }
        if ((e.PropertyName is "" or nameof(SmartScanViewModel.State) && _vm.State != _rendered)
            || e.PropertyName == nameof(SmartScanViewModel.RecycleBinChanged)) Render();
        else if (e.PropertyName is "") Render();
        UpdateSummary();
    }

    private string Sub => _vm.ScannedAt is { } at
        ? $"{at.LocalDateTime:HH:mm} 스캔 · {Common.Seconds(_vm.ScanDuration)} 걸렸어요 · 스캔은 아무것도 지우지 않아요"
        : "스캔은 아무것도 지우지 않아요";

    private void Render()
    {
        foreach (var c in _watched) c.PropertyChanged -= OnCategoryExpanded;
        _watched.Clear();
        _rendered = _vm.State;
        _headerCta = null;
        _summary = new ContentControl(); // 새 화면 틀마다 새로(옛 틀이 아직 붙들고 있을 수 있다)
        var page = PagePanel();
        var rescan = Btn("다시 스캔", "\uE72C");
        rescan.Click += async (_, _) => await _vm.ScanAsync();

        switch (_vm.State)
        {
            case PageState.Idle:
                var start = Btn("스캔 시작", "\uE721", accent: true);
                start.Click += async (_, _) => await _vm.ScanAsync();
                page.Children.Add(Header("스마트 스캔", "스캔은 아무것도 지우지 않아요", start));
                page.Children.Add(Common.Empty("아직 스캔하지 않았어요", "임시 파일 · 캐시 · 개발 도구 폴더에서 지워도 되는 것을 찾아요."));
                break;
            case PageState.Scanning:
                page.Children.Add(Header("스마트 스캔", "스캔은 아무것도 지우지 않아요"));
                page.Children.Add(Common.Progress("스캔하고 있어요…", "임시 파일 · 브라우저와 앱 캐시 · 개발 도구 캐시 · 휴지통의 크기를 재고 있어요. 아무것도 지우지 않아요.", _vm.CancelScan));
                page.Children.Add(OneDriveInfo().M(0, 8, 0, 0));
                break;
            case PageState.Working:
                page.Children.Add(Header("스마트 스캔", Sub));
                page.Children.Add(Common.Progress("정리하고 있어요…", $"고른 항목 {_vm.SelectedCount}개 · {Sizes.Format(_vm.SelectedBytes)}. 사용 중인 파일은 건너뛰어요.", _vm.CancelWork, "멈추기"));
                break;
            case PageState.Done:
                page.Children.Add(Header("스마트 스캔", "정리를 마쳤어요", rescan));
                page.Children.Add(Common.Done(_vm.Outcome!, trash: false));
                break;
            case PageState.Empty:
                page.Children.Add(Header("스마트 스캔", Sub, rescan));
                page.Children.Add(Common.Empty("정리할 것이 없어요", "임시 파일 · 캐시가 거의 없어요. 며칠 뒤에 다시 스캔해 보세요."));
                page.Children.Add(OneDriveInfo().M(0, 8, 0, 0));
                break;
            case PageState.Failed:
                page.Children.Add(Header("스마트 스캔", "", rescan));
                page.Children.Add(Common.Failed(_vm.Error));
                break;
            default:
                if (_dark) ResultsB(page, rescan);
                else ResultsA(page, rescan);
                break;
        }
        _scroll = Scroll(page);
        Content = _scroll;
        UpdateSummary();
    }

    private IEnumerable<JunkCategoryViewModel> Shown => _vm.Categories.Where(c => c.TotalBytes > 0);

    // ---------- A ----------

    private void ResultsA(StackPanel page, Button rescan)
    {
        page.Children.Add(Header("스마트 스캔", Sub, rescan));
        var summary = new Border { Style = S("Card"), Padding = new Thickness(24, 20, 24, 20), Margin = new Thickness(0, 0, 0, 14), Child = _summary };
        summary.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        page.Children.Add(summary);
        if (_vm.RecycleBinChanged)
            page.Children.Add(InfoBar("휴지통이 바뀌었어요.", "스캔 뒤 큰 파일을 휴지통으로 옮겨서 휴지통 비우기는 고를 수 없어요. 비우려면 다시 스캔하세요.", "caution"));
        page.Children.Add(OneDriveInfo());
        var cards = new List<(FrameworkElement Card, bool Wide)>();
        foreach (var c in Shown)
        {
            cards.Add((CategoryCardA(c), c.IsExpanded));
            c.PropertyChanged += OnCategoryExpanded;
            _watched.Add(c);
        }
        if (_vm.Unreadable.Count > 0) cards.Add((UnreadableCard(), true));
        page.Children.Add(TwoColumns(cards, _narrow ? 1 : 2, 12).M(0, 8, 0, 0));
    }

    private readonly List<JunkCategoryViewModel> _watched = [];

    /// <summary>A: 펼친 카드는 한 줄 전체를 쓰므로 격자를 다시 짠다(스크롤 위치는 그대로)</summary>
    private void OnCategoryExpanded(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(JunkCategoryViewModel.IsExpanded) || _vm.State != PageState.Results) return;
        double offset = _scroll?.VerticalOffset ?? 0;
        Render();
        Dispatcher.BeginInvoke(() => _scroll?.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>2열 카드 격자(한 줄의 두 카드는 높이를 맞춘다). Wide 카드는 한 줄 전체.</summary>
    private static Grid TwoColumns(IReadOnlyList<(FrameworkElement Card, bool Wide)> items, int columns, double gap)
    {
        var g = new Grid();
        for (int c = 0; c < columns; c++)
        {
            if (c > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        int row = -1, col = columns;
        foreach (var (card, wide) in items)
        {
            if (col >= columns || (wide && col > 0))
            {
                if (row >= 0) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row += row < 0 ? 1 : 2;
                col = 0;
            }
            card.Margin = new Thickness(0);
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col * 2);
            if (wide) Grid.SetColumnSpan(card, columns * 2 - 1);
            g.Children.Add(card);
            col = wide ? columns : col + 1;
        }
        return g;
    }

    private FrameworkElement SummaryA()
    {
        bool caution = _vm.HasCautionSelected;
        var big = V(T(caution ? "고른 항목을 비울 수 있어요" : "지금 비울 수 있어요", "Secondary", 13).Also(t => t.FontWeight = FontWeights.SemiBold),
            T(Sizes.Format(_vm.SelectedBytes), "PageTitle", 40).Fg("Sw.Accent").Also(t => t.FontWeight = FontWeights.ExtraBold),
            T(CountText(), "Secondary", 12.5).Fg(caution ? "Sw.WarnText" : "Sw.Muted"));
        big.Width = 190;
        big.VerticalAlignment = VerticalAlignment.Center;

        // 고른 분류별 색 막대 + 고르지 않은 것(회색)
        var bar = new Grid { Height = 14 };
        var picked = Shown.Where(c => c.SelectedBytes > 0).ToList();
        foreach (var c in picked)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.SelectedBytes, GridUnitType.Star) });
            var seg = new Border { Background = Hex(Glyphs.Look(c.Category).Color), Margin = new Thickness(0, 0, 2, 0) };
            Grid.SetColumn(seg, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(seg);
        }
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, _vm.UnselectedBytes), GridUnitType.Star) });
        var rest = new Border().Bg("Sw.Track");
        Grid.SetColumn(rest, bar.ColumnDefinitions.Count - 1);
        bar.Children.Add(rest);
        var barBox = new Border { CornerRadius = new CornerRadius(7), Child = bar, ClipToBounds = true };
        barBox.SizeChanged += (_, e) => bar.Clip = new RectangleGeometry(new Rect(e.NewSize), 7, 7);
        var legend = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var c in picked)
            legend.Children.Add(LegendItem(Hex(Glyphs.Look(c.Category).Color), c.Title, null));
        legend.Children.Add(LegendItem(null, "고르지 않은 것", Sizes.Format(_vm.UnselectedBytes)));
        var mid = V(barBox, legend);
        mid.VerticalAlignment = VerticalAlignment.Center;

        var cta = Btn("정리하기", "\uE74D", accent: true).Named("정리하기");
        cta.MinHeight = 46;
        cta.FontSize = 15;
        cta.Padding = new Thickness(22, 0, 22, 0);
        cta.IsEnabled = _vm.CanClean;
        cta.Click += async (_, _) => await _vm.RequestCleanAsync();

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(big);
        mid.Margin = new Thickness(28, 0, 28, 0);
        Grid.SetColumn(mid, 1);
        g.Children.Add(mid);
        Grid.SetColumn(cta, 2);
        cta.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(cta);
        return g;
    }

    private static FrameworkElement LegendItem(Brush? color, string name, string? value)
    {
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        if (color is not null) dot.Background = color;
        else dot.Bg("Sw.Track");
        var text = T(value is null ? name : $"{name} {value}", "Secondary", 12).Fg("Sw.Muted2");
        return H(dot, text).M(0, 0, 14, 6);
    }

    private string CountText() =>
        _vm.SelectedCount == 0 ? "고른 항목이 없어요" : _vm.HasCautionSelected ? $"고른 항목 {_vm.SelectedCount}개 · 주의 포함" : $"안전한 항목 {_vm.SelectedCount}개";

    private FrameworkElement CategoryCardA(JunkCategoryViewModel c)
    {
        var (glyph, color) = Glyphs.Look(c.Category);
        var square = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(13), Background = Hex(color, 0x1C / 255.0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = glyph, Style = S("Glyph"), FontSize = 19, Foreground = Hex(color) },
        };
        var head = CategoryHead(c, square, miniBar: false);
        var card = new Border { Style = S("Card"), Padding = new Thickness(16, 14, 16, 14), MinHeight = 76 };
        if (c.HasCaution)
        {
            card.BorderThickness = new Thickness(1.5);
            card.SetResourceReference(Border.BorderBrushProperty, "Sw.CautionBorder");
        }
        card.Child = V(head, ItemsPanel(c, -16));
        return card;
    }

    // ---------- B ----------

    private void ResultsB(StackPanel page, Button rescan)
    {
        _headerCta = Btn("정리하기", "\uE74D", accent: true).Named("정리하기");
        _headerCta.Click += async (_, _) => await _vm.RequestCleanAsync();
        page.Children.Add(Header("스마트 스캔 결과", Sub, rescan, _headerCta));

        var right = new StackPanel();
        if (_vm.RecycleBinChanged)
            right.Children.Add(InfoBar("휴지통이 바뀌었어요.", "스캔 뒤 큰 파일을 휴지통으로 옮겨서 휴지통 비우기는 고를 수 없어요. 비우려면 다시 스캔하세요.", "caution"));
        right.Children.Add(OneDriveInfo().M(0, 0, 0, 12));
        var list = new StackPanel();
        var shown = Shown.ToList();
        long max = Math.Max(1, shown.Select(c => c.TotalBytes).DefaultIfEmpty(1).Max());
        for (int i = 0; i < shown.Count; i++)
        {
            var row = CategoryRowB(shown[i], max);
            if (i < shown.Count - 1) row.BorderThickness = new Thickness(0, 0, 0, 1);
            list.Children.Add(row);
        }
        right.Children.Add(new Border { Style = S("Card"), Padding = new Thickness(0), Margin = new Thickness(0), Child = list });
        if (_vm.Unreadable.Count > 0) right.Children.Add(UnreadableCard().M(0, 12, 0, 0));

        var left = new Border { Style = S("Card"), Padding = new Thickness(22), Margin = new Thickness(0), Child = _summary, VerticalAlignment = VerticalAlignment.Top };
        var g = new Grid();
        if (_narrow)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(right, 2);
        }
        else
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(right, 2);
        }
        g.Children.Add(left);
        g.Children.Add(right);
        page.Children.Add(g);
    }

    private FrameworkElement SummaryB()
    {
        var picked = Shown.Where(c => c.SelectedBytes > 0).ToList();
        long total = Math.Max(1, picked.Sum(c => c.SelectedBytes));
        var center = V(T("비울 수 있어요", "Secondary", 12).Also(t => { t.FontWeight = FontWeights.SemiBold; t.HorizontalAlignment = HorizontalAlignment.Center; }),
            T(Sizes.Format(_vm.SelectedBytes), "BodyStrong", 36).Fg("Sw.Accent").Also(t => { t.FontWeight = FontWeights.Bold; t.HorizontalAlignment = HorizontalAlignment.Center; }),
            T(CountText(), "Secondary", 12).Fg(_vm.HasCautionSelected ? "Sw.WarnText" : "Sw.Muted").Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
        center.VerticalAlignment = VerticalAlignment.Center;
        var donut = Charts.Ring(220, 26, picked.Select(c => ((double)c.SelectedBytes / total, (Brush)Hex(Glyphs.Look(c.Category).Color))).ToList(), "Sw.RingTrack", picked.Count > 1 ? 2 : 0, center);
        donut.HorizontalAlignment = HorizontalAlignment.Center;

        var legend = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (var c in picked) legend.Children.Add(LegendRow(Hex(Glyphs.Look(c.Category).Color), c.Title, Sizes.Format(c.SelectedBytes), false));
        var off = LegendRow(null, "고르지 않은 것", Sizes.Format(_vm.UnselectedBytes), true);
        off.BorderThickness = new Thickness(0, 1, 0, 0);
        off.Margin = new Thickness(0, 6, 0, 0);
        off.Padding = new Thickness(0, 4, 0, 0);
        legend.Children.Add(off);

        var label = T("고른 항목 구성", "Secondary", 12).Also(t => t.FontWeight = FontWeights.SemiBold).M(0, 0, 0, 16);
        if (_narrow)
        {
            legend.Margin = new Thickness(0);
            legend.VerticalAlignment = VerticalAlignment.Center;
            return V(label, Row(donut, legend, null, 32));
        }
        return V(label, donut, legend);
    }

    private static Border LegendRow(Brush? color, string name, string value, bool muted)
    {
        var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        if (color is not null) dot.Background = color;
        else dot.Bg("Sw.ToggleOff");
        var row = Row(dot, T(name, "Body", 13).Fg(muted ? "Sw.Muted" : "Sw.Ink").VCenter(), T(value, "Secondary", 13).Also(t => t.Typography.NumeralAlignment = FontNumeralAlignment.Tabular), 10);
        row.Height = 27;
        var b = new Border { Child = row };
        b.SetResourceReference(Border.BorderBrushProperty, "Sw.CardBorder");
        return b;
    }

    private Border CategoryRowB(JunkCategoryViewModel c, long max)
    {
        var (glyph, color) = Glyphs.Look(c.Category);
        var square = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = glyph, Style = S("Glyph"), FontSize = 15, Foreground = Hex(color) },
        }.Bg("Sw.GlyphTile");
        var head = CategoryHead(c, square, miniBar: true, max: max);
        var row = new Border { Padding = new Thickness(16, 10, 16, 10), MinHeight = 52, Child = V(head, ItemsPanel(c, -16)) };
        row.SetResourceReference(Border.BorderBrushProperty, "Sw.Line");
        return row;
    }

    // ---------- 공통: 분류 머리 · 펼친 항목 ----------

    private FrameworkElement CategoryHead(JunkCategoryViewModel c, FrameworkElement icon, bool miniBar, long max = 1)
    {
        var title = H(T(c.Title, "BodyStrong", miniBar ? 13.5 : 14.5).Also(t => t.FontWeight = miniBar ? FontWeights.SemiBold : FontWeights.Bold));
        if (c.HasCaution) title.Children.Add(Tag("주의"));
        if (c.IsInfoOnly) title.Children.Add(Tag("안내만", "neutral"));
        var subtitle = T("", "Secondary", miniBar ? 11.5 : 12).M(0, miniBar ? 2 : 3, 0, 0)
            .Bind(TextBlock.TextProperty, c, nameof(JunkCategoryViewModel.SelectionText)).Tip(c.Subtitle);
        subtitle.TextWrapping = TextWrapping.NoWrap;
        var text = V(title, subtitle);
        text.VerticalAlignment = VerticalAlignment.Center;

        var right = H();
        right.VerticalAlignment = VerticalAlignment.Center;
        if (c.Category == JunkCategory.systemItems)
        {
            var open = Btn("설정 열기", "\uE8A7").Also(b => { b.MinHeight = 30; b.FontSize = 12; b.Padding = new Thickness(10, 0, 10, 0); });
            open.Click += (_, _) => _links.OpenStorageSettings();
            right.Children.Add(open.M(0, 0, 14, 0).VCenter());
        }
        if (miniBar && !_narrow)
        {
            var bar = Charts.Bar(Math.Max(0.02, (double)c.TotalBytes / max), "", "Sw.Track", 5, 2.5, Hex(Glyphs.Look(c.Category).Color));
            bar.Width = 90;
            bar.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(bar.M(0, 0, 14, 0));
        }
        var size = T(c.TotalText + (c.Category == JunkCategory.systemItems ? "+" : ""), "SizeText", miniBar ? 13.5 : 15);
        size.FontWeight = miniBar ? FontWeights.Bold : FontWeights.ExtraBold;
        size.MinWidth = 62;
        void SizeColor() => size.Fg(c.IsInfoOnly || (!c.IsOn && !c.IsMixed) ? "Sw.Faint" : "Sw.Ink");
        SizeColor();
        right.Children.Add(size);
        if (c.IsInfoOnly) right.Children.Add(new Border { Width = 54 });
        else
        {
            var sw = Switch(c.IsOn, c.CanToggle).M(14, 0, 0, 0).Named($"{c.Title} 켜기")
                .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, c, nameof(JunkCategoryViewModel.IsOn), System.Windows.Data.BindingMode.TwoWay);
            void Mixed() => sw.Opacity = !c.CanToggle ? 0.4 : c.IsMixed ? 0.6 : 1;
            Mixed();
            c.PropertyChanged += (_, _) => { Mixed(); SizeColor(); };
            right.Children.Add(sw);
        }
        var chevron = new Button { Style = S("GhostButton"), Content = Glyph("\uE70D", 11, "Sw.Faint"), Margin = new Thickness(6, 0, -8, 0), Padding = new Thickness(6) }
            .Named($"{c.Title} 펼치기");
        chevron.Click += (_, _) => c.IsExpanded = !c.IsExpanded;
        right.Children.Add(chevron);
        void Chevron() => ((TextBlock)chevron.Content).Text = c.IsExpanded ? "\uE70E" : "\uE70D";
        Chevron();
        c.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(JunkCategoryViewModel.IsExpanded) or "") Chevron();
        };

        var head = Row(icon, text, right, 14);
        head.Background = Brushes.Transparent;
        head.Cursor = Cursors.Hand;
        head.MouseLeftButtonUp += (_, e) =>
        {
            if (!e.Handled) c.IsExpanded = !c.IsExpanded;
        };
        return head;
    }

    private static StackPanel ItemsPanel(JunkCategoryViewModel c, double bleed)
    {
        var items = new StackPanel();
        items.Children.Add(Divider().M(bleed, 12, bleed, 4));
        foreach (var i in c.Items) items.Children.Add(ItemRow(i));
        items.Bind(VisibilityProperty, c, nameof(JunkCategoryViewModel.IsExpanded), converter: Visible);
        return items;
    }

    private static Border OneDriveInfo() => InfoBar("OneDrive · 동기화 폴더는 보지 않았어요.",
        "지우면 클라우드에서도 지워져서 OneDrive · Dropbox · Google Drive 폴더는 스캔하지도 정리하지도 않아요.", "info");

    private void UpdateSummary()
    {
        if (_vm.State != PageState.Results) return;
        _summary.Content = _dark ? SummaryB() : SummaryA();
        if (_headerCta is not null)
        {
            _headerCta.IsEnabled = _vm.CanClean;
            ((TextBlock)((StackPanel)_headerCta.Content).Children[1]).Text = _vm.SelectedBytes > 0 ? $"{Sizes.Format(_vm.SelectedBytes)} 정리하기" : "정리하기";
        }
    }

    private static Grid ItemRow(JunkItemViewModel i)
    {
        var name = H(T(i.Name, "Body"));
        if (i.IsCaution) name.Children.Add(Tag("주의"));
        if (i.IsInfoOnly) name.Children.Add(Tag("안내만", "neutral"));
        var check = Check(i.IsSelected, i.CanSelect).Named(i.Name)
            .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, i, nameof(JunkItemViewModel.IsSelected), System.Windows.Data.BindingMode.TwoWay);
        var size = T(i.SizeText, "SizeText", 13);
        size.Fg(i.IsInfoOnly ? "Sw.Faint" : "Sw.Ink");
        var line = Row(check.M(46, 0, 0, 0), V(name, T(i.Detail, "Secondary").M(0, 1, 0, 0).Tip(i.Detail)).VCenter(), size, 12);
        ((FrameworkElement)line.Children[^1]).Margin = new Thickness(12, 0, 84, 0);
        line.Margin = new Thickness(0, 6, 0, 6);
        return line;
    }

    private FrameworkElement UnreadableCard()
    {
        var list = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(40, 8, 0, 0) };
        foreach (var p in _vm.Unreadable) list.Children.Add(T(p, "Secondary", 13).M(0, 2, 0, 2).Tip(p));
        var toggle = Btn("목록 보기");
        toggle.Click += (_, _) =>
        {
            list.Visibility = list.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            toggle.Content = list.Visibility == Visibility.Visible ? "목록 닫기" : "목록 보기";
        };
        var head = Row(Glyph("\uE72E", 20, "Sw.Muted").M(4, 0, 0, 0),
            V(T($"관리자 권한이 필요한 곳 {_vm.Unreadable.Count}곳은 건너뛰었어요", "BodyStrong"),
                T("Sweeply는 관리자 권한 없이 돌아요. 이 폴더들은 읽지도 지우지도 않아요.", "Secondary").M(0, 2, 0, 0)),
            toggle);
        return Card(V(head, list));
    }
}
