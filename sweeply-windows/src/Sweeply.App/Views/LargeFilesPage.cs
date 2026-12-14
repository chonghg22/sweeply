using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Sweeply.App.ViewModels;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>큰 파일 찾기(초안 3-large-files): 도구 줄 + 건너뛴 곳 + 표(탐색기 '자세히' 모양) + 아래 명령 줄.</summary>
public sealed class LargeFilesPage : UserControl, IDetachable
{
    private readonly LargeFilesViewModel _vm;
    private PageState _rendered = (PageState)(-1);
    private StackPanel? _rows;
    private TextBlock? _selection;
    private Button? _move;
    private Button? _videoChip;

    public LargeFilesPage(LargeFilesViewModel vm)
    {
        _vm = vm;
        _vm.PropertyChanged += OnChanged;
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
        if (e.PropertyName is "" or nameof(LargeFilesViewModel.VideoOnly) || (e.PropertyName == nameof(LargeFilesViewModel.State) && _vm.State != _rendered)) Render();
        else if (e.PropertyName == nameof(LargeFilesViewModel.Files)) FillRows();
        UpdateSelection();
    }

    private void Render()
    {
        _rendered = _vm.State;
        _rows = null;
        _videoChip = null;
        var rescan = Btn("다시 스캔", "\uE72C");
        rescan.Click += async (_, _) => await _vm.ScanAsync();
        string scope = $"{_vm.ProfilePath} 안 · AppData · 숨김 폴더 · OneDrive · 동기화 폴더 · 다른 드라이브는 보지 않아요";
        string sub = _vm.Result is { } r ? $"{scope} · {r.ScannedAt.LocalDateTime:HH:mm} 스캔" : scope;

        if (_vm.State is PageState.Results or PageState.Empty)
        {
            Content = ResultsView(Header("큰 파일 찾기", sub, rescan));
            FillRows();
            UpdateSelection();
            return;
        }

        var page = new StackPanel().PageMargin();
        switch (_vm.State)
        {
            case PageState.Scanning:
                page.Children.Add(Header("큰 파일 찾기", scope));
                page.Children.Add(Common.Progress("큰 파일을 찾고 있어요…", "사용자 폴더 안의 100 MB가 넘는 파일을 찾아요. 파일을 열거나 지우지 않아요.", _vm.CancelScan));
                break;
            case PageState.Working:
                page.Children.Add(Header("큰 파일 찾기", sub));
                page.Children.Add(Common.Progress("휴지통으로 옮기고 있어요…", $"파일 {_vm.SelectedCount}개 · {Sizes.Format(_vm.SelectedBytes)}", null));
                break;
            case PageState.Done:
                page.Children.Add(Header("큰 파일 찾기", "휴지통으로 옮겼어요", rescan));
                page.Children.Add(Common.Done(_vm.Outcome!, trash: true));
                break;
            case PageState.Failed:
                page.Children.Add(Header("큰 파일 찾기", scope, rescan));
                page.Children.Add(Common.Failed(_vm.Error));
                break;
            default:
                var start = Btn("스캔 시작", "\uE721", accent: true);
                start.Click += async (_, _) => await _vm.ScanAsync();
                page.Children.Add(Header("큰 파일 찾기", scope, start));
                break;
        }
        Content = Scroll(page);
    }

