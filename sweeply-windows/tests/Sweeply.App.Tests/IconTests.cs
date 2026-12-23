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

    /// <summary>build-zip.ps1이 넣는 파일 = install.ps1이 기대하는 파일 = CI가 산출물로 올리는 파일</summary>
    [Fact]
    public void InstallerZipAndCiArtifactsHoldTheSameFiles()
    {
        static string[] Names(string text) => [.. System.Text.RegularExpressions.Regex.Matches(text, @"[\w-]+\.exe").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal)];
        static string Line(string text, string start) => text.Split('\n').Single(l => l.TrimStart().StartsWith(start, StringComparison.Ordinal));
        var expected = Names(Line(File.ReadAllText(Path.Combine(Root(), "install.ps1")), "$names = @("));
        Assert.Equal(["Sweeply.exe", "sweeply-elevate.exe", "sweeply-mcp.exe"], expected);
        Assert.Equal(expected, Names(Line(File.ReadAllText(Path.Combine(Root(), "tools", "local-preview", "build-zip.ps1")), "$payload = @(")));
        string ci = File.ReadAllText(Path.Combine(Root(), "..", ".github", "workflows", "windows.yml"));
        Assert.Equal(expected, Names(string.Join('\n', ci.Split('\n').Where(l => l.TrimStart().StartsWith("path: ", StringComparison.Ordinal)))));
    }

    /// <summary>표시 버전은 미리보기 번호까지 보이고, install.ps1이 받아 주는 꼴이며, 업데이트 확인은 정식 같은 버전을 새것으로 보지 않는다</summary>
    [Fact]
    public void PreviewVersionIsShownAndDoesNotTriggerAnUpdate()
    {
        string version = File.ReadAllText(Path.Combine(Root(), "..", "VERSION")).Trim();
        string shown = Sweeply.App.Services.AppInfo.Version;
        Assert.Equal(version + "-preview.3", shown);
        Assert.Matches(@"^\d+(\.\d+){1,3}([-.][0-9A-Za-z.-]+)?$", shown);
        Assert.False(Sweeply.App.Services.AppInfo.IsNewer("v" + version, shown));
        Assert.True(Sweeply.App.Services.AppInfo.IsNewer("v99.0.0", shown));
        _ = new System.Net.Http.Headers.ProductInfoHeaderValue("Sweeply-Windows", shown); // User-Agent로 쓸 수 있는 꼴
        Assert.Equal(Version.Parse(version), new Version(typeof(Brand).Assembly.GetName().Version!.ToString(3)));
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
