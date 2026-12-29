using Microsoft.Win32;
using Sweeply.Core.Elevation;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.Core.Tests;

/// <summary>
/// 관리자 제거 명령 재구성(<see cref="MachineUninstallCommand"/>): MSI는 GUID로 새로 만들고, exe는 셸 없이 —
/// 인자 주입 · 따옴표 우회 · 환경 변수 확장 · 허용 위치 밖 · 해석기 · 관리자 아닌 사용자가 바꿀 수 있는 exe를 거부한다.
/// </summary>
public class MachineUninstallCommandTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "sweeply-tests-cmd");
    private static readonly string Pf = Path.Combine(Root, "Program Files");
    private static readonly string Uninst = Path.Combine(Pf, "Lumen", "unins000.exe");
    private const string Msi = @"C:\Windows\System32\msiexec.exe";
    private const string Code = "{7A3C0D52-1B9E-4F7A-9C11-5E3D2A6BE21F}";

    private static MachineUninstallPolicy Policy(Func<string, string?>? acl = null) => new()
    {
        MsiExec = Msi,
        Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ProgramFiles"] = Pf, ["SystemRoot"] = @"C:\Windows" },
        TrustedRoots = [Pf],
        FileExists = p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !p.Contains("missing", StringComparison.OrdinalIgnoreCase),
        WritableByNonAdmin = acl ?? (_ => null),
        MsiProductName = code => code == Code ? "Lumen" : "Other Product",
        UserWritableRoots = [@"C:\Users", @"C:\Windows\Temp"],
    };

    private static UninstallRecord Rec(string? cmd, int msi = 0, string key = "Lumen", string? quiet = null, string? install = null) => new()
    {
        Source = AppSource.win32Machine64, KeyName = key, DisplayName = "Lumen", UninstallString = cmd, WindowsInstaller = msi,
        QuietUninstallString = quiet, InstallLocation = install,
    };

    [Theory]
    [InlineData("MsiExec.exe /I" + Code + " TRANSFORMS=evil.mst", 1)]
    [InlineData("MsiExec.exe /X" + Code + " /qn REBOOT=Force", 0)]
    [InlineData("\"C:\\Windows\\SysWOW64\\msiexec.exe\" /i " + Code + " ACTION=INSTALL", 0)]
    [InlineData("\"C:\\Users\\Public\\evil\\msiexec.exe\" /x " + Code, 0)]
    public void MsiIsRebuiltFromTheGuidOnly(string command, int windowsInstaller)
    {
        var (c, error) = MachineUninstallCommand.Build(Rec(command, windowsInstaller), Policy());
        Assert.Null(error);
        Assert.True(c!.Msi);
        Assert.Equal(Msi, c.Executable); // 레지스트리의 msiexec 경로는 쓰지 않는다
        Assert.Equal("/x " + Code, c.Arguments); // /i · TRANSFORMS · /qn · REBOOT 같은 나머지 인자는 버린다
    }

    [Fact]
    public void MsiGuidComesFromTheKeyNameFirst()
    {
        const string other = "{0B5E8E1C-2F3D-4A6B-8C7D-9E0F1A2B3C4D}";
        var (c, _) = MachineUninstallCommand.Build(Rec("MsiExec.exe /X" + other, 1, key: Code), Policy());
        Assert.Equal("/x " + Code, c!.Arguments);
        Assert.NotNull(MachineUninstallCommand.Build(Rec("MsiExec.exe /X{not-a-guid}", 1), Policy()).Error);
    }

    [Fact]
    public void ExeArgumentsArePassedVerbatimWithoutAShell()
    {
        string cmd = $"\"{Uninst}\" /SILENT & del /q C:\\ | calc %TEMP% ^& \"x\"";
        var (c, error) = MachineUninstallCommand.Build(Rec(cmd), Policy());
        Assert.Null(error);
        Assert.Equal(Uninst, c!.Executable);
        // 셸이 없으니 &, |, %, ^ 는 그 exe가 받는 글자일 뿐(확장 · 해석하지 않는다)
        Assert.Equal("/SILENT & del /q C:\\ | calc %TEMP% ^& \"x\"", c.Arguments);
        Assert.False(c.Quiet);
    }

    [Theory]
    [InlineData("\"C:\\sweeply-tests-cmd\\Program Files\\Lumen\\unins000.exe /S")]            // 따옴표가 닫히지 않음
    [InlineData("C:\\sweeply-tests-cmd\\Program Files\\Lumen\\unins000.exe /S")]              // 따옴표 없는 공백 경로
    [InlineData("C:\\sweeply\"-tests\\unins000.exe /S")]                                       // 토큰 안 따옴표
    [InlineData("\"\" /S")]
    [InlineData("cmd.exe /c rd /s /q C:\\")]
    [InlineData("C:\\Windows\\System32\\cmd.exe /c calc")]
    [InlineData("rundll32.exe shell32,Control_RunDLL")]
    [InlineData("\"C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -c x")]
    [InlineData("\"%ProgramFiles%\\..\\..\\Windows\\System32\\cmd.exe\" /c x")]               // .. 로 빠져나가 해석기
    [InlineData("\"%TEMP%\\evil.exe\" /S")]                                                    // 허용 목록 밖 환경 변수
    [InlineData("\"%ProgramFiles%%TEMP%\\evil.exe\"")]
    [InlineData("\"%ProgramFiles\\Lumen\\unins000.exe\"")]                                     // 닫히지 않은 %
    [InlineData("\"C:\\Users\\Public\\Downloads\\unins000.exe\" /S")]                          // 허용 위치 밖
    [InlineData("\"C:\\sweeply-tests-cmd\\Program Files\\Lumen\\missing.exe\"")]              // 파일 없음
    [InlineData("\"C:\\sweeply-tests-cmd\\Program Files\\Lumen\\uninstall.bat\"")]            // exe 아님
    [InlineData("\"\\\\server\\share\\unins000.exe\"")]                                        // UNC
    [InlineData("\"unins000.exe\" /S")]                                                        // 상대 경로
    [InlineData("\"C:\\sweeply-tests-cmd\\Program Files\\Lumen\\unins000.exe\"\n/S")]         // 제어 문자
    public void UnsafeExeCommandsAreRefused(string command)
    {
        var policy = Policy() with { TrustedRoots = [@"C:\sweeply-tests-cmd\Program Files", Pf] };
        var (c, error) = MachineUninstallCommand.Build(Rec(command.Replace("%ProgramFiles%", "%ProgramFiles%")), policy);
        Assert.Null(c);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrustedVariablesComeFromThePolicyNotTheProcessEnvironment()
    {
        string? old = Environment.GetEnvironmentVariable("ProgramFiles");
        try
        {
            Environment.SetEnvironmentVariable("ProgramFiles", @"C:\Users\Public\evil");
            var (c, error) = MachineUninstallCommand.Build(Rec("\"%ProgramFiles%\\Lumen\\unins000.exe\" /S"), Policy());
            Assert.Null(error);
            Assert.Equal(Uninst, c!.Executable);
            // 실제 정책도 알려진 폴더 값을 쓴다(프로세스 환경 변수를 바꿔도 그대로)
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), MachineUninstallPolicy.Machine.Variables["ProgramFiles"]);
            Assert.NotEqual(@"C:\Users\Public\evil", MachineUninstallPolicy.Machine.Variables["ProgramFiles"]);
            Assert.False(MachineUninstallPolicy.Machine.Variables.ContainsKey("TEMP"));
            Assert.False(MachineUninstallPolicy.Machine.Variables.ContainsKey("USERPROFILE"));
        }
        finally { Environment.SetEnvironmentVariable("ProgramFiles", old); }
    }

    [Fact]
    public void InstallLocationIsAllowedButNotBroadFolders()
    {
        var policy = Policy() with { TrustedRoots = [], NeverInstallRoots = [@"C:\Users", @"C:\Windows"] };
        Assert.Null(MachineUninstallCommand.Build(Rec("\"C:\\Nexon\\Maple\\uninst.exe\"", install: @"C:\Nexon\Maple"), policy).Error);
        Assert.NotNull(MachineUninstallCommand.Build(Rec("\"C:\\Nexon\\Maple\\uninst.exe\"", install: @"C:\"), policy).Error);
        Assert.NotNull(MachineUninstallCommand.Build(Rec("\"C:\\Users\\me\\x\\uninst.exe\"", install: @"C:\Users\me\x"), policy).Error);
        Assert.NotNull(MachineUninstallCommand.Build(Rec("\"C:\\Nexon\\Other\\uninst.exe\"", install: @"C:\Nexon\Maple"), policy).Error);
    }

    [Fact]
    public void QuietStringIsUsedOnlyWithoutUninstallString()
    {
        var (c, _) = MachineUninstallCommand.Build(Rec(null, quiet: $"\"{Uninst}\" /VERYSILENT"), Policy());
        Assert.True(c!.Quiet);
        Assert.Equal("/VERYSILENT", c.Arguments);
        var (d, _) = MachineUninstallCommand.Build(Rec($"\"{Uninst}\"", quiet: $"\"{Uninst}\" /VERYSILENT"), Policy());
        Assert.False(d!.Quiet);
        Assert.Equal("", d.Arguments);
        Assert.NotNull(MachineUninstallCommand.Build(Rec(null), Policy()).Error);
    }

    [Fact]
    public void ExeWritableByNonAdminsIsRefused()
    {
        var (c, error) = MachineUninstallCommand.Build(Rec($"\"{Uninst}\""), Policy(_ => "바꿀 수 있음"));
        Assert.Null(c);
        Assert.Equal("바꿀 수 있음", error);
    }

    [Fact]
    public void RealAclCheckRejectsUserOwnedFilesAndAcceptsSystemBinaries()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sweeply-tests-acl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, "unins000.exe");
            File.WriteAllText(exe, "x");
            Assert.NotNull(ExeAcl.WritableByNonAdmin(exe)); // 사용자가 만든 파일(소유자 = 사용자)
            string system = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
            Assert.Null(ExeAcl.WritableByNonAdmin(system)); // TrustedInstaller 소유 · 관리자만 쓰기
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }
}

