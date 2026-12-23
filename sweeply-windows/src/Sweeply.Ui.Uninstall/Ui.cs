using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace Sweeply.Ui.Uninstall;

/// <summary>
/// 코드로 화면을 짜는 작은 도우미. 글자 · 카드 · 꼬리표 · 단추 스타일과 색은 앱 본체의 테마(Sweeply.App의 Styles.xaml ·
/// Themes/Light.xaml(초안 A) · Themes/Dark.xaml(초안 B))에서 찾는다. 이 어셈블리의 사전에는 글꼴만 있다.
/// </summary>
internal static class Ui
{
    private static readonly ResourceDictionary Styles = new()
    {
        Source = new Uri("/Sweeply.Ui.Uninstall;component/UninstallStyles.xaml", UriKind.Relative),
    };

    public static ResourceDictionary Resources => Styles;

    public static Style S(string key) => (Style)(Styles[key] ?? Application.Current.FindResource(key));

    public static Style? AppStyle(string key) => Application.Current?.TryFindResource(key) as Style;

    public static FontFamily Mono => (FontFamily)Styles["MonoFont"];

    public static TextBlock T(string text, string style = "Body", double? size = null)
    {
        var t = new TextBlock { Text = text, Style = S(style) };
        if (size is double s) t.FontSize = s;
        return t;
    }

