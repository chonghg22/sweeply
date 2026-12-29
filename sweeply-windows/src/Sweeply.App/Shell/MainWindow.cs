using System.ComponentModel;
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
/// 앱 창: 왼쪽 탐색(<see cref="Sidebar"/>, <see cref="Pages.All"/>에서 만든다) + 본문 + 확인 창 층.
/// 테마가 바뀌면(<see cref="Theme.Changed"/>) 사이드바와 페이지를 그 테마의 레이아웃으로 다시 만든다. 상태는 뷰모델에 있어 그대로다.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly ContentControl _side = new();
    private readonly ColumnDefinition _sideColumn = new();
    private readonly ContentControl _body = new();
    private readonly Grid _dialogLayer = new() { Visibility = Visibility.Collapsed };
    private readonly ContentControl _dialogHost = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _main = new();
    private readonly Dictionary<string, FrameworkElement> _pages = [];
    private Sidebar? _sidebar;
    private bool _builtDark;
    private Action<bool>? _closeDialog;
    internal DateTime DialogOpenedAt { get; private set; }

    /// <summary>확인 창이 뜬 뒤 이 시간 안의 Enter · Space는 무시한다(창을 연 키가 그대로 확인 창의 단추를 누르지 않게)</summary>
    internal static readonly TimeSpan EnterGrace = Sweeply.Ui.Uninstall.DialogKeys.Grace;

    public AppServices Services { get; }
    public string CurrentPage { get; private set; } = "";

    /// <summary>지금 그린 레이아웃이 다크(B)인가(시험용)</summary>
    internal bool IsDarkLayout => _builtDark;
    internal Sidebar? CurrentSidebar => _sidebar;

    public MainWindow(Func<IConfirmService, AppServices> createServices, string startPage = "home")
    {
        Title = "Sweeply";
        Icon = Brand.LoadIcon();
        // 초안 크기 1280×860. 화면이 작으면 작업 영역에 맞춘다
        Width = Math.Min(1280, SystemParameters.WorkArea.Width - 40);
        Height = Math.Min(860, SystemParameters.WorkArea.Height - 40);
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // 글꼴: Segoe UI Variable Text → Segoe UI → Malgun Gothic(한글)
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        this.Bg("Sw.Bg");
        Services = createServices(new DialogConfirmService(this));
        Services.Navigate = Navigate;

        _main.ColumnDefinitions.Add(_sideColumn);
        _main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _main.Children.Add(_side);
        var bodyLayer = new Border { Child = _body }.Bg("Sw.Bg");
        Grid.SetColumn(bodyLayer, 1);
        _main.Children.Add(bodyLayer);

        var root = new Grid();
        root.Children.Add(_main);
        _dialogLayer.SetResourceReference(Panel.BackgroundProperty, "Sw.Smoke");
        _dialogLayer.Children.Add(_dialogHost);
        root.Children.Add(_dialogLayer);
        Content = root;

        // 저장된 테마(명령줄 --theme이 있으면 그것)를 적용하고, 설정에서 바꾸면 바로 따른다
        Theme.ApplySaved(Services.Settings.Theme);
        Services.Settings.PropertyChanged += OnSettingsChanged;
        Theme.Changed += OnThemeChanged;
        Services.SmartScan.PropertyChanged += OnVmChanged;
        Services.LargeFiles.PropertyChanged += OnVmChanged;
        Closed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            Services.Settings.PropertyChanged -= OnSettingsChanged;
            Services.SmartScan.PropertyChanged -= OnVmChanged;
            Services.LargeFiles.PropertyChanged -= OnVmChanged;
        };

        PreviewKeyDown += OnPreviewKeyDown;
        BuildChrome();
        Navigate(Pages.Exists(startPage) ? startPage : "home");
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.Theme)) Theme.SetChoice(Services.Settings.Theme);
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnThemeChanged);
            return;
        }
        if (_builtDark == Theme.IsDark && _sidebar is not null) return;
        // 레이아웃이 다른 테마로: 사이드바와 페이지를 새로 만든다(뷰모델 · 진행 중인 작업은 그대로)
        foreach (var page in _pages.Values) (page as IDetachable)?.Detach();
        _pages.Clear();
        string current = CurrentPage.Length > 0 ? CurrentPage : "home";
        CurrentPage = "";
        BuildChrome();
        Navigate(current);
    }

    private void BuildChrome()
    {
        _builtDark = Theme.IsDark;
        _sidebar = new Sidebar(Services, Navigate, rail: _builtDark);
        _sideColumn.Width = new GridLength(_sidebar.Width);
        _side.Content = _sidebar.Root;
    }

    /// <summary>페이지로 간다(처음이면 만든다).</summary>
    public void Navigate(string key)
    {
        if (!Pages.Exists(key)) key = "home";
        var page = Pages.Get(key);
        if (!_pages.TryGetValue(key, out var view))
        {
            view = page.Create(Services);
            _pages[key] = view;
        }
        bool changed = CurrentPage != key;
        CurrentPage = key;
        if (changed || _body.Content != view) _body.Content = view;
        _sidebar?.Select(key);
        if (changed) page.OnShown?.Invoke(Services);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 정리 · 이동이 끝나면 디스크 여유 공간을 다시 읽는다
        if (e.PropertyName is "" or nameof(SmartScanViewModel.State)) Dispatcher.BeginInvoke(() => _sidebar?.RefreshDisk());
    }

    // ---- 확인 창 층 ----

    /// <summary>
    /// 창 안에 확인 창을 띄우고 결과를 기다린다. <paramref name="build"/>는 닫기 함수를 받아 창 내용을 만든다.
    /// Esc는 취소, Enter는 창의 기본 단추(IsDefault = 취소)다.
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
    /// 기본 단추는 '취소'다. 본문의 '정리하기…'를 누른 Enter를 길게 누르고 있어도 창이 저절로 승인되거나 닫히지 않는다.
    /// </summary>
    internal bool ShouldSwallowKey(Key key, bool isRepeat, DateTime utcNow) =>
        _closeDialog is not null && Sweeply.Ui.Uninstall.DialogKeys.ShouldSwallow(key, isRepeat, utcNow - DialogOpenedAt);

    private sealed class DialogConfirmService(MainWindow window) : IConfirmService
    {
        public Task<bool> ConfirmCleanAsync(CleanPlan plan) => window.ShowDialogAsync(close => new CleanConfirmDialog(plan, close));
        public Task<bool> ConfirmTrashAsync(TrashPlan plan) => window.ShowDialogAsync(close => new TrashConfirmDialog(plan, close));
    }
}
