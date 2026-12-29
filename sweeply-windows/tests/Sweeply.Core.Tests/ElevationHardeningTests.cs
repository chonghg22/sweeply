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
    public void PinnedFolderCannotBeRenamedOrDeletedUntilReleased()
    {
        string root = TempDir("pinfolder");
        try
        {
            string folder = Path.Combine(root, "Admin");
            Directory.CreateDirectory(folder);
            var (pin, error) = PinnedExecutable.Open(folder, checkAcl: false, folder: true);
            Assert.Null(error);
            using (pin)
            {
                Assert.ThrowsAny<IOException>(() => Directory.Move(folder, folder + "2"));
                Assert.ThrowsAny<IOException>(() => Directory.Delete(folder));
            }
            Directory.Move(folder, folder + "2");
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
        var env = ChildEnvironment.Build(@"C:\ProgramData\Sweeply\UninstallTemp");
        Assert.Equal(@"C:\ProgramData\Sweeply\UninstallTemp", env["TEMP"]);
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
    public void SwappedHelperIsRefusedBeforeUac()
    {
        string dir = TempDir("helperhash");
        try
        {
            string exe = Path.Combine(dir, HelperLauncher.HelperFileName);
            File.WriteAllText(exe, "MZ genuine");
            string expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe)));
            using (var pin = HelperLauncher.PinVerified(exe, expected.ToLowerInvariant()))
            {
                // 확인한 뒤 UAC 창이 떠 있는 동안: 덮어쓰기 · 이름 바꾸기 · 폴더 바꿔치기 불가
                Assert.ThrowsAny<IOException>(() => File.WriteAllText(exe, "MZ evil"));
                Assert.ThrowsAny<IOException>(() => File.Move(exe, exe + ".old"));
                Assert.ThrowsAny<IOException>(() => Directory.Move(dir, dir + "2"));
                Assert.Equal(expected, Convert.ToHexString(pin.Sha256()));
            }
            // UAC 전에 바꿔 둔 도우미(같은 이름 · 같은 크기)
            File.WriteAllText(exe, "MZ g3nuine");
            Assert.Contains("새로 받아", Assert.Throws<HelperMismatchException>(() => HelperLauncher.PinVerified(exe, expected)).Message);
            // 거부한 뒤에는 고정을 풀어 다시 설치할 수 있다
            File.WriteAllText(exe, "MZ genuine");
            HelperLauncher.PinVerified(exe, expected).Dispose();
            Assert.Throws<HelperMismatchException>(() => HelperLauncher.PinVerified(exe, "")); // 값이 비었으면 통과시키지 않는다
            HelperLauncher.PinVerified(exe, null).Dispose();                               // 개발 빌드: 고정만
            File.Delete(exe);
            Assert.Throws<FileNotFoundException>(() => HelperLauncher.PinVerified(exe, expected));
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }

    [Fact]
    public void HelperWithALeftoverWritableMappingIsNotPinned()
    {
        // 쓰기 매핑만 남기고 파일 핸들을 닫아, 해시를 확인한 뒤 내용을 바꾸려는 시도
        string dir = TempDir("helpermap");
        try
        {
            string exe = Path.Combine(dir, HelperLauncher.HelperFileName);
            File.WriteAllBytes(exe, new byte[8192]);
            string expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe)));
            var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(exe, FileMode.Open);
            using (var view = map.CreateViewAccessor())
            {
                map.Dispose();
                Assert.ThrowsAny<IOException>(() => HelperLauncher.PinVerified(exe, expected));
                view.Write(0, (byte)1);
            }
            Assert.Throws<HelperMismatchException>(() => HelperLauncher.PinVerified(exe, expected));
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }

    [Fact]
    public async Task SwappedHelperIsReportedAsAFailureNotAsDeclined()
    {
        var client = new ElevationClient(_ => throw new HelperMismatchException("AA", "BB"), ElevationPipe.AdminOnlySddl);
        var app = new AppIdentity { Name = "Lumen", Source = AppSource.win32Machine64, KeyName = "Lumen" };
        var result = await client.UninstallAsync(app, stopWaiting: TestContext.Current.CancellationToken);
        Assert.Equal(AdminUninstallStatus.Failed, result.Status);
        Assert.Contains("새로 받아", result.Message);
    }

    [Fact]
    public async Task UnreadableHelperIsAFailureNotAnUnhandledError()
    {
        // 다른 프로그램이 파일 일부를 잠가 고정은 되지만 해시를 읽을 수 없는 경우(디스크 읽기 오류도 같은 길)
        string dir = TempDir("helperlock");
        try
        {
            string exe = Path.Combine(dir, HelperLauncher.HelperFileName);
            File.WriteAllBytes(exe, new byte[8192]);
            using var other = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            other.Lock(0, 4096);
            var client = new ElevationClient(_ => { HelperLauncher.PinVerified(exe, "AA").Dispose(); throw new InvalidOperationException("읽히면 안 됨"); }, ElevationPipe.AdminOnlySddl);
            var app = new AppIdentity { Name = "Lumen", Source = AppSource.win32Machine64, KeyName = "Lumen" };
            Assert.Equal(AdminUninstallStatus.Failed, (await client.UninstallAsync(app, stopWaiting: TestContext.Current.CancellationToken)).Status);
            other.Unlock(0, 4096);
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }

    [Fact]
    public void BusyHelperMessageNamesTheHelper()
    {
        string dir = TempDir("helperbusy");
        try
        {
            string exe = Path.Combine(dir, HelperLauncher.HelperFileName);
            File.WriteAllText(exe, "x");
            using var writer = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            string message = Assert.ThrowsAny<IOException>(() => HelperLauncher.PinVerified(exe, "AA")).Message;
            Assert.Contains("관리자 도우미", message);
            Assert.DoesNotContain("제거 프로그램", message);
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }

    [Fact]
    public void RefusedHelperIsLoggedWithBothHashes()
    {
        string dir = TempDir("helperlog");
        try
        {
            HelperLauncher.LogMismatch(Path.Combine(dir, "Sweeply"), @"C:\x\sweeply-elevate.exe", new HelperMismatchException("AAAA", "BBBB"));
            string log = File.ReadAllText(Path.Combine(dir, "Sweeply", "error.log"));
            Assert.Contains(@"C:\x\sweeply-elevate.exe", log);
            Assert.Contains("AAAA", log);
            Assert.Contains("BBBB", log);
            // 적을 수 없어도(폴더 자리에 파일) 예외가 새지 않는다
            File.WriteAllText(Path.Combine(dir, "blocked"), "");
            HelperLauncher.LogMismatch(Path.Combine(dir, "blocked"), "x", new HelperMismatchException("A", "B"));
        }
        finally { FakeApp.SafeDeleteTree(dir); }
    }

    [Fact]
    public void HelperHashComesFromTheAppsOwnMetadata()
    {
        Assert.Null(HelperLauncher.ExpectedFrom([new("Other", "x")]));
        Assert.Equal("AB", HelperLauncher.ExpectedFrom([new("Other", "x"), new(HelperLauncher.HashMetadataKey, "AB")]));
        Assert.Equal("", HelperLauncher.ExpectedFrom([new(HelperLauncher.HashMetadataKey, null)])); // 빈 값은 '개발 빌드'로 보지 않는다
        // 빌드가 넣는 이름과 코드가 읽는 이름이 같고, 띄우는 길은 항상 확인을 거친다
        var csproj = File.ReadAllText(Path.Combine(FakeApp.WindowsDir(), @"src\Sweeply.App\Sweeply.App.csproj"));
        Assert.Contains($"<AssemblyMetadata Include=\"{HelperLauncher.HashMetadataKey}\"", csproj);
        var launcher = File.ReadAllText(Path.Combine(FakeApp.WindowsDir(), @"src\Sweeply.Core\Elevation\HelperLauncher.cs"));
        Assert.Contains("using var pin = PinVerified(exe, ExpectedSha256);", launcher);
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
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var (root, why2) = AdminFolders.EnsureWithReason(pd, "Sweeply");
        Assert.True(root is not null, why2);
        var (temp, why) = AdminFolders.EnsureWithReason(root!, "UninstallTemp");
        Assert.True(temp is not null, why);
        Assert.Equal(temp, AdminFolders.UninstallTemp());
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
    [InlineData("unins000.exe", "/LOG=C:/Users/me/x.log")]                       // '/' 표기
    [InlineData("unins000.exe", "/LOG=C:\\\\Users\\me\\x.log")]                // 겹친 '\'
    [InlineData("unins000.exe", "/LOG=C:\\ProgramData\\u\\..\\..\\Users\\me\\a")] // '..'로 빠져나가기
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
        Assert.Contains("키 이름", svc.Handle(new ElevationRequest { Session = "s", App = noKey, ItemIds = [adminId], Seen = SeenItem.From(scan, [adminId]) }, "s").Error);
        // 키를 다른 이름으로 바꿔 '제거됨'처럼 보이게 해도, 같은 이름 · 게시자의 앱이 목록에 있으면 거부
        var otherKey = AppIdentity.From(app.Entry()) with { KeyName = "NotTheRealKey", ProductCode = null };
        Assert.Contains("아직 설치", svc.Handle(new ElevationRequest { Session = "s", App = otherKey, ItemIds = [adminId], Seen = SeenItem.From(scan, [adminId]) }, "s").Error);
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

    [Fact]
    public void CleanRequestsMustCarryExactlyWhatWasSeenForEveryItem()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(new AppIdentity
        {
            Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, KeyName = FakeApp.ProductCode, Source = AppSource.win32User,
        });
        var item = scan.Items.Single(i => i.Location == Path.Combine(app.ProgramFiles, "Lumen Notes"));
        var seen = SeenItem.From(scan, [item.Id]).Single();
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        var request = new ElevationRequest { Session = "s", App = scan.App, ItemIds = [item.Id], Seen = [seen] };
        foreach (var bad in new List<SeenItem>?[] { null, [], [seen, seen], [seen with { Id = "f:0123456789abcdef" }],
                     [seen, seen with { Id = "f:0123456789abcdef" }], [seen with { Confidence = (LeftoverConfidence)9 }], [null!] })
            Assert.Contains("본 판정", svc.Handle(request with { Seen = bad }, "s").Error);
        // 화면에서 본 것과 다르면(여기서는 경고가 있었다고 함) 요청은 받아도 그 항목은 건너뛴다
        var changed = svc.Handle(request with { Seen = [seen with { Warning = "다른 경고" }] }, "s");
        Assert.True(changed.Accepted, changed.Error);
        Assert.Contains("판정이 바뀌었어요", Assert.Single(changed.Outcomes).Reason);
        Assert.True(Directory.Exists(item.Location));
        // 파이프로 오가도 판정이 그대로 전해진다
        var sent = ElevationWire.ParseRequest(ElevationWire.Serialize(request))!;
        Assert.Equal([seen], sent.Seen);
        Assert.True(Assert.Single(svc.Handle(sent, "s").Outcomes).Done);
        Assert.False(Directory.Exists(item.Location));
    }

    // ---- 재확인(pr18-recheck.md) A · B ----

    /// <summary>공격자도 같은 질의로 찾아 판정을 맞춰 보낼 수 있다(못 찾은 항목은 가장 그럴듯한 값으로 꾸민다)</summary>
    private static List<SeenItem> Forge(FakeApp app, AppIdentity identity, params string[] ids)
    {
        var scan = new LeftoverScanner(app.Env).Scan(identity, new LeftoverScanner.Options { BrokenApp = true });
        return ids.Select(id => scan.Item(id) is { } i ? new SeenItem(id, i.Kind, i.Confidence, i.Warning)
            : new SeenItem(id, id[0] == 'r' ? LeftoverKind.registryKey : LeftoverKind.folder, LeftoverConfidence.exact, null)).ToList();
    }

    private static (ElevationReply Reply, string Folder, string Key) ForgedClean(FakeApp app, AppIdentity forged)
    {
        var real = AppIdentity.From(AppInventory.Scan(app.Roots, false).Apps.Single(a => a.Name == FakeApp.StudioName));
        // 정상 질의로 찾은 Lumen Studio의 관리자 항목 ID(공격자도 위치에서 ID를 계산할 수 있다)
        string folder = Path.Combine(app.ProgramFiles, "Lumen Studio");
        string folderId = LeftoverScanner.MakeId(LeftoverKind.folder, folder);
        string key = app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Studio";
        string keyId = LeftoverScanner.MakeId(LeftoverKind.registryKey, @"HKCU\" + key);
        _ = real;
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        var reply = svc.Handle(new ElevationRequest { Session = "s", App = forged, ItemIds = [folderId, keyId], Seen = Forge(app, forged, folderId, keyId), BrokenApp = forged.KeyName == "Fake" }, "s");
        return (reply, folder, key);
    }

    [Theory]
    [InlineData(true, false)]   // 가짜 키 이름 + BrokenApp=true
    [InlineData(false, true)]   // 가짜 키 이름 + 게시자 변조
    [InlineData(true, true)]    // 둘 다 + 이름도 살짝 바꿈
    public void ForgedKeyCannotCleanAnInstalledAppsFolderOrKey(bool broken, bool alterPublisherAndName)
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        var studio = AppIdentity.From(AppInventory.Scan(app.Roots, false).Apps.Single(a => a.Name == FakeApp.StudioName));
        var forged = studio with { KeyName = broken ? "Fake" : "Fake2", ProductCode = null };
        if (alterPublisherAndName) forged = forged with { Publisher = "Lumen Labs", Name = alterPublisherAndName && broken ? "Lumen Studio" : forged.Name };
        var (reply, folder, key) = ForgedClean(app, forged);
        Assert.True(Directory.Exists(folder), reply.Error);
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, key), reply.Error);
        Assert.True(File.Exists(app.StudioExe));
        if (reply.Accepted) Assert.All(reply.Outcomes, o => Assert.False(o.Done, o.Display));
        // 이름이 같으면 요청부터 거부한다
        if (!(alterPublisherAndName && broken)) Assert.Contains("아직 설치", reply.Error);
    }

    [Fact]
    public void BrokenAppWithoutInstallLocationCanStillHaveItsAdminLeftoversCleaned()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        using (var k = Registry.CurrentUser.OpenSubKey(app.StudioUninstallKey!, writable: true)!)
        {
            k.SetValue("UninstallString", $"\"{Path.Combine(app.Base, "gone", "unins000.exe")}\" /S");
            k.DeleteValue("InstallLocation");
        }
        var entry = AppInventory.Scan(app.Roots, false).Apps.Single(a => a.Name == FakeApp.StudioName);
        // 앱 쪽 판정: 제거 프로그램도 설치 폴더도 없으면 '제거됨'(키만 남음) → BrokenApp=false로 보낸다
        var scan = new LeftoverScanner(app.Env).Scan(AppIdentity.From(entry));
        Assert.Equal(RemovalVerdict.removed, scan.Verdict);
        var admin = scan.Items.Where(i => i.RequiresAdmin && i.Blocked is null && i.Confidence == LeftoverConfidence.exact).ToList();
        var uninstallKey = Assert.Single(admin, i => i.IsRegistry && i.Display.EndsWith(FakeApp.StudioCode));
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        var reply = svc.Handle(new ElevationRequest { Session = "s", App = scan.App, ItemIds = admin.Select(i => i.Id).ToList(), Seen = SeenItem.From(scan, admin.Select(i => i.Id)) }, "s");
        Assert.True(reply.Accepted, reply.Error);
        Assert.True(reply.Outcomes.Single(o => o.Id == uninstallKey.Id).Done, reply.Outcomes.Single(o => o.Id == uninstallKey.Id).Reason);
        Assert.False(app.KeyExists(RegistryHive.CurrentUser, app.StudioUninstallKey!));
        Assert.False(Directory.Exists(Path.Combine(app.ProgramData, @"Lumen Labs\Lumen Studio")));
    }

    [Fact]
    public void LiveOtherInstallFoldersAndKeysAreBlockedInTheUserFlowToo()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        // 다른 앱(설치된 Lumen Studio)과 이름이 비슷한 질의: 그 설치 폴더 · 이름 키는 막힘
        var probe = new AppIdentity { Name = "Lumen Studio", Publisher = FakeApp.Publisher, Source = AppSource.win32Machine64, KeyName = "Gone" };
        var scan = new LeftoverScanner(app.Env).Scan(probe);
        Assert.All(scan.Items.Where(i => i.Location.Equals(Path.Combine(app.ProgramFiles, "Lumen Studio"), StringComparison.OrdinalIgnoreCase)
                                         || i.Display == @"HKLM\SOFTWARE\Lumen Labs\Lumen Studio"),
            i => Assert.Contains("지금 설치된", i.Blocked));
        Assert.DoesNotContain(scan.DefaultSelection, id => scan.Item(id)!.Blocked is not null);
    }

    // ---- 2차 재확인 G · H ----

    [Theory]
    [InlineData(@"C:\Program Files\App\unins.exe /S", true, "Exists")]                     // 따옴표 없는 공백 경로, 파일 있음
    [InlineData(@"C:\Program Files\App\unins.exe /S", false, "Missing")]
    [InlineData(@"""C:\Program Files\App\unins.exe"" /S", true, "Exists")]
    [InlineData(@"""C:\Program Files\App\unins.exe"" /S", false, "Missing")]
    [InlineData(@"rundll32.exe ""C:\Program Files\App\app.dll"",Uninstall", true, "Exists")]
    [InlineData(@"rundll32.exe C:\Program Files\App\app.dll,Uninstall", false, "Unknown")] // 따옴표 없는 DLL 경로는 확실하지 않음
    [InlineData(@"C:\Windows\System32\rundll32.exe ""C:\Program Files\App\app.dll"",Uninstall", false, "Missing")]
    [InlineData(@"regsvr32 /u /s ""C:\Program Files\App\app.dll""", true, "Exists")]
    [InlineData(@"MsiExec.exe /X{7A3C0D52-1B9E-4F7A-9C11-5E3D2A6BE21F}", false, "Unknown")]
    [InlineData(@"cmd.exe /c ""C:\Program Files\App\uninstall.bat""", false, "Unknown")]
    [InlineData(@"unins000.exe /S", false, "Unknown")]                                          // 상대 경로
    [InlineData(@"""C:\Program Files\App\unins.exe", false, "Unknown")]                        // 따옴표 안 닫힘
    public void UninstallTargetIsResolvedAndUncertaintyIsReported(string command, bool fileThere, string expected)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\App\unins.exe", @"C:\Program Files\App\app.dll", @"C:\Windows\System32\rundll32.exe",
        };
        bool Exists(string p) => p.Equals(@"C:\Windows\System32\rundll32.exe", StringComparison.OrdinalIgnoreCase) || fileThere && known.Contains(p);
        Assert.Equal(expected, AppInventory.ResolveUninstallTarget(command, Exists).State.ToString());
    }

    /// <summary>제거 명령이 셸 없이 실행할 수 없는 꼴(따옴표 없는 공백 경로 · rundll32)이어도, 대상 파일이 있으면 '살아 있음' — 위조 정리 거부</summary>
    [Theory]
    [InlineData("unquoted", false)]
    [InlineData("unquoted", true)]
    [InlineData("rundll32", false)]
    [InlineData("rundll32", true)]
    public void LiveAppWithUninterpretableCommandIsNotTreatedAsRemoved(string form, bool fakeKey)
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        string dll = Path.Combine(app.StudioInstallDir!, @"plugins\render.dll");
        using (var k = Registry.CurrentUser.OpenSubKey(app.StudioUninstallKey!, writable: true)!)
        {
            k.SetValue("UninstallString", form == "unquoted" ? $"{app.StudioExe} /S" : $"rundll32.exe \"{dll}\",Uninstall");
            k.DeleteValue("InstallLocation");
        }
        Assert.Contains(' ', app.StudioExe!); // 시험 경로에 공백이 있어야 '따옴표 없는 공백 경로'가 된다
        var entry = AppInventory.Scan(app.Roots, false).Apps.Single(a => a.Name == FakeApp.StudioName);
        var identity = AppIdentity.From(entry) with { KeyName = fakeKey ? "Fake" : entry.KeyName };
        Assert.Equal(RemovalVerdict.stillInstalled, new LeftoverScanner(app.Env).Presence(AppIdentity.From(entry), AppInventory.Scan(app.Roots, false)));
        string folderId = LeftoverScanner.MakeId(LeftoverKind.folder, app.StudioInstallDir!);
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        var reply = svc.Handle(new ElevationRequest { Session = "s", App = identity, ItemIds = [folderId], Seen = Forge(app, identity, folderId), BrokenApp = true }, "s");
        if (reply.Accepted) Assert.All(reply.Outcomes, o => Assert.False(o.Done, o.Display));
        Assert.True(Directory.Exists(app.StudioInstallDir), reply.Error);
        Assert.True(File.Exists(app.StudioExe));
    }

    [Fact]
    public void ParentItemsHoldingABlockedItemAreBlockedToo()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.AddMachineApp(FakeUninstaller());
        // 살아 있는 Lumen Studio와 이름이 비슷한 질의: Lumen Studio 키 · 데이터는 막히고, 그걸 품은 게시자 공용 키 · 폴더도 막혀야 한다
        var probe = new AppIdentity { Name = "Lumen Studio", Publisher = FakeApp.Publisher, Source = AppSource.win32Machine64, KeyName = "Gone" };
        var scan = new LeftoverScanner(app.Env).Scan(probe);
        var childKey = scan.Items.Single(i => i.Display == @"HKLM\SOFTWARE\Lumen Labs\Lumen Studio");
        Assert.NotNull(childKey.Blocked);
        var parentKey = scan.Items.SingleOrDefault(i => i.Display == @"HKLM\SOFTWARE\Lumen Labs");
        if (parentKey is not null) Assert.Contains("안에 정리하지 않는 항목", parentKey.Blocked);
        string dataChild = Path.Combine(app.ProgramData, @"Lumen Labs\Lumen Studio");
        string dataParent = Path.Combine(app.ProgramData, "Lumen Labs");
        foreach (var i in scan.Items.Where(i => i.Location.Equals(dataParent, StringComparison.OrdinalIgnoreCase)))
            Assert.NotNull(i.Blocked);
        Assert.Contains(scan.Items, i => i.Blocked?.Contains("안에 정리하지 않는 항목") == true);

        // 도우미에 상위 항목을 골라 보내도 하위(살아 있는 앱 것)까지 지워지지 않는다
        var parentIds = scan.Items.Where(i => i.RequiresAdmin && (i.Display == @"HKLM\SOFTWARE\Lumen Labs" || i.Location.Equals(dataParent, StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.Id).ToList();
        Assert.NotEmpty(parentIds);
        var reply = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin"))).Handle(
            new ElevationRequest { Session = "s", App = probe, ItemIds = parentIds, Seen = SeenItem.From(scan, parentIds) }, "s");
        if (reply.Accepted) Assert.All(reply.Outcomes, o => Assert.False(o.Done, o.Display));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Studio"));
        Assert.True(Directory.Exists(dataChild));
    }
}
