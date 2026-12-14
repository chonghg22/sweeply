using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Sweeply.App.Shell;

/// <summary>
/// Sweeply 표식: 쓸어 낸 곡선 두 줄 + 반짝임(맥 앱 아이콘 · make-icon.swift와 같은 24×24 격자 그림).
/// 앱 아이콘(assets/icon/Sweeply.ico)과 사이드바 로고가 이 그림을 같이 쓴다.
/// </summary>
internal static class Brand
{
    /// <summary>창 아이콘. .ico의 모든 크기(16~256px)가 들어 있어 제목 표시줄 · 작업 표시줄이 맞는 크기를 고른다.</summary>
    public const string IconPath = "/Sweeply;component/Assets/Sweeply.ico";

    /// <remarks>pack:// 주소는 Application이 있어야 쓸 수 있어 부를 때 만든다.</remarks>
    public static ImageSource LoadIcon() =>
        BitmapFrame.Create(new Uri("pack://application:,,," + IconPath, UriKind.Absolute), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

    // 24×24 격자(y는 아래로). 곡선 범위 x 4~22 · y 1~20
    private static readonly Geometry Sweep = Freeze(Geometry.Parse("M4 16C8 15 12 11 14 5M5 20C11 19.5 17 15 19 8"));
    private static readonly Geometry Sparkle = Freeze(Geometry.Parse("M19 2.1Q19.56 4.64 22.1 5.2Q19.56 5.76 19 8.3Q18.44 5.76 15.9 5.2Q18.44 4.64 19 2.1Z"));
    private static readonly Geometry SmallSparkle = Freeze(Geometry.Parse("M15.6 1.05Q15.81 1.99 16.75 2.2Q15.81 2.41 15.6 3.35Q15.39 2.41 14.45 2.2Q15.39 1.99 15.6 1.05Z"));

    /// <summary>
    /// 표식을 <paramref name="size"/>px 정사각형에 그린다. 곡선과 반짝임 색은 <paramref name="brushKey"/> 리소스(테마를 따른다).
    /// </summary>
    public static FrameworkElement Mark(double size, string brushKey)
    {
        var sweep = new Path
        {
            Data = Sweep, StrokeThickness = 2.3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        sweep.SetResourceReference(Shape.StrokeProperty, brushKey);
        var sparkle = new Path { Data = Sparkle };
        sparkle.SetResourceReference(Shape.FillProperty, brushKey);
        var small = new Path { Data = SmallSparkle, Opacity = 0.85 };
        small.SetResourceReference(Shape.FillProperty, brushKey);
        // 그림 범위(선 끝 포함 x 2.9~22.1 · y 1~21.2)의 가운데가 칸 가운데에 오게 살짝 옮긴다
        var canvas = new Canvas { Width = 24, Height = 24, RenderTransform = new TranslateTransform(-0.5, 0.9) };
        canvas.Children.Add(sweep);
        canvas.Children.Add(sparkle);
        canvas.Children.Add(small);
        return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
    }

    private static Geometry Freeze(Geometry g)
    {
        g.Freeze();
        return g;
    }
}