    private DockPanel ResultsView(Grid header)
    {
        var page = new DockPanel().PageMargin();
        DockPanel.SetDock(header, Dock.Top);
        page.Children.Add(header);

        var size = new ComboBox { Width = 150, ItemsSource = LargeFilesViewModel.Thresholds.Select(t => t.Label).ToList() }.Named("기준 크기")
            .Bind(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, _vm, nameof(LargeFilesViewModel.ThresholdIndex), System.Windows.Data.BindingMode.TwoWay);
        var sort = new ComboBox { Width = 150, ItemsSource = LargeFilesViewModel.Sorts.Select(t => t.Label).ToList() }.Named("정렬")
            .Bind(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, _vm, nameof(LargeFilesViewModel.SortIndex), System.Windows.Data.BindingMode.TwoWay);
        // 동영상 필터: 확장자로만 고른다(파일을 열지 않는다). 켜면 동영상이 아닌 파일은 목록과 고른 것에서 빠진다
        var allKinds = Chip($"모든 파일", !_vm.VideoOnly, () => _vm.VideoOnly = false).Named("모든 파일");
        var videos = _videoChip = Chip($"동영상만 {_vm.VideoCount}", _vm.VideoOnly, () => _vm.VideoOnly = true, "").Named("동영상만");
        var tools = H(T("기준 크기", "Body").VCenter().M(0, 0, 8, 0), size, T("정렬", "Body").VCenter().M(20, 0, 8, 0), sort,
            T("종류", "Body").VCenter().M(20, 0, 8, 0), allKinds, videos.M(6, 0, 0, 0));
        tools.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(tools, Dock.Top);
        page.Children.Add(tools);

        var info = InfoBar("건너뛴 곳:", _vm.SkippedSummary, "info");
        info.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(info, Dock.Top);
        page.Children.Add(info);

        _selection = T("", "BodyStrong").VCenter();
        var clear = Btn("모두 해제").M(16, 0, 0, 0);
        clear.Click += (_, _) => _vm.ClearSelection();
        _move = Btn("휴지통으로 이동…", "\uE74D", accent: true).Named("휴지통으로 이동");
        _move.Click += async (_, _) => await _vm.RequestTrashAsync();
        var bottom = Row(null, H(_selection, clear),
            H(T("휴지통에서 되돌릴 수 있어요 · 공간은 휴지통을 비워야 생겨요", "Secondary").VCenter().M(0, 0, 16, 0), _move), 0);
        var bottomBar = Card(bottom, new Thickness(16, 10, 12, 10));
        bottomBar.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        page.Children.Add(bottomBar);

        var table = new DockPanel();
        var head = Columns(new Border { Width = 20 }, T("이름", "Secondary"), T("위치", "Secondary"), T("수정한 날짜", "Secondary"), T("크기", "Secondary"), header: true);
        var headBox = V(head, Divider());
        DockPanel.SetDock(headBox, Dock.Top);
        table.Children.Add(headBox);
        _rows = new StackPanel();
        table.Children.Add(Scroll(_rows));
        page.Children.Add(Common.TableBox(table));
        return page;
    }

    private void FillRows()
    {
        if (_rows is null) return;
        if (_videoChip is not null) ChipLabel(_videoChip, $"동영상만 {_vm.VideoCount}");
        _rows.Children.Clear();
        if (_vm.Files.Count == 0)
        {
            _rows.Children.Add(T(_vm.VideoOnly
                    ? $"{LargeFilesViewModel.Thresholds[_vm.ThresholdIndex].Label}인 동영상 파일이 없어요. 기준 크기를 낮추거나 '모든 파일'을 눌러 보세요."
                    : $"{LargeFilesViewModel.Thresholds[_vm.ThresholdIndex].Label}인 파일이 없어요. 기준 크기를 낮춰 보세요.", "Body")
                .Fg("TextFillColorSecondaryBrush").M(20, 16, 20, 16));
            return;
        }
        foreach (var f in _vm.Files)
        {
            var name = H(Glyph(Glyphs.ForFile(f.Name), 16, "TextFillColorSecondaryBrush").M(0, 0, 10, 0), T(f.Name, "Body").VCenter());
            var label = (TextBlock)name.Children[1];
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Tip(f.File.Id);
            var check = Check(f.IsSelected).Named(f.Name)
                .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, f, nameof(LargeFileViewModel.IsSelected), System.Windows.Data.BindingMode.TwoWay);
            var row = Columns(check, name, T(f.Location, "Secondary", 13).VCenter().Tip(f.Location), T(f.ModifiedText, "Secondary", 13).VCenter(),
                T(f.SizeText, "SizeText", 13));
            void Highlight()
            {
                if (f.IsSelected) row.Bg("Sw.AccentSoft");
                else row.Background = System.Windows.Media.Brushes.Transparent;
            }
            Highlight();
            f.PropertyChanged += (_, _) => Highlight();
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (!e.Handled) f.IsSelected = !f.IsSelected;
            };
            _rows.Children.Add(row);
        }
    }

    private void UpdateSelection()
    {
        if (_selection is not null) _selection.Text = _vm.SelectedCount == 0 ? "고른 파일 없음" : $"{_vm.SelectedCount}개 고름 · {Sizes.Format(_vm.SelectedBytes)}";
        if (_move is not null) _move.IsEnabled = _vm.CanMove;
    }

    private static Grid Columns(UIElement check, UIElement name, UIElement where, UIElement date, UIElement size, bool header = false)
    {
        var g = new Grid { MinHeight = header ? 34 : 40 };
        foreach (var w in new[] { 52.0, -1, 170, 120, 110 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        var cells = new[] { check, name, where, date, size };
        for (int i = 0; i < cells.Length; i++)
        {
            var c = (FrameworkElement)cells[i];
            c.VerticalAlignment = VerticalAlignment.Center;
            if (i == 0) c.Margin = new Thickness(16, 0, 0, 0);
            if (i == 2) c.Margin = new Thickness(0, 0, 12, 0);
            if (i == 4)
            {
                c.Margin = new Thickness(0, 0, 20, 0);
                c.HorizontalAlignment = HorizontalAlignment.Right;
            }
            Grid.SetColumn(c, i);
            g.Children.Add(c);
        }
        return g;
    }
}
