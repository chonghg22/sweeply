using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Sweeply.App.ViewModels;
using Sweeply.App.Views;
using Sweeply.Core;
using Sweeply.Core.Elevation;
using Sweeply.Core.Tests;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.App.Tests;

/// <summary>
/// 화면 읽기 · 음성 제어 프로그램은 체크를 UI 자동화의 Toggle로 바꾼다(Click 이벤트가 나지 않는다).
/// 그렇게 뺀 항목이 정리 · 휴지통 · 끄기 대상에 남지 않는지 화면마다 확인한다. 실제로 지우는 것은 임시 폴더와 HKCU 시험 키뿐이다.
/// WPF Application은 프로세스에 하나라서 <see cref="UiSmokeTests"/>의 창 흐름 안에서 돈다.
/// </summary>
public partial class UiSmokeTests
{
    private static async Task AutomationToggleDrivesWhatGetsCleaned()
    {
        await ToggleOnLeftovers();
        await ToggleOnSmartScan();
        await ToggleOnLargeFiles();
        await ToggleOnPcCare();
    }

    private static Window Show(UIElement page)
    {
        var w = new Window { Content = page, Width = 1100, Height = 800, ShowActivated = false, Left = -4000, WindowStartupLocation = WindowStartupLocation.Manual };
        w.Show();
        return w;
    }

    /// <summary>다시 그리기가 끝난 뒤의 화면</summary>
    private static async Task Settle(Window w)
    {
        await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
    }

    private static CheckBox Box(Window w, string name) => Find<CheckBox>(w).Single(c => AutomationProperties.GetName(c) == name);