    public static TextBlock Glyph(string code, double size = 20, string? brush = null)
    {
        var t = new TextBlock { Text = code, Style = S("Glyph"), FontSize = size };
        if (brush is not null) t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static T Fg<T>(this T element, string brush) where T : FrameworkElement
    {
        if (element is TextBlock tb) tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
        else if (element is Control c) c.SetResourceReference(Control.ForegroundProperty, brush);
        return element;
    }

    public static T Bg<T>(this T element, string brush) where T : FrameworkElement
    {
        if (element is Border b) b.SetResourceReference(Border.BackgroundProperty, brush);
        else if (element is Panel p) p.SetResourceReference(Panel.BackgroundProperty, brush);
        else if (element is Control c) c.SetResourceReference(Control.BackgroundProperty, brush);
        return element;
    }

    public static T M<T>(this T element, double l, double t, double r, double b) where T : FrameworkElement
    {
        element.Margin = new Thickness(l, t, r, b);
        return element;
    }

    public static T VCenter<T>(this T element) where T : FrameworkElement
    {
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    public static T Also<T>(this T element, Action<T> action)
    {
        action(element);
        return element;
    }

    /// <summary>꼬리표. kind: caution · neutral · critical · success</summary>
    public static Border Tag(string text, string kind = "caution") => Wrap(new TextBlock { Text = text, Style = S("TagText") }, kind);

    /// <summary>방패 아이콘이 붙은 꼬리표(관리자 필요)</summary>
    public static Border ShieldTag(string text, string kind = "caution") =>
        Wrap(H(Glyph("", 10).Also(g => g.SetResourceReference(TextBlock.ForegroundProperty, kind == "neutral" ? "Sw.NeutralText" : "Sw.CautionText")).M(0, 0, 4, 0),
            new TextBlock { Text = text, Style = S("TagText") }), kind);

    public static Border Wrap(UIElement child, string kind) => new()
    {
        Style = S(kind switch { "neutral" => "TagNeutral", "critical" => "TagCritical", "success" => "TagSuccess", _ => "TagCaution" }),
        Child = child,
    };

    public static StackPanel H(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel V(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    /// <summary>왼쪽 · 가운데(늘어남) · 오른쪽 세 칸 줄</summary>
    public static Grid Row(UIElement? left, UIElement middle, UIElement? right, double gap = 16)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (left is FrameworkElement l) { l.Margin = new Thickness(0, 0, gap, 0); Grid.SetColumn(l, 0); g.Children.Add(l); }
        Grid.SetColumn(middle, 1); g.Children.Add(middle);
        if (right is FrameworkElement r) { r.Margin = new Thickness(gap, 0, 0, 0); r.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(r, 2); g.Children.Add(r); }
        return g;
    }

    public static Border Card(UIElement child, Thickness? padding = null)
    {
        var b = new Border { Style = S("Card"), Child = child };
        if (padding is Thickness p) b.Padding = p;
        return b;
    }

    public static Button Btn(string text, string? glyph = null, bool accent = false, bool enabled = true, Action? click = null)
    {
        object content = text;
        if (glyph is not null)
        {
            var g = Glyph(glyph, 14);
            g.Foreground = null;
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            content = H(g.M(0, 0, 8, 0), label);
            g.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        }
        var b = new Button { Content = content, IsEnabled = enabled };
        // 아이콘 + 글자 단추는 내용이 패널이라 자동화 이름이 비므로 글자를 이름으로 준다
        if (glyph is not null) System.Windows.Automation.AutomationProperties.SetName(b, text);
        if (accent && AppStyle("AccentButtonStyle") is { } st) b.Style = st;
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    public static Border Divider() => new Border { Height = 1 }.Bg("Sw.Line");

    /// <summary>안내 띠(앱 본체의 Views/Ui.InfoBar와 같은 모양). kind: info · caution · critical · neutral · success</summary>
    public static Border InfoBar(string title, string message, string kind = "info", UIElement? action = null)
    {
        string glyph = kind switch { "caution" => "", "critical" => "", "success" => "", "neutral" => "", _ => "" };
        string brush = kind switch { "caution" => "Sw.Warn", "critical" => "Sw.Bad", "success" => "Sw.Ok", "neutral" => "Sw.Muted", _ => "Sw.Info" };
        var icon = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top,
            Child = Glyph(glyph, 15, brush),
        }.Bg(kind == "info" ? "Sw.NoteIconBg" : "Sw.Surface");
        // 다크(초안 B)는 그림자 토큰이 비어 있고 아이콘에 바탕이 없다
        if (Application.Current?.TryFindResource("Sw.CardShadow") is null) { icon.Width = 20; icon.Background = null; }
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, LineHeight = 19 };
        if (title.Length > 0) text.Inlines.Add(new Run(title + " ") { FontWeight = FontWeights.Bold });
        text.Inlines.Add(new Run(message));
        return new Border
        {
            Style = S(kind switch { "caution" => "InfoBarCaution", "critical" => "InfoBarCritical", "neutral" => "InfoBarNeutral", _ => "InfoBar" }),
            Child = Row(icon, text, action, 12),
        };
    }

    /// <summary>페이지 바깥 여백(앱 테마 토큰 Sw.PageMargin)</summary>
    public static T PageMargin<T>(this T element) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.MarginProperty, "Sw.PageMargin");
        return element;
    }

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>페이지 머리: 제목 + 한 줄 설명 + 오른쪽 단추들</summary>
    public static Grid Header(string title, string subtitle, params UIElement[] actions)
    {
        var text = V(T(title, "PageTitle"), T(subtitle, "Secondary", 13).Also(t => t.TextWrapping = TextWrapping.Wrap).M(0, 4, 0, 0));
        var right = H(actions);
        foreach (FrameworkElement a in actions) a.Margin = new Thickness(10, 0, 0, 0);
        return Row(null, text, right, 0).M(0, 0, 0, 18);
    }

    /// <summary>고정폭 글꼴 명령 상자</summary>
    public static Border Code(string text) => new Border
    {
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 7), Margin = new Thickness(0, 4, 0, 0),
        Child = new TextBlock { Text = text, FontFamily = Mono, FontSize = 13, TextWrapping = TextWrapping.Wrap }.Fg("TextFillColorPrimaryBrush"),
    }.Bg("Sw.Surface2");

    /// <summary>앱 머리글자 상자</summary>
    public static Border Initial(string name, double size, double font)
    {
        string first = name.Trim().Length > 0 ? char.ToUpperInvariant(name.Trim()[0]).ToString() : "?";
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 5.5), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = first, Style = S("BodyStrong"), FontSize = font, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        }.Bg("Sw.GlyphTile").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "Sw.CardBorder"));
    }

    public static string Bytes(long b) => Sweeply.Core.Format.Bytes(b);
}