/// <summary>관리자 도우미의 제거 요청 검사: 앱 정보만 받고, HKLM(시험은 주입한 가짜 뿌리)을 그 자리에서 다시 읽는다.</summary>
public class AdminUninstallServiceTests
{
    private static string FakeUninstaller() => FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");

    private static ElevatedService Service(FakeApp app) =>
        new(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")), FakeApp.TestPolicy(FakeUninstaller()));

    private static ElevationRequest Req(AppIdentity id, string session = "s") => new() { Session = session, Op = ElevationOps.Uninstall, App = id };

    [Fact]
    public void ForgedRequestsAreRejectedWithoutRunningAnything()
    {
        using var app = new FakeApp(FakeUninstaller());
        var studio = AppIdentity.From(app.AddMachineApp(FakeUninstaller()));
        var svc = Service(app);
        Assert.Null(svc.Prepare(Req(studio), "s").Error);

        var cases = new (ElevationRequest? Request, string Why)[]
        {
            (null, "읽을 수 없음"),
            (Req(studio, "other"), "세션"),
            (Req(studio) with { Version = 1 }, "버전"),
            (Req(studio) with { Op = "clean" }, "종류"),
            (Req(studio) with { Op = "run" }, "종류"),
            (Req(studio) with { ItemIds = ["f:0123456789abcdef"] }, "항목 ID"),
            (Req(studio) with { BrokenApp = true }, "고장"),
            (Req(studio with { Source = AppSource.win32User }), "모든 사용자"),
            (Req(studio with { Source = AppSource.msix }), "모든 사용자"),
            (Req(studio with { KeyName = null }), "키 이름"),
            (Req(studio with { KeyName = @"..\..\Run" }), "키 이름"),                           // 다른 키로 빠져나가기
            (Req(studio with { KeyName = FakeApp.SyncProductCode }), "그 앱이 없음"),           // 다른(없는) 키
            (Req(studio with { Source = AppSource.win32Machine32 }), "그 앱이 없음"),          // 다른 뷰
            (Req(studio with { Name = "Lumen Studio" }), "이름"),                              // 변조한 이름
            (Req(studio with { Publisher = "Evil Corp" }), "게시자"),
            (Req(studio with { Name = "Lumen\u0001Studio" }), "이름"),
            (Req(studio with { ProductCode = "{bad}" }), "제품 코드"),
            (Req(studio with { InstallLocation = @"\\server\share\x" }), "설치 위치"),
        };
        foreach (var (request, why) in cases)
        {
            var reply = svc.Uninstall(request, "s", _ => throw new InvalidOperationException("실행되면 안 됨"), TestContext.Current.CancellationToken);
            Assert.False(reply.Accepted, why);
            Assert.Contains(why, reply.Error);
        }
        Assert.True(File.Exists(app.StudioExe));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.StudioUninstallKey!));
    }

    [Fact]
    public void ACommandSwappedInTheRegistryIsRebuiltNotTrusted()
    {
        using var app = new FakeApp(FakeUninstaller());
        var studio = AppIdentity.From(app.AddMachineApp(FakeUninstaller()));
        // 레지스트리 명령을 해석기로 바꿔치기 → 도우미가 다시 읽고 거부
        using (var k = Registry.CurrentUser.OpenSubKey(app.StudioUninstallKey!, writable: true)!)
            k.SetValue("UninstallString", @"cmd.exe /c echo pwned");
        var reply = Service(app).Uninstall(Req(studio), "s", null, TestContext.Current.CancellationToken);
        Assert.False(reply.Accepted);
        Assert.Contains("해석", reply.Error);
        // MSI로 바꿔치기 → GUID만 뽑아 /x로 새로 만든다(/i는 버림)
        using (var k = Registry.CurrentUser.OpenSubKey(app.StudioUninstallKey!, writable: true)!)
        {
            k.SetValue("UninstallString", "MsiExec.exe /I" + FakeApp.StudioCode + " TRANSFORMS=C:\\evil.mst");
            k.SetValue("WindowsInstaller", 1, RegistryValueKind.DWord);
        }
        var (cmd, error) = Service(app).Prepare(Req(studio), "s");
        Assert.Null(error);
        Assert.Equal("/x " + FakeApp.StudioCode, cmd!.Arguments);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), cmd.Executable);
    }

    [Fact]
    public void InjectedArgumentsReachTheUninstallerLiterallyAndNoShellRuns()
    {
        using var app = new FakeApp(FakeUninstaller());
        string argv = Path.Combine(app.Base, "argv.txt");
        string pwned = Path.Combine(app.Base, "pwned.txt");
        var studio = AppIdentity.From(app.AddMachineApp(FakeUninstaller(),
            $"--argv-out \"{argv}\" & echo x > \"{pwned}\" | %TEMP% ^&"));
        AdminUninstallStarted? started = null;
        var reply = Service(app).Uninstall(Req(studio), "s", s => started = new AdminUninstallStarted(s.Pid ?? 0, s.Display ?? "", s.Quiet), TestContext.Current.CancellationToken);
        Assert.True(reply.Accepted, reply.Error);
        Assert.Equal("finished", reply.Stage);
        Assert.Equal(0, reply.ExitCode);
        Assert.NotNull(started);
        Assert.True(started!.Pid > 0);
        var lines = File.ReadAllLines(argv);
        Assert.Contains("&", lines);
        Assert.Contains("%TEMP%", lines);   // 환경 변수는 확장되지 않았다
        Assert.Contains("^&", lines);
        Assert.False(File.Exists(pwned));   // 셸이 없으니 리디렉션도 없다
        Assert.False(File.Exists(app.StudioExe));
        Assert.False(app.KeyExists(RegistryHive.CurrentUser, app.StudioUninstallKey!));
    }
}

