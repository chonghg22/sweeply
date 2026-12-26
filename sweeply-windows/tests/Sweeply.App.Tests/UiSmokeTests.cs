using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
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
public partial class UiSmokeTests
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
        var pcCare = new FakePcCare();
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
                        PcCare = pcCare,
                        StorageEngine = new FakeStorageEngine(),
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

                    // 두 테마 모두에서 모든 페이지를 그린다. 테마를 바꾸면 사이드바 · 홈 레이아웃이 바뀐다(색만이 아니라)
                    Assert.True(w.IsDarkLayout);
                    foreach (var dark in new[] { true, false, true })
                    {
                        Theme.SetChoice(dark ? ThemeChoice.Dark : ThemeChoice.Light);
                        await Task.Delay(100);
                        Assert.Equal(dark, w.IsDarkLayout);
                        Assert.Equal(dark ? Sidebar.RailWidth : Sidebar.WideWidth, w.CurrentSidebar!.Width);
                        Assert.Equal(Pages.All.Count, w.CurrentSidebar.Items.Count);
                        foreach (var key in Pages.All.Select(p => p.Key))
                        {
                            w.Navigate(key);
                            await Task.Delay(50);
                            w.UpdateLayout();
                            Assert.Equal(key, w.CurrentPage);
                            Assert.True(w.CurrentSidebar.Items[key].IsChecked);
                            AssertButtonsNamed(w, key);
                            // 최소 크기 ↔ 기본 크기: 좁은 레이아웃으로 바꿔 그려도 깨지지 않는다
                            foreach (var (width, height) in new[] { (900.0, 600.0), (1280.0, 860.0) })
                            {
                                w.Width = width;
                                w.Height = height;
                                w.UpdateLayout();
                                await Task.Delay(30);
                            }
                        }
                        w.Navigate("home");
                        await Task.Delay(50);
                        w.UpdateLayout();
                        Assert.IsType(dark ? typeof(Sweeply.App.Views.HomeDark) : typeof(Sweeply.App.Views.HomeLight), ((System.Windows.Controls.ContentControl)((System.Windows.Controls.Border)((System.Windows.Controls.Grid)((System.Windows.Controls.Grid)w.Content).Children[0]).Children[1]).Child).Content);
                    }
                    // 시작 프로그램 · 예약 작업: 바꿀 수 없는 항목의 스위치는 막혀 있고, 막힌 스위치로는 엔진에 아무 요청도 가지 않는다
                    foreach (var key in new[] { "startup", "tasks" })
                    {
                        w.Navigate(key);
                        if (key == "startup") await Until(() => w.Services.Startup.State == PageState.Results);
                        else await Until(() => w.Services.Tasks.State == PageState.Results);
                        await Task.Delay(300);
                        w.UpdateLayout();
                    }
                    w.Navigate("startup");
                    await Task.Delay(300);
                    w.UpdateLayout();
                    var switches = Find<System.Windows.Controls.CheckBox>(w).Where(c => c.Style == w.FindResource("ToggleSwitch")).ToList();
                    string Name(DependencyObject d) => System.Windows.Automation.AutomationProperties.GetName(d);
                    Assert.False(switches.Single(c => Name(c) == "Realtek HD Audio 끄기").IsEnabled);
                    Assert.False(switches.Single(c => Name(c) == "Setup cleanup 끄기").IsEnabled);
                    Assert.True(switches.Single(c => Name(c) == "Discord 끄기").IsEnabled);
                    Assert.Empty(pcCare.StartupCalls);
                    Assert.Empty(pcCare.TaskCalls);

                    // 설정에서 고르면 바로 적용되고 저장된다
                    w.Services.Settings.Theme = ThemeChoice.Light;
                    await Task.Delay(100);
                    Assert.False(w.IsDarkLayout);
                    Assert.Equal(ThemeChoice.Light, w.Services.SettingsStore.Load().Theme);
                    Assert.Empty(engine.Cleaned);
                    w.Close();
                    await AppListWorksWithKeyboardAndAutomation();
                    await AutomationToggleDrivesWhatGetsCleaned();
                    await ConfirmDialogsNeedADeliberateYes();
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

    /// <summary>화면의 모든 단추는 화면 읽기 프로그램이 읽을 이름이 있어야 한다</summary>
    private static void AssertButtonsNamed(DependencyObject root, string page)
    {
        foreach (var b in Find<Button>(root).Where(b => b.IsVisible && b.TemplatedParent is null))
            Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(b).GetName()), $"{page}: 이름 없는 단추({b.Content})");
    }

    private sealed class ListEngine : IUninstallEngine
    {
        private static AppEntry App(string name, long size) => new()
            { Id = name, Name = name, Source = AppSource.win32User, UninstallKind = UninstallKind.executable, EstimatedSize = size };
        public List<AppEntry> Apps { get; } = [App("Alpha", 3000), App("Beta", 2000), App("Gamma", 1000)];
        public Task<AppInventoryResult> ListAppsAsync() => Task.FromResult(new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = [.. Apps] });
        public UninstallPlan Plan(AppEntry a) => new() { App = a, Kind = a.UninstallKind, DisplayCommand = "x", Executable = "x" };
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) => throw new NotSupportedException();
        public RemovalVerdict Check(AppEntry a) => RemovalVerdict.stillInstalled;
        public Task<LeftoverScanResult> ScanAsync(AppEntry a) => throw new NotSupportedException();
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => throw new NotSupportedException();
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
    }

    /// <summary>앱 제거 목록: 화살표 · Home · End로 고르고, 자동화에는 목록 항목으로 보이고, 목록을 다시 그려도 하나만 골라져 있다.</summary>
    private static async Task AppListWorksWithKeyboardAndAutomation()
    {
        var engine = new ListEngine();
        var vm = new UninstallViewModel(engine);
        await vm.RefreshAsync();
        var w = new Window { Content = new AppsUninstallPage(vm), Width = 1000, Height = 700, ShowActivated = false, Left = -4000, WindowStartupLocation = WindowStartupLocation.Manual };
        w.Show();
        await Task.Delay(100);
        w.UpdateLayout();
        AssertButtonsNamed(w, "apps(목록)");
        Assert.Contains(Find<Button>(w), b => System.Windows.Automation.AutomationProperties.GetName(b) == "제거 시작");
        List<AppRow> Rows() => [.. Find<AppRow>(w)];
        void Press(System.Windows.Input.Key key)
        {
            var row = Rows().Single(r => r.IsSelected);
            row.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(row)!, 0, key)
                { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
        }
        async Task Expect(string name)
        {
            await Task.Delay(50);
            Assert.Equal(name, vm.Selected!.Name);
            var on = Assert.Single(Rows(), r => r.IsSelected);
            Assert.Equal(name, on.Id);
            Assert.Same(on, Assert.Single(Rows(), System.Windows.Input.KeyboardNavigation.GetIsTabStop)); // Tab은 고른 줄에서 한 번만 멈춘다
        }
        Assert.All(Rows(), r => Assert.True(r.Focusable));
        await Expect("Alpha");
        var first = Rows()[0];
        Press(System.Windows.Input.Key.Down);
        await Expect("Beta");
        Assert.Same(first, Rows()[0]); // 고르기만 바뀌면 줄을 다시 만들지 않는다(초점 유지)
        Assert.True(Rows()[1].IsFocused);
        Press(System.Windows.Input.Key.End);
        await Expect("Gamma");
        Press(System.Windows.Input.Key.Down);
        await Expect("Gamma");
        Press(System.Windows.Input.Key.Home);
        await Expect("Alpha");

        var peer = UIElementAutomationPeer.CreatePeerForElement(Rows()[1]);
        Assert.Equal(AutomationControlType.ListItem, peer.GetAutomationControlType());
        Assert.Equal("Beta", peer.GetName());
        Assert.True(peer.IsKeyboardFocusable());
        var item = Assert.IsAssignableFrom<System.Windows.Automation.Provider.ISelectionItemProvider>(peer.GetPattern(PatternInterface.SelectionItem));
        Assert.False(item.IsSelected);
        item.Select();
        await Expect("Beta");
        Assert.True(item.IsSelected);

        engine.Apps.RemoveAt(1); // 목록이 바뀌면 다시 그린다
        await vm.RefreshAsync();
        await Expect("Alpha");
        w.Close();
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in Find<T>(c)) yield return x;
        }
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
