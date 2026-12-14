using System.Collections;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Sweeply.App.Shell;

namespace Sweeply.App.Tests;

/// <summary>앱 아이콘(assets/icon/Sweeply.ico)과 사이드바 표식.</summary>
public class IconTests
{
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 256];

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sweeply.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public void IcoHoldsEverySizeWithAlpha()
    {
        using var stream = File.OpenRead(Path.Combine(Root(), "assets", "icon", "Sweeply.ico"));
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(Sizes, decoder.Frames.Select(f => f.PixelWidth).Order());
        Assert.All(decoder.Frames, f =>
        {
            Assert.Equal(f.PixelWidth, f.PixelHeight);
            Assert.Equal(32, f.Format.BitsPerPixel);
        });
    }

    [Fact]
    public void ProjectsUseTheIcon()
    {
        foreach (var project in new[] { "Sweeply.App", "Sweeply.Mcp" })
        {
            string text = File.ReadAllText(Path.Combine(Root(), "src", project, project + ".csproj"));
            Assert.Contains(@"<ApplicationIcon>..\..\assets\icon\Sweeply.ico</ApplicationIcon>", text);
        }
        // 창 아이콘(Brand.LoadIcon)이 읽는 리소스가 앱 어셈블리에 들어 있다
        var asm = typeof(Brand).Assembly;
        using var g = asm.GetManifestResourceStream(asm.GetName().Name + ".g.resources");
        Assert.NotNull(g);
        using var reader = new ResourceReader(g);
        Assert.Contains("assets/sweeply.ico", reader.Cast<DictionaryEntry>().Select(e => (string)e.Key));
        Assert.Equal("/Sweeply;component/Assets/Sweeply.ico", Brand.IconPath);
    }

    [Fact]
    public void InstallerPointsShortcutAndAppsListAtTheExeIcon()
    {
        string install = File.ReadAllText(Path.Combine(Root(), "install.ps1"));
        Assert.Contains("$shortcut.IconLocation = \"$app,0\"", install);
        Assert.Contains("-Name 'DisplayIcon' -Value \"$app,0\"", install);
    }

    [Fact]
    public void SidebarMarkIsTheSweepAndSparkle()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var mark = Assert.IsType<Viewbox>(Brand.Mark(26, "Sw.OnAccent"));
                Assert.Equal(26, mark.Width);
                var canvas = Assert.IsType<Canvas>(mark.Child);
                var paths = canvas.Children.OfType<System.Windows.Shapes.Path>().ToList();
                Assert.Equal(3, paths.Count); // 곡선 두 줄(한 경로) + 반짝임 두 개
                var probe = new Border { Child = mark };
                probe.Resources["Sw.OnAccent"] = System.Windows.Media.Brushes.Red;
                Assert.Same(System.Windows.Media.Brushes.Red, paths[0].Stroke);
                Assert.Same(System.Windows.Media.Brushes.Red, paths[1].Fill);
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
