using Microsoft.Win32;
using Sweeply.Core.Elevation;
using Sweeply.Core.Native;
using Sweeply.TestKit;

namespace Sweeply.Core.Tests;

/// <summary>
/// 보호할 곳(다른 앱의 설치 위치 · 동기화 폴더 · 알려진 폴더)이 다른 꼴로 등록돼 있어도 지키는지(PR #24 리뷰의 재현 시험).
/// 임시 폴더의 가짜 앱 · HKCU 시험 키 · 가짜 휴지통만 쓴다.
/// </summary>
public class RegisteredPathTests
{
    private static FakeApp App() => new(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
    private static FakeTrasher Bin(FakeApp app) => new(Path.Combine(app.Base, "bin"));

    private static string Write(string path, string text = "keep")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Uninstall(string key) => @"\Microsoft\Windows\CurrentVersion\Uninstall\" + key;

    private static AppIdentity Removed(FakeApp app, bool alone = false)
    {
        if (alone) Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + Uninstall(FakeApp.SyncProductCode));
        var identity = AppIdentity.From(app.Entry());
        app.SimulateUninstall();
        return identity;
    }

    private static void Install(FakeApp app, string name, string? location, string uninstaller)
    {
        using var k = Registry.CurrentUser.CreateSubKey(app.Roots.UserSoftware + Uninstall(name));
        k.SetValue("DisplayName", name);
        k.SetValue("Publisher", "Zebra");
        if (location is not null) k.SetValue("InstallLocation", location);
        k.SetValue("UninstallString", uninstaller);
    }

    private static LeftoverScanResult Scan(FakeApp app, AppIdentity id) => new LeftoverScanner(app.Env).Scan(id);

    /// <summary>같은 폴더를 다른 꼴로 적은 경로. 다 쓰면 subst를 푼다.</summary>
    private sealed class Spelling : IDisposable
    {
        public string Path { get; }
        private readonly string? _letter;

