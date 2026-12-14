using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Sweeply.Core.Elevation;
using Sweeply.TestKit;

namespace Sweeply.Core.Tests;

/// <summary>
/// PR #18 보안 리뷰 반영: 핸들로 고정한 exe만 실행(검사 · 실행 사이 바꿔치기 불가, 상위 폴더 권한), 최소 · 고정 환경,
/// 도우미 자기 점검, MSI GUID 출처, 해석기 · 사용자 경로 인자, 키 이름 없는 정리 요청, ServiceDll.
/// </summary>
public class ElevationHardeningTests
{
    private static string FakeUninstaller() => FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");

    private static string TempDir(string tag)
    {
        string d = Path.Combine(Path.GetTempPath(), $"sweeply-tests-{tag}-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void PinnedExecutableCannotBeSwappedRenamedOrWrittenUntilReleased()
    {
        string root = TempDir("pin");
        try
        {
            string app = Path.Combine(root, "Tools", "App");
            Directory.CreateDirectory(app);
            string exe = Path.Combine(app, "unins000.exe");
            File.WriteAllText(exe, "original");
            var (pin, error) = PinnedExecutable.Open(exe, checkAcl: false);
            Assert.Null(error);
            using (pin)
            {
                Assert.Equal(exe, pin!.FinalPath, ignoreCase: true);
                Assert.Equal(app, pin.Directory, ignoreCase: true);
                Assert.ThrowsAny<IOException>(() => File.WriteAllText(exe, "evil"));
                Assert.ThrowsAny<IOException>(() => File.Move(exe, exe + ".old"));
                Assert.ThrowsAny<Exception>(() => File.Delete(exe));
                // 상위 폴더 바꿔치기(이름 바꾸고 같은 이름으로 내 폴더 두기)도 막힌다
                Assert.ThrowsAny<IOException>(() => Directory.Move(app, app + "2"));
                Assert.ThrowsAny<IOException>(() => Directory.Move(Path.Combine(root, "Tools"), Path.Combine(root, "Tools2")));
                Assert.Equal("original", File.ReadAllText(exe));
            }
            // 풀고 나면 다시 바꿀 수 있다(고정은 실행할 때까지만)
            File.WriteAllText(exe, "changed");
            Directory.Move(app, app + "2");
        }
        finally { FakeApp.SafeDeleteTree(root); }
    }

    [Fact]
    public void JunctionAnywhereInThePathIsRefused()
    {
        string root = TempDir("pinlink");
        try
        {
            string real = Path.Combine(root, "real");
            Directory.CreateDirectory(real);
            File.WriteAllText(Path.Combine(real, "u.exe"), "x");
            Links.Junction(Path.Combine(root, "link"), real);
            var (pin, error) = PinnedExecutable.Open(Path.Combine(root, "link", "u.exe"), checkAcl: false);
            Assert.Null(pin);
            Assert.Contains("정션", error);
            Assert.Null(PinnedExecutable.Open(Path.Combine(root, "real"), checkAcl: false).Pin); // 폴더는 exe가 아님
        }
        finally { FakeApp.SafeDeleteTree(root); }
    }

    [Fact]
    public void RealAclCoversEveryAncestor()
    {
        string msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var (ok, error) = PinnedExecutable.Open(msiexec, checkAcl: true);
        Assert.Null(error);
        ok!.Dispose();
        string root = TempDir("acl");
        try
        {
            string exe = Path.Combine(root, "u.exe");
            File.WriteAllText(exe, "x");
            Assert.NotNull(PinnedExecutable.Open(exe, checkAcl: true).Error); // 사용자 소유
            Assert.NotNull(ExeAcl.WritableByNonAdmin(exe));
        }
        finally { FakeApp.SafeDeleteTree(root); }
    }

    [Theory]
    // 소유자 · 쓰기 권한
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x1200a9;;;BU)", "Executable", true)]
    [InlineData("O:BUD:(A;;FA;;;BA)", "Executable", false)]                     // 소유자가 사용자
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x2;;;BU)", "Executable", false)]         // 쓰기
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x10000;;;AU)", "Executable", false)]     // 삭제
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x40000;;;WD)", "Executable", false)]     // 권한 바꾸기
    [InlineData("O:BAD:(A;OICIIO;FA;;;BU)(A;;FA;;;BA)", "Executable", true)]    // 상속 전용은 이 객체에 안 걸림
    [InlineData("O:BA", "Executable", false)]                                   // NULL DACL
    // 바로 위 폴더: 파일 추가(DLL 심기)까지 막음
    [InlineData("O:BAD:(A;;0x2;;;BU)(A;;FA;;;BA)", "ParentFolder", false)]
    [InlineData("O:BAD:(A;;0x40;;;BU)(A;;FA;;;BA)", "ParentFolder", false)]      // 자식 삭제
    [InlineData("O:BAD:(A;;0x1200a9;;;BU)(A;;FA;;;BA)", "ParentFolder", true)]
    // 더 위: 새 폴더 만들기(C:\의 Authenticated Users)는 괜찮고, 지우기 · 자식 삭제 · 권한 바꾸기는 막음
    [InlineData("O:SYD:(A;;0x4;;;AU)(A;;FA;;;BA)", "Ancestor", true)]
    [InlineData("O:SYD:(A;;0x40;;;AU)(A;;FA;;;BA)", "Ancestor", false)]
    [InlineData("O:SYD:(A;;0x10000;;;AU)(A;;FA;;;BA)", "Ancestor", false)]
    [InlineData("O:BUD:(A;;FA;;;BA)", "Ancestor", false)]                        // 사용자가 만든 상위 폴더(C:\Tools)
    public void AclRulesPerRole(string sddl, string role, bool allowed)
    {
        var sd = new RawSecurityDescriptor(sddl);
        var why = PinnedExecutable.CheckDescriptor(sd, Enum.Parse<PinnedExecutable.AclRole>(role), "시험");
        Assert.Equal(allowed, why is null);
    }

    [Fact]
    public void SwapAttemptBetweenCheckAndLaunchFailsAndTheCheckedFileRuns()
    {
        using var app = new FakeApp(FakeUninstaller());
        // 가짜 제거 프로그램을 시험 폴더 안(사용자가 쓸 수 있는 곳)에 복사해 두고 그걸 실행 대상으로
        string tools = Path.Combine(app.Base, "Tools");
        Directory.CreateDirectory(tools);
        foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(FakeUninstaller())!, "Sweeply.FakeUninstaller.*"))
            File.Copy(f, Path.Combine(tools, Path.GetFileName(f)));
        string uninst = Path.Combine(tools, "Sweeply.FakeUninstaller.exe");
        var studio = AppIdentity.From(app.AddMachineApp(uninst));
        bool swapped = false, rewritten = false;
        var policy = FakeApp.TestPolicy(uninst) with
        {
            Pin = p =>
            {
                var r = PinnedExecutable.Open(p, checkAcl: false);
                // 검사가 끝난 바로 그 순간 공격: 폴더를 치우고 같은 이름으로 내 폴더를 두거나, exe를 덮어쓰기
                try { Directory.Move(tools, tools + "-moved"); swapped = true; } catch (IOException) { }
                try { File.WriteAllText(uninst, "MZ evil"); rewritten = true; } catch (IOException) { } catch (UnauthorizedAccessException) { }
                return r;
            },
        };
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")), policy);
        var reply = svc.Uninstall(new ElevationRequest { Session = "s", Op = ElevationOps.Uninstall, App = studio }, "s",
            null, TestContext.Current.CancellationToken);
        Assert.False(swapped);
        Assert.False(rewritten);
        Assert.True(reply.Accepted, reply.Error);
        Assert.Equal(0, reply.ExitCode);
        Assert.False(File.Exists(app.StudioExe)); // 검사한 그 제거 프로그램이 돌았다
    }

    [Fact]
    public void UninstallerGetsAFixedMinimalEnvironmentAndWorkingDirectory()
    {
        using var app = new FakeApp(FakeUninstaller());
        string envOut = Path.Combine(app.Base, "env.txt");
        var studio = AppIdentity.From(app.AddMachineApp(FakeUninstaller(), $"--env-out \"{envOut}\""));
        string? oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("SWEEPLY_POISON", "user-value");
            Environment.SetEnvironmentVariable("PATH", @"C:\Users\Public\evil;" + oldPath);
            var policy = FakeApp.TestPolicy(FakeUninstaller());
            var reply = new ElevatedService(app.Env, null, null, policy).Uninstall(
                new ElevationRequest { Session = "s", Op = ElevationOps.Uninstall, App = studio }, "s", null, TestContext.Current.CancellationToken);
            Assert.True(reply.Accepted, reply.Error);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SWEEPLY_POISON", null);
            Environment.SetEnvironmentVariable("PATH", oldPath);
        }
        var env = File.ReadAllLines(envOut).Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[1], StringComparer.OrdinalIgnoreCase);
        Assert.False(env.ContainsKey("SWEEPLY_POISON"));
        Assert.False(env.ContainsKey("USERPROFILE"));
        Assert.False(env.ContainsKey("APPDATA"));
        Assert.Equal(FakeApp.TestPolicy(FakeUninstaller()).ChildTemp()!, env["TEMP"], ignoreCase: true);
        Assert.Equal(env["TEMP"], env["TMP"]);
        Assert.DoesNotContain("evil", env["PATH"], StringComparison.OrdinalIgnoreCase);
        Assert.All(env["PATH"].Split(';'), p => Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), p, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Path.GetDirectoryName(FakeUninstaller()), env["CWD"].TrimEnd('\\'), ignoreCase: true);
    }

    [Fact]
    public void ChildEnvironmentBlockIsSortedAndTerminated()
    {
        var env = ChildEnvironment.Build(@"C:\Windows\Temp\Sweeply-Uninstall");
        Assert.Equal(@"C:\Windows\Temp\Sweeply-Uninstall", env["TEMP"]);
        Assert.False(env.ContainsKey("USERPROFILE"));
        Assert.False(env.ContainsKey("LOCALAPPDATA"));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.Windows), env["SystemRoot"]);
        string block = ChildEnvironment.ToBlock(env);
        Assert.EndsWith("\0\0", block);
        var keys = block.TrimEnd('\0').Split('\0').Select(x => x.Split('=')[0]).ToList();
        Assert.Equal(keys.Order(StringComparer.OrdinalIgnoreCase), keys);
        Assert.Throws<ArgumentException>(() => ChildEnvironment.ToBlock(new Dictionary<string, string> { ["A=B"] = "x" }));
    }

    [Fact]
    public void HelperSelfCheckRefusesPlantedFilesBesideTheSingleFileHelper()
    {
        string dir = TempDir("helper");
        try
        {
            string exe = Path.Combine(dir, "sweeply-elevate.exe");
            File.WriteAllText(exe, "x");
            File.WriteAllText(Path.Combine(dir, "Sweeply.exe"), "x");
            Assert.Null(HelperIntegrity.Check(exe, singleFile: true));
            File.WriteAllText(Path.Combine(dir, "version.dll"), "planted");
            Assert.Contains("version.dll", HelperIntegrity.Check(exe, singleFile: true));
            Assert.Null(HelperIntegrity.Check(exe, singleFile: false)); // 개발 빌드(프레임워크 의존)는 DLL이 옆에 있다
            File.Delete(Path.Combine(dir, "version.dll"));
            Directory.CreateDirectory(Path.Combine(dir, "sweeply-elevate.exe.local")); // DotLocal 리디렉션
            Assert.NotNull(HelperIntegrity.Check(exe, singleFile: true));
            Assert.NotNull(HelperIntegrity.Check(Path.Combine(dir, "Sweeply.exe"), singleFile: false)); // 다른 이름
            Assert.NotNull(HelperIntegrity.Check(null, singleFile: true));
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }

    [Fact]
    public void AdminFoldersAreNotCreatedUnderUserOwnedParents()
    {
        // 사용자 소유 폴더(임시 폴더) 아래에는 관리자 폴더를 두지 않는다(상위 폴더를 사용자가 바꿀 수 있음)
        string parent = TempDir("adminfolder");
        try
        {
            var (path, why) = AdminFolders.EnsureWithReason(parent, "Sweeply-Uninstall");
            Assert.Null(path);
            Assert.NotNull(why);
        }
        finally { FakeApp.SafeDeleteTree(parent); }
    }

    /// <summary>CI(관리자 러너): 도우미가 쓰는 TEMP · 백업 폴더를 실제로 만들고 보호된 권한인지 본다.</summary>
    [Fact]
    public void AdminFoldersAreProtected_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_ELEVATED") != "1") Assert.Skip("관리자 시험은 명시적으로 켰을 때만 실행");
        Assert.True(ElevationTests.IsElevated());
        string windowsTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        var (temp, why) = AdminFolders.EnsureWithReason(windowsTemp, "Sweeply-Uninstall");
        Assert.True(temp is not null, why);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var (root, why2) = AdminFolders.EnsureWithReason(pd, "Sweeply");
        Assert.True(root is not null, why2);
        Assert.NotNull(AdminFolders.RegistryBackup());
        var sd = new RawSecurityDescriptor(new DirectoryInfo(temp!).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access));
        Assert.Equal("S-1-5-32-544", sd.Owner!.Value);
        Assert.Null(PinnedExecutable.CheckDescriptor(sd, PinnedExecutable.AclRole.ParentFolder, "x"));
    }

    [Fact]
    public void MsiGuidFromTheCommandMustBelongToThisApp()
    {
        const string code = "{7A3C0D52-1B9E-4F7A-9C11-5E3D2A6BE21F}";
        const string other = "{0B5E8E1C-2F3D-4A6B-8C7D-9E0F1A2B3C4D}";
        var policy = MachineUninstallPolicy.Machine with { MsiProductName = c => c == code ? "Lumen" : "Other Product" };
        UninstallRecord Rec(string key, string cmd) => new() { Source = AppSource.win32Machine64, KeyName = key, DisplayName = "Lumen", UninstallString = cmd, WindowsInstaller = 1 };
        Assert.Null(MachineUninstallCommand.Build(Rec("Lumen", "MsiExec.exe /X" + code), policy).Error);
        Assert.Contains("맞지 않음", MachineUninstallCommand.Build(Rec("Lumen", "MsiExec.exe /X" + other), policy).Error);
        // 키 이름이 GUID면 그 GUID(명령의 다른 GUID는 무시)
        Assert.Equal("/x " + other, MachineUninstallCommand.Build(Rec(other, "MsiExec.exe /X" + code), policy).Command!.Arguments);
        Assert.Null(Msi.ProductName("{00000000-0000-0000-0000-000000000000}"));
    }

    [Theory]
    [InlineData("python.exe", "/x")]
    [InlineData("node.exe", "uninstall.js")]
    [InlineData("javaw.exe", "-jar u.jar")]
    [InlineData("AutoHotkey64.exe", "u.ahk")]
    [InlineData("unins000.exe", "/script C:\\Users\\me\\AppData\\Local\\Temp\\evil.py")]
    [InlineData("unins000.exe", "/LOG=\"C:\\Users\\me\\x.log\"")]
    public void LaunchersAndUserWritablePathsInArgumentsAreRefused(string exeName, string args)
    {
        string pf = @"C:\Program Files";
        var policy = MachineUninstallPolicy.Machine with
        {
            TrustedRoots = [pf], FileExists = _ => true, WritableByNonAdmin = _ => null, UserWritableRoots = [@"C:\Users"],
        };
        var rec = new UninstallRecord { Source = AppSource.win32Machine64, KeyName = "Lumen", DisplayName = "Lumen", UninstallString = $"\"{pf}\\Lumen\\{exeName}\" {args}" };
        Assert.NotNull(MachineUninstallCommand.Build(rec, policy).Error);
        var fine = rec with { UninstallString = $"\"{pf}\\Lumen\\unins000.exe\" /SILENT /LOG=\"C:\\ProgramData\\x.log\"" };
        Assert.Null(MachineUninstallCommand.Build(fine, policy).Error);
        Assert.Contains(MachineUninstallPolicy.Machine.UserWritableRoots, r => r.Equals(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CleanRequestsWithoutAKeyNameOrForAStillListedAppAreRefused()
    {
        using var app = new FakeApp(FakeUninstaller());
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        var scan = new LeftoverScanner(app.Env).Scan(AppIdentity.From(app.Entry()));
        var adminId = scan.Items.First(i => i.RequiresAdmin && i.Kind == LeftoverKind.folder).Id;
        var noKey = AppIdentity.From(app.Entry()) with { KeyName = null, ProductCode = null };
        Assert.Contains("키 이름", svc.Handle(new ElevationRequest { Session = "s", App = noKey, ItemIds = [adminId] }, "s").Error);
        // 키를 다른 이름으로 바꿔 '제거됨'처럼 보이게 해도, 같은 이름 · 게시자의 앱이 목록에 있으면 거부
        var otherKey = AppIdentity.From(app.Entry()) with { KeyName = "NotTheRealKey", ProductCode = null };
        Assert.Contains("아직 설치", svc.Handle(new ElevationRequest { Session = "s", App = otherKey, ItemIds = [adminId] }, "s").Error);
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
    }

    [Fact]
    public void ServiceDllAndExtendedPrefixesAreNormalized()
    {
        Assert.Equal(@"C:\Program Files\X\svc.dll", ServiceRegistry.Normalize(@"\\?\C:\Program Files\X\svc.dll"));
        Assert.Equal(@"C:\Program Files\X\svc.dll", ServiceRegistry.Normalize(@"\\.\C:\Program Files\X\svc.dll"));
        // svchost 서비스의 ServiceDll도 목록에 들어온다(이 PC의 실제 등록, 읽기만)
        Assert.Contains(ServiceRegistry.ReadImages(), s => s.ImagePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HelperPipeClientAsksOnlyForIdentification()
    {
        var src = File.ReadAllText(Path.Combine(FakeApp.WindowsDir(), @"src\Sweeply.Core\Elevation\ElevationClient.cs"));
        Assert.Contains("TokenImpersonationLevel.Identification", src);
        _ = TokenImpersonationLevel.Identification;
        _ = Registry.CurrentUser;
    }
}