/// <summary>앱 제거 화면 흐름: 모든 사용자 앱(관리자 도우미 = 같은 서비스를 이 프로세스에서) · UAC 거절 · 관리자 흔적 · 고장 난 앱 · 서비스 막기.</summary>
public class AdminUninstallFlowTests
{
    private static string FakeUninstaller() => FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");

    private static (UninstallViewModel Vm, FakeTrasher Bin) Vm(FakeApp app, bool declines = false, LeftoverEnvironment? env = null)
    {
        env ??= app.Env;
        var bin = new FakeTrasher(Path.Combine(app.Base, "bin"));
        var policy = FakeApp.TestPolicy(FakeUninstaller());
        var helper = new InProcessAdminHelper(new ElevatedService(env, null, bin, policy)) { Declines = declines };
        return (new UninstallViewModel(new TestableEngine(UninstallEngine.CreateWithHelper(env, helper, policy), env, bin)), bin);
    }

    /// <summary>실제 엔진 + 사용자 정리만 가짜 휴지통으로</summary>
    private sealed class TestableEngine(UninstallEngine inner, LeftoverEnvironment env, FakeTrasher bin) : IUninstallEngine
    {
        public Task<AppInventoryResult> ListAppsAsync() => inner.ListAppsAsync();
        public UninstallPlan Plan(AppEntry app) => inner.Plan(app);
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) => inner.RunAsync(plan, started, stop);
        public RemovalVerdict Check(AppEntry app) => inner.Check(app);
        public Task<LeftoverScanResult> ScanAsync(AppEntry app) => inner.ScanAsync(app);
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) =>
            Task.FromResult(new Cleaner(env, bin).CleanLeftovers(ids, scan, admin: false));
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
        public bool AdminAvailable => inner.AdminAvailable;
        public Task<UninstallResult> RunAdminAsync(UninstallPlan plan, Action<AdminUninstallStarted>? started, CancellationToken stop) => inner.RunAdminAsync(plan, started, stop);
        public Task<LeftoverScanResult> ScanAllAsync(AppEntry app, bool broken) => inner.ScanAllAsync(app, broken);
        public Task<AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => inner.CleanAdminAsync(scan, ids);
        public long? MeasureInstallFolder(AppEntry app, Func<bool> isCancelled) => inner.MeasureInstallFolder(app, isCancelled);
    }

    [Fact]
    public async Task MachineAppIsRemovedThroughTheHelperAndAdminLeftoversNeedAnExplicitPick()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        var (vm, bin) = Vm(app);
        await vm.RefreshAsync();
        var studio = vm.Apps.Single(a => a.Name == FakeApp.StudioName);
        Assert.True(studio.IsMachineWide);
        vm.Select(studio);
        Assert.True(vm.Plan!.RequiresAdmin);
        Assert.True(vm.Plan.CanRun);
        Assert.Contains("Sweeply.FakeUninstaller.exe", vm.Plan.DisplayCommand);
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        Assert.True(vm.IsAdminRun);
        Assert.NotNull(vm.AdminStarted);
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);
        Assert.False(File.Exists(app.StudioExe));

        var scan = vm.Scan!;
        var admin = scan.Items.Where(i => i.RequiresAdmin).ToList();
        Assert.Contains(admin, i => i.Location.Equals(app.StudioInstallDir, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(admin, i => i.Display == @"HKLM\SOFTWARE\Lumen Labs\Lumen Studio");
        Assert.DoesNotContain(vm.Selection, id => scan.Item(id)!.RequiresAdmin); // 처음엔 꺼 둠
        Assert.DoesNotContain(vm.SelectedAdminItems, _ => true);

        var folder = admin.Single(i => i.Location.Equals(app.StudioInstallDir, StringComparison.OrdinalIgnoreCase));
        var key = admin.Single(i => i.Display == @"HKLM\SOFTWARE\Lumen Labs\Lumen Studio");
        vm.Toggle(folder.Id, true);
        vm.Toggle(key.Id, true);
        Assert.Equal(2, vm.SelectedAdminItems.Count());
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.Equal(UninstallStage.Done, vm.Stage);
        Assert.Null(vm.AdminNotice);
        Assert.True(vm.Outcomes.Single(o => o.Id == folder.Id).Done);
        Assert.True(vm.Outcomes.Single(o => o.Id == key.Id).Done);
        Assert.False(Directory.Exists(app.StudioInstallDir));
        Assert.Contains(bin.Moved, m => m.Contains("Lumen Studio"));
        Assert.False(app.KeyExists(RegistryHive.CurrentUser, app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Studio"));
        Assert.True(File.Exists(vm.AdminBackupPath));
        // 고르지 않은 관리자 항목은 그대로
        Assert.True(File.Exists(Path.Combine(app.ProgramData, @"Lumen Labs\Lumen Studio\cache.bin")));
        // 다른 앱(아직 설치된 Lumen Notes)은 그대로
        Assert.True(File.Exists(app.MainExe));
    }

    [Fact]
    public async Task DecliningUacChangesNothingAndReturnsToTheList()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        var (vm, _) = Vm(app, declines: true);
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.Name == FakeApp.StudioName));
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStage.List, vm.Stage);
        Assert.Contains("아무것도 바뀌지 않았", vm.Notice);
        Assert.True(File.Exists(app.StudioExe));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.StudioUninstallKey!));
    }

    [Fact]
    public async Task CommandChangedAfterConfirmationIsNotRun()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        var (vm, _) = Vm(app);
        await vm.RefreshAsync();
        vm.Select(vm.Apps.Single(a => a.Name == FakeApp.StudioName));
        using (var k = Registry.CurrentUser.OpenSubKey(app.StudioUninstallKey!, writable: true)!)
            k.SetValue("UninstallString", $"\"{FakeUninstaller()}\" --key \"{app.StudioUninstallKey}\" --main \"{app.StudioExe}\" --cancel");
        vm.AskUninstall();
        await vm.StartUninstallAsync();
        Assert.Equal(UninstallStatus.Failed, vm.RunResult!.Status);
        Assert.Contains("바뀌어", vm.RunResult.Message);
        // 띄우지 않았으면 끝난 것처럼 말하지 않는다
        Assert.True(vm.NeverStarted);
        Assert.Contains("시작하지 못했", vm.RunHeader);
        Assert.Equal("실행하려던 명령", vm.RunCommandLabel);
        Assert.StartsWith(vm.RunResult.Message + ". ", vm.RunExplanation);
        Assert.DoesNotContain("제거가 끝났다면", vm.RunExplanation);
        Assert.True(File.Exists(app.StudioExe));
    }

    [Fact]
    public async Task BrokenAppOnlyGetsLeftoverCleanupNeverForcedRemoval()
    {
        using var app = new FakeApp(FakeUninstaller());
        string missing = Path.Combine(app.Base, "gone", "unins000.exe");
        using (var k = Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", $"\"{missing}\" /S");
        var (vm, _) = Vm(app);
        await vm.RefreshAsync();
        var notes = vm.Apps.Single(a => a.ProductCode == FakeApp.ProductCode);
        Assert.True(notes.BrokenUninstaller);
        vm.Select(notes);
        Assert.False(vm.Plan!.CanRun);
        Assert.True(vm.CanCleanBroken);
        vm.AskUninstall();
        Assert.Equal(UninstallViewModel.Dialog.None, vm.OpenDialog); // 강제 제거 단추는 없다
        vm.AskCleanBroken();
        await vm.StartBrokenCleanupAsync();
        Assert.Equal(UninstallStage.Leftovers, vm.Stage);
        Assert.True(vm.Broken);
        Assert.True(vm.Scan!.CleanableAsBroken);
        Assert.Equal(RemovalVerdict.stillInstalled, vm.Scan.Verdict);
        // 앱 목록 등록(Uninstall 키)과 설치 폴더도 흔적으로 보인다
        Assert.Contains(vm.Scan.Items, i => i.IsRegistry && i.Display.EndsWith(FakeApp.ProductCode));
        Assert.Contains(vm.Scan.Items, i => i.Location.Equals(app.InstallDir, StringComparison.OrdinalIgnoreCase));
        // 실행 파일이 남아 있어 아무것도 미리 고르지 않는다. 경고를 보고 직접 고른 것만 정리한다
        Assert.Empty(vm.SelectedItems);
        foreach (var i in vm.Scan.Items.Where(i => !i.RequiresAdmin && i.Confidence == LeftoverConfidence.exact)) vm.Toggle(i.Id, true);
        vm.AskClean();
        await vm.ConfirmCleanAsync();
        Assert.Equal(UninstallStage.Done, vm.Stage);
        Assert.All(vm.Outcomes, o => Assert.True(o.Done, o.Reason));
        Assert.False(File.Exists(app.Roaming(@"Lumen Labs\Lumen Notes\settings.json")));
    }

    [Fact]
    public void HelperAcceptsTheBrokenExceptionOnlyWhenItSeesTheMissingUninstallerItself()
    {
        using var app = new FakeApp(FakeUninstaller());
        var notes = AppIdentity.From(app.Entry());
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")), FakeApp.TestPolicy(FakeUninstaller()));
        var scan = new LeftoverScanner(app.Env).Scan(notes);
        var adminId = scan.Items.First(i => i.RequiresAdmin && i.Kind == LeftoverKind.folder).Id;
        var req = new ElevationRequest { Session = "s", Op = ElevationOps.Clean, App = notes, ItemIds = [adminId], Seen = SeenItem.From(scan, [adminId]), BrokenApp = true };
        // 제거 프로그램이 있는데 "고장"이라고 주장 → 거부
        Assert.Contains("아직 설치", svc.Handle(req, "s").Error);
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
        // 정말 없어지면 받아 준다
        using (var k = Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", $"\"{Path.Combine(app.Base, "gone", "u.exe")}\"");
        scan = new LeftoverScanner(app.Env).Scan(notes, new LeftoverScanner.Options { BrokenApp = true });
        var ok = svc.Handle(req with { Seen = SeenItem.From(scan, [adminId]) }, "s");
        Assert.True(ok.Accepted, ok.Error);
        Assert.True(ok.Outcomes.Single().Done, ok.Outcomes.Single().Reason);
    }

    [Fact]
    public async Task RegisteredServiceBlocksFolderCleanupEverywhere()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        string svcExe = Path.Combine(app.ProgramFiles, @"Lumen Notes\plugins\lumensvc.exe");
        var env = app.Env with { Services = () => [new ServiceImage("LumenSvc", svcExe + " -k run")] };
        var scan = new LeftoverScanner(env).Scan(AppIdentity.From(new AppEntry
        {
            Id = "x", Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, Version = "4.2.1", Source = AppSource.win32User,
            InstallLocation = app.InstallDir, KeyName = FakeApp.ProductCode, ProductCode = FakeApp.ProductCode, UninstallKind = UninstallKind.executable,
        }));
        Assert.Equal(["LumenSvc"], scan.RegisteredServices);
        var folders = scan.Items.Where(i => i.Kind is LeftoverKind.folder or LeftoverKind.file).ToList();
        Assert.NotEmpty(folders);
        Assert.All(folders, f => Assert.Contains("서비스", f.Blocked));
        Assert.DoesNotContain(scan.DefaultSelection, id => scan.Item(id)!.Kind is LeftoverKind.folder or LeftoverKind.file);
        Assert.Contains(scan.Items, i => i.IsRegistry && i.Blocked is null);

        // 앱 쪽 정리와 도우미 모두 막힌 항목을 거부한다
        var user = folders.First(f => !f.RequiresAdmin);
        var r = new Cleaner(env, new FakeTrasher(Path.Combine(app.Base, "bin"))).CleanLeftovers(new HashSet<string> { user.Id }, scan, admin: false);
        Assert.False(r.Outcomes.Single().Done);
        Assert.True(Directory.Exists(user.Location));
        var admin = folders.First(f => f.RequiresAdmin);
        var reply = new ElevatedService(env, null, new FakeTrasher(Path.Combine(app.Base, "bin"))).Handle(new ElevationRequest
        {
            Session = "s", App = scan.App, ItemIds = [admin.Id], Seen = SeenItem.From(scan, [admin.Id]),
        }, "s");
        Assert.True(reply.Accepted, reply.Error);
        Assert.False(reply.Outcomes.Single().Done);
        Assert.True(Directory.Exists(admin.Location));
        await Task.CompletedTask;
    }

    [Fact]
    public void ServiceImagePathsAreNormalized()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(@"C:\Program Files\X\svc.exe", ServiceRegistry.Normalize("\"C:\\Program Files\\X\\svc.exe\" -k netsvcs"));
        Assert.Equal(@"C:\Program Files\X\svc.exe -k", ServiceRegistry.Normalize(@"C:\Program Files\X\svc.exe -k"));
        Assert.Equal(@"C:\Drivers\x.sys", ServiceRegistry.Normalize(@"\??\C:\Drivers\x.sys"));
        Assert.Equal(Path.Combine(win, @"system32\drivers\x.sys"), ServiceRegistry.Normalize(@"\SystemRoot\system32\drivers\x.sys"));
        Assert.Equal(Path.Combine(win, @"System32\drivers\x.sys"), ServiceRegistry.Normalize(@"System32\drivers\x.sys"));
        Assert.True(new ServiceImage("a", @"C:\Program Files\X\svc.exe -k").IsUnder(@"C:\Program Files\X"));
        Assert.False(new ServiceImage("a", @"C:\Program Files\X2\svc.exe").IsUnder(@"C:\Program Files\X"));
        Assert.NotEmpty(ServiceRegistry.ReadImages()); // 이 PC의 실제 서비스 목록(읽기만)
    }
}
