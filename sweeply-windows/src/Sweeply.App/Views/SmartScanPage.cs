using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>스마트 스캔(초안 1-smart-scan): 위 요약 카드 + OneDrive 안내 + 분류 카드(SettingsExpander 모양).</summary>
public sealed class SmartScanPage : UserControl
{
    private readonly SmartScanViewModel _vm;
    private readonly ISystemLinks _links;
    private PageState _rendered = (PageState)(-1);
    private ScrollViewer? _scroll;

    // 요약 카드(고를 때마다 바뀌는 부분)
    private TextBlock _sumLabel = new(), _sumSize = new(), _sumCount = new(), _legendOn = new(), _legendOff = new(), _ctaHint = new();
    private ColumnDefinition _barOn = new(), _barOff = new();
    private Button _cta = new();

    public SmartScanPage(SmartScanViewModel vm, ISystemLinks links)
    {
        _vm = vm;
        _links = links;
        _vm.PropertyChanged += OnChanged;
        Render();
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

    private void Render()
    {
        _rendered = _vm.State;
        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 24) };
        var rescan = Btn("다시 스캔", "\uE72C");
        rescan.Click += async (_, _) => await _vm.ScanAsync();
        string sub = _vm.ScannedAt is { } at
            ? $"{at.LocalDateTime:HH:mm} 스캔 · {Common.Seconds(_vm.ScanDuration)} 걸렸어요 · 스캔은 아무것도 지우지 않아요"
            : "스캔은 아무것도 지우지 않아요";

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
                page.Children.Add(Header("스마트 스캔", sub));
                page.Children.Add(Common.Progress("정리하고 있어요…", $"고른 항목 {_vm.SelectedCount}개 · {Sizes.Format(_vm.SelectedBytes)}. 사용 중인 파일은 건너뛰어요.", _vm.CancelWork, "멈추기"));
                break;
            case PageState.Done:
                page.Children.Add(Header("스마트 스캔", "정리를 마쳤어요", rescan));
                page.Children.Add(Common.Done(_vm.Outcome!, trash: false));
                break;
            case PageState.Empty:
                page.Children.Add(Header("스마트 스캔", sub, rescan));
                page.Children.Add(Common.Empty("정리할 것이 없어요", "임시 파일 · 캐시가 거의 없어요. 며칠 뒤에 다시 스캔해 보세요."));
                page.Children.Add(OneDriveInfo().M(0, 8, 0, 0));
                break;
            case PageState.Failed:
                page.Children.Add(Header("스마트 스캔", "", rescan));
                page.Children.Add(Common.Failed(_vm.Error));
                break;
            default:
                page.Children.Add(Header("스마트 스캔", sub, rescan));
                page.Children.Add(Summary().M(0, 0, 0, 8));
                if (_vm.RecycleBinChanged)
                    page.Children.Add(InfoBar("휴지통이 바뀌었어요.", "스캔 뒤 큰 파일을 휴지통으로 옮겨서 휴지통 비우기는 고를 수 없어요. 비우려면 다시 스캔하세요.", "caution"));
                page.Children.Add(OneDriveInfo());
                page.Children.Add(T("분류", "SectionHeader"));
                foreach (var c in _vm.Categories.Where(c => c.TotalBytes > 0)) page.Children.Add(CategoryCard(c));
                if (_vm.Unreadable.Count > 0) page.Children.Add(UnreadableCard());
                break;
        }
        _scroll = Scroll(page);
        Content = _scroll;
        UpdateSummary();
    }

    private static Border OneDriveInfo() => InfoBar("OneDrive · 동기화 폴더는 보지 않았어요.",
        "거기서 지우면 클라우드에서도 지워져서, 이 버전은 OneDrive · Dropbox · Google Drive 폴더 안을 스캔하지도 정리하지도 않아요.", "info");

    private Border Summary()
    {
        _sumLabel = T("", "Secondary", 13);
        _sumSize = T("", "PageTitle", 40);
        _sumCount = T("", "Secondary", 13);
        _barOn = new ColumnDefinition();
        _barOff = new ColumnDefinition();
        _legendOn = T("", "Secondary");
        _legendOff = T("", "Secondary");
        _ctaHint = T("", "Secondary");
        _cta = Btn("정리하기…", "\uE74D", accent: true).Named("정리하기");
        _cta.Click += async (_, _) => await _vm.RequestCleanAsync();
        var big = V(_sumLabel, _sumSize, _sumCount);
        var bar = new Grid { Height = 8, Margin = new Thickness(0, 14, 0, 8) };
        bar.ColumnDefinitions.Add(_barOn);
        bar.ColumnDefinitions.Add(_barOff);
        var on = new Border { CornerRadius = new CornerRadius(4, 0, 0, 4) }.Bg("AccentFillColorDefaultBrush");
        var off = new Border { CornerRadius = new CornerRadius(0, 4, 4, 0), Margin = new Thickness(2, 0, 0, 0) }.Bg("ControlStrongStrokeColorDisabledBrush");
        Grid.SetColumn(off, 1);
        bar.Children.Add(on);
        bar.Children.Add(off);
        var legend = H(
            new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2) }.Bg("AccentFillColorDefaultBrush").M(0, 0, 6, 0).VCenter(),
            _legendOn.M(0, 0, 16, 0),
            new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2) }.Bg("ControlStrongStrokeColorDisabledBrush").M(0, 0, 6, 0).VCenter(),
            _legendOff);
        var mid = V(bar, legend).VCenter();
        _cta.Padding = new Thickness(20, 8, 20, 9);
        _cta.FontSize = 15;
        _cta.HorizontalAlignment = HorizontalAlignment.Right;
        _ctaHint.TextAlignment = TextAlignment.Right;
        _ctaHint.MaxWidth = 320;
        _ctaHint.TextWrapping = TextWrapping.Wrap;
        var ctaBox = V(_cta, _ctaHint.M(0, 8, 0, 0));
        var summary = new Grid();
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summary.Children.Add(big);
        Grid.SetColumn(mid, 1);
        summary.Children.Add(mid);
        Grid.SetColumn(ctaBox, 2);
        ctaBox.Margin = new Thickness(28, 0, 0, 0);
        ctaBox.VerticalAlignment = VerticalAlignment.Center;
        summary.Children.Add(ctaBox);
        return Card(summary, new Thickness(24, 18, 24, 18));
    }

    private void UpdateSummary()
    {
        if (_vm.State != PageState.Results) return;
        bool caution = _vm.HasCautionSelected;
        _sumLabel.Text = caution ? "고른 항목을 비울 수 있어요" : "지금 비울 수 있어요";
        _sumSize.Text = Sizes.Format(_vm.SelectedBytes);
        _sumCount.Text = _vm.SelectedCount == 0 ? "고른 항목이 없어요" : caution ? $"고른 항목 {_vm.SelectedCount}개 · 주의 포함" : $"안전한 항목 {_vm.SelectedCount}개";
        _sumCount.Fg(caution ? "SystemFillColorCautionBrush" : "AccentTextFillColorPrimaryBrush");
        _barOn.Width = new GridLength(Math.Max(0.0001, _vm.SelectedBytes), GridUnitType.Star);
        _barOff.Width = new GridLength(Math.Max(0.0001, _vm.UnselectedBytes), GridUnitType.Star);
        _legendOn.Text = $"고른 것 {Sizes.Format(_vm.SelectedBytes)}";
        _legendOff.Text = $"고르지 않은 것 {Sizes.Format(_vm.UnselectedBytes)}";
        _ctaHint.Text = caution ? "주의 항목이 들어 있어요 · 지우기 전에 한 번 더 보여 드려요" : "지워도 저절로 다시 만들어지는 것만 골랐어요";
        _cta.IsEnabled = _vm.CanClean;
    }

    private UIElement CategoryCard(JunkCategoryViewModel c)
    {
        var title = H(T(c.Title, "BodyStrong"));
        if (c.HasCaution) title.Children.Add(Tag("주의"));
        if (c.IsInfoOnly) title.Children.Add(Tag("안내만", "neutral"));
        var subtitle = T("", "Secondary").M(0, 2, 0, 0).Bind(TextBlock.TextProperty, c, nameof(JunkCategoryViewModel.SelectionText)).Tip(c.Subtitle);
        var text = V(title, subtitle);

        var right = H();
        if (c.Category == JunkCategory.systemItems)
        {
            var open = Btn("설정 열기", "\uE8A7");
            open.Click += (_, _) => _links.OpenStorageSettings();
            right.Children.Add(open.M(0, 0, 20, 0).VCenter());
        }
        var size = T(c.TotalText + (c.Category == JunkCategory.systemItems ? "+" : ""), "SizeText");
        size.MinWidth = 72;
        if (c.IsInfoOnly) size.Fg("TextFillColorSecondaryBrush");
        right.Children.Add(size);
        if (c.IsInfoOnly) right.Children.Add(new Border { Width = 92 });
        else
        {
            var sw = Switch(c.IsOn, c.CanToggle).M(20, 0, 0, 0).Named($"{c.Title} 켜기")
                .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, c, nameof(JunkCategoryViewModel.IsOn), System.Windows.Data.BindingMode.TwoWay);
            right.Children.Add(sw);
        }
        var chevron = new Button
        {
            Content = Glyph("\uE70D", 12, "TextFillColorSecondaryBrush"),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(8, 0, -8, 0),
        }.Named($"{c.Title} 펼치기");
        chevron.Click += (_, _) => c.IsExpanded = !c.IsExpanded;
        right.Children.Add(chevron);

        var head = Row(Glyph(Glyphs.For(c.Category), 20).M(4, 0, 0, 0), text, right);
        head.Background = System.Windows.Media.Brushes.Transparent;
        head.Cursor = Cursors.Hand;
        head.MouseLeftButtonUp += (_, e) =>
        {
            if (!e.Handled) c.IsExpanded = !c.IsExpanded;
        };

        var items = new StackPanel();
        items.Children.Add(Divider().M(-16, 12, -16, 4));
        foreach (var i in c.Items) items.Children.Add(ItemRow(i));
        items.Bind(VisibilityProperty, c, nameof(JunkCategoryViewModel.IsExpanded), converter: Visible);
        void Chevron() => ((TextBlock)chevron.Content).Text = c.IsExpanded ? "\uE70E" : "\uE70D";
        Chevron();
        c.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(JunkCategoryViewModel.IsExpanded) or "") Chevron();
        };
        return Card(V(head, items));
    }

    private static Grid ItemRow(JunkItemViewModel i)
    {
        var name = H(T(i.Name, "Body"));
        if (i.IsCaution) name.Children.Add(Tag("주의"));
        if (i.IsInfoOnly) name.Children.Add(Tag("안내만", "neutral"));
        var check = Check(i.IsSelected, i.CanSelect).Named(i.Name)
            .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, i, nameof(JunkItemViewModel.IsSelected), System.Windows.Data.BindingMode.TwoWay);
        var size = T(i.SizeText, "SizeText", 13);
        size.Fg(i.IsInfoOnly ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        var line = Row(check.M(40, 0, 0, 0), V(name, T(i.Detail, "Secondary").M(0, 1, 0, 0).Tip(i.Detail)).VCenter(), size, 12);
        ((FrameworkElement)line.Children[^1]).Margin = new Thickness(12, 0, 124, 0);
        line.Margin = new Thickness(0, 6, 0, 6);
        return line;
    }

    private UIElement UnreadableCard()
    {
        var list = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(40, 8, 0, 0) };
        foreach (var p in _vm.Unreadable) list.Children.Add(T(p, "Secondary", 13).M(0, 2, 0, 2).Tip(p));
        var toggle = Btn("목록 보기");
        toggle.Click += (_, _) =>
        {
            list.Visibility = list.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            toggle.Content = list.Visibility == Visibility.Visible ? "목록 닫기" : "목록 보기";
        };
        var head = Row(Glyph("\uE72E", 20, "TextFillColorSecondaryBrush").M(4, 0, 0, 0),
            V(T($"관리자 권한이 필요한 곳 {_vm.Unreadable.Count}곳은 건너뛰었어요", "BodyStrong"),
                T("Sweeply는 관리자 권한 없이 돌아요. 이 폴더들은 읽지도 지우지도 않아요.", "Secondary").M(0, 2, 0, 0)),
            toggle);
        return Card(V(head, list));
    }
}
