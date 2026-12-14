using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Sweeply.App.Views;

/// <summary>원형 게이지 · 도넛(초안의 SVG 원을 Path · ArcSegment로 옮긴 것). 12시에서 시계 방향으로 그린다.</summary>
internal static class Charts
{
    /// <summary>
    /// 고리 하나. <paramref name="segments"/>는 (비율 0~1, 붓). 비율의 합이 1보다 작으면 나머지는 바탕 고리가 보인다.
    /// <paramref name="gap"/>은 조각 사이 틈(px). <paramref name="center"/>는 가운데에 놓는다.
    /// </summary>
    public static Grid Ring(double size, double stroke, IReadOnlyList<(double Fraction, Brush Brush)> segments, string trackBrush, double gap = 0, UIElement? center = null)
    {
        var grid = new Grid { Width = size, Height = size };
        var track = new Ellipse { StrokeThickness = stroke, Margin = new Thickness(0) };
        track.SetResourceReference(Shape.StrokeProperty, trackBrush);
        grid.Children.Add(track);
        double r = (size - stroke) / 2, c = size / 2;
        double circumference = 2 * Math.PI * r;
        double start = 0;
        foreach (var (fraction, brush) in segments)
        {
            double f = Math.Clamp(fraction, 0, 1);
            double length = Math.Max(f * circumference - gap, 0.5);
            double sweep = Math.Min(length / circumference, 0.9999);
            if (f > 0) grid.Children.Add(Arc(c, r, stroke, start, sweep, brush));
            start += f;
        }
        if (center is not null) grid.Children.Add(center);
        return grid;
    }

    private static Path Arc(double c, double r, double stroke, double startFraction, double sweepFraction, Brush brush)
    {
        Point At(double f)
        {
            double a = 2 * Math.PI * f - Math.PI / 2;
            return new Point(c + r * Math.Cos(a), c + r * Math.Sin(a));
        }
        var figure = new PathFigure { StartPoint = At(startFraction), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = At(startFraction + sweepFraction),
            Size = new Size(r, r),
            IsLargeArc = sweepFraction > 0.5,
            SweepDirection = SweepDirection.Clockwise,
        });
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return new Path { Data = geometry, Stroke = brush, StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Flat, StrokeEndLineCap = PenLineCap.Flat };
    }

    /// <summary>테마 붓 하나로 채우는 게이지</summary>
    public static Grid Gauge(double size, double stroke, double fraction, string brushKey, string trackKey, UIElement? center = null)
    {
        var brush = Application.Current.TryFindResource(brushKey) as Brush ?? Brushes.Orange;
        return Ring(size, stroke, [(fraction, brush)], trackKey, 0, center);
    }

    /// <summary>가로 막대(초안 B 분류 줄의 작은 막대, A 사이드바 디스크 막대)</summary>
    public static Grid Bar(double fraction, string fillKey, string trackKey, double height, double radius, Brush? fill = null)
    {
        var g = new Grid { Height = height, ClipToBounds = true };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, Math.Clamp(fraction, 0, 1)), GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - Math.Clamp(fraction, 0, 1)), GridUnitType.Star) });
        var back = new Border { CornerRadius = new CornerRadius(radius) };
        back.SetResourceReference(Border.BackgroundProperty, trackKey);
        Grid.SetColumnSpan(back, 2);
        g.Children.Add(back);
        var front = new Border { CornerRadius = new CornerRadius(radius) };
        if (fill is not null) front.Background = fill;
        else front.SetResourceReference(Border.BackgroundProperty, fillKey);
        g.Children.Add(front);
        return g;
    }
}
