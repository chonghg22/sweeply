using System.Text.RegularExpressions;
using System.Windows;
using Sweeply.App.Services;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using Sweeply.Core.Tests;
using Sweeply.Connect;
using Sweeply.Ui.Uninstall;
using Microsoft.Win32;

namespace Sweeply.App.Tests;

/// <summary>
/// 실제 WPF 창을 띄워 모든 페이지 · 확인 창을 한 번씩 그려 본다(가짜 엔진, 파일 시스템 안 건드림).
/// 확인 창이 열려 있는 동안에는 정리가 시작되지 않고, Esc · 취소면 아무것도 지우지 않는지 확인한다.
/// </summary>
public class UiSmokeTests
{
    [Fact]
    public void AllPagesRenderAndConfirmDialogGuardsCleaning()
    {
        Exception? failure = null;
        var engine = new FakeEngine
        {
            Junk = new JunkScanResult
            {
                ScannedAt = DateTimeOffset.Now,
                Items =
                [
                    FakeEngine.Item(JunkCategory.tempFiles, "temp", 4000),
                    FakeEngine.Item(JunkCategory.developerCaches, "npm", 3000, Safety.caution),
                    FakeEngine.Item(JunkCategory.recycleBin, @"C:\", 2000, Safety.caution),
                    FakeEngine.Item(JunkCategory.systemItems, "wu", 1000, Safety.infoOnly),
                ],
                Unreadable = [@"C:\Windows\Temp"],
            },
        };
        var thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Sweeply.App.App.Configure(app, "dark");
            app.Startup += async (_, _) =>
            {
                try
                {
                    using var profile = new FakeProfile();
                    string registry = @"Software\SweeplyTests\UiSmoke-" + Guid.NewGuid().ToString("N");
                    var roots = new SoftwareRoots
                    {
                        UserHive = RegistryHive.CurrentUser, UserSoftware = registry + @"\User",
                        MachineHive = RegistryHive.CurrentUser, MachineSoftware = registry + @"\Machine",
                    };
                    var env = LeftoverEnvironment.Create(profile.Locations, roots, null, null, null, null, null, null, null);
                    var paths = new ConnectPaths(profile.Locations.Profile, profile.Locations.RoamingAppData, profile.Locations.LocalAppData, []);
                    var w = new MainWindow(confirm => new AppServices
                    {
                        Engine = engine,
                        Confirm = confirm,
                        Links = new NoLinks(),
                        SettingsStore = new MemorySettings(),
                        Updates = new FakeUpdates(null),
                        Uninstall = UninstallEngine.CreateForUser(env),
                        Connector = new McpConnector(paths, Path.Combine(profile.Locations.Profile, "sweeply-mcp.exe")),
                    })
                    { ShowActivated = false, Left = -4000, WindowStartupLocation = WindowStartupLocation.Manual };
                    w.Show();
                    var scan = w.Services.SmartScan;
                    await Until(() => scan.State == PageState.Results);
                    scan.Categories.Single(c => c.Category == JunkCategory.recycleBin).IsOn = true;

                    var request = scan.RequestCleanAsync();
                    await Until(() => w.IsDialogOpen);
                    await Task.Delay(200);
                    Assert.Empty(engine.Cleaned); // 확인 창이 떠 있는 동안 정리하지 않는다
                    // Enter를 누르고 있어도(자동 반복) · 창이 뜬 직후의 Enter로는 '정리하기'가 눌리지 않는다
                    var now = w.DialogOpenedAt.AddMilliseconds(1);
                    Assert.True(w.ShouldSwallowKey(System.Windows.Input.Key.Enter, isRepeat: true, now.AddSeconds(5)));
                    Assert.True(w.ShouldSwallowKey(System.Windows.Input.Key.Space, isRepeat: true, now.AddSeconds(5)));
                    Assert.True(w.ShouldSwallowKey(System.Windows.Input.Key.Enter, isRepeat: false, now));
                    Assert.False(w.ShouldSwallowKey(System.Windows.Input.Key.Enter, isRepeat: false, now.AddSeconds(5)));
                    Assert.False(w.ShouldSwallowKey(System.Windows.Input.Key.Tab, isRepeat: true, now));
                    w.CancelDialog();
                    Assert.False(await request);
                    Assert.False(w.ShouldSwallowKey(System.Windows.Input.Key.Enter, isRepeat: true, DateTime.UtcNow)); // 창이 닫히면 평소대로
                    Assert.Empty(engine.Cleaned);

                    foreach (var key in Pages.All.Select(p => p.Key))
                    {
                        w.Navigate(key);
                        await Task.Delay(100);
                        w.UpdateLayout();
                        Assert.Equal(key, w.CurrentPage);
                    }
                    w.Close();
                }
                catch (Exception e)
                {
                    failure = e;
                }
                app.Shutdown();
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "WPF 시험이 끝나지 않음");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(50);
        }
    }

}

