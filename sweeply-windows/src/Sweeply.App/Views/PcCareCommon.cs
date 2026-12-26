using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>
/// PC 관리 화면의 공통 틀: 뷰모델이 바뀌면 한 번에 모아 다시 그리고(스크롤 위치는 그대로), 처음 보일 때 읽기를 시작한다.
/// 라이트(초안 A)와 다크(초안 B)는 같은 토큰을 쓰고, 요약 카드 모양만 다르다(A 색 사각형, B 고리).
/// </summary>
public abstract class PcPage : UserControl, IDetachable
{
    private readonly INotifyPropertyChanged[] _sources;
    private bool _queued;
    private ScrollViewer? _scroll;
    protected readonly bool Dark = Theme.IsDark;

    protected PcPage(params INotifyPropertyChanged[] sources)
    {
        _sources = sources;
        foreach (var s in sources) s.PropertyChanged += OnChanged;
        Loaded += (_, _) => Render();
    }

    public void Detach()
    {
        foreach (var s in _sources) s.PropertyChanged -= OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _queued = false;
            Render();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>다시 그린다(스크롤 위치를 지킨다)</summary>
    public void Render()
    {
        double offset = _scroll?.VerticalOffset ?? 0;
        var page = PagePanel();
        Build(page);
        _scroll = Scroll(page);
        Content = _scroll;
        if (offset > 0) Dispatcher.BeginInvoke(() => _scroll?.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    protected abstract void Build(StackPanel page);

    protected static Button Rescan(Func<Task> load, bool enabled = true)
    {
        var b = Btn("다시 보기", "", enabled: enabled).Named("다시 보기");
        b.Click += async (_, _) => await load();
        return b;
    }

    /// <summary>
    /// 요약 카드. 라이트: 왼쪽 옅은 색 사각형 + 아이콘, 다크: 고리(<paramref name="fraction"/>) 안에 숫자 또는 아이콘.
    /// <paramref name="brush"/>는 테마 토큰(Sw.Ok · Sw.Warn · Sw.Bad · Sw.Info · Sw.Accent · Sw.Muted).
    /// </summary>
    protected Border Stat(string glyph, string brush, string label, string value, string sub, double? fraction = null, string? ringText = null)
    {
        FrameworkElement icon;
        if (Dark)
        {
            UIElement center = ringText is not null
                ? T(ringText, "BodyStrong", 15).Fg(brush).Also(t => { t.FontWeight = FontWeights.Bold; t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; })
                : Glyph(glyph, 18, brush);
            var b = Application.Current.TryFindResource(brush) as Brush ?? Brushes.Gray;
            icon = Charts.Ring(60, 7, fraction is > 0 ? [(fraction.Value, b)] : [], "Sw.RingTrack", 0, center);
        }
        else
        {
            var soft = Application.Current.TryFindResource(brush) is SolidColorBrush sb ? new SolidColorBrush(Color.FromArgb(0x24, sb.Color.R, sb.Color.G, sb.Color.B)) : null;
            icon = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(14), Background = soft, Child = Glyph(glyph, 21, brush) };
        }
        StackPanel text;
        if (Dark)
        {
            var big = T(value, "BodyStrong", 19).Also(t => t.FontWeight = FontWeights.Bold);
            var line = H(big);
            if (sub.Length > 0) line.Children.Add(T(" · " + sub, "Secondary", 12).VCenter().M(2, 3, 0, 0));
            text = V(T(label, "Secondary", 12).Also(t => t.FontWeight = FontWeights.SemiBold), line.M(0, 2, 0, 0));
        }
        else
        {
            text = V(T(value, "BodyStrong", 21).Also(t => t.FontWeight = FontWeights.ExtraBold),
                T(sub.Length > 0 ? $"{label} · {sub}" : label, "Secondary", 12.5).M(0, 3, 0, 0));
        }
        text.VerticalAlignment = VerticalAlignment.Center;
        var card = new Border { Style = S("Card"), Margin = new Thickness(0), Padding = Dark ? new Thickness(20, 16, 20, 16) : new Thickness(20, 18, 20, 18), Child = Row(icon, text, null, 16) };
        if (!Dark) card.SetResourceReference(Border.CornerRadiusProperty, "Sw.BigRadius");
        return card;
    }

    /// <summary>같은 너비 칸 여러 개(요약 카드 줄). 좁으면 두 줄로.</summary>
    protected static Grid Columns(IReadOnlyList<FrameworkElement> cells, double gap = 14, int? perRow = null)
    {
        int n = perRow ?? cells.Count;
        var g = new Grid();
        for (int c = 0; c < n; c++)
        {
            if (c > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
        }
        int rows = (cells.Count + n - 1) / n;
        for (int r = 0; r < rows; r++)
        {
            if (r > 0) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gap) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].Margin = new Thickness(0);
            Grid.SetColumn(cells[i], (i % n) * 2);
            Grid.SetRow(cells[i], (i / n) * 2);
            g.Children.Add(cells[i]);
        }
        return g;
    }

    /// <summary>목록 상자(카드, 안쪽 여백 없음)</summary>
    protected static Border ListBox(UIElement child)
    {
        var b = new Border { Style = S("Card"), Padding = new Thickness(0), Margin = new Thickness(0), Child = child };
        return b;
    }

    /// <summary>목록 줄 사이 구분선을 넣어 쌓는다</summary>
    protected static StackPanel Lines(IEnumerable<FrameworkElement> rows)
    {
        var p = new StackPanel();
        foreach (var r in rows)
        {
            if (p.Children.Count > 0) p.Children.Add(Divider().M(16, 0, 16, 0));
            p.Children.Add(r);
        }
        return p;
    }

    protected static TextBlock Section(string text, string? right = null)
    {
        var t = T(text, "SectionHeader");
        if (right is not null) t.Inlines.Add(new System.Windows.Documents.Run("  " + right) { FontSize = 12, FontWeight = FontWeights.Normal }.Also(r => r.SetResourceReference(TextBlock.ForegroundProperty, "Sw.Muted")));
        return t;
    }

    /// <summary>머리글자 사각형(초안의 앱 아이콘 자리). 색은 이름으로 정한다.</summary>
    protected static Border Avatar(string name, string initial, double size = 34)
    {
        string[] palette = ["#4C6EF5", "#7950F2", "#E64980", "#1C7ED6", "#E8590C", "#2F9E44", "#1098AD", "#AE3EC9", "#F08C00", "#495057"];
        int h = 0;
        foreach (char c in name) h = (h * 31 + c) & 0x7FFFFFFF;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(Theme.IsDark ? 7 : 9), Background = Hex(palette[h % palette.Length]),
            Child = new TextBlock { Text = initial, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = size * 0.42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    /// <summary>아이콘 사각형(예약 작업 · 디스크 등)</summary>
    protected static Border GlyphBox(string glyph, string brush, double size = 34)
    {
        var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(Theme.IsDark ? 7 : 9), Child = Glyph(glyph, size * 0.46, brush) };
        b.SetResourceReference(Border.BackgroundProperty, "Sw.GlyphTile");
        return b;
    }

    /// <summary>
    /// 켬/끔 안내줄(바꾼 뒤 · 되돌린 뒤). 바꾼 기록이 있으면 '원래대로 되돌리기' 단추를 단다.
    /// </summary>
    protected static Border NoticeBar(ChangeNotice n, Func<string, Task> undo, Action dismiss, bool busy)
    {
        var actions = H();
        if (n.UndoId is { } id)
        {
            var b = Btn("원래대로 되돌리기", "", enabled: !busy).Named("안내줄 원래대로 되돌리기");
            b.Click += async (_, _) => await undo(id);
            actions.Children.Add(b);
        }
        var close = new Button { Style = S("GhostButton"), Content = Glyph("", 11, "Sw.Muted") }.Named("안내 닫기").M(6, 0, 0, 0);
        close.Click += (_, _) => dismiss();
        actions.Children.Add(close);
        return InfoBar(n.Title, n.Message, n.Kind, actions).M(0, 0, 0, 14);
    }

    /// <summary>켬/끔 스위치. 바꿀 수 없으면 막고 이유 꼬리표를 앞에 둔다. 바꾸려 하면(누르기 · 키보드 · 자동화 Toggle) 화면 값은 그대로 두고 뷰모델에 부탁한다.</summary>
    protected static FrameworkElement SwitchCell(ToggleEntry e, bool busy, Func<bool, Task> set)
    {
        var state = T(e.IsOn ? "켬" : "끔", "Secondary", 12.5).VCenter().M(0, 0, 10, 0);
        var sw = Switch(e.IsOn, enabled: e.CanToggle && !busy).Named($"{e.Name} {(e.IsOn ? "끄기" : "켜기")}");
        // Click이 아니라 상태 변경을 듣는다: 화면 읽기 프로그램의 Toggle은 Click 없이 IsChecked만 바꾼다
        async void Requested(object sender, RoutedEventArgs args)
        {
            if (sw.IsChecked == e.IsOn) return; // 아래에서 되돌려 놓을 때
            sw.IsChecked = e.IsOn; // 실제 값은 엔진이 바꾼 뒤 다시 스캔해서 그린다
            await set(!e.IsOn);
        }
        sw.Checked += Requested;
        sw.Unchecked += Requested;
        var cell = H(state, sw);
        if (e.LockTag is { } tag)
        {
            sw.ToolTip = e.LockNote;
            ToolTipService.SetShowOnDisabled(sw, true);
            cell.Children.Insert(0, Tag(tag, "neutral").Tip(e.LockNote).Also(t => ToolTipService.SetShowOnDisabled(t, true)).M(0, 0, 12, 0));
        }
        cell.VerticalAlignment = VerticalAlignment.Center;
        return cell;
    }
}
