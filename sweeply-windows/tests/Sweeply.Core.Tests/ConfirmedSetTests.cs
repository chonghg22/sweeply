using Microsoft.Win32;
using Sweeply.Core.Elevation;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.Core.Tests;

/// <summary>
/// 사용자가 확인한 것만 정리하는지(PR #21 리뷰의 재현 시험). 임시 폴더의 가짜 앱 · HKCU 시험 키 · 가짜 휴지통만 쓰고,
/// 관리자 도우미는 UAC 없이 같은 서비스를 이 프로세스에서 부른다.
/// </summary>
public class ConfirmedSetTests
{
    private static FakeApp App() => new(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));

    private static void Write(string path, string text = "keep")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>같은 게시자의 다른 앱(Lumen Sync) 없이, Lumen Notes를 제거한 상태</summary>
    private static AppIdentity RemovedAlone(FakeApp app)
    {
        Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + FakeApp.SyncProductCode);
        var identity = AppIdentity.From(app.Entry());
        app.SimulateUninstall();
        return identity;
    }

    private static FakeTrasher Bin(FakeApp app) => new(Path.Combine(app.Base, "bin"));

    private sealed class Engine(FakeApp app) : IUninstallEngine
    {
        private readonly InProcessAdminHelper _helper = new(new ElevatedService(app.Env, null, Bin(app)));
        public int UserCleans { get; private set; }
        public bool AdminAvailable => true;
        public Task<AppInventoryResult> ListAppsAsync() => Task.FromResult(AppInventory.Scan(app.Roots, includeMsix: false));
        public UninstallPlan Plan(AppEntry a) => new Uninstaller(app.Env).Plan(a);
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) =>
            new Uninstaller(app.Env).RunAsync(plan, started, stop, TimeSpan.FromSeconds(2));
        public RemovalVerdict Check(AppEntry a) => new Uninstaller(app.Env).Check(a);
        public Task<LeftoverScanResult> ScanAsync(AppEntry a) => ScanAllAsync(a, false);
        public Task<LeftoverScanResult> ScanAllAsync(AppEntry a, bool broken) =>
            Task.FromResult(new LeftoverScanner(app.Env).Scan(AppIdentity.From(a), new LeftoverScanner.Options { BrokenApp = broken }));
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids)
        {
            UserCleans++;
            return Task.FromResult(new Cleaner(app.Env, Bin(app)).CleanLeftovers(ids, scan, admin: false));
        }
        public Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => _helper.CleanAsync(scan, ids);
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
    }

    private static async Task<(UninstallViewModel Vm, Engine Engine)> Leftovers(FakeApp app)
    {
        var engine = new Engine(app);
        var vm = new UninstallViewModel(engine);
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);
        return (vm, engine);
    }

    // ---- 1. 확인한 뒤 판정이 바뀐 항목 ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FolderWhoseJudgementChangedAfterConfirmationIsKept(bool admin)
    {
        using var app = App();
        var identity = RemovedAlone(app);
        string folder = admin ? Path.Combine(app.ProgramData, "Lumen Labs") : app.Local("Lumen Labs");
        var scan = new LeftoverScanner(app.Env).Scan(identity);
        var item = scan.Items.Single(i => i.Location == folder);
        Assert.Equal(LeftoverConfidence.exact, item.Confidence);
        var ids = scan.Items.Where(i => i == item || item.Holds(i)).Select(i => i.Id).ToHashSet();

        string added = Path.Combine(folder, "New App", "work.db"); // 확인한 뒤 다른 앱의 데이터가 생김
        Write(added);
        var report = admin
            ? (await new InProcessAdminHelper(new ElevatedService(app.Env, null, Bin(app))).CleanAsync(scan, ids, TestContext.Current.CancellationToken)).Report!
            : new Cleaner(app.Env, Bin(app)).CleanLeftovers(ids, scan, admin: false);

        Assert.True(File.Exists(added));
        var outcome = report.Outcomes.Single(o => o.Id == item.Id);
        Assert.False(outcome.Done);
        Assert.Contains("판정이 바뀌었어요", outcome.Reason);
        Assert.True(report.Outcomes.Single(o => o.Id != item.Id).Done); // 판정이 그대로인 앱 폴더는 정리한다
    }

    // ---- 3. 확인 창이 열린 뒤의 변경 ----

    [Fact]
    public async Task ConfirmationCleansOnlyWhatItWasOpenedWith()
    {
        using var app = App();
        Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\" + FakeApp.SyncProductCode);
        var (vm, engine) = await Leftovers(app);
        var child = vm.Scan!.Items.Single(i => i.Location == app.Local(@"Lumen Labs\Lumen Notes"));
        vm.Toggle(child.Id, false);
        vm.AskClean();
        int before = vm.SelectedItems.Count();

        // 확인 창 뒤에서 다시 골라도 정리 대상은 그대로다
        vm.Toggle(child.Id, true);
        vm.ToggleAdminGroup(true);
        Assert.Equal(before, vm.SelectedItems.Count());

        // 다시 찾으면(선택이 기본값으로 돌아간다) 확인 창이 닫혀 그대로 승인되지 않는다
        await vm.ScanAsync();
        Assert.Equal(UninstallViewModel.Dialog.None, vm.OpenDialog);
        await vm.ConfirmCleanAsync();
        Assert.Equal(0, engine.UserCleans);
        Assert.True(Directory.Exists(child.Location));

        vm.Toggle(child.Id, false);
        vm.AskClean();
        vm.Toggle(child.Id, true);
        await vm.ConfirmCleanAsync();
        Assert.Equal(UninstallStage.Done, vm.Stage);
        Assert.True(File.Exists(Path.Combine(child.Location, "Cache", "data_0")));
        Assert.DoesNotContain(vm.Outcomes, o => o.Id == child.Id);
    }

    [Fact]
    public async Task UninstallConfirmationClosesWhenAnotherAppIsSelectedBehindIt()
    {
        using var app = App();
        var vm = new UninstallViewModel(new Engine(app));
        await vm.RefreshAsync();
        var notes = vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode);
        vm.Select(notes);
        vm.AskUninstall();
        vm.Recheck(); // 같은 앱을 다시 확인하는 것은 괜찮다
        Assert.Equal(UninstallViewModel.Dialog.ConfirmUninstall, vm.OpenDialog);
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.SyncProductCode));
        Assert.Equal(UninstallViewModel.Dialog.None, vm.OpenDialog);
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.List, vm.Stage);
    }

    // ---- 4. 안에 든 동기화 폴더 · 알려진 폴더 ----

    [Theory]
    [InlineData("cloud")]
    [InlineData("known")]
    public void FolderHoldingASyncOrKnownFolderIsNeverMovedWhole(string kind)
    {
        using var app = App();
        var identity = RemovedAlone(app);
        string inner = app.Roaming(@"Lumen Labs\Lumen Notes\Data\MySync");
        Write(Path.Combine(inner, "doc.txt"));
        var locations = kind == "cloud" ? app.Locations with { CloudRoots = [.. app.Locations.CloudRoots, inner.ToUpperInvariant()] }
            : app.Locations with { KnownFolders = [.. app.Locations.KnownFolders, inner.ToUpperInvariant()] };
        var env = app.Env with { User = locations };
        string folder = app.Roaming(@"Lumen Labs\Lumen Notes");

        // 등록하기 전의 결과를 들고 있어도(확인한 뒤 등록됨) 정리 단계에서 거부한다
        var before = new LeftoverScanner(app.Env).Scan(identity);
        var item = before.Items.Single(i => i.Location == folder);
        var report = new Cleaner(env, Bin(app)).CleanLeftovers(new HashSet<string> { item.Id }, before, admin: false);
        Assert.False(report.Outcomes.Single().Done);
        Assert.True(File.Exists(Path.Combine(inner, "doc.txt")));

        var scan = new LeftoverScanner(env).Scan(identity);
        Assert.DoesNotContain(scan.Items, i => i.Kind == LeftoverKind.folder && PathSyntax.IsSameOrUnder(inner, i.Location));
        Assert.Contains(scan.Skipped, s => s.Display == @"%APPDATA%\Lumen Labs\Lumen Notes" && s.Reason.Contains("동기화 폴더"));
        Assert.False(env.FileGuard(admin: false).Check(Path.Combine(folder, "Data")).Ok);
        Assert.True(env.FileGuard(admin: false).Check(Path.Combine(folder, "settings.json")).Ok);
        Assert.True(env.FileGuard(admin: false).Check(app.Local(@"Lumen Labs\Lumen Notes")).Ok);
    }

    [Fact]
    public void ARegisteredSyncFolderThatNoLongerExistsDoesNotBlockCleanup()
    {
        using var app = App();
        var env = app.Env with { User = app.Locations with { CloudRoots = [app.Roaming(@"Lumen Labs\Lumen Notes\Gone")] } };
        Assert.True(env.FileGuard(admin: false).Check(app.Roaming(@"Lumen Labs\Lumen Notes")).Ok);
    }

    // ---- 5. 게시자 공용 폴더 안의 다른 앱 데이터 ----

    [Fact]
    public async Task PublisherFolderHoldingAnotherInstalledAppsDataIsBlocked()
    {
        using var app = App(); // Lumen Sync가 아직 설치돼 있다
        string sync = Path.Combine(app.ProgramData, @"Lumen Labs\Lumen Sync\db.sqlite");
        string roamingSync = app.Roaming(@"Lumen Labs\Lumen Sync\sync.json");
        string syncKey = app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Sync";
        Write(sync);
        using (var k = Registry.CurrentUser.CreateSubKey(syncKey)) k.SetValue("Account", "me");
        var (vm, _) = await Leftovers(app);
        var scan = vm.Scan!;
        var parents = scan.Items.Where(i => i.Location == Path.Combine(app.ProgramData, "Lumen Labs") || i.Location == app.Roaming("Lumen Labs")
                                            || i.IsRegistry && i.Display.EndsWith(@"\Lumen Labs")).ToList();
        Assert.Equal(4, parents.Count);

        vm.ToggleAdminGroup(true);
        foreach (var p in parents) vm.Toggle(p.Id, true); // 직접 골라도
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.Equal(UninstallStage.Done, vm.Stage);
        Assert.True(File.Exists(sync));
        Assert.True(File.Exists(roamingSync));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, syncKey));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Sync"));
        Assert.All(parents, p => Assert.Contains("Lumen Sync", p.Blocked));
        // 이 앱 것은 따로 정리된다
        Assert.False(Directory.Exists(Path.Combine(app.ProgramData, @"Lumen Labs\Lumen Notes")));

        // 화면을 거치지 않고 상위만 보내도 거부한다
        var forged = scan with { Items = scan.Items.Select(i => i with { Blocked = null }).ToList() };
        var user = parents.Where(p => !p.RequiresAdmin).Select(p => p.Id).ToHashSet();
        Assert.All(new Cleaner(app.Env, Bin(app)).CleanLeftovers(user, forged, admin: false).Outcomes, o => Assert.False(o.Done));
        Assert.True(File.Exists(roamingSync));
    }

    [Fact]
    public async Task SelectAllAdminItemsPicksOnlyCertainOnes()
    {
        using var app = App(); // 관리자 영역의 게시자 폴더 · 키에는 이 앱 것만 있지만 같은 게시자의 앱이 설치돼 있어 '함께 쓰는 곳'이다
        Directory.CreateDirectory(Path.Combine(app.ProgramData, "LumenNotesHelper"));
        var (vm, _) = await Leftovers(app);
        vm.ToggleAdminGroup(true);
        Assert.NotEmpty(vm.SelectedAdminItems);
        Assert.All(vm.SelectedAdminItems, i => Assert.True(i.Confidence == LeftoverConfidence.exact && i.Warning is null, i.Display));
        Assert.Contains(vm.Scan!.Items, i => i.RequiresAdmin && i.Confidence == LeftoverConfidence.shared && vm.CanSelect(i));
        vm.ToggleAdminGroup(false);
        Assert.Empty(vm.SelectedAdminItems);
    }

    [Fact]
    public void AppNamedLikeItsPublisherDoesNotTakeSiblingAppsAlong()
    {
        using var app = App();
        // 앱 이름 = 게시자 이름: 게시자 폴더가 '앱 이름 일치'로 잡히지만 그 안에 설치된 Lumen Sync의 데이터가 있다
        var scan = new LeftoverScanner(app.Env).Scan(new AppIdentity
        {
            Name = "Lumen Labs", Publisher = FakeApp.Publisher, Source = AppSource.win32User, KeyName = "Gone",
        });
        var folder = scan.Items.Single(i => i.Location == app.Roaming("Lumen Labs"));
        var key = scan.Items.Single(i => i.IsRegistry && !i.RequiresAdmin && i.Display.EndsWith(@"\Lumen Labs"));
        Assert.Contains("다른 설치된 앱", folder.Blocked);
        Assert.Contains("다른 설치된 앱", key.Blocked);
        Assert.DoesNotContain(folder.Id, scan.DefaultSelection);
    }

    // ---- 6. 고장 난 앱 정리: 앱 본체 ----

    [Fact]
    public async Task BrokenAppThatStillRunsIsNotPickedByDefault()
    {
        using var app = App();
        using (var k = Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", $"\"{Path.Combine(app.InstallDir, "gone.exe")}\"");
        var vm = new UninstallViewModel(new Engine(app));
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
        vm.AskCleanBroken();
        await vm.StartBrokenCleanupAsync();
        var body = vm.Scan!.Items.Single(i => i.Location == app.InstallDir);
        Assert.DoesNotContain(body.Id, vm.Selection);
        Assert.Contains("실행될 수 있어요", body.Warning);
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.True(File.Exists(app.MainExe));

        // 실행 파일이 없으면 예전처럼 기본으로 고른다
        File.Delete(app.MainExe);
        await vm.ScanAsync();
        Assert.Contains(vm.Scan!.Items.Single(i => i.Location == app.InstallDir).Id, vm.Selection);
    }

    // ---- 8. 스캔한 뒤 바뀐 큰 파일 ----

    [Fact]
    public void LargeFileReplacedAfterTheScanIsNotMoved()
    {
        using var fp = new FakeProfile();
        string replaced = fp.Write(fp.P(@"Downloads\a.iso"), "old image"), same = fp.Write(fp.P(@"Downloads\b.iso"), "same image");
        string touched = fp.Write(fp.P(@"Downloads\c.iso"), "0123456789");
        var scan = new LargeFileScanner(fp.Locations, minimumSize: 1).Scan();
        File.Delete(replaced);
        File.WriteAllText(replaced, "a different, newer document");
        File.WriteAllText(touched, "9876543210"); // 크기는 같고 내용 · 수정 시각만 다름
        File.SetLastWriteTimeUtc(touched, DateTime.UtcNow.AddMinutes(1));
        var report = new Cleaner(fp.Locations, new FakeTrasher(fp.Area.Dir("bin")))
            .MoveToRecycleBin(scan.Files.Select(f => f.Id).ToHashSet(), scan);
        Assert.True(File.Exists(replaced));
        Assert.True(File.Exists(touched));
        Assert.False(File.Exists(same));
        Assert.Equal(2, report.SkippedItems.Count(s => s.Reason.Contains("바뀐 파일")));
    }
}
