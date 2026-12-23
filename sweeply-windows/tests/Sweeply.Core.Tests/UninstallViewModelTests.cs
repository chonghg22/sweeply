using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.Core.Tests;

/// <summary>앱 제거 화면의 뷰모델 흐름(가짜 앱 · 가짜 휴지통).</summary>
public class UninstallViewModelTests
{
    private sealed class TestEngine(FakeApp app) : IUninstallEngine
    {
        private readonly string _bin = Path.Combine(app.Base, "bin");
        public Task<AppInventoryResult> ListAppsAsync() => Task.FromResult(AppInventory.Scan(app.Roots, includeMsix: false));
        public UninstallPlan Plan(AppEntry a) => new Uninstaller(app.Env).Plan(a);
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) =>
            new Uninstaller(app.Env).RunAsync(plan, started, stop, TimeSpan.FromSeconds(2));
        public RemovalVerdict Check(AppEntry a) => new Uninstaller(app.Env).Check(a);
        public Task<LeftoverScanResult> ScanAsync(AppEntry a) => Task.FromResult(new LeftoverScanner(app.Env).Scan(AppIdentity.From(a)));
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
            Task.FromResult(new Cleaner(app.Env, new FakeTrasher(_bin)).CleanLeftovers(ids, scan, admin: false));
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
    }

    [Fact]
    public async Task ConfirmationKeepsAdministratorItemsOutOfUserCleanup()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        var vm = new UninstallViewModel(new TestEngine(app));
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        Assert.True(vm.Plan!.CanRun);
        vm.AskUninstall();
        Assert.Equal(UninstallViewModel.Dialog.ConfirmUninstall, vm.OpenDialog);
        vm.CloseDialog();
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.List, vm.Stage);
        Assert.True(File.Exists(app.MainExe));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);

        // 기본 선택 = 정확히 일치 · 경고 없음 · 관리자 아님
        var scan = vm.Scan!;
        Assert.Equal(scan.DefaultSelection.Order(), vm.Selection.Order());
        Assert.DoesNotContain(vm.SelectedItems, i => i.RequiresAdmin || i.Confidence != LeftoverConfidence.exact);

        // 스캔 결과에 관리자 항목이 들어와도 사용자 정리 선택에 포함되지 않는다.
        var adminItem = scan.Items.First(i => i.RequiresAdmin && i.Kind == LeftoverKind.folder && i.Confidence == LeftoverConfidence.exact);
        vm.Toggle(adminItem.Id, true);
        Assert.DoesNotContain(adminItem.Id, vm.Selection);
        vm.AskClean();
        Assert.Equal(UninstallViewModel.Dialog.ConfirmClean, vm.OpenDialog);
        vm.CloseDialog();
        await vm.ConfirmCleanAsync();
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);
        Assert.Null(vm.UserReport);
        Assert.True(File.Exists(app.Roaming(@"Lumen Labs\Lumen Notes\settings.json")));
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.Equal(UninstallStage.Done, vm.Stage);
        Assert.All(vm.UserReport!.Outcomes, o => Assert.True(o.Done, o.Reason));
        Assert.True(Directory.Exists(adminItem.Location));
        Assert.True(File.Exists(vm.UserReport.BackupPath));
        // 고르지 않은 곳(이름만 비슷 · 함께 쓰는 곳)은 그대로
        Assert.True(File.Exists(app.Local(@"LumenUpdater\updater.ini")));
        Assert.Contains(vm.Untouched, i => i.Confidence == LeftoverConfidence.shared);
    }

    [Fact]
    public async Task UserReleaseGuidesMachineRemovalAndScansOnlyUserLeftovers()
    {
        string exe = FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");
        using var app = new FakeApp(exe);
        var user = app.Entry();
        const string key = "FixtureMachine";
        var location = app.Roots.UninstallKeyOf(AppSource.win32Machine64, key)!;
        using (var registration = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(location.SubKey))
        {
            registration.SetValue("DisplayName", "Fixture Machine");
            registration.SetValue("UninstallString", $"\"{exe}\"");
        }
        var machine = user with { Source = AppSource.win32Machine64, KeyName = key, Name = "Fixture Machine" };
        var preview = UninstallEngine.CreateForUser(app.Env);
        var plan = preview.Plan(machine);
        Assert.False(plan.CanRun);
        Assert.False(plan.RequiresAdmin);
        Assert.Contains("설정 › 앱", plan.Note); // 시험 폴더의 exe는 허용 위치가 아니라 안내만
        var blocked = await preview.RunAsync(plan with { Kind = UninstallKind.executable, Executable = exe }, null, TestContext.Current.CancellationToken);
        Assert.Equal(UninstallStatus.RequiresAdministrator, blocked.Status);
        Assert.True(File.Exists(app.MainExe));

        app.SimulateUninstall();
        var scan = await preview.ScanAsync(user);
        Assert.NotEmpty(scan.Items);
        Assert.DoesNotContain(scan.Items, item => item.RequiresAdmin);
    }

    /// <summary>목록만 있는 엔진(파일 · 레지스트리를 건드리지 않음)</summary>
    private sealed class ListEngine(params AppEntry[] apps) : IUninstallEngine
    {
        public Task<AppInventoryResult> ListAppsAsync() => Task.FromResult(new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = apps });
        public UninstallPlan Plan(AppEntry a) => new() { App = a, Kind = a.UninstallKind, DisplayCommand = "x", Executable = "x" };
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) => throw new NotSupportedException();
        public RemovalVerdict Check(AppEntry a) => RemovalVerdict.stillInstalled;
        public Task<LeftoverScanResult> ScanAsync(AppEntry a) => throw new NotSupportedException();
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => throw new NotSupportedException();
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
    }

    private static AppEntry App(string name, AppSource source = AppSource.win32User, UninstallKind kind = UninstallKind.executable) =>
        new() { Id = name, Name = name, Source = source, UninstallKind = kind };

    [Fact]
    public async Task SearchAndFilterNeverLeaveAHiddenAppSelected()
    {
        var vm = new UninstallViewModel(new ListEngine(App("Alpha"), App("Beta"), App("Beta Two"), App("Locked", kind: UninstallKind.none),
            App("Store", AppSource.msix, UninstallKind.msixPackage)));
        await vm.RefreshAsync();
        Assert.Equal("Alpha", vm.Selected!.Name);

        vm.AskUninstall();
        Assert.Equal(UninstallViewModel.Dialog.ConfirmUninstall, vm.OpenDialog);
        vm.SetSearch("beta"); // 고른 앱이 빠지면 보이는 첫 앱으로, 이전 앱을 묻던 확인 창은 닫는다
        Assert.Equal("Beta", vm.Selected!.Name);
        Assert.Equal("Beta", vm.Plan!.App.Name);
        Assert.Equal(UninstallViewModel.Dialog.None, vm.OpenDialog);

        vm.Select(vm.Apps.Single(a => a.Name == "Beta Two"));
        vm.SetSearch("beta t"); // 아직 보이면 그대로
        Assert.Equal("Beta Two", vm.Selected!.Name);
        vm.SetSearch("");
        Assert.Equal("Beta Two", vm.Selected!.Name);

        vm.SetSearch("없는 앱"); // 맞는 앱이 없으면 해제
        Assert.Null(vm.Selected);
        Assert.Null(vm.Plan);
        vm.AskUninstall();
        Assert.Equal(UninstallViewModel.Dialog.None, vm.OpenDialog);
        vm.SetSearch("locked"); // 제거할 수 없는 앱을 저절로 고르지 않는다
        Assert.Null(vm.Selected);
        vm.SetSearch("");
        Assert.Equal("Alpha", vm.Selected!.Name);

        vm.SetFilter(AppFilter.Store);
        Assert.Equal("Store", vm.Selected!.Name);
        await vm.RefreshAsync("Alpha"); // 다시 읽어도 보이지 않는 앱은 고르지 않는다
        Assert.Equal("Store", vm.Selected!.Name);
    }

    [Fact]
    public async Task SizeBeforeCleaningEqualsWhatIsMoved()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        // 같은 게시자의 다른 앱이 없어야 게시자 폴더도 이 앱 것(기본 선택)이 된다
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + FakeApp.SyncProductCode);
        var vm = new UninstallViewModel(new TestEngine(app));
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        // 게시자 폴더와 그 안의 앱 폴더가 둘 다 골라져 있다
        var parent = vm.SelectedItems.Single(i => i.Location == app.Local("Lumen Labs"));
        var child = vm.SelectedItems.Single(i => i.Location == app.Local(@"Lumen Labs\Lumen Notes"));
        Assert.True(child.Size >= 23000);
        long before = vm.SelectedBytes;
        var low = vm.SelectedItems.Single(i => i.Location == app.P(@"AppData\LocalLow\Lumen Labs\Lumen Notes")); // LocalLow의 게시자 폴더도 골라져 있다
        Assert.Equal(vm.SelectedItems.Where(i => !i.IsRegistry).Sum(i => i.Size) - child.Size - low.Size, before);
        vm.Toggle(parent.Id, false); // 부모만 빼면 자식은 그대로
        Assert.Equal(before - parent.Size + child.Size, vm.SelectedBytes);
        vm.Toggle(parent.Id, true);
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.All(vm.Outcomes, o => Assert.True(o.Done, o.Reason));
        Assert.Equal(before, vm.UserReport!.TrashedBytes);
    }

    /// <summary>같은 게시자의 다른 앱이 없는 가짜 앱을 제거한 상태(게시자 폴더 · 키도 이 앱 것)</summary>
    private static async Task<UninstallViewModel> Leftovers(FakeApp app)
    {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + FakeApp.SyncProductCode);
        var vm = new UninstallViewModel(new TestEngine(app));
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        return vm;
    }

    [Fact]
    public async Task UncheckedChildIsNeverMovedWithItsCheckedParent()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        var vm = await Leftovers(app);
        var parent = vm.SelectedItems.Single(i => i.Location == app.Local("Lumen Labs"));
        var child = vm.SelectedItems.Single(i => i.Location == app.Local(@"Lumen Labs\Lumen Notes"));
        long before = vm.SelectedBytes;

        vm.Toggle(child.Id, false); // 안의 항목을 빼면 상위 체크도 빠진다(화면에 그대로 보인다)
        Assert.DoesNotContain(parent.Id, vm.Selection);
        Assert.Equal(before - parent.Size, vm.SelectedBytes);
        vm.Toggle(parent.Id, true); // 상위를 다시 고르면 안의 항목도 함께 골라진다
        Assert.Contains(child.Id, vm.Selection);
        Assert.Equal(before, vm.SelectedBytes);

        vm.Toggle(child.Id, false);
        long shown = vm.SelectedBytes;
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.True(File.Exists(app.Local(@"Lumen Labs\Lumen Notes\Cache\data_0")));
        Assert.DoesNotContain(vm.Outcomes, o => o.Id == parent.Id || o.Id == child.Id);
        Assert.All(vm.Outcomes, o => Assert.True(o.Done, o.Reason));
        Assert.Equal(shown, vm.UserReport!.TrashedBytes);
        Assert.Contains(vm.Untouched, i => i.Id == child.Id);
    }

    [Fact]
    public async Task CleanerRefusesAParentHoldingAnUnselectedItemEvenIfAsked()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        var vm = await Leftovers(app);
        var scan = vm.Scan!;
        // 화면을 거치지 않고 상위 폴더 · 상위 키만 골라 보낸다
        var folder = scan.Items.Single(i => i.Location == app.Local("Lumen Labs"));
        var childKey = scan.Items.Single(i => i.IsRegistry && !i.RequiresAdmin && i.Display.EndsWith(@"\Lumen Labs\Lumen Notes"));
        var key = scan.Items.Single(i => i.IsRegistry && i.Holds(childKey));
        var low = scan.Items.Single(i => i.Location == app.P(@"AppData\LocalLow\Lumen Labs\Lumen Notes"));
        var report = new Cleaner(app.Env, new FakeTrasher(Path.Combine(app.Base, "bin2")))
            .CleanLeftovers(new HashSet<string> { folder.Id, key.Id, low.Id }, scan, admin: false);
        foreach (var id in new[] { folder.Id, key.Id })
        {
            var o = report.Outcomes.Single(x => x.Id == id);
            Assert.False(o.Done);
            Assert.Contains("안에 정리하지 않는 항목", o.Reason);
        }
        Assert.True(report.Outcomes.Single(x => x.Id == low.Id).Done); // 다른 고른 항목은 정리한다
        Assert.True(File.Exists(app.Local(@"Lumen Labs\Lumen Notes\Cache\data_0")));
        Assert.True(app.KeyExists(Microsoft.Win32.RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Notes"));
        Assert.Null(report.BackupPath);
    }

    [Fact]
    public void DefaultSelectionSkipsParentsHoldingAnItemThatIsNotPicked()
    {
        static LeftoverItem Item(string path, LeftoverConfidence c = LeftoverConfidence.exact) => new()
            { Id = path, Kind = LeftoverKind.folder, Location = path, Display = path, Confidence = c, Reason = "" };
        var scan = new LeftoverScanResult
        {
            App = new AppIdentity { Name = "App" }, ScannedAt = DateTimeOffset.Now, Verdict = RemovalVerdict.removed,
            Items = [Item(@"C:\x\Pub"), Item(@"C:\x\Pub\App"), Item(@"C:\x\Pub\App Helper", LeftoverConfidence.nameOnly), Item(@"C:\x\Pub2")],
        };
        Assert.Equal([@"C:\x\Pub2", @"C:\x\Pub\App"], scan.DefaultSelection.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void BlockedParentsDoNotSwallowTheirChildrenInTheSize()
    {
        static LeftoverItem Item(string path, long size, string? blocked = null, LeftoverKind kind = LeftoverKind.folder) => new()
        {
            Id = path, Kind = kind, Location = path, Display = path, Confidence = LeftoverConfidence.exact, Reason = "", Size = size, Blocked = blocked,
        };
        var parent = Item(@"C:\x\Pub", 100);
        var child = Item(@"C:\x\pub\App", 60);
        var similar = Item(@"C:\x\Pub2", 7);
        var key = Item(@"HKCU\Software\Pub", 999, kind: LeftoverKind.registryKey);
        Assert.Equal(107, LeftoverSizes.Total([child, parent, similar, key]));
        Assert.Equal(67, LeftoverSizes.Total([child, parent with { Blocked = "막힘" }, similar, key]));
    }

    [Fact]
    public void UacGuideNamesMatchTheHelperExe()
    {
        string exe = FakeApp.BuiltExe(@"src\Sweeply.Elevate", Sweeply.Core.Elevation.HelperLauncher.HelperFileName);
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
        Assert.Equal(UacGuide.Description, info.FileDescription);
        Assert.Equal(UacGuide.FileName, Path.GetFileNameWithoutExtension(exe));
        Assert.Contains(UacGuide.FileName, UacGuide.HowToCheck);
        Assert.Contains(UacGuide.Description, UacGuide.HowToCheck);
        Assert.Contains("알 수 없음", UacGuide.HowToCheck);
    }

    [Fact]
    public async Task GuidanceOnlyAppsCannotBeStarted()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", @"cmd.exe /c rd /s /q C:\");
        var vm = new UninstallViewModel(new TestEngine(app));
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        Assert.False(vm.Plan!.CanRun);
        vm.AskUninstall();
        Assert.Equal(UninstallViewModel.Dialog.None, vm.OpenDialog);
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.List, vm.Stage);
        Assert.True(File.Exists(app.MainExe));
    }
}