    private static async Task UiaToggle(Window w, string name)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(Box(w, name));
        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
        await Settle(w);
    }

    private sealed class LeftoverEngine(FakeApp app) : IUninstallEngine
    {
        private readonly string _bin = Path.Combine(app.Base, "bin");
        public List<IReadOnlySet<string>> AdminCleaned { get; } = [];
        public bool AdminAvailable => true;
        public Task<AppInventoryResult> ListAppsAsync() => Task.FromResult(AppInventory.Scan(app.Roots, includeMsix: false));
        public UninstallPlan Plan(AppEntry a) => new Uninstaller(app.Env).Plan(a);
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) =>
            new Uninstaller(app.Env).RunAsync(plan, started, stop, TimeSpan.FromSeconds(2));
        public RemovalVerdict Check(AppEntry a) => new Uninstaller(app.Env).Check(a);
        public Task<LeftoverScanResult> ScanAsync(AppEntry a) => Task.FromResult(new LeftoverScanner(app.Env).Scan(AppIdentity.From(a)));
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
            Task.FromResult(new Sweeply.Core.Cleaner(app.Env, new FakeTrasher(_bin)).CleanLeftovers(ids, scan, admin: false));
        public Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids)
        {
            AdminCleaned.Add(ids); // 관리자 항목은 무엇을 넘겼는지만 본다
            return Task.FromResult(new AdminCleanResult(AdminCleanStatus.Failed, null, "시험"));
        }
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
    }

    private static async Task ToggleOnLeftovers()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + FakeApp.SyncProductCode);
        var engine = new LeftoverEngine(app);
        var vm = new UninstallViewModel(engine);
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);
        var w = Show(new AppsUninstallPage(vm));
        await Settle(w);

        var scan = vm.Scan!;
        var parent = scan.Items.Single(i => i.Location == app.Local("Lumen Labs"));
        var child = scan.Items.Single(i => i.Location == app.Local(@"Lumen Labs\Lumen Notes"));
        var childKey = scan.Items.Single(i => i.IsRegistry && !i.RequiresAdmin && i.Display.EndsWith(@"\Lumen Labs\Lumen Notes"));
        var parentKey = scan.Items.Single(i => i.IsRegistry && i.Holds(childKey));
        void ScreenMatchesSelection()
        {
            foreach (var item in scan.Items) Assert.Equal(vm.Selection.Contains(item.Id) && vm.CanSelect(item), Box(w, item.Display).IsChecked);
        }
        ScreenMatchesSelection();

        await UiaToggle(w, child.Display);
        await UiaToggle(w, childKey.Display);
        foreach (var item in new[] { child, childKey, parent, parentKey }) Assert.DoesNotContain(item.Id, vm.Selection);
        ScreenMatchesSelection();
        await UiaToggle(w, parent.Display); // 다시 고르면 안의 항목도 함께
        Assert.Contains(child.Id, vm.Selection);
        ScreenMatchesSelection();
        await UiaToggle(w, child.Display);

        // 관리자 영역 모두 고르기: 켜기 → 끄기 → 켜기, 그리고 하나만 빼기
        const string all = "관리자 영역 모두 고르기";
        var admins = scan.Items.Where(i => i.RequiresAdmin && vm.CanSelect(i)).ToList();
        Assert.NotEmpty(admins);
        Assert.Empty(vm.SelectedAdminItems);
        await UiaToggle(w, all);
        Assert.Equal(admins.Count, vm.SelectedAdminItems.Count());
        ScreenMatchesSelection();
        await UiaToggle(w, all);
        Assert.Empty(vm.SelectedAdminItems);
        ScreenMatchesSelection();
        await UiaToggle(w, all);
        var skipped = admins[0];
        await UiaToggle(w, skipped.Display);
        ScreenMatchesSelection();

        var expected = vm.SelectedAdminItems.Select(i => i.Id).ToList();
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.True(File.Exists(app.Local(@"Lumen Labs\Lumen Notes\Cache\data_0")));
        Assert.True(app.KeyExists(Microsoft.Win32.RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Notes"));
        Assert.DoesNotContain(vm.Outcomes, o => o.Id == child.Id || o.Id == childKey.Id || o.Id == skipped.Id);
        Assert.Contains(vm.Outcomes, o => o.Done);
        foreach (var ids in engine.AdminCleaned) Assert.DoesNotContain(skipped.Id, ids);
        Assert.Equal(expected.Count, engine.AdminCleaned.Sum(ids => ids.Count));
        w.Close();
    }

    private static async Task ToggleOnSmartScan()
    {
        var engine = new FakeEngine
        {
            Junk = new JunkScanResult
            {
                ScannedAt = DateTimeOffset.Now,
                Items =
                [
                    FakeEngine.Item(JunkCategory.developerCaches, "npm", 3000),
                    FakeEngine.Item(JunkCategory.developerCaches, "nuget", 2000),
                    FakeEngine.Item(JunkCategory.tempFiles, "temp", 1000),
                    FakeEngine.Item(JunkCategory.systemItems, "wu", 500, Safety.infoOnly),
                ],
                Unreadable = [@"C:\Windows\Temp"],
            },
        };
        var vm = new SmartScanViewModel(engine, new FakeConfirm(true));
        var w = Show(new SmartScanPage(vm, new NoLinks()));
        await Settle(w);
        AssertControlsNamed(w, "scan(처음)");
        await vm.ScanAsync();
        await Settle(w);
        AssertControlsNamed(w, "scan(결과)");

        string Name(string id) => vm.AllItems.Single(i => i.Item.Name == id).Name;
        string Id(string name) => vm.AllItems.Single(i => i.Item.Name == name).Item.Id;
        await UiaToggle(w, Name("nuget"));
        await UiaToggle(w, $"{vm.Categories.Single(c => c.Category == JunkCategory.tempFiles).Title} 켜기");
        Assert.Equal([Id("npm")], vm.BuildPlan().ItemIds);
        Assert.False(Box(w, Name("temp")).IsChecked);
        Assert.True(await vm.RequestCleanAsync());
        Assert.Equal([Id("npm")], Assert.Single(engine.Cleaned));
        await Settle(w);
        AssertControlsNamed(w, "scan(완료)");

        engine.Junk = new JunkScanResult { ScannedAt = DateTimeOffset.Now, Items = [] };
        await vm.ScanAsync();
        await Settle(w);
        AssertControlsNamed(w, "scan(빈 상태)");
        engine.ScanError = new IOException("시험");
        await vm.ScanAsync();
        await Settle(w);
        AssertControlsNamed(w, "scan(실패)");
        w.Close();
    }

    /// <summary>단추 · 체크 · 스위치 모두 화면 읽기 프로그램이 읽을 이름이 있어야 한다</summary>
    private static void AssertControlsNamed(Window w, string page)
    {
        foreach (var b in Find<ButtonBase>(w).Where(b => b.IsVisible && b.TemplatedParent is null))
            Assert.False(string.IsNullOrWhiteSpace(UIElementAutomationPeer.CreatePeerForElement(b).GetName()), $"{page}: 이름 없는 단추({b.Content})");
    }

    private static async Task ToggleOnLargeFiles()
    {
        static LargeFile File(string name, long size) => new() { Id = $@"C:\Users\시험\{name}", Name = name, Path = $@"C:\Users\시험\{name}", Size = size };
        var engine = new FakeEngine
        {
            Large = new LargeFileScanResult
            {
                ScannedAt = DateTimeOffset.Now, Root = "%USERPROFILE%", MinimumSize = 0,
                Files = [File("a.iso", 3 * Sizes.GiB), File("b.iso", 2 * Sizes.GiB)],
            },
        };
        var vm = new LargeFilesViewModel(engine, new FakeConfirm(true)) { OtherDrives = () => [] };
        var w = Show(new LargeFilesPage(vm));
        await vm.ScanAsync();
        await Settle(w);
        await UiaToggle(w, "a.iso");
        await UiaToggle(w, "b.iso");
        await UiaToggle(w, "b.iso");
        Assert.True(await vm.RequestTrashAsync());
        Assert.Equal([@"C:\Users\시험\a.iso"], Assert.Single(engine.Trashed));
        w.Close();
    }

    private static async Task ToggleOnPcCare()
    {
        var engine = new FakePcCare();
        var startup = new StartupViewModel(engine);
        var w = Show(new StartupPage(startup));
        await startup.LoadAsync();
        await Settle(w);
        var discord = startup.All.Single(e => e.Name == "Discord");
        await UiaToggle(w, "Discord 끄기");
        await Until(() => !startup.Busy && engine.StartupCalls.Count == 1);
        Assert.Equal((discord.Item.Id, false), engine.StartupCalls[0]);
        await Settle(w);
        Assert.False(Box(w, "Discord 켜기").IsChecked); // 화면은 엔진이 바꾼 값 그대로
        await UiaToggle(w, "Discord 켜기");
        await Until(() => !startup.Busy && engine.StartupCalls.Count == 2);
        Assert.Equal((discord.Item.Id, true), engine.StartupCalls[1]);
        w.Close();

        var tasks = new ScheduledTasksViewModel(engine);
        w = Show(new TasksPage(tasks));
        await tasks.LoadAsync();
        await Settle(w);
        await UiaToggle(w, "GoogleUpdateTaskUser 끄기");
        await Until(() => !tasks.Busy && engine.TaskCalls.Count == 1);
        Assert.Equal((@"\GoogleUpdateTaskUser", false), engine.TaskCalls[0]);
        w.Close();
    }
}
