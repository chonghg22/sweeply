using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.App.Views;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Shell;

/// <summary>
/// 앱 창: 왼쪽 탐색(<see cref="Pages.All"/>에서 만든다) + 본문 + 확인 창 층(ContentDialog 모양).
/// </summary>
public sealed class MainWindow : Window
{
    private readonly StackPanel _nav = new();
    private readonly StackPanel _footer = new();
    private readonly ContentControl _body = new();
    private readonly Grid _dialogLayer = new() { Visibility = Visibility.Collapsed };
    private readonly ContentControl _dialogHost = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _main = new();
    private readonly Dictionary<string, FrameworkElement> _pages = [];
    private readonly Dictionary<string, RadioButton> _navItems = [];
    private readonly DiskCard _disk = new();
    private Action<bool>? _closeDialog;
    internal DateTime DialogOpenedAt { get; private set; }

    /// <summary>확인 창이 뜬 뒤 이 시간 안의 Enter는 무시한다(창을 연 Enter가 그대로 '정리하기'를 누르지 않게)</summary>
    internal static readonly TimeSpan EnterGrace = TimeSpan.FromMilliseconds(400);

    public AppServices Services { get; }
    public string CurrentPage { get; private set; } = "";

    public MainWindow(Func<IConfirmService, AppServices> createServices, string startPage = "scan")
    {
        Title = "Sweeply";
        Width = 1180;
        Height = 1000;
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // 글꼴: Segoe UI Variable Text → Segoe UI → Malgun Gothic(한글)
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        Services = createServices(new DialogConfirmService(this));

        _main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });
        _main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var side = new DockPanel { Margin = new Thickness(8, 6, 8, 12) };
        var brand = H(
            new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Child = Glyph("\uE945", 15, "TextOnAccentFillColorPrimaryBrush") }.Bg("AccentFillColorDefaultBrush"),
            T("Sweeply", "BodyStrong", 15).M(10, 0, 0, 0).VCenter(),
            Tag("미리보기", "neutral"));
        brand.Margin = new Thickness(10, 6, 0, 18);
        DockPanel.SetDock(brand, Dock.Top);
        side.Children.Add(brand);
        var bottom = V(_disk.M(0, 0, 0, 8), _footer);
        DockPanel.SetDock(bottom, Dock.Bottom);
        side.Children.Add(bottom);
        side.Children.Add(_nav);
        _main.Children.Add(side);

        var bodyLayer = new Border
        {
            CornerRadius = new CornerRadius(8, 0, 0, 0),
            BorderThickness = new Thickness(1, 1, 0, 0),
            Child = _body,
        }.Bg("LayerFillColorDefaultBrush").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush"));
        Grid.SetColumn(bodyLayer, 1);
        _main.Children.Add(bodyLayer);

        var root = new Grid();
        root.Children.Add(_main);
        _dialogLayer.SetResourceReference(Panel.BackgroundProperty, "SmokeFillColorDefaultBrush");
        _dialogLayer.Children.Add(_dialogHost);
        root.Children.Add(_dialogLayer);
        Content = root;

        foreach (var page in Pages.All) AddNavItem(page);
        PreviewKeyDown += OnPreviewKeyDown;
        Navigate(startPage);
    }

    private void AddNavItem(PageInfo page)
    {
        var label = T(page.Title, "Body").VCenter().M(14, 0, 0, 0);
        label.TextWrapping = TextWrapping.NoWrap;
        var row = H(Glyph(page.Glyph, 16).Also(g => g.Width = 20), label);
        var dock = new DockPanel { LastChildFill = true };
        if (page.Badge?.Invoke(Services) is { } badgeSource)
        {
            var badge = T("", "Secondary").VCenter().M(0, 0, 4, 0).Fg("AccentTextFillColorPrimaryBrush")
                .Bind(TextBlock.TextProperty, badgeSource, nameof(INavBadge.Badge));
            badge.FontWeight = FontWeights.SemiBold;
            DockPanel.SetDock(badge, Dock.Right);
            dock.Children.Add(badge);
        }
        dock.Children.Add(row);
        var item = new RadioButton { Style = S("NavItem"), Content = dock, HorizontalContentAlignment = HorizontalAlignment.Stretch }
            .Named(page.Title);
        item.Checked += (_, _) => Navigate(page.Key);
        _navItems[page.Key] = item;
        (page.Placement == NavPlacement.Footer ? _footer : _nav).Children.Add(item);
    }

    /// <summary>페이지로 간다(처음이면 만든다).</summary>
    public void Navigate(string key)
    {
        var page = Pages.Get(key);
        if (!_pages.TryGetValue(key, out var view))
        {
            view = page.Create(Services);
            _pages[key] = view;
            if (view.DataContext is null && TryVm(key) is INotifyPropertyChanged vm)
                vm.PropertyChanged += OnVmChanged;
        }
        CurrentPage = key;
        _body.Content = view;
        if (_navItems.TryGetValue(key, out var nav) && nav.IsChecked != true) nav.IsChecked = true;
        page.OnShown?.Invoke(Services);
    }

    private object? TryVm(string key) => key switch
    {
        "scan" => Services.SmartScan,
        "large" => Services.LargeFiles,
        _ => null,
    };

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 정리 · 이동이 끝나면 디스크 여유 공간을 다시 읽는다
        if (e.PropertyName is "" or nameof(SmartScanViewModel.State)) _disk.Refresh();
    }

    // ---- 확인 창 층 ----

    /// <summary>
    /// 창 안에 확인 창을 띄우고 결과를 기다린다. <paramref name="build"/>는 닫기 함수를 받아 창 내용을 만든다.
    /// Esc는 취소, Enter는 창의 기본 단추(IsDefault)다.
    /// </summary>
    public Task<bool> ShowDialogAsync(Func<Action<bool>, FrameworkElement> build)
    {
        _closeDialog?.Invoke(false);
        var tcs = new TaskCompletionSource<bool>();
        void Close(bool result)
        {
            if (_closeDialog is null) return;
            _closeDialog = null;
            _dialogHost.Content = null;
            _dialogLayer.Visibility = Visibility.Collapsed;
            _main.IsEnabled = true;
            tcs.TrySetResult(result);
        }
        _closeDialog = Close;
        DialogOpenedAt = DateTime.UtcNow;
        var dialog = build(Close);
        _dialogHost.Content = dialog;
        _main.IsEnabled = false;
        _dialogLayer.Visibility = Visibility.Visible;
        dialog.Loaded += (_, _) => FocusDefault(dialog);
        return tcs.Task;
    }

    public bool IsDialogOpen => _closeDialog is not null;

    /// <summary>열린 확인 창을 취소로 닫는다(스크린샷 도구 · 시험용).</summary>
    public void CancelDialog() => _closeDialog?.Invoke(false);

    private static void FocusDefault(DependencyObject root)
    {
        if (FindDefault(root) is Button b) Keyboard.Focus(b);
    }

    private static Button? FindDefault(DependencyObject d)
    {
        if (d is Button { IsDefault: true } b) return b;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindDefault(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _closeDialog is not null)
        {
            _closeDialog(false);
            e.Handled = true;
            return;
        }
        if (ShouldSwallowKey(e.Key, e.IsRepeat, DateTime.UtcNow)) e.Handled = true;
    }

    /// <summary>
    /// 확인 창이 열려 있을 때 Enter · Space 자동 반복과 창이 뜬 직후의 Enter · Space를 먹는다.
    /// 기본 단추('정리하기')는 그대로 두되, 본문의 '정리하기…'를 누른 Enter를 길게 누르고 있어도 바로 승인되지 않게 한다.
    /// </summary>
    internal bool ShouldSwallowKey(Key key, bool isRepeat, DateTime utcNow) =>
        _closeDialog is not null && key is (Key.Enter or Key.Space) && (isRepeat || utcNow - DialogOpenedAt < EnterGrace);

    private sealed class DialogConfirmService(MainWindow window) : IConfirmService
    {
        public Task<bool> ConfirmCleanAsync(CleanPlan plan) => window.ShowDialogAsync(close => new CleanConfirmDialog(plan, close));
        public Task<bool> ConfirmTrashAsync(TrashPlan plan) => window.ShowDialogAsync(close => new TrashConfirmDialog(plan, close));
    }
}

/// <summary>왼쪽 아래 시스템 드라이브 카드(여유 공간)</summary>
internal sealed class DiskCard : Border
{
    private readonly TextBlock _name = T("", "Secondary");
    private readonly TextBlock _free = T("", "Subtitle").M(0, 2, 0, 8);
    private readonly ProgressBar _bar = new() { Height = 4, Maximum = 100 };
    private readonly TextBlock _detail = T("", "Secondary").M(0, 8, 0, 0);

    public DiskCard()
    {
        Style = S("Card");
        Padding = new Thickness(14, 12, 14, 12);
        Child = V(_name, _free, _bar, _detail);
        Refresh();
    }

    public void Refresh()
    {
        try
        {
            string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
            var d = new DriveInfo(root);
            string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "로컬 디스크" : d.VolumeLabel;
            _name.Text = $"{label} ({root.TrimEnd('\\')})";
            _free.Text = $"{Sizes.Format(d.AvailableFreeSpace)} 여유";
            double used = d.TotalSize == 0 ? 0 : 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize;
            _bar.Value = used;
            _detail.Text = $"전체 {Sizes.Format(d.TotalSize)} · {used:0}% 사용";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Visibility = Visibility.Collapsed;
        }
    }
}
