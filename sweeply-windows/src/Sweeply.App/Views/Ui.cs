using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sweeply.App.Views;

/// <summary>코드로 화면을 짜기 위한 작은 도우미. 색은 모두 Fluent 테마 리소스(라이트 · 다크 자동).</summary>
internal static class Ui
{
    public static Style S(string key) => (Style)Application.Current.FindResource(key);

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

    /// <summary>꼬리표. kind: caution · neutral · critical · success</summary>
    public static Border Tag(string text, string kind = "caution") => new()
    {
        Style = S(kind switch { "neutral" => "TagNeutral", "critical" => "TagCritical", "success" => "TagSuccess", _ => "TagCaution" }),
        Child = new TextBlock { Text = text, Style = S("TagText") },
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

    public static Button Btn(string text, string? glyph = null, bool accent = false, bool enabled = true)
    {
        object content = text;
        if (glyph is not null)
        {
            var g = Glyph(glyph, 14);
            g.Foreground = null;
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            content = H(g.M(0, 0, 8, 0), label);
            g.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        }
        var b = new Button { Content = content, IsEnabled = enabled, Padding = new Thickness(12, 5, 12, 6) };
        if (accent) b.Style = S("AccentButtonStyle");
        return b;
    }

    public static CheckBox Switch(bool on, bool enabled = true) => new() { Style = S("ToggleSwitch"), IsChecked = on, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center };

    public static CheckBox Check(bool on, bool enabled = true) => new() { IsChecked = on, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0) };

    public static Border Divider() => new Border { Height = 1, Margin = new Thickness(0) }.Bg("DividerStrokeColorDefaultBrush");

    /// <summary>InfoBar. kind: info · caution · critical · neutral</summary>
    public static Border InfoBar(string title, string message, string kind = "info", UIElement? action = null)
    {
        string glyph = kind switch { "caution" => "\uE7BA", "critical" => "\uEA39", _ => "\uE946" };
        string brush = kind switch { "caution" => "SystemFillColorCautionBrush", "critical" => "SystemFillColorCriticalBrush", "neutral" => "TextFillColorSecondaryBrush", _ => "AccentTextFillColorPrimaryBrush" };
        var icon = new TextBlock { Text = glyph, Style = S("InfoIcon") }.Fg(brush);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }.Fg("TextFillColorPrimaryBrush");
        if (title.Length > 0) text.Inlines.Add(new System.Windows.Documents.Run(title + "  ") { FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(new System.Windows.Documents.Run(message));
        return new Border
        {
            Style = S(kind switch { "caution" => "InfoBarCaution", "critical" => "InfoBarCritical", "neutral" => "InfoBarNeutral", _ => "InfoBar" }),
            Child = Row(icon, text, action, 10),
        };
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
        var text = V(T(title, "PageTitle"), T(subtitle, "Secondary", 13).M(0, 4, 0, 0));
        var right = H(actions);
        foreach (FrameworkElement a in actions) a.Margin = new Thickness(8, 0, 0, 0);
        return Row(null, text, right, 0).M(0, 0, 0, 16);
    }

    public static Brush? Res(string key) => Application.Current.TryFindResource(key) as Brush;

    /// <summary>속성 바인딩(코드로 짠 화면에서 뷰모델에 묶는다)</summary>
    public static T Bind<T>(this T element, DependencyProperty property, object source, string path,
        System.Windows.Data.BindingMode mode = System.Windows.Data.BindingMode.OneWay, System.Windows.Data.IValueConverter? converter = null)
        where T : FrameworkElement
    {
        element.SetBinding(property, new System.Windows.Data.Binding(path) { Source = source, Mode = mode, Converter = converter });
        return element;
    }

    public static T Also<T>(this T x, Action<T> f)
    {
        f(x);
        return x;
    }

    public static T Tip<T>(this T element, string? text) where T : FrameworkElement
    {
        if (!string.IsNullOrEmpty(text)) element.ToolTip = text;
        return element;
    }

    public static T Named<T>(this T element, string automationName) where T : FrameworkElement
    {
        System.Windows.Automation.AutomationProperties.SetName(element, automationName);
        return element;
    }

    /// <summary>bool → Visibility(거꾸로도)</summary>
    public static readonly System.Windows.Data.IValueConverter Visible = new BoolVisibility(false);
    public static readonly System.Windows.Data.IValueConverter Hidden = new BoolVisibility(true);

    private sealed class BoolVisibility(bool invert) : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            bool on = value switch { bool b => b, string s => s.Length > 0, null => false, _ => true };
            return on != invert ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>값 → 글자</summary>
    public static System.Windows.Data.IValueConverter Text<TIn>(Func<TIn, string> f) => new FuncConverter<TIn>(f);

    private sealed class FuncConverter<TIn>(Func<TIn, string> f) : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is TIn v ? f(v) : "";

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}

internal static class UiWrap
{
    /// <summary>아무 내용이나 꼬리표 상자에 넣는다</summary>
    public static Border Wrap(this UIElement child, string kind) => new()
    {
        Style = Ui.S(kind switch { "neutral" => "TagNeutral", "critical" => "TagCritical", "success" => "TagSuccess", _ => "TagCaution" }),
        Child = child,
    };
}
