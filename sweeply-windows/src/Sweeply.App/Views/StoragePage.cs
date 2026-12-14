using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using Sweeply.Core.Storage;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>저장 공간 분류 색(초안 drafts-v3 storage-*). 알 수 없음은 빗금.</summary>
internal static class StorageColors
{
    private static readonly Dictionary<StorageCategory, string> Light = new()
    {
        [StorageCategory.apps] = "#E64980", [StorageCategory.unknown] = "#ADB5BD", [StorageCategory.devTools] = "#F59F00",
        [StorageCategory.system] = "#1C7ED6", [StorageCategory.appData] = "#7048E8", [StorageCategory.userFiles] = "#1098AD",
        [StorageCategory.cleanable] = "#2F9E44", [StorageCategory.free] = "#E9ECEF",
    };

    private static readonly Dictionary<StorageCategory, string> Dark = new()
    {
        [StorageCategory.apps] = "#F06595", [StorageCategory.unknown] = "#6B7684", [StorageCategory.devTools] = "#FFA94D",
        [StorageCategory.system] = "#4DABF7", [StorageCategory.appData] = "#9775FA", [StorageCategory.userFiles] = "#66D9E8",
        [StorageCategory.cleanable] = "#3DDC97", [StorageCategory.free] = "#232C37",
    };

    public static string Hex(StorageCategory c) => (Theme.IsDark ? Dark : Light)[c];

    public static Brush For(StorageCategory c)
    {
        if (c != StorageCategory.unknown) return Ui.Hex(Hex(c));
        var a = (Color)ColorConverter.ConvertFromString(Hex(c));
        var b = (Color)ColorConverter.ConvertFromString(Theme.IsDark ? "#3A4350" : "#CED4DA");
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(7, 7), MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat,
            GradientStops = [new(a, 0), new(a, 0.5), new(b, 0.5), new(b, 1)],
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>막대 위 글자색(밝은 색 위에는 진하게)</summary>
    public static Brush OnColor(StorageCategory c) =>
        c == StorageCategory.free ? Res("Sw.Muted")! : Theme.IsDark && c is StorageCategory.userFiles or StorageCategory.cleanable or StorageCategory.devTools
            ? Ui.Hex("#0E1116") : Brushes.White;
}

/// <summary>
/// 저장 공간 분석(초안 drafts-v3 storage-light · storage-dark · storage-drill-*): 개요(분류 막대 · 분류별 목록 · 원인 · 바로 갈 기능)와
/// 폴더로 들어가기(빵부스러기 · 트리맵 · 폴더 순위 · 상세). <b>지우기 단추가 없다</b> — 지우기는 늘 원래 기능의 확인 창을 거친다.
/// </summary>
public sealed class StoragePage : UserControl, IDetachable
{
    private readonly StorageViewModel _vm;
    private bool _queued;
    private bool _wide = true;
    private TextBlock? _progressText;
    private ProgressBar? _progressBar;

    public StoragePage(StorageViewModel vm)
    {
        _vm = vm;
        _vm.PropertyChanged += OnChanged;
        SizeChanged += (_, e) =>
        {
            bool wide = e.NewSize.Width >= 1000;
            if (wide != _wide) { _wide = wide; Render(); }
        };
        Render();
    }

