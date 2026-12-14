using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.App.Views;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Shell;

/// <summary>
/// 왼쪽 탐색. 라이트 = 초안 A(글자 있는 넓은 사이드바: 정리 · 관리 · 점검 · 연결 묶음 + 아래 디스크 카드),
/// 다크 = 초안 B(아이콘 레일). 둘 다 <see cref="Pages.All"/>에서 만들고, 항목은 <c>nav</c> 묶음의 RadioButton이다.
/// </summary>
internal sealed class Sidebar
{
    public const double WideWidth = 236, RailWidth = 84;

    private readonly AppServices _services;
    private readonly Action<string> _navigate;
    private readonly Dictionary<string, RadioButton> _items = [];
    private DiskCard? _disk;

    public FrameworkElement Root { get; }
    public double Width { get; }
    public IReadOnlyDictionary<string, RadioButton> Items => _items;

    public Sidebar(AppServices services, Action<string> navigate, bool rail)
    {
        _services = services;
        _navigate = navigate;
        Width = rail ? RailWidth : WideWidth;
        Root = rail ? BuildRail() : BuildWide();
    }

    /// <summary>고른 항목 표시(창이 페이지를 바꿀 때)</summary>
    public void Select(string key)
    {
        if (_items.TryGetValue(key, out var item) && item.IsChecked != true) item.IsChecked = true;
    }

    public void RefreshDisk() => _disk?.Refresh();

    // ---------- A: 넓은 사이드바 ----------

