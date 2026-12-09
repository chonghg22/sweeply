using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Effects;
using Sweeply.App.ViewModels;
using static Sweeply.App.Views.Ui;

namespace Sweeply.App.Views;

/// <summary>여러 화면이 같이 쓰는 상태 조각: 진행 중 · 완료 · 빈 상태 · 오류 · 자리만 있는 페이지 · 확인 창 틀.</summary>
internal static class Common
{
    /// <summary>스캔 중 · 정리 중: 같은 모양의 진행 카드</summary>
    public static Border Progress(string title, string message, Action? cancel, string cancelText = "취소")
    {
        var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 16, 0, 0) };
        var text = V(T(title, "Subtitle"), T(message, "Body").Fg("TextFillColorSecondaryBrush").M(0, 6, 0, 0), bar);
        UIElement? right = null;
        if (cancel is not null)
        {
            var b = Btn(cancelText);
            b.Click += (_, _) => cancel();
            right = b;
        }
        return Card(Row(Glyph("\uE721", 28, "AccentTextFillColorPrimaryBrush").M(4, 0, 8, 0), text, right), new Thickness(24, 22, 24, 22));
    }

    /// <summary>정리 완료: 비운 양(또는 옮긴 양) + 건너뛴 항목과 이유</summary>
    public static StackPanel Done(CleanOutcome o, bool trash)
    {
        var panel = new StackPanel();
        string headline = trash
            ? (o.ProcessedCount == 0 ? "옮긴 파일이 없어요" : $"{o.ProcessedCount}개 파일 · {Sizes.Format(o.TrashedBytes)}를 휴지통으로 옮겼어요")
            : (o.FreedBytes == 0 && o.ProcessedCount == 0 ? "비운 것이 없어요" : $"{Sizes.Format(o.FreedBytes)}를 비웠어요");
        string sub = trash
            ? "휴지통에서 되돌릴 수 있어요 · 공간은 휴지통을 비워야 생겨요"
            : $"항목 {o.ProcessedCount:N0}개를 지웠어요 · {Seconds(o.Duration)} 걸렸어요";
        bool ok = o.ProcessedCount > 0;
        var icon = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(22),
            Child = Glyph(ok ? "\uE73E" : "\uE946", 22, ok ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
        }.Bg(ok ? "SystemFillColorSuccessBrush" : "SubtleFillColorSecondaryBrush");
        panel.Children.Add(Card(Row(icon, V(T(headline, "Subtitle"), T(sub, "Body").Fg("TextFillColorSecondaryBrush").M(0, 4, 0, 0)).VCenter(), null),
            new Thickness(24, 20, 24, 20)).M(0, 0, 0, 8));

        foreach (var p in o.PermanentlyDeleted)
            panel.Children.Add(InfoBar("휴지통에 들어가지 않았어요.", $"{p} — 영구 삭제되었어요.", "critical"));

        if (o.Skipped.Count == 0)
        {
            panel.Children.Add(InfoBar("", "건너뛴 항목이 없어요.", "neutral"));
            return panel;
        }
        panel.Children.Add(T($"건너뛴 항목 {o.Skipped.Count:N0}개", "SectionHeader"));
        var reasons = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (reason, count) in o.SkippedByReason)
            reasons.Children.Add(Tag($"{reason} {count:N0}", "neutral").M(0, 0, 8, 4));
        panel.Children.Add(reasons);
        if (o.SkippedByReason.Any(r => r.Reason == "사용 중"))
            panel.Children.Add(InfoBar("", "'사용 중'은 앱이 쓰고 있는 파일이에요. 앱(브라우저 등)을 닫은 뒤 다시 하면 처리할 수 있어요.", "neutral").M(0, 0, 0, 8));

        var list = new StackPanel();
        foreach (var s in o.Skipped.Take(300))
        {
            var line = Row(null, T(s.Path, "Body", 13).Also(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; }).Tip(s.Path),
                T(s.Reason, "Secondary", 13), 12);
            line.Margin = new Thickness(0, 4, 0, 4);
            list.Children.Add(line);
        }
        if (o.Skipped.Count > 300) list.Children.Add(T($"외 {o.Skipped.Count - 300:N0}개", "Secondary").M(0, 4, 0, 0));
        panel.Children.Add(Card(list, new Thickness(16, 8, 16, 8)));
        return panel;
    }

    public static string Seconds(TimeSpan t) => t.TotalSeconds < 1 ? "1초도 안" : $"{t.TotalSeconds:0}초";

    /// <summary>빈 상태(정리할 것이 없음 등)</summary>
    public static Border Empty(string title, string message, string glyph = "\uE73E") =>
        Card(Row(Glyph(glyph, 28, "AccentTextFillColorPrimaryBrush").M(4, 0, 8, 0),
            V(T(title, "Subtitle"), T(message, "Body").Fg("TextFillColorSecondaryBrush").M(0, 6, 0, 0)), null), new Thickness(24, 22, 24, 22));

    public static Border Failed(string? error) =>
        InfoBar("스캔하지 못했어요.", error ?? "알 수 없는 오류", "critical");

    /// <summary>ContentDialog 모양의 확인 창 틀: 본문 + 아래 단추 두 개(왼쪽이 기본 단추)</summary>
    public static Border Dialog(UIElement body, Button primary, Button secondary, double width = 560)
    {
        primary.HorizontalAlignment = HorizontalAlignment.Stretch;
        secondary.HorizontalAlignment = HorizontalAlignment.Stretch;
        var buttons = new Grid { Margin = new Thickness(24, 20, 24, 24) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.Children.Add(primary);
        Grid.SetColumn(secondary, 2);
        buttons.Children.Add(secondary);
        var footer = new Border { Child = buttons, CornerRadius = new CornerRadius(0, 0, 8, 8), BorderThickness = new Thickness(0, 1, 0, 0) }
            .Bg("SolidBackgroundFillColorBaseBrush").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush"));
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 640 };
        var grid = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        grid.Children.Add(footer);
        grid.Children.Add(scroll);
        return new Border
        {
            Width = width,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = grid,
            Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Opacity = 0.3 },
        }.Bg("SolidBackgroundFillColorTertiaryBrush").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush"));
    }

    /// <summary>표 테두리 상자</summary>
    public static Border TableBox(UIElement child) =>
        new Border { Child = child, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) }
            .Bg("CardBackgroundFillColorDefaultBrush").Also(b => b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush"));
}

/// <summary>다른 작업이 채울 페이지의 자리</summary>
public sealed class PlaceholderPage : UserControl
{
    public PlaceholderPage(string title, string message)
    {
        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 24) };
        page.Children.Add(Header(title, "준비 중이에요"));
        page.Children.Add(Common.Empty("곧 들어와요", message, "\uE823"));
        Content = Scroll(page);
    }
}