        public Spelling(string form, string folder, string scratch)
        {
            string link = System.IO.Path.Combine(scratch, "link-" + Guid.NewGuid().ToString("N")[..6]);
            string parent = System.IO.Path.GetDirectoryName(folder)!, name = System.IO.Path.GetFileName(folder);
            switch (form)
            {
                case "case": Path = folder.ToUpperInvariant(); break;
                case "slash": Path = folder.Replace('\\', '/'); break;
                case "dots": Path = parent + @"\.\x\..\" + name + @"\\"; break;
                case "extended": Path = @"\\?\" + folder; break;
                case "quoted": Path = "\"" + folder + "\\\""; break;
                case "short":
                    Path = Win32.ShortPath(folder) ?? folder;
                    if (string.Equals(System.IO.Path.GetFileName(Path), name, StringComparison.OrdinalIgnoreCase)) Assert.Skip("이 볼륨은 8.3 이름을 만들지 않음");
                    break;
                case "volume": Path = Win32.VolumeGuidPath(PathSyntax.DriveRoot(folder)) + folder[3..]; break;
                case "junction": Links.Junction(link, folder); Path = link; break;
                case "junction-chain":
                    Links.Junction(link, folder);
                    Links.Junction(link + "-2", link);
                    Path = link + "-2";
                    break;
                case "parent-junction": Links.Junction(link, parent); Path = System.IO.Path.Combine(link, name); break;
                case "subst":
                    for (char c = 'Z'; c > 'H' && _letter is null; c--)
                        if (!Directory.Exists(c + @":\") && Links.Run("subst.exe", $"{c}:", folder).ExitCode == 0) _letter = c + ":";
                    if (_letter is null) Assert.Skip("subst로 쓸 드라이브 문자가 없음");
                    Path = _letter + @"\";
                    break;
                default: Path = folder; break;
            }
        }

        public void Dispose() { if (_letter is not null) Links.Run("subst.exe", _letter, "/D"); }
    }

    // ---- 중간 1. 다른 앱의 설치 위치 ----

    public static TheoryData<string> Forms => ["plain", "case", "slash", "dots", "extended", "quoted", "short", "volume", "junction", "junction-chain", "parent-junction", "subst"];

    [Theory]
    [MemberData(nameof(Forms))]
    public void AnotherAppInsideTheFolderIsKeptHoweverItsLocationIsSpelled(string form)
    {
        using var app = App();
        var id = Removed(app);
        string other = Path.Combine(app.InstallDir, "Other Product Folder");
        string exe = Write(Path.Combine(other, "zebra.exe"));
        using var spelled = new Spelling(form, other, app.Base);
        Install(app, "Zebra Painter", spelled.Path, "msiexec-like.cmd /x"); // 해석할 수 없는 명령 = 살아 있음, 위치는 InstallLocation만으로 안다

        var scan = Scan(app, id);
        var folder = scan.Items.Single(i => i.Location == app.InstallDir);
        Assert.Contains("Zebra Painter", folder.Blocked);
        Assert.DoesNotContain(folder.Id, scan.DefaultSelection);
        new Cleaner(app.Env, Bin(app)).CleanLeftovers(scan.DefaultSelection.Append(folder.Id).ToHashSet(), scan, admin: false);
        Assert.True(File.Exists(exe));
        Assert.False(Directory.Exists(app.Local(@"Lumen Labs\Lumen Notes"))); // 다른 흔적은 그대로 정리한다
    }

    [Theory]
    [InlineData("slash")]
    [InlineData("short")]
    [InlineData("junction")]
    [InlineData("subst")]
    public void AnotherAppKnownOnlyByItsUninstallerIsKept(string form)
    {
        using var app = App();
        var id = Removed(app);
        string other = Path.Combine(app.InstallDir, "Other Product Folder");
        string exe = Write(Path.Combine(other, "unins.exe"));
        using var spelled = new Spelling(form, other, app.Base);
        Install(app, "Zebra Painter", null, $"\"{spelled.Path.TrimEnd('\\', '/')}{(form == "slash" ? "/" : "\\")}unins.exe\" /S");
        var scan = Scan(app, id);
        Assert.Contains("Zebra Painter", scan.Items.Single(i => i.Location == app.InstallDir).Blocked);
        new Cleaner(app.Env, Bin(app)).CleanLeftovers(scan.DefaultSelection, scan, admin: false);
        Assert.True(File.Exists(exe));
    }

    [Theory]
    [InlineData("slash")]
    [InlineData("junction")]
    public async Task AdminHelperKeepsAnotherAppToo(string form)
    {
        using var app = App();
        var id = Removed(app);
        string mine = Path.Combine(app.ProgramFiles, "Lumen Notes"), other = Path.Combine(mine, "Other Product Folder");
        string exe = Write(Path.Combine(other, "zebra.exe"));
        var before = Scan(app, id); // 그 앱이 등록되기 전에 본 결과를 보내도
        using var spelled = new Spelling(form, other, app.Base);
        Install(app, "Zebra Painter", spelled.Path, "msiexec-like.cmd /x");
        var item = before.Items.Single(i => i.Location == mine);
        Assert.Null(item.Blocked);
        await new InProcessAdminHelper(new ElevatedService(app.Env, null, Bin(app))).CleanAsync(before, new HashSet<string> { item.Id }, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(exe));
        Assert.Contains("Zebra Painter", Scan(app, id).Items.Single(i => i.Location == mine).Blocked);
    }

    [Theory]
    [InlineData(@"Zebra\Painter")]
    [InlineData(@"C:Zebra")]
    [InlineData(@"\\localhost\C$\Zebra")]
    [InlineData(@"\\?\GLOBALROOT\Device\Nowhere\Zebra")]
    [InlineData(@"C:\Zebra|Painter")]
    public void AnAppWhoseLocationCannotBeResolvedLeavesFoldersUnselected(string location)
    {
        using var app = App();
        var id = Removed(app);
        Install(app, "Zebra Painter", location, "msiexec-like.cmd /x");
        var scan = Scan(app, id);
        Assert.DoesNotContain(scan.Items, i => i.Kind == LeftoverKind.folder && scan.DefaultSelection.Contains(i.Id));
        Assert.Contains("Zebra Painter", scan.Items.Single(i => i.Location == app.InstallDir).Warning);
        Assert.Contains(scan.Items, i => i.Kind != LeftoverKind.folder && scan.DefaultSelection.Contains(i.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"\\fileserver\apps\Zebra")]
    [InlineData(@"C:\No Such Folder 7f3a\Zebra")]
    public void AnAppInstalledElsewhereChangesNothing(string? location)
    {
        using var app = App();
        var id = Removed(app);
        var before = Scan(app, id).DefaultSelection;
        Install(app, "Zebra Painter", location, "msiexec-like.cmd /x");
        Assert.Equal(before.Order(), Scan(app, id).DefaultSelection.Order());
    }

    [Fact]
    public void ServiceRegisteredThroughAJunctionStillBlocksTheFolder()
    {
        using var app = App();
        var id = Removed(app);
        Write(Path.Combine(app.InstallDir, "svc.exe"));
        string link = Path.Combine(app.Base, "svc-link");
        Links.Junction(link, app.InstallDir);
        var env = app.Env with { Services = () => [new ServiceImage("LumenSvc", Path.Combine(link, "svc.exe"))] };
        var scan = new LeftoverScanner(env).Scan(id);
        Assert.Equal(["LumenSvc"], scan.RegisteredServices);
        Assert.NotNull(scan.Items.Single(i => i.Location == app.InstallDir).Blocked);
    }

    // ---- 중간 2. 동기화 폴더 · 알려진 폴더 ----

    public static TheoryData<string, string> ProtectedForms
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var kind in new[] { "cloud", "known" })
                foreach (string form in new[] { "plain", "case", "slash", "dots", "extended", "quoted", "short", "volume", "junction", "junction-chain", "parent-junction", "subst" })
                    data.Add(kind, form);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ProtectedForms))]
    public void SyncAndKnownFoldersAreKeptHoweverTheyAreSpelled(string kind, string form)
    {
        using var app = App();
        var id = Removed(app, alone: true);
        string folder = app.Roaming(@"Lumen Labs\Lumen Notes"), inner = Path.Combine(folder, "My Sync Folder");
        string doc = Write(Path.Combine(inner, "doc.txt"));
        using var spelled = new Spelling(form, inner, app.Base);
        var locations = kind == "cloud" ? app.Locations with { CloudRoots = [.. app.Locations.CloudRoots, spelled.Path] }
            : app.Locations with { KnownFolders = [.. app.Locations.KnownFolders, spelled.Path] };
        var env = app.Env with { User = locations };
        var guard = env.FileGuard(admin: false);
        Assert.Equal(PathRejection.HoldsProtected, guard.Check(folder).Rejection);
        Assert.Equal(PathRejection.HoldsProtected, guard.Check(app.Roaming("Lumen Labs")).Rejection);
        Assert.Equal(kind == "cloud" ? PathRejection.CloudSyncFolder : PathRejection.ProtectedPath, guard.Check(inner).Rejection);
        if (kind == "cloud") Assert.Equal(PathRejection.CloudSyncFolder, guard.Check(doc).Rejection);
        Assert.True(guard.Check(app.Local(@"Lumen Labs\Lumen Notes")).Ok); // 관계없는 폴더는 그대로 정리할 수 있다

        var scan = new LeftoverScanner(env).Scan(id);
        Assert.DoesNotContain(scan.Items, i => i.Location == folder || i.Location == app.Roaming("Lumen Labs"));
        new Cleaner(env, Bin(app)).CleanLeftovers(scan.DefaultSelection, scan, admin: false);
        // 정리하기 전에 등록되지 않은 상태로 찾은 결과를 들고 있어도 거부한다
        var stale = Scan(app, id);
        new Cleaner(env, Bin(app)).CleanLeftovers(stale.DefaultSelection, stale, admin: false);
        Assert.True(File.Exists(doc));
    }

    [Theory]
    [InlineData("slash")]
    [InlineData("junction")]
    [InlineData("subst")]
    public void LargeFilesInASyncFolderAreNeitherListedNorMoved(string form)
    {
        using var fp = new FakeProfile();
        string sync = fp.P(@"Videos\Team Share");
        string file = fp.Write(Path.Combine(sync, "a.mp4"), "video"), mine = fp.Write(fp.P(@"Videos\b.mp4"), "video");
        var stale = new LargeFileScanner(fp.Locations, minimumSize: 1).Scan();
        using var spelled = new Spelling(form, sync, fp.Area.Base);
        var locations = fp.Locations with { CloudRoots = [spelled.Path] };
        Assert.Equal([mine], new LargeFileScanner(locations, minimumSize: 1).Scan().Files.Select(f => f.Path));
        Assert.Throws<ArgumentException>(() => new LargeFileScanner(locations, sync, 1).Scan());
        new Cleaner(locations, new FakeTrasher(fp.Area.Dir("bin"))).MoveToRecycleBin(stale.Files.Select(f => f.Id).ToHashSet(), stale);
        Assert.True(File.Exists(file));
        Assert.False(File.Exists(mine));
    }

    [Theory]
    [InlineData(@"OneDrive - Corp", true)]
    [InlineData(@"\\localhost\C$\Sync", true)]
    [InlineData(@"C:\Sync|Folder", true)]
    [InlineData(@"\\fileserver\home\Documents", false)]
    [InlineData(@"C:\No Such Folder 7f3a\Sync", false)]
    [InlineData("", false)]
    public void AProtectedFolderThatCannotBeResolvedStopsCleaning(string registered, bool refused)
    {
        using var app = App();
        foreach (var user in new[] { app.Locations with { CloudRoots = [registered] }, app.Locations with { KnownFolders = [registered] } })
        {
            var result = (app.Env with { User = user }).FileGuard(admin: false).Check(app.Roaming(@"Lumen Labs\Lumen Notes"));
            Assert.Equal(refused ? PathRejection.ProtectionUnresolved : PathRejection.None, result.Rejection);
        }
    }

    [Fact]
    public void AJunctionThatLeadsNowhereDoesNotStopCleaningButItsPlaceIsKnown()
    {
        using var area = new TempArea();
        string link = Path.Combine(area.Base, "link"), target = area.Dir("target");
        Links.Junction(link, target);
        Directory.Delete(target);
        var r = RegisteredPath.Of(link);
        Assert.False(r.Unresolved);
        Assert.Contains(link, r.Forms);
        Assert.Contains(Path.Combine(target, "later"), RegisteredPath.Of(target.Replace('\\', '/') + "/later").Forms); // 아직 없는 폴더도 푼다
    }

    [Fact]
    public void CleanupTargetsAreStillNeverFollowed()
    {
        using var fp = new FakeProfile();
        string link = fp.Roaming(@"App\link");
        fp.Write(fp.Roaming(@"App\a.txt"));
        Links.Junction(link, fp.Outside);
        fp.Write(Path.Combine(fp.Outside, "keep.txt"));
        var guard = new PathGuard([fp.Roaming("")]);
        Assert.Equal(GuardedKind.ReparsePoint, guard.Check(link).Kind);
        Assert.Equal(PathRejection.AncestorReparsePoint, guard.Check(Path.Combine(link, "keep.txt")).Rejection);
    }

    // ---- 중간 3. 함께 쓰는 폴더 · 키의 내용이 바뀜 ----

    [Theory]
    [InlineData("folder", false)]
    [InlineData("folder", true)]
    [InlineData("nested", false)]
    [InlineData("nested", true)]
    [InlineData("key", false)]
    [InlineData("key", true)]
    [InlineData("value", false)]
    public async Task SharedPlaceThatGainedSomethingAfterConfirmationIsKept(string what, bool admin)
    {
        using var app = App(); // 같은 게시자의 Lumen Sync가 설치돼 있어 경고 글은 늘 같다
        Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Lumen Labs\Lumen Sync");
        var id = Removed(app);
        string folder = admin ? Path.Combine(app.ProgramData, "Lumen Labs") : app.Local("Lumen Labs");
        string key = (admin ? app.Roots.MachineSoftware : app.Roots.UserSoftware) + @"\Lumen Labs";
        Write(Path.Combine(folder, "Shared", "a.dat"));
        var scan = Scan(app, id);
        bool registry = what is "key" or "value";
        var item = scan.Items.Single(i => i.RequiresAdmin == admin && (registry ? i.IsRegistry && i.Display.EndsWith(@"\Lumen Labs") : i.Location == folder));
        Assert.Equal(LeftoverConfidence.shared, item.Confidence);
        Assert.Null(item.Blocked);
        var ids = scan.Items.Where(i => i == item || item.Holds(i)).Select(i => i.Id).ToHashSet();

        string db = Path.Combine(folder, what == "nested" ? "Shared" : "New App", "work.db");
        if (what is "folder" or "nested") Write(db);
        else
            using (var k = Registry.CurrentUser.CreateSubKey(what == "key" ? key + @"\New App" : key)) k.SetValue("Work", 1);

        var report = admin
            ? (await new InProcessAdminHelper(new ElevatedService(app.Env, null, Bin(app))).CleanAsync(scan, ids, TestContext.Current.CancellationToken)).Report!
            : new Cleaner(app.Env, Bin(app)).CleanLeftovers(ids, scan, admin: false);
        var outcome = report.Outcomes.Single(o => o.Id == item.Id);
        Assert.False(outcome.Done);
        Assert.Contains("판정이 바뀌었어요", outcome.Reason);
        Assert.Equal(admin, outcome.Reason!.Contains("다른 관리자 계정"));
        if (registry) Assert.True(app.KeyExists(RegistryHive.CurrentUser, key));
        else Assert.True(File.Exists(db));

        // 다시 찾아 확인하면 정리된다
        var again = Scan(app, id);
        var fresh = again.Items.Single(i => i.Id == item.Id);
        var all = again.Items.Where(i => i == fresh || fresh.Holds(i)).Select(i => i.Id).ToHashSet();
        var second = admin
            ? (await new InProcessAdminHelper(new ElevatedService(app.Env, null, Bin(app))).CleanAsync(again, all, TestContext.Current.CancellationToken)).Report!
            : new Cleaner(app.Env, Bin(app)).CleanLeftovers(all, again, admin: false);
        Assert.True(second.Outcomes.Single(o => o.Id == item.Id).Done, second.Outcomes.Single(o => o.Id == item.Id).Reason);
    }

    // ---- 중간 4. 다른 앱의 데이터를 찾는 범위 ----

    [Fact]
    public void DataNamedAfterAnotherAppInsideTheAppsOwnFolderIsNotSelectedByDefault()
    {
        using var app = App();
        var id = Removed(app);
        string db = Write(app.Local(@"Lumen Notes\Lumen Sync\db.sqlite"));
        string key = app.Roots.UserSoftware + @"\Lumen Notes\Lumen Sync";
        Registry.CurrentUser.CreateSubKey(key).Dispose();
        var scan = Scan(app, id);
        foreach (var item in new[]
                 {
                     scan.Items.Single(i => i.Location == app.Local("Lumen Notes")),
                     scan.Items.Single(i => i.IsRegistry && !i.RequiresAdmin && i.Display.EndsWith(@"Software\Lumen Notes")),
                 })
        {
            Assert.Null(item.Blocked); // 이 앱의 연동 데이터일 수도 있어 직접 고를 수는 있다
            Assert.Contains("Lumen Sync", item.Warning);
        }
        new Cleaner(app.Env, Bin(app)).CleanLeftovers(scan.DefaultSelection, scan, admin: false);
        Assert.True(File.Exists(db));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, key));
    }

    [Fact]
    public void PublisherPlacesHoldingAnotherAppDeeperInsideAreBlocked()
    {
        using var app = App();
        Registry.CurrentUser.DeleteSubKeyTree(app.Roots.UserSoftware + @"\Lumen Labs\Lumen Sync");
        Registry.CurrentUser.CreateSubKey(app.Roots.UserSoftware + @"\Lumen Labs\Apps\Lumen Sync").Dispose();
        string menu = app.Roaming(@"Microsoft\Windows\Start Menu\Programs\Lumen Labs");
        FakeApp.MakeShortcut(Path.Combine(menu, "Lumen Notes.lnk"), app.MainExe);
        FakeApp.MakeShortcut(Path.Combine(menu, @"Lumen Sync\Tools\Lumen Sync.lnk"), app.Local(@"Programs\Lumen Sync\Lumen Sync.exe"));
        Write(app.Local(@"Lumen Labs\Apps\Lumen Sync\db.sqlite"));
        var scan = Scan(app, Removed(app));
        Assert.Contains("Lumen Sync", scan.Items.Single(i => i.Location == app.Local("Lumen Labs")).Blocked);
        Assert.Contains("Lumen Sync", scan.Items.Single(i => i.Location == menu).Blocked);
        Assert.Contains("Lumen Sync", scan.Items.Single(i => i.IsRegistry && !i.RequiresAdmin && i.Display.EndsWith(@"\Lumen Labs")).Blocked);
        Assert.Contains(scan.Items.Single(i => i.Location == app.Local(@"Lumen Labs\Lumen Notes")).Id, scan.DefaultSelection);
    }

    // ---- 낮음 5. 고장 난 앱 ----

    [Fact]
    public void BrokenAppThatMayStillRunHasNothingSelectedByDefault()
    {
        using var app = App();
        using (var k = Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", $"\"{Path.Combine(app.InstallDir, "gone.exe")}\"");
        var id = AppIdentity.From(app.Entry());
        var options = new LeftoverScanner.Options { BrokenApp = true };
        var scan = new LeftoverScanner(app.Env).Scan(id, options);
        Assert.True(scan.CleanableAsBroken);
        Assert.Empty(scan.DefaultSelection);
        // 관리자 도우미처럼 한쪽만 찾아도 판정이 같다
        var adminOnly = new LeftoverScanner(app.Env).Scan(id, options with { IncludeUser = false });
        Assert.All(adminOnly.Items, i => Assert.Equal(scan.Item(i.Id)!.Warning, i.Warning));
        File.Delete(app.MainExe);
        Assert.NotEmpty(new LeftoverScanner(app.Env).Scan(id, options).DefaultSelection);
    }
}