    private FrameworkElement BuildWide()
    {
        var dock = new DockPanel { Margin = new Thickness(14, 14, 14, 14), LastChildFill = true };
        var logo = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(11),
            Child = Brand.Mark(26, "Sw.OnAccent"),
        }.Bg("Sw.Accent");
        var chip = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = T("미리보기", "Secondary", 11).Fg("Sw.ChipText"),
        }.Bg("Sw.ChipBg");
        var brand = H(logo, T("Sweeply", "BodyStrong", 18).Also(t => t.FontWeight = FontWeights.Bold).M(10, 0, 0, 0).VCenter(), chip);
        brand.Margin = new Thickness(6, 4, 6, 14);
        DockPanel.SetDock(brand, Dock.Top);
        dock.Children.Add(brand);

        _disk = new DiskCard(_services.Disk);
        // 디스크 카드를 누르면 저장 공간 분석으로
        var diskButton = new Button { Style = S("PlainButton"), Content = _disk, ToolTip = "무엇이 공간을 차지하는지 보기" }.Named("디스크 카드 · 저장 공간 분석");
        diskButton.Click += (_, _) => _navigate("storage");
        var settings = WideItem(Pages.Get("settings"), chipColors: true);
        settings.Margin = new Thickness(0, 8, 0, 0);
        var bottom = V(diskButton, settings);
        bottom.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        var list = new StackPanel();
        list.Children.Add(WideItem(Pages.Get("home")));
        foreach (var group in Pages.Groups)
        {
            list.Children.Add(T(group, "Secondary", 12).Fg("Sw.NavGroup").Also(t => t.FontWeight = FontWeights.SemiBold).M(8, 12, 8, 4));
            foreach (var p in Pages.All.Where(p => p.Group == group)) list.Children.Add(WideItem(p));
        }
        dock.Children.Add(new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        // 창이 낮으면 디스크 카드를 접어 탐색 항목이 먼저 보이게 한다
        dock.SizeChanged += (_, e) => diskButton.Visibility = e.NewSize.Height < 700 ? Visibility.Collapsed : Visibility.Visible;

        return new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = dock }
            .Bg("Sw.SideBg").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "Sw.SideBorder"));
    }

    private RadioButton WideItem(PageInfo page, bool chipColors = false)
    {
        var square = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(8),
            Child = chipColors ? Glyph(page.Glyph, 13, "Sw.ChipText") : new TextBlock
            {
                Text = page.Glyph, Style = S("Glyph"), FontSize = 13, Foreground = Hex(page.Color),
            },
        };
        if (chipColors) square.Bg("Sw.ChipBg");
        else square.Background = Hex(page.Color, 0x1F / 255.0);
        var label = T(page.Title, "Body").VCenter().M(10, 0, 0, 0);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var grid = new Grid { Height = 36, Margin = new Thickness(8, 0, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        square.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(square);
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (page.Badge?.Invoke(_services) is { } badgeSource)
        {
            var badge = T("", "Secondary", 12).VCenter().Fg("Sw.NavActiveText")
                .Bind(TextBlock.TextProperty, badgeSource, nameof(INavBadge.Badge));
            badge.FontWeight = FontWeights.Bold;
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);
        }
        var item = MakeItem(page, grid);
        void Paint()
        {
            bool on = item.IsChecked == true;
            label.Fg(on ? "Sw.NavActiveText" : "Sw.NavText");
            label.FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
        }
        Paint();
        item.Checked += (_, _) => Paint();
        item.Unchecked += (_, _) => Paint();
        return item;
    }

    // ---------- B: 아이콘 레일 ----------

    private FrameworkElement BuildRail()
    {
        var dock = new DockPanel { Margin = new Thickness(0, 12, 0, 12) };
        var logo = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 0, 12),
            Child = Brand.Mark(28, "Sw.OnAccent"),
        }.Bg("Sw.Accent");
        DockPanel.SetDock(logo, Dock.Top);
        dock.Children.Add(logo);
        var settings = RailItem(Pages.Get("settings"));
        settings.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(settings, Dock.Bottom);
        dock.Children.Add(settings);
        var list = new StackPanel();
        foreach (var p in Pages.All.Where(p => p.Placement == NavPlacement.Top)) list.Children.Add(RailItem(p));
        dock.Children.Add(new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        return new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = dock }
            .Bg("Sw.SideBg").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "Sw.SideBorder"));
    }

    private RadioButton RailItem(PageInfo page)
    {
        var glyph = Glyph(page.Glyph, 18, "Sw.NavText");
        var label = T(page.Rail, "Secondary", 11).M(0, 5, 0, 0);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = V(glyph, label);
        stack.VerticalAlignment = VerticalAlignment.Center;
        var pill = new Border
        {
            Width = 3, Height = 26, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-8, 0, 0, 0), Visibility = Visibility.Collapsed,
        }.Bg("Sw.Accent");
        var grid = new Grid { Width = 68, Height = 54 };
        grid.Children.Add(pill);
        grid.Children.Add(stack);
        var item = MakeItem(page, grid);
        item.HorizontalAlignment = HorizontalAlignment.Center;
        item.ToolTip = page.Title;
        void Paint()
        {
            bool on = item.IsChecked == true;
            glyph.Fg(on ? "Sw.NavActiveText" : "Sw.NavText");
            label.Fg(on ? "Sw.NavActiveText" : "Sw.NavText");
            pill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        Paint();
        item.Checked += (_, _) => Paint();
        item.Unchecked += (_, _) => Paint();
        return item;
    }

    private RadioButton MakeItem(PageInfo page, FrameworkElement content)
    {
        var item = new RadioButton { Style = S("NavItem"), Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch }
            .Named(page.Title);
        item.Checked += (_, _) => _navigate(page.Key);
        _items[page.Key] = item;
        return item;
    }
}

/// <summary>초안 A 사이드바 아래 시스템 드라이브 카드(여유 공간)</summary>
internal sealed class DiskCard : Border
{
    private readonly IDiskInfo _disk;
    private readonly TextBlock _name = T("", "Secondary", 12);
    private readonly TextBlock _free = T("", "BodyStrong", 19).M(0, 2, 0, 8);
    private readonly ContentControl _bar = new();
    private readonly TextBlock _detail = T("", "Secondary", 12).M(0, 7, 0, 0);

    public DiskCard(IDiskInfo disk)
    {
        _disk = disk;
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(14);
        this.Bg("Sw.Surface2");
        _free.FontWeight = FontWeights.ExtraBold;
        Child = V(_name, _free, _bar, _detail);
        Refresh();
    }

    public void Refresh()
    {
        if (_disk.Read() is not { } d)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        _name.Text = d.Name;
        _free.Text = $"{Sizes.Format(d.FreeBytes)} 여유";
        _bar.Content = Charts.Bar(d.UsedPercent / 100, d.UsedPercent >= 85 ? "Sw.Warn" : "Sw.Accent", "Sw.Track", 7, 3.5);
        _detail.Text = $"{Sizes.Format(d.TotalBytes)} 중 {d.UsedPercent:0}% 사용";
    }
}
