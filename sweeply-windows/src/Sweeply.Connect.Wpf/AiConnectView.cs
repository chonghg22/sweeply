using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Sweeply.Connect.Wpf;

/// <summary>
/// AI 연결 페이지(화면 5-ai-connect): Claude Desktop · Claude Code · Cursor에 sweeply-mcp를 등록 · 해제한다.
/// 앱 본체의 페이지 자리에 그대로 넣는다: <c>new AiConnectView(new McpConnector(ConnectPaths.Current, mcpExePath))</c>.
/// 색은 모두 WPF Fluent 테마 리소스(<c>TextFillColorPrimaryBrush</c> 등)라 앱의 라이트 · 다크를 따른다.
/// 이 페이지는 설정 파일만 고친다(<see cref="McpConnector"/>). 프로세스 실행 · 파일 삭제는 하지 않는다.
/// </summary>
public sealed class AiConnectView : UserControl
{
    private readonly McpConnector _connector;
    private readonly StackPanel _clients = new();
    private readonly Dictionary<AiClient, string> _messages = [];

    /// <summary>클립보드 복사(시험은 바꿔 끼운다)</summary>
    internal Action<string> CopyToClipboard { get; set; } = text => Clipboard.SetText(text);

    public AiConnectView(McpConnector connector)
    {
        _connector = connector;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 24), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Stretch };

        var refresh = Btn("새로 고침", "");
        refresh.Click += (_, _) => Refresh();
        page.Children.Add(Header("AI 연결", "Claude · Cursor 같은 AI 앱이 Sweeply로 살펴보고, 확인한 것만 정리해요", refresh));

        page.Children.Add(Card(Row(Glyph("", 24, "AccentTextFillColorPrimaryBrush").M(4, 0, 0, 0), V(
            T("AI 앱에 Sweeply를 도구로 연결해요(MCP)", "BodyStrong"),
            T("앱마다 ‘연결’을 한 번 누르면 돼요. “지금 뭘 비울 수 있어?”, “큰 파일 찾아 줘”에 AI가 Sweeply의 스캔으로 답하고, 정리는 이 PC의 확인 창에서 직접 누른 것만 해요.", "Body")
                .Fg("TextFillColorSecondaryBrush").M(0, 2, 0, 0)), null), new Thickness(16, 14, 16, 14)));

        page.Children.Add(T("앱별 연결", "Section"));
        page.Children.Add(_clients);

        page.Children.Add(T("안전", "Section"));
        page.Children.Add(Card(Row(Glyph("", 24, "SystemFillColorSuccessBrush").M(4, 0, 0, 0), V(
            T("지우기는 늘 이 PC에서 직접 눌러야 해요", "BodyStrong"),
            T("AI는 경로를 넘길 수 없고, 스캔한 목록의 항목만 고를 수 있어요. 미리보기를 보여 준 뒤 이 PC 화면 맨 위에 확인 창이 뜨고, 거기서 누르지 않으면 아무것도 지우지 않아요(40초가 지나면 자동 취소). 원격 · 서비스 세션처럼 화면이 없는 곳에서는 정리 요청을 거절해요.", "Body")
                .Fg("TextFillColorSecondaryBrush").M(0, 2, 0, 0)), null), new Thickness(16, 14, 16, 14)));

        Content = new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Refresh();
    }

    /// <summary>설정 파일을 다시 읽어 카드를 새로 그린다.</summary>
    public void Refresh()
    {
        _clients.Children.Clear();
        foreach (var state in _connector.States()) _clients.Children.Add(ClientCard(state));
    }

    /// <summary>지금 보이는 상태(시험용)</summary>
    internal IReadOnlyList<ClientState> CurrentStates => _connector.States();

    /// <summary>'연결' · '연결 해제'(시험과 단추가 같은 길을 쓴다)</summary>
    internal ConnectResult Press(AiClient client, bool connect)
    {
        var r = connect ? _connector.Connect(client) : _connector.Disconnect(client);
        _messages[client] = r.Message;
        Refresh();
        return r;
    }

    internal string? MessageFor(AiClient client) => _messages.GetValueOrDefault(client);

    private UIElement ClientCard(ClientState s)
    {
        string glyph = s.Client switch { AiClient.ClaudeDesktop => "", AiClient.ClaudeCode => "", _ => "" };
        var (tagText, tagKind) = s.Status switch
        {
            ConnectionStatus.Connected => ("연결됨", "success"),
            ConnectionStatus.ConnectedElsewhere => ("다른 위치에 연결됨", "caution"),
            ConnectionStatus.NotInstalled => ("앱이 설치돼 있지 않음", "neutral"),
            ConnectionStatus.ConfigUnreadable => ("설정을 읽을 수 없음", "critical"),
            _ => ("연결 안 됨", "neutral"),
        };
        UIElement? action;
        if (s.Client == AiClient.ClaudeCode)
        {
            action = null;
        }
        else if (s.Status == ConnectionStatus.Connected)
        {
            var off = Btn("연결 해제");
            off.Click += (_, _) => Press(s.Client, connect: false);
            action = off;
        }
        else
        {
            var on = Btn("연결", "", accent: true, enabled: s.Status is ConnectionStatus.NotConnected or ConnectionStatus.ConnectedElsewhere);
            on.Click += (_, _) => Press(s.Client, connect: true);
            action = on;
        }

        var head = Row(Glyph(glyph, 24).M(4, 0, 0, 0),
            V(H(T(s.Name, "BodyStrong"), StatusTag(tagText, tagKind)), T(s.Detail, "Caption").M(0, 2, 0, 0)).VCenter(), action);
        var extra = new List<UIElement>();
        if (s.Problem is { } problem) extra.Add(InfoBar("설정 파일이 올바르지 않아요.", problem + ". 파일을 고친 뒤 ‘새로 고침’을 눌러 주세요.", "critical"));
        if (s.Client == AiClient.ClaudeCode && s.Status != ConnectionStatus.NotInstalled) extra.Add(ClaudeCodeCommands(s));
        if (MessageFor(s.Client) is { } msg)
            extra.Add(s.Client == AiClient.ClaudeDesktop && s.Status == ConnectionStatus.Connected
                ? InfoBar("Claude를 다시 켜야 적용돼요.", "Claude를 정상 종료한 뒤 다시 열어요. 저장하지 않은 내용이 있으면 Claude가 먼저 물어봐요.", "info")
                : InfoBar("", msg, "info"));
        if (extra.Count == 0) return Card(head);
        var v = V(head);
        foreach (var e in extra)
        {
            v.Children.Add(Divider().M(-16, 12, -16, 12));
            v.Children.Add(e);
        }
        return Card(v);
    }

    private UIElement ClaudeCodeCommands(ClientState s)
    {
        bool connected = s.Status == ConnectionStatus.Connected;
        string command = connected ? _connector.ClaudeCodeRemoveCommand : _connector.ClaudeCodeAddCommand;
        var copy = Btn("복사", "");
        copy.Click += (_, _) =>
        {
            try
            {
                CopyToClipboard(command);
                _messages[AiClient.ClaudeCode] = "명령을 복사했어요. 터미널에 붙여 넣어 실행해 주세요.";
            }
            catch (Exception e)
            {
                // 다른 프로그램이 클립보드를 쥐고 있으면(CLIPBRD_E_CANT_OPEN) 실패한다 — 명령은 화면에서 직접 고를 수 있다
                _messages[AiClient.ClaudeCode] = $"클립보드에 복사하지 못했어요({e.GetType().Name}). 위 명령을 직접 복사해 주세요.";
            }
            Refresh();
        };
        return V(
            Row(null, T(connected ? "연결 해제하기 · 터미널에서 한 번 실행해요" : "직접 설정하기 · 터미널에서 한 번 실행해요", "Caption").VCenter(), copy, 0),
            new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 8, 12, 9), Margin = new Thickness(0, 8, 0, 6),
                Child = new TextBlock { Text = command, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 }
                    .Fg("TextFillColorPrimaryBrush"),
            }.Bg("ControlFillColorTertiaryBrush"),
            T("경로는 이 PC에 맞게 자동으로 채워져요. 새로 여는 Claude Code부터 적용돼요.", "Caption"));
    }

    // ---- 작은 도우미(Fluent 테마 리소스만 쓴다) ----

    private static TextBlock T(string text, string style)
    {
        var t = new TextBlock { Text = text };
        switch (style)
        {
            case "Title": t.FontSize = 28; t.FontWeight = FontWeights.SemiBold; break;
            case "BodyStrong": t.FontSize = 14; t.FontWeight = FontWeights.SemiBold; t.TextTrimming = TextTrimming.CharacterEllipsis; break;
            case "Section": t.FontSize = 14; t.FontWeight = FontWeights.SemiBold; t.Margin = new Thickness(2, 18, 0, 8); break;
            case "Caption": t.FontSize = 12; t.TextWrapping = TextWrapping.Wrap; t.Fg("TextFillColorSecondaryBrush"); return t;
            default: t.FontSize = 14; t.TextWrapping = TextWrapping.Wrap; break;
        }
        return t.Fg("TextFillColorPrimaryBrush");
    }

    private static TextBlock Glyph(string code, double size, string brush = "TextFillColorPrimaryBrush") => new TextBlock
    {
        Text = code, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    }.Fg(brush);

    private static Border StatusTag(string text, string kind) => new Border
    {
        CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold }.Fg("TextFillColorPrimaryBrush"),
    }.Bg(kind switch
    {
        "success" => "SystemFillColorSuccessBackgroundBrush",
        "caution" => "SystemFillColorCautionBackgroundBrush",
        "critical" => "SystemFillColorCriticalBackgroundBrush",
        _ => "SystemFillColorNeutralBackgroundBrush",
    });

    private static Button Btn(string text, string? glyph = null, bool accent = false, bool enabled = true)
    {
        object content = text;
        if (glyph is not null)
        {
            var g = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            content = H(g, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        }
        var b = new Button { Content = content, IsEnabled = enabled, Padding = new Thickness(12, 5, 12, 6) };
        if (!enabled) b.Opacity = 0.45;
        if (accent) b.SetResourceReference(StyleProperty, "AccentButtonStyle");
        return b;
    }

    private static Border Card(UIElement child, Thickness? padding = null)
    {
        var b = new Border
        {
            Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = padding ?? new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 4),
        }.Bg("CardBackgroundFillColorDefaultBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return b;
    }

    private static Border InfoBar(string title, string message, string kind)
    {
        var icon = Glyph(kind == "critical" ? "" : "", 16, kind == "critical" ? "SystemFillColorCriticalBrush" : "AccentTextFillColorPrimaryBrush");
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 1, 0, 0);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }.Fg("TextFillColorPrimaryBrush");
        if (title.Length > 0) text.Inlines.Add(new Run(title + "  ") { FontWeight = FontWeights.SemiBold });
        text.Inlines.Add(new Run(message));
        var b = new Border
        {
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 10),
            Child = Row(icon, text, null, 12),
        }.Bg(kind == "critical" ? "SystemFillColorCriticalBackgroundBrush" : "SystemFillColorAttentionBackgroundBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return b;
    }

    private static Border Divider() => new Border { Height = 1 }.Bg("DividerStrokeColorDefaultBrush");

    private static Grid Header(string title, string subtitle, UIElement action) =>
        Row(null, V(T(title, "Title"), T(subtitle, "Caption").M(0, 4, 0, 0)), action, 0).M(0, 0, 0, 16);

    private static StackPanel H(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static StackPanel V(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static Grid Row(UIElement? left, UIElement middle, UIElement? right, double gap = 16)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (left is FrameworkElement l) { l.Margin = new Thickness(l.Margin.Left, l.Margin.Top, gap, l.Margin.Bottom); Grid.SetColumn(l, 0); g.Children.Add(l); }
        Grid.SetColumn(middle, 1);
        g.Children.Add(middle);
        if (right is FrameworkElement r) { r.Margin = new Thickness(gap, 0, 0, 0); r.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(r, 2); g.Children.Add(r); }
        return g;
    }
}

internal static class UiExtensions
{
    public static T Fg<T>(this T e, string brush) where T : FrameworkElement
    {
        if (e is TextBlock tb) tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
        else if (e is Control c) c.SetResourceReference(Control.ForegroundProperty, brush);
        return e;
    }

    public static T Bg<T>(this T e, string brush) where T : FrameworkElement
    {
        if (e is Border b) b.SetResourceReference(Border.BackgroundProperty, brush);
        else if (e is Panel p) p.SetResourceReference(Panel.BackgroundProperty, brush);
        return e;
    }

    public static T M<T>(this T e, double l, double t, double r, double b) where T : FrameworkElement
    {
        e.Margin = new Thickness(l, t, r, b);
        return e;
    }

    public static T VCenter<T>(this T e) where T : FrameworkElement
    {
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }
}