    public void Detach() => _vm.PropertyChanged -= OnChanged;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnChanged(sender, e));
            return;
        }
        if (e.PropertyName is nameof(StorageViewModel.Progress) or nameof(StorageViewModel.ProgressLine) or nameof(StorageViewModel.ProgressFraction))
        {
            if (_progressText is not null) _progressText.Text = _vm.ProgressLine;
            if (_progressBar is not null)
            {
                _progressBar.IsIndeterminate = _vm.ProgressFraction <= 0;
                _progressBar.Value = _vm.ProgressFraction * 100;
            }
            return;
        }
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() => { _queued = false; Render(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Render()
    {
        _progressText = null;
        _progressBar = null;
        if (_vm.Report is not null && _vm.IsDrilling)
        {
            Content = Scroll(DrillView());
            return;
        }
        Content = Scroll(Overview());
    }

    // ================= 개요 =================

    private const string Subtitle = "무엇이 {0} 드라이브를 차지하는지 보여 줘요 · 읽기만 하고 아무것도 지우지 않아요";

    private FrameworkElement PageHeader(string subtitle, params UIElement[] right)
    {
        var sub = T(subtitle, "Secondary", 13).M(0, 4, 0, 0);
        sub.TextWrapping = TextWrapping.Wrap;
        var text = V(T("저장 공간 분석", "PageTitle"), sub);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        foreach (var r in right) actions.Children.Add(r);
        return Row(null, text, actions, 12).M(0, 0, 0, 16);
    }

    private Border DriveChip()
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14, 0, 14, 0), MinHeight = 38,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            Child = H(Glyph("", 14, "Sw.Muted2").VCenter().M(0, 0, 8, 0), T($"로컬 디스크 ({_vm.RootLabel})", "BodyStrong", 13.5).VCenter()),
        }.Bg("Sw.BtnBg");
        chip.SetResourceReference(Border.BorderBrushProperty, "Sw.BtnBorder");
        return chip.Tip("Windows가 설치된 드라이브를 분석해요");
    }

    private FrameworkElement Overview()
    {
        var page = PagePanel();
        var rescan = Btn(_vm.State == PageState.Scanning ? "분석 중…" : "다시 분석", "").Named("다시 분석").M(10, 0, 0, 0);
        rescan.IsEnabled = _vm.State != PageState.Scanning;
        rescan.Click += async (_, _) => await _vm.AnalyzeAsync();
        var when = T(_vm.ScannedLine, "Secondary", 12.5).VCenter();
        page.Children.Add(PageHeader(string.Format(Subtitle, _vm.RootLabel), when, DriveChip(), rescan));

        if (_vm.State == PageState.Scanning) page.Children.Add(ProgressCard().M(0, 0, 0, 12));
        if (_vm.State == PageState.Failed)
        {
            page.Children.Add(InfoBar("분석하지 못했어요.", _vm.Error ?? "알 수 없는 오류", "critical"));
            return page;
        }
        if (_vm.Report is not { } r)
        {
            if (_vm.State != PageState.Scanning)
            {
                var start = Btn("분석 시작", "", accent: true);
                start.Click += async (_, _) => await _vm.AnalyzeAsync();
                page.Children.Add(Common.Empty("아직 분석하지 않았어요", "폴더 크기를 읽기만 해요. 파일을 열거나 지우지 않아요.", ""));
                page.Children.Add(start.M(0, 8, 0, 0));
            }
            return page;
        }
        if (_vm.IsStale && _vm.State != PageState.Scanning)
        {
            var again = Btn("다시 분석", "");
            again.Click += async (_, _) => await _vm.AnalyzeAsync();
            page.Children.Add(InfoBar("다시 분석할까요?", $"{_vm.ScannedLine.Split(" · ")[0]} 결과예요. 그 뒤로 시간이 꽤 지났거나 여유 공간이 바뀌었어요.", "caution", again).M(0, 0, 0, 12));
        }
        if (r.IsPartial && _vm.State != PageState.Scanning)
            page.Children.Add(InfoBar("부분 결과예요.", "분석을 멈춰 지금까지 센 것만 보여 줘요. 세지 못한 폴더는 '알 수 없음'에 들어가 있어요.", "neutral").M(0, 0, 0, 12));
        if (_vm.Error is { } err)
            page.Children.Add(InfoBar("다시 분석하지 못했어요.", err, "critical").M(0, 0, 0, 12));

        page.Children.Add(SummaryCard(r));

        var left = CategoriesCard(r);
        var right = V(CausesCard(), ActionsCard().M(0, 12, 0, 0));
        if (_wide)
        {
            var g = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(318) });
            g.Children.Add(left);
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            page.Children.Add(g);
        }
        else
        {
            page.Children.Add(left.M(0, 12, 0, 0));
            page.Children.Add(right.M(0, 12, 0, 0));
        }
        return page;
    }

    private Border ProgressCard()
    {
        _progressText = T(_vm.ProgressLine, "Secondary", 13).M(0, 6, 0, 0);
        _progressText.TextTrimming = TextTrimming.CharacterEllipsis;
        _progressBar = new ProgressBar { Height = 6, Margin = new Thickness(0, 14, 0, 0), Maximum = 100, Value = _vm.ProgressFraction * 100, IsIndeterminate = _vm.ProgressFraction <= 0 };
        var cancel = Btn("멈추기").Named("분석 멈추기");
        cancel.Click += (_, _) => _vm.Cancel();
        var text = V(T($"{_vm.RootLabel} 드라이브를 분석하고 있어요", "Subtitle"), _progressText, _progressBar,
            T("폴더 크기만 읽어요 · 게임이나 작업을 방해하지 않게 낮은 우선순위로 읽어요 · 멈추면 센 데까지 보여 줘요", "Secondary", 12).M(0, 10, 0, 0));
        return Card(Row(Glyph("", 26, "Sw.Accent").M(4, 0, 6, 0), text, cancel), new Thickness(22, 18, 22, 18));
    }

    private Border SummaryCard(StorageReport r)
    {
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Bottom };
        title.Inlines.Add(new Run(_vm.UsedText) { FontSize = 24, FontWeight = FontWeights.ExtraBold }.Also(x => x.SetResourceReference(TextElement.ForegroundProperty, "Sw.Ink")));
        var sub = new TextBlock { FontSize = 13, Margin = new Thickness(10, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Sw.Muted");
        sub.Inlines.Add(new Run(_vm.TotalLine));
        sub.Inlines.Add(new Run(_vm.FreeText) { FontWeight = FontWeights.Bold }.Also(x => x.SetResourceReference(TextElement.ForegroundProperty, "Sw.Warn")));
        var lockChip = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 3, 10, 4), VerticalAlignment = VerticalAlignment.Center,
            Child = H(Glyph("", 11, "Sw.Muted2").VCenter().M(0, 0, 5, 0), T("정션 · 바로가기 링크는 따라가지 않았어요", "Secondary", 11.5).Fg("Sw.Muted2").VCenter()),
        }.Bg("Sw.ChipBg").Tip($"정션 · 심볼릭 링크 · 마운트 지점 {r.LinkCount:N0}곳은 따라가지 않았어요(두 번 세지 않게). 다른 드라이브도 세지 않아요.");
        var head = Row(null, H(title, sub), lockChip, 8);

        var segments = r.Categories.Where(c => c.Bytes > 0).Select(c => (c.Id, c.Bytes)).Append((StorageCategory.free, r.FreeBytes)).ToList();
        var bar = StackBar(segments, r.TotalBytes).M(0, 14, 0, 12);
        var legend = Legend(r);
        var body = V(head, bar, legend);

        FrameworkElement content = body;
        if (Theme.IsDark)
        {
            var center = V(T($"{_vm.RootLabel} 사용 중", "Secondary", 11.5).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center),
                T($"{_vm.UsedPercent:0}%", "BodyStrong", 30).Also(t => { t.FontWeight = FontWeights.Bold; t.HorizontalAlignment = HorizontalAlignment.Center; }),
                T($"{Sizes.Format(r.FreeBytes)} 남음", "Secondary", 11.5).Also(t => t.HorizontalAlignment = HorizontalAlignment.Center));
            center.VerticalAlignment = VerticalAlignment.Center;
            var ring = Charts.Ring(150, 15, r.Categories.Where(c => c.Bytes > 0).Select(c => ((double)c.Bytes / Math.Max(1, r.TotalBytes), StorageColors.For(c.Id))).ToList(),
                "Sw.RingTrack", 3, center);
            content = Row(ring, body, null, 26);
        }
        var card = Card(content, new Thickness(22, 18, 22, 18));
        card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        return card.Named("사용량 요약");
    }

    /// <summary>겹치지 않는 분류 + 여유를 한 줄로(합계 = 전체)</summary>
    private static Grid StackBar(IReadOnlyList<(StorageCategory Id, long Bytes)> segments, long total)
    {
        var g = new Grid { Height = 40 };
        double sum = Math.Max(1, segments.Sum(s => s.Bytes));
        int i = 0;
        foreach (var (id, bytes) in segments)
        {
            double f = bytes / sum;
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(f, 0.004), GridUnitType.Star) });
            bool first = i == 0, last = i == segments.Count - 1;
            var cell = new Border
            {
                Background = StorageColors.For(id), Margin = new Thickness(first ? 0 : 1, 0, last ? 0 : 1, 0),
                CornerRadius = new CornerRadius(first ? 9 : 0, last ? 9 : 0, last ? 9 : 0, first ? 9 : 0),
            };
            string label = f >= 0.075 ? $"{id.Short()} {bytes / (double)Sizes.GiB:0}" : f >= 0.035 ? $"{bytes / (double)Sizes.GiB:0}" : "";
            if (id == StorageCategory.free && f >= 0.075) label = $"여유 {bytes / (double)Sizes.GiB:0.0}";
            if (label.Length > 0)
            {
                var t = new TextBlock
                {
                    Text = label, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = StorageColors.OnColor(id),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                if (id == StorageCategory.unknown)
                    cell.Child = new Border { Background = Ui.Hex(Theme.IsDark ? "#0E1116" : "#868E96", 0.75), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = t.Also(x => x.Foreground = Brushes.White) };
                else cell.Child = t;
            }
            cell.ToolTip = $"{id.Title()} {Sizes.Format(bytes)} ({100 * f:0.0}%)";
            Grid.SetColumn(cell, i++);
            g.Children.Add(cell);
        }
        _ = total;
        return g;
    }

    private static Grid Legend(StorageReport r)
    {
        var items = r.Categories.Select(c => (c.Id, c.Title, c.Bytes)).Append((StorageCategory.free, StorageCategory.free.Title(), r.FreeBytes)).ToList();
        var g = new Grid();
        const int cols = 4;
        for (int c = 0; c < cols; c++)
        {
            if (c > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (i % cols == 0) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
            var (id, title, bytes) = items[i];
            var dot = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(3), Background = StorageColors.For(id), VerticalAlignment = VerticalAlignment.Center };
            if (id == StorageCategory.free) dot.SetResourceReference(Border.BackgroundProperty, "Sw.Track");
            var line = Row(dot, T(title, "Body", 13).VCenter().Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis),
                T(Sizes.Format(bytes), "BodyStrong", 13).VCenter(), 8);
            Grid.SetRow(line, i / cols);
            Grid.SetColumn(line, (i % cols) * 2);
            g.Children.Add(line);
        }
        return g;
    }

    private Border CategoriesCard(StorageReport r)
    {
        var drill = LinkButton("폴더로 들어가기", () => _vm.Drill());
        var head = Row(null, H(T("분류별로 보기", "BodyStrong", 15).Also(t => t.FontWeight = FontWeights.Bold).VCenter(),
            T("큰 순서 · 눌러서 펼치면 큰 폴더 순위", "Secondary", 12.5).VCenter().M(10, 0, 0, 0)), drill, 8).M(18, 14, 18, 12);
        var list = new StackPanel();
        list.Children.Add(head);
        long max = Math.Max(1, r.Categories.Max(c => c.Bytes));
        foreach (var c in r.Categories)
        {
            list.Children.Add(Divider());
            list.Children.Add(CategoryRow(c, max));
            if (_vm.Expanded == c.Id)
            {
                long gmax = Math.Max(1, c.Groups.Count == 0 ? 1 : c.Groups.Max(g => g.Bytes));
                var groups = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
                foreach (var g in c.Groups) groups.Children.Add(GroupRow(c, g, gmax));
                if (c.Groups.Count == 0)
                    groups.Children.Add(T(c.Id == StorageCategory.cleanable && !r.HasCleanable ? "스마트 스캔을 마치면 여기에 안전하게 비울 항목이 나와요." : "해당하는 폴더가 없어요.", "Secondary", 12.5).M(70, 4, 18, 10));
                list.Children.Add(new Border { Child = groups }.Bg("Sw.Surface2").Also(b => b.Background = Theme.IsDark ? Ui.Hex("#131820") : Ui.Hex("#FAFBFC")));
            }
        }
        var card = Card(list, new Thickness(0, 0, 0, 6));
        card.Margin = new Thickness(0);
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }

    private Button CategoryRow(StorageCategorySummary c, long max)
    {
        bool open = _vm.Expanded == c.Id;
        var g = new Grid { MinHeight = 44, Margin = new Thickness(14, 0, 18, 0) };
        foreach (var w in new[] { 22.0, 20, 168, -1, 130, 86 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        var chevron = Glyph(open ? "" : "", 10, "Sw.Muted").VCenter();
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = StorageColors.For(c.Id), VerticalAlignment = VerticalAlignment.Center };
        var title = T(c.Title, "BodyStrong", 14).VCenter();
        var summary = T(c.Summary, "Secondary", 12.5).VCenter().Also(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; }).Tip(c.Summary);
        summary.Margin = new Thickness(0, 0, 14, 0);
        var bar = Charts.Bar((double)c.Bytes / max, "Sw.Track", "Sw.Track", 6, 3, StorageColors.For(c.Id)).VCenter();
        var size = T(Sizes.Format(c.Bytes), "BodyStrong", 14).VCenter().Also(t => t.HorizontalAlignment = HorizontalAlignment.Right);
        UIElement[] cells = [chevron, dot, title, summary, bar, size];
        for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]); }
        var b = new Button { Style = S("PlainButton"), Content = g }.Named($"{c.Title} {(open ? "접기" : "펼치기")}");
        b.Click += (_, _) => _vm.Toggle(c.Id);
        return b;
    }

    private FrameworkElement GroupRow(StorageCategorySummary c, StorageGroup grp, long max)
    {
        var g = new Grid { MinHeight = 42, Margin = new Thickness(56, 0, 18, 0) };
        foreach (var w in new[] { -1.0, 150, 28, 130, 86 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        var name = T(grp.Name, "BodyStrong", 13).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis);
        if (grp.IsEstimate) name.Inlines.Add(new Run(" · 추정") { FontWeight = FontWeights.Normal }.Also(r => r.SetResourceReference(TextElement.ForegroundProperty, "Sw.Muted")));
        string subText = grp.Kind switch
        {
            StorageGroupKind.appFolder when grp.AppCount is { } n => $"{grp.Path ?? grp.Note} · 앱 {n}개",
            StorageGroupKind.app or StorageGroupKind.appFolder or StorageGroupKind.folder => grp.Path ?? grp.Note ?? "",
            _ => grp.Note ?? "",
        };
        if (grp.CleanableBytes > 0) subText += $" · 정리 가능 {Sizes.Format(grp.CleanableBytes)} 따로 셈";
        var sub = T(subText, "Secondary", 11.5).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis).Tip(subText);
        var left = V(name, sub);
        left.VerticalAlignment = VerticalAlignment.Center;
        left.Margin = new Thickness(0, 0, 10, 0);

        FrameworkElement? link = grp.Kind switch
        {
            StorageGroupKind.app => LinkButton("앱 제거에서 보기", () => _vm.ShowInUninstall(grp)),
            StorageGroupKind.appFolder => LinkButton("앱별로 보기", () => _vm.ShowInUninstall(grp)),
            StorageGroupKind.cleanable => LinkButton("스마트 스캔에서 보기", _vm.GoToSmartScan),
            StorageGroupKind.folder when grp.Path is not null => LinkButton("폴더 보기", () => _vm.Drill(grp.Path)),
            _ => null,
        };
        FrameworkElement? explorer = null;
        if (grp.Path is not null && grp.Kind is StorageGroupKind.app or StorageGroupKind.appFolder or StorageGroupKind.folder)
        {
            var e = new Button { Style = S("GhostButton"), Padding = new Thickness(4), Content = Glyph("", 14, "Sw.Muted"), VerticalAlignment = VerticalAlignment.Center }
                .Named($"{grp.Name} 탐색기에서 열기").Tip("탐색기에서 열기");
            e.Click += (_, _) => _vm.OpenInExplorer(grp.Path);
            explorer = e;
        }
        var bar = Charts.Bar((double)grp.Bytes / max, "Sw.Track", "Sw.Track", 6, 3, StorageColors.For(c.Id)).VCenter();
        var size = T(Sizes.Format(grp.Bytes), "BodyStrong", 13).VCenter().Also(t => t.HorizontalAlignment = HorizontalAlignment.Right);
        Grid.SetColumn(left, 0); g.Children.Add(left);
        if (link is not null) { link.HorizontalAlignment = HorizontalAlignment.Right; Grid.SetColumn(link, 1); g.Children.Add(link); }
        if (explorer is not null) { Grid.SetColumn(explorer, 2); g.Children.Add(explorer); }
        Grid.SetColumn(bar, 3); bar.Margin = new Thickness(6, 0, 0, 0); g.Children.Add(bar);
        Grid.SetColumn(size, 4); g.Children.Add(size);
        return g;
    }

    private static Button LinkButton(string text, Action click)
    {
        var label = H(T(text, "BodyStrong", 12.5).Fg("Sw.AccentText").VCenter(), Glyph("", 9, "Sw.AccentText").VCenter().M(5, 1, 0, 0));
        var b = new Button { Style = S("PlainButton"), Content = label, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right }.Named(text);
        b.Click += (_, _) => click();
        return b;
    }

    private Border CausesCard()
    {
        var list = new StackPanel();
        list.Children.Add(T(_vm.CausesTitle, "BodyStrong", 15.5).Also(t => { t.FontWeight = FontWeights.Bold; t.TextWrapping = TextWrapping.Wrap; }).M(0, 0, 0, 10));
        int n = 1;
        foreach (var c in _vm.Causes)
        {
            if (n > 1) list.Children.Add(Divider().M(0, 10, 0, 10));
            var badge = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = StorageColors.For(c.Category), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = n.ToString(), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = c.Category == StorageCategory.unknown ? Brushes.White : StorageColors.OnColor(c.Category),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            if (c.Category == StorageCategory.unknown) badge.Background = Ui.Hex(Theme.IsDark ? "#4B5563" : "#ADB5BD");
            var detail = T(c.Detail, "Secondary", 12.5).M(0, 3, 0, 0);
            detail.TextWrapping = TextWrapping.Wrap;
            var title = T(c.Title, "BodyStrong", 13.5);
            title.TextWrapping = TextWrapping.Wrap;
            list.Children.Add(Row(badge, V(title, detail), null, 10));
            n++;
        }
        if (_vm.Causes.Count == 0) list.Children.Add(T("크게 차지하는 것이 없어요.", "Secondary"));
        var card = Card(list, new Thickness(20, 18, 20, 18));
        card.Margin = new Thickness(0);
        return card.Named("원인");
    }

    private Border ActionsCard()
    {
        var list = new StackPanel();
        list.Children.Add(T("지금 할 수 있는 것", "BodyStrong", 15.5).Also(t => t.FontWeight = FontWeights.Bold));
        list.Children.Add(T("지우기는 늘 원래 기능의 확인을 거쳐요", "Secondary", 12.5).M(0, 3, 0, 10));
        list.Children.Add(Action("", "#4C6EF5", "스마트 스캔", _vm.SmartScanHint, _vm.GoToSmartScan));
        list.Children.Add(Action("", "#D6336C", "앱 제거", _vm.AppsHint, _vm.GoToApps).M(0, 8, 0, 0));
        list.Children.Add(Action("", "#F76707", "큰 파일 찾기", _vm.LargeFilesHint, _vm.GoToLargeFiles).M(0, 8, 0, 0));
        var card = Card(list, new Thickness(20, 18, 20, 18));
        card.Margin = new Thickness(0);
        return card;
    }

    private static Button Action(string glyph, string color, string title, string hint, Action click)
    {
        var icon = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = Ui.Hex(color, Theme.IsDark ? 0.22 : 0.12),
            Child = new TextBlock { Text = glyph, Style = S("Glyph"), FontSize = 15, Foreground = Ui.Hex(color), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var text = V(T(title, "BodyStrong", 13.5), T(hint, "Secondary", 12).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        text.VerticalAlignment = VerticalAlignment.Center;
        var box = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Child = Row(icon, text, Glyph("", 10, "Sw.Faint"), 12) }.Bg("Sw.Surface2");
        var b = new Button { Style = S("PlainButton"), Content = box }.Named(title);
        b.Click += (_, _) => click();
        return b;
    }

    // ================= 폴더로 들어가기 =================

    private FrameworkElement DrillView()
    {
        var page = PagePanel();
        var back = Btn("분류로 돌아가기", "").Named("분류로 돌아가기");
        back.Click += (_, _) => _vm.BackToCategories();
        var open = Btn("탐색기에서 열기", "").Named("지금 폴더 탐색기에서 열기").M(10, 0, 0, 0);
        open.Click += (_, _) => _vm.OpenInExplorer(_vm.CurrentPath);
        page.Children.Add(PageHeader("폴더로 들어가 보기 · 읽기만 해요", back, open).M(0, 0, 0, 10));
        page.Children.Add(Breadcrumb().M(0, 0, 0, 14));

        var rows = _vm.Rows;
        var left = new StackPanel();
        left.Children.Add(Treemap(rows));
        left.Children.Add(FolderList(rows).M(0, 12, 0, 0));
        var detail = DetailCard();
        if (_wide)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            g.Children.Add(left);
            Grid.SetColumn(detail, 2);
            g.Children.Add(detail);
            page.Children.Add(g);
        }
        else
        {
            page.Children.Add(left);
            page.Children.Add(detail.M(0, 12, 0, 0));
        }
        return page;
    }

    private FrameworkElement Breadcrumb()
    {
        var p = new WrapPanel();
        var crumbs = _vm.Breadcrumb;
        for (int i = 0; i < crumbs.Count; i++)
        {
            int index = i;
            bool last = i == crumbs.Count - 1;
            if (i > 0) p.Children.Add(Glyph("", 9, "Sw.Faint").VCenter().M(10, 0, 10, 0));
            UIElement label = i == 0
                ? H(Glyph("", 13, "Sw.AccentText").VCenter().M(0, 0, 5, 0), T(crumbs[i].Name, "BodyStrong", 13.5).Fg("Sw.AccentText").VCenter())
                : T(crumbs[i].Name, "BodyStrong", 13.5).Fg(last ? "Sw.Ink" : "Sw.AccentText").VCenter();
            if (last)
            {
                var pill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4, 10, 5), Child = label }.Bg("Sw.Surface");
                p.Children.Add(pill);
            }
            else
            {
                var b = new Button { Style = S("PlainButton"), Content = label, VerticalAlignment = VerticalAlignment.Center }.Named($"{crumbs[i].Name}로 가기");
                b.Click += (_, _) => _vm.GoToCrumb(index);
                p.Children.Add(b);
            }
        }
        if (_vm.CurrentNode is { } node)
            p.Children.Add(T($"{Sizes.Format(node.Bytes)} · {_vm.RootLabel} 사용량의 {(_vm.UsedBytes > 0 ? 100.0 * node.Bytes / _vm.UsedBytes : 0):0}%", "Secondary", 12.5).VCenter().M(16, 0, 0, 0));
        return p;
    }

    private Border Treemap(IReadOnlyList<StorageDirRow> rows)
    {
        const double height = 250;
        var items = rows.Where(r => r.Bytes > 0).ToList();
        var shown = items.Take(7).ToList();
        if (items.Count > 7)
        {
            var rest = items.Skip(7).ToList();
            shown.Add(new StorageDirRow($"그 밖의 {rest.Count}개", _vm.CurrentPath, rest.Sum(r => r.Bytes), 0, StorageCategory.userFiles,
                string.Join(" · ", rest.Take(3).Select(r => r.Name)) + " …", false, null, true));
        }
        var canvas = new Canvas { Height = height, ClipToBounds = true };
        void Layout()
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth;
            if (w <= 0 || shown.Count == 0) return;
            var rects = Squarify(shown.Select(s => (double)s.Bytes).ToList(), new Rect(0, 0, w, height));
            var selected = _vm.Selected;
            for (int i = 0; i < shown.Count; i++)
            {
                var r = shown[i];
                var rc = rects[i];
                bool isSel = selected is not null && !r.IsRest && string.Equals(selected.Path, r.Path, StringComparison.OrdinalIgnoreCase);
                var fill = r.IsRest ? Ui.Hex(Theme.IsDark ? "#2B3440" : "#CED4DA") : StorageColors.For(r.Category);
                var fg = r.IsRest ? Res("Sw.Ink")! : StorageColors.OnColor(r.Category);
                var text = new StackPanel { Margin = new Thickness(10, 8, 8, 6) };
                if (rc.Height > 22 && rc.Width > 50) text.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeights.Bold, FontSize = 13.5, Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis });
                if (rc.Height > 40 && rc.Width > 50) text.Children.Add(new TextBlock { Text = Sizes.Format(r.Bytes), FontSize = 11.5, Foreground = fg, Opacity = 0.92 });
                if (rc.Height > 60 && rc.Width > 90) text.Children.Add(new TextBlock { Text = r.Hint, FontSize = 11.5, Foreground = fg, Opacity = 0.9, TextTrimming = TextTrimming.CharacterEllipsis });
                var tile = new Border
                {
                    Width = Math.Max(0, rc.Width - 4), Height = Math.Max(0, rc.Height - 4), CornerRadius = new CornerRadius(6), Background = fill, Child = text,
                    BorderThickness = new Thickness(isSel ? 3 : 0), Cursor = r.IsRest ? Cursors.Arrow : Cursors.Hand, ToolTip = $"{r.Name} · {Sizes.Format(r.Bytes)}",
                };
                if (isSel) tile.SetResourceReference(Border.BorderBrushProperty, Theme.IsDark ? "Sw.Ink" : "Sw.Ink");
                Canvas.SetLeft(tile, rc.X + 2);
                Canvas.SetTop(tile, rc.Y + 2);
                tile.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2) _vm.Enter(r); else _vm.Select(r);
                    e.Handled = true;
                };
                canvas.Children.Add(tile);
            }
        }
        canvas.SizeChanged += (_, _) => Layout();
        var card = Card(canvas, new Thickness(10));
        card.Margin = new Thickness(0);
        card.Named("트리맵");
        return card;
    }

    /// <summary>정사각형에 가까운 트리맵 칸(Bruls · Huizing · van Wijk). 값은 큰 순서.</summary>
    internal static List<Rect> Squarify(IReadOnlyList<double> values, Rect area)
    {
        var result = new Rect[values.Count];
        double total = values.Sum();
        if (total <= 0) return [.. result];
        var scaled = values.Select(v => v / total * area.Width * area.Height).ToList();
        int start = 0;
        var rect = area;
        while (start < scaled.Count)
        {
            double side = Math.Min(rect.Width, rect.Height);
            int end = start + 1;
            double Worst(int s, int e)
            {
                double sum = 0, mx = 0, mn = double.MaxValue;
                for (int i = s; i < e; i++) { sum += scaled[i]; mx = Math.Max(mx, scaled[i]); mn = Math.Min(mn, scaled[i]); }
                if (sum <= 0 || mn <= 0) return double.MaxValue;
                return Math.Max(side * side * mx / (sum * sum), sum * sum / (side * side * mn));
            }
            while (end < scaled.Count && Worst(start, end + 1) <= Worst(start, end)) end++;
            double rowSum = 0;
            for (int i = start; i < end; i++) rowSum += scaled[i];
            bool horizontal = rect.Width >= rect.Height; // 왼쪽에 세로 줄로 놓는다
            double thickness = horizontal ? rowSum / Math.Max(rect.Height, 1e-9) : rowSum / Math.Max(rect.Width, 1e-9);
            double offset = 0;
            for (int i = start; i < end; i++)
            {
                double len = scaled[i] / Math.Max(thickness, 1e-9);
                result[i] = horizontal ? new Rect(rect.X, rect.Y + offset, thickness, len) : new Rect(rect.X + offset, rect.Y, len, thickness);
                offset += len;
            }
            rect = horizontal ? new Rect(rect.X + thickness, rect.Y, Math.Max(0, rect.Width - thickness), rect.Height)
                : new Rect(rect.X, rect.Y + thickness, rect.Width, Math.Max(0, rect.Height - thickness));
            start = end;
        }
        return [.. result];
    }

    private Border FolderList(IReadOnlyList<StorageDirRow> rows)
    {
        var list = new StackPanel();
        int folders = rows.Count(r => !r.IsRest);
        list.Children.Add(Row(null, H(T($"폴더 {folders}개", "BodyStrong", 13.5).VCenter(), T("큰 순서", "Secondary", 12.5).VCenter().M(8, 0, 0, 0)),
            T("두 번 누르면 들어가요", "Secondary", 12.5), 8).M(16, 12, 16, 10));
        long parent = Math.Max(1, _vm.CurrentNode?.Bytes ?? 1);
        var selected = _vm.Selected;
        foreach (var r in rows)
        {
            list.Children.Add(Divider());
            var g = new Grid { MinHeight = 48, Margin = new Thickness(16, 0, 12, 0) };
            foreach (var w in new[] { 32.0, -1, 150, 50, 86, 20 })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            var icon = Glyph(r.Denied ? "" : r.IsRest ? "" : "", 18, r.Denied ? "Sw.Muted" : "Sw.Warn").VCenter();
            if (!r.Denied && !r.IsRest) icon.Text = "";
            var name = V(T(r.Name, "BodyStrong", 13.5).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis),
                T(r.Hint, "Secondary", 11.5).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis).Tip(r.Hint));
            name.VerticalAlignment = VerticalAlignment.Center;
            name.Margin = new Thickness(0, 0, 12, 0);
            var bar = Charts.Bar((double)r.Bytes / parent, "Sw.Track", "Sw.Track", 6, 3, r.IsRest ? Res("Sw.Faint") : StorageColors.For(r.Category)).VCenter();
            var pct = T($"{100.0 * r.Bytes / parent:0}%", "Secondary", 12).VCenter().Also(t => t.HorizontalAlignment = HorizontalAlignment.Right);
            var size = T(r.Denied ? "—" : Sizes.Format(r.Bytes), "BodyStrong", 13.5).VCenter().Also(t => t.HorizontalAlignment = HorizontalAlignment.Right);
            var chev = Glyph("", 9, "Sw.Faint").VCenter().Also(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.Visibility = r.CanEnter ? Visibility.Visible : Visibility.Hidden; });
            UIElement[] cells = [icon, name, bar, pct, size, chev];
            for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]); }
            bool isSel = selected is not null && !r.IsRest && string.Equals(selected.Path, r.Path, StringComparison.OrdinalIgnoreCase);
            var rowBox = new Border { Child = g, Background = Brushes.Transparent, Cursor = r.IsRest ? Cursors.Arrow : Cursors.Hand }.Named(r.Name);
            if (isSel) rowBox.Bg("Sw.AccentSoft");
            rowBox.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2) _vm.Enter(r); else _vm.Select(r);
            };
            list.Children.Add(rowBox);
        }
        if (rows.Count == 0) list.Children.Add(T("이 폴더에는 1 MB가 넘는 하위 폴더가 없어요.", "Secondary").M(16, 8, 16, 14));
        var card = Card(list, new Thickness(0, 0, 0, 4));
        card.Margin = new Thickness(0);
        return card.Named("폴더 순위");
    }

    private Border DetailCard()
    {
        var panel = new StackPanel();
        if (_vm.Selected is not { } s)
        {
            panel.Children.Add(T("폴더를 고르면 자세히 보여 줘요", "Secondary"));
            return Card(panel, new Thickness(20)).Also(c => c.Margin = new Thickness(0));
        }
        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = Ui.Hex(StorageColors.Hex(s.Category), Theme.IsDark ? 0.2 : 0.14),
            Child = new TextBlock { Text = "", Style = S("Glyph"), FontSize = 18, Foreground = Ui.Hex(Theme.IsDark ? "#F5B544" : "#F59F00"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var title = V(T(s.Name, "BodyStrong", 15.5).Also(t => { t.FontWeight = FontWeights.Bold; t.TextTrimming = TextTrimming.CharacterEllipsis; }),
            T(_vm.SelectedCategoryLine ?? "", "Secondary", 12).Also(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        title.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(Row(icon, title, null, 12));
        panel.Children.Add(T(s.Denied ? "크기 모름" : Sizes.Format(s.Bytes), "BodyStrong", 30).Also(t => t.FontWeight = FontWeights.ExtraBold).M(0, 16, 0, 2));
        panel.Children.Add(T($"{_vm.SelectedShare(s)}{(s.Files > 0 ? $" · 파일 {s.Files:N0}개" : "")}", "Secondary", 12.5));
        panel.Children.Add(Divider().M(0, 14, 0, 0));
        panel.Children.Add(Fact("경로", s.Path, mono: true));
        panel.Children.Add(Fact("가장 큰 하위 폴더", _vm.BiggestChild(s) ?? "—"));
        panel.Children.Add(Fact("마지막 수정", StorageViewModel.Ago(s.Node?.LastWriteTime, _vm.Now)));

        var guide = _vm.SelectedGuide ?? "";
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19 };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Sw.NoteText");
        int dot = guide.IndexOf("예요.", StringComparison.Ordinal);
        if (dot > 0 && dot < 40)
        {
            note.Inlines.Add(new Run(KeepAll(guide[..(dot + 3)])) { FontWeight = FontWeights.Bold });
            note.Inlines.Add(new Run(KeepAll(guide[(dot + 3)..])));
        }
        else note.Inlines.Add(new Run(KeepAll(guide)));
        panel.Children.Add(new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 16, 0, 14), Child = note }.Bg("Sw.NoteBg"));

        var open = Btn("탐색기에서 열기", "").Named("탐색기에서 열기");
        open.HorizontalAlignment = HorizontalAlignment.Stretch;
        open.IsEnabled = !s.Denied;
        open.Click += (_, _) => _vm.OpenInExplorer(s.Path);
        var large = Btn("큰 파일 찾기에서 보기", "").Named("큰 파일 찾기에서 보기");
        large.HorizontalAlignment = HorizontalAlignment.Stretch;
        large.Click += (_, _) => _vm.GoToLargeFiles();
        large.ToolTip = "큰 파일 찾기는 사용자 폴더 안의 100 MB 넘는 파일을 보여 줘요";
        var copy = Btn("경로 복사", "").Named("경로 복사");
        copy.HorizontalAlignment = HorizontalAlignment.Stretch;
        copy.Click += (_, _) => _vm.CopyPath(s);
        panel.Children.Add(open);
        panel.Children.Add(large.M(0, 8, 0, 0));
        panel.Children.Add(copy.M(0, 8, 0, 0));
        var card = Card(panel, new Thickness(20, 18, 20, 18));
        card.Margin = new Thickness(0);
        card.VerticalAlignment = VerticalAlignment.Top;
        card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        return card.Named("폴더 상세");
    }

    private static Grid Fact(string label, string value, bool mono = false)
    {
        var v = T(value, "BodyStrong", 12.5).Also(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.HorizontalAlignment = HorizontalAlignment.Right; }).Tip(value);
        if (mono) v.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        var g = Row(T(label, "Secondary", 12.5).VCenter(), new Border(), v, 8);
        g.MinHeight = 34;
        return g.Also(x => x.Margin = new Thickness(0, 0, 0, 0)).Also(x => x.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom }.Bg("Sw.Line").Also(b => Grid.SetColumnSpan(b, 3))));
    }
}
