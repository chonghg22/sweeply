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