/// <summary>앱 소스 규칙: 지우기는 엔진(CoreEngine → Cleaner)만 거친다.</summary>
public class AppSourceRulesTests
{
    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sweeply.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "Sweeply.App");
    }

    private static IEnumerable<(string Rel, string Text)> Sources() =>
        Directory.EnumerateFiles(AppDir(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(f => (Path.GetRelativePath(AppDir(), f), File.ReadAllText(f)));

    [Fact]
    public void OnlyTheEngineAdapterTouchesTheCleaner()
    {
        var hits = Sources().Where(s => Regex.IsMatch(s.Text, @"\bCleaner\b|ITrasher|IRecycleBinEmptier")).Select(s => s.Rel.Replace('\\', '/')).ToList();
        Assert.Equal(["Services/Engine.cs"], hits);
    }

    [Fact]
    public void AppDeclaresNoNativeImports()
    {
        // 셸 삭제 API(SHFileOperation · SHEmptyRecycleBin · IFileOperation)를 앱에서 직접 부르는 길을 막는다. 네이티브 호출은 Sweeply.Core에만.
        var hits = Sources().Where(s => Regex.IsMatch(s.Text, @"\b(DllImport|LibraryImport|ComImport|GeneratedComInterface)\b")).Select(s => s.Rel).ToList();
        Assert.Empty(hits);
    }

    [Fact]
    public void ManifestRunsWithoutAdmin()
    {
        string manifest = File.ReadAllText(Path.Combine(AppDir(), "app.manifest"));
        Assert.Contains("level=\"asInvoker\"", manifest);
    }

    [Fact]
    public void CleanAndTrashAreCalledOnlyAfterTheConfirmDialog()
    {
        // 엔진의 Clean · MoveToRecycleBin을 부르는 곳은 뷰모델의 Request…Async 하나씩이고, 그 앞에 확인 창이 있다
        foreach (var (file, call, confirm) in new[]
                 {
                     ("ViewModels/SmartScanViewModel.cs", "_engine.Clean(", "await _confirm.ConfirmCleanAsync(plan)"),
                     ("ViewModels/LargeFilesViewModel.cs", "_engine.MoveToRecycleBin(", "await _confirm.ConfirmTrashAsync(plan)"),
                 })
        {
            string text = File.ReadAllText(Path.Combine(AppDir(), file));
            Assert.Single(Regex.Matches(text, Regex.Escape(call)));
            int c = text.IndexOf(confirm, StringComparison.Ordinal);
            Assert.True(c > 0 && c < text.IndexOf(call, StringComparison.Ordinal), $"{file}: 확인 창이 정리보다 먼저여야 함");
        }
        var others = Sources().Where(s => !s.Rel.StartsWith("ViewModels", StringComparison.Ordinal) && !s.Rel.StartsWith("Services", StringComparison.Ordinal))
            .Where(s => s.Text.Contains(".Clean(", StringComparison.Ordinal) || s.Text.Contains(".MoveToRecycleBin(", StringComparison.Ordinal))
            .Select(s => s.Rel).ToList();
        Assert.Empty(others);
    }
}
