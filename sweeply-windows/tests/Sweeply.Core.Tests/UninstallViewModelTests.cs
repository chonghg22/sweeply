using Sweeply.Core.Elevation;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.Core.Tests;

/// <summary>앱 제거 화면의 뷰모델 흐름(가짜 앱 · 가짜 휴지통 · UAC 거절 흉내).</summary>
public class UninstallViewModelTests
{
    private sealed class TestEngine(FakeApp app, Func<string, LaunchedProcess> launch) : IUninstallEngine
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
        public Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
            new ElevationClient(launch, ElevationPipe.AdminOnlySddl).CleanAsync(scan, ids);
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
    }

    [Fact]
    public async Task FlowDefaultsAndDeclinedUac()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        var vm = new UninstallViewModel(new TestEngine(app, _ => throw new LaunchDeclinedException()));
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

        // 관리자 항목 하나를 고르고 정리 — UAC 거절 → 사용자 항목만 정리, 관리자 항목은 건너뜀으로 남는다
        var adminItem = scan.Items.First(i => i.RequiresAdmin && i.Kind == LeftoverKind.folder && i.Confidence == LeftoverConfidence.exact);
        vm.Toggle(adminItem.Id, true);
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
        Assert.Equal(AdminCleanStatus.Declined, vm.AdminResult!.Status);
        Assert.Equal([adminItem.Id], vm.AdminSkipped.Select(i => i.Id));
        Assert.All(vm.UserReport!.Outcomes, o => Assert.True(o.Done, o.Reason));
        Assert.True(Directory.Exists(adminItem.Location));
        Assert.Single(vm.BackupPaths);
        // 고르지 않은 곳(이름만 비슷 · 함께 쓰는 곳)은 그대로
        Assert.True(File.Exists(app.Local(@"LumenUpdater\updater.ini")));
        Assert.Contains(vm.Untouched, i => i.Confidence == LeftoverConfidence.shared);
    }

    [Fact]
    public async Task UserPreviewKeepsMachineUninstallAndAdminCleanupOutOfTheEngine()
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
        var preview = UninstallEngine.CreateUserPreview(app.Env);
        var plan = new Uninstaller(app.Env).Plan(machine);
        Assert.True(plan.CanRun);
        Assert.False(preview.Plan(machine).CanRun);
        Assert.Equal(UninstallStatus.Failed, (await preview.RunAsync(plan, null, TestContext.Current.CancellationToken)).Status);
        Assert.True(File.Exists(app.MainExe));

        app.SimulateUninstall();
        var scan = await preview.ScanAsync(user);
        Assert.NotEmpty(scan.Items);
        Assert.DoesNotContain(scan.Items, item => item.RequiresAdmin);
        var admin = await preview.CleanAdminAsync(scan, new HashSet<string>());
        Assert.Equal(AdminCleanStatus.Failed, admin.Status);
        Assert.Null(admin.Report);
    }

    [Fact]
    public async Task GuidanceOnlyAppsCannotBeStarted()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", @"cmd.exe /c rd /s /q C:\");
        var vm = new UninstallViewModel(new TestEngine(app, _ => throw new LaunchDeclinedException()));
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
