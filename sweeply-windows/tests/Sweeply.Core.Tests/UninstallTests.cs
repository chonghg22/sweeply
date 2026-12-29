using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Sweeply.Core.Elevation;
using Sweeply.TestKit;

namespace Sweeply.Core.Tests;

public class AppNamesTests
{
    [Theory]
    [InlineData("7-Zip 24.08 (x64)", "7-Zip")]
    [InlineData("Notepad++ (64-bit x64)", "Notepad++")]
    [InlineData("Lumen Notes 4.2.1", "Lumen Notes")]
    [InlineData("Zoom Workplace", "Zoom Workplace")]
    [InlineData("Python 3.13.7 (64-bit)", "Python")]
    [InlineData("Git version 2.47.0", "Git version")]
    public void CleansVersionAndArchitecture(string display, string expected) => Assert.Equal(expected, AppNames.CleanName(display));

    [Theory]
    [InlineData("Lumen Labs, Inc.", "Lumen Labs")]
    [InlineData("Microsoft Corporation", null)] // 시스템 이름은 게시자로 쓰지 않는다
    [InlineData("Igor Pavlov", "Igor Pavlov")]
    [InlineData("Valve Corporation", "Valve")]
    [InlineData("Spotify AB", "Spotify")]
    [InlineData("", null)]
    public void CleansPublisher(string publisher, string? expected) => Assert.Equal(expected, AppNames.CleanPublisher(publisher));

    [Fact]
    public void SystemNamesAreNeverUsedAsKeys()
    {
        Assert.Empty(AppNames.NameKeys("Windows", "Microsoft Corporation"));
        Assert.Empty(AppNames.NameKeys("Microsoft", null));
        Assert.Empty(AppNames.NameKeys("Temp", null));
        Assert.Equal(["microsoftteams", "teams"], AppNames.NameKeys("Microsoft Teams", "Microsoft Corporation").Order());
    }
}

public class RegistryRulesTests
{
    private static RegistryLocation U(string rel) => SoftwareRoots.Real.User(rel);
    private static RegistryLocation M(string rel) => SoftwareRoots.Real.Machine(rel);

    [Theory]
    [InlineData("Lumen Labs")]
    [InlineData(@"Lumen Labs\Lumen Notes")]
    [InlineData(@"Microsoft\Windows\CurrentVersion\Uninstall\{7A3C0D52-1B9E-4F7A-9C11-5E3D2A6BE21F}")]
    [InlineData(@"Classes\lumennotes")]
    [InlineData(@"Classes\LumenNotes.Document")]
    public void AllowsOnlyAppShapedUserKeys(string rel) => Assert.Null(RegistryRules.Check(U(rel)));

    [Theory]
    [InlineData("Microsoft")]
    [InlineData(@"Microsoft\Windows")]
    [InlineData(@"Microsoft\Windows\CurrentVersion\Run")]
    [InlineData(@"Microsoft\Windows\CurrentVersion\Uninstall")]
    [InlineData(@"Microsoft\Teams")]
    [InlineData("Classes")]
    [InlineData(@"Classes\CLSID")]
    [InlineData(@"Classes\CLSID\{00000000-0000-0000-0000-000000000000}")]
    [InlineData(@"Classes\.txt")]
    [InlineData(@"Classes\http")]
    [InlineData(@"Classes\exefile")]
    [InlineData(@"Classes\lumennotes\shell")]
    [InlineData("Policies")]
    [InlineData(@"Policies\Lumen Labs")]
    [InlineData("WOW6432Node")]
    [InlineData(@"Lumen Labs\Lumen Notes\Deep")]
    [InlineData("Sweeply")]
    [InlineData("Windows NT")]
    [InlineData("Clients")]
    [InlineData("RegisteredApplications")]
    [InlineData(@"..\Lumen")]
    public void RefusesSystemSharedAndDeepUserKeys(string rel) => Assert.NotNull(RegistryRules.Check(U(rel)));

    [Theory]
    [InlineData(@"WOW6432Node\Lumen Labs\Lumen Notes", true)]
    [InlineData(@"WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\X", true)]
    [InlineData(@"WOW6432Node\Microsoft", false)]
    [InlineData(@"Classes\lumennotes", false)] // 모든 사용자 Classes는 안 다룬다
    [InlineData(@"Microsoft\Windows NT\CurrentVersion", false)]
    [InlineData("Lumen Labs", true)]
    public void MachineRules(string rel, bool allowed) => Assert.Equal(allowed, RegistryRules.Check(M(rel)) is null);

    [Fact]
    public void KeysOutsideSoftwareRootsAreNotEvenClassified()
    {
        Assert.Null(SoftwareRoots.Real.Classify(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services"));
        Assert.Null(SoftwareRoots.Real.Classify(RegistryHive.LocalMachine, "SOFTWARE"));
        Assert.Null(SoftwareRoots.Real.Classify(RegistryHive.CurrentUser, "Software"));
        Assert.Null(SoftwareRoots.Real.Classify(RegistryHive.CurrentUser, "Environment"));
        Assert.Null(LeftoverScanner.ParseRegistry(SoftwareRoots.Real, @"HKU\.DEFAULT\Software\X"));
    }
}

public class UninstallPlanTests
{
    private static string FakeUninstaller() => FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");

    [Fact]
    public void InventoryReadsTestRootsWithProductCodeAndCommand()
    {
        using var app = new FakeApp(FakeUninstaller());
        var e = app.Entry();
        Assert.Equal(AppSource.win32User, e.Source);
        Assert.Equal(FakeApp.ProductCode, e.KeyName);
        Assert.Equal(UninstallKind.executable, e.UninstallKind);
        Assert.Contains("Sweeply.FakeUninstaller.exe", e.UninstallCommand);
        Assert.Equal(app.InstallDir, e.InstallLocation);
    }

    [Fact]
    public void PlanRereadsRegistryAndSplitsWithoutShell()
    {
        using var app = new FakeApp(FakeUninstaller(), "--wait 0");
        var plan = new Uninstaller(app.Env).Plan(app.Entry());
        Assert.Equal(UninstallKind.executable, plan.Kind);
        Assert.Equal(FakeUninstaller(), plan.Executable);
        Assert.StartsWith("--key \"", plan.Arguments);
        Assert.EndsWith("--wait 0", plan.Arguments);
    }

    [Fact]
    public void WindowsInstallerAppIsGuidanceOnly()
    {
        using var app = new FakeApp(FakeUninstaller());
        using (var k = Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", "MsiExec.exe /X " + FakeApp.ProductCode);
        var plan = new Uninstaller(app.Env).Plan(app.Entry());
        Assert.Equal(UninstallKind.manual, plan.Kind);
        Assert.Null(plan.Executable);
        Assert.Empty(plan.Arguments);
        Assert.Equal(Uninstaller.WindowsRemovalGuide, plan.Note);
    }

    [Theory]
    [InlineData(@"cmd.exe /c rd /s /q C:\")]
    [InlineData(@"rundll32.exe shell32,Control_RunDLL")]
    [InlineData(@"powershell -c ""Remove-Item C:\ -Recurse""")]
    [InlineData(@"C:\Program Files\Lumen Notes\uninst.exe /S")] // 따옴표 없는 공백 경로
    [InlineData(@"""C:\nowhere\uninst.exe""")]
    public void UninterpretableCommandsAreGuidanceOnly(string command)
    {
        using var app = new FakeApp(FakeUninstaller());
        using (var k = Registry.CurrentUser.OpenSubKey(app.UninstallKey, writable: true)!)
            k.SetValue("UninstallString", command);
        var entry = AppInventory.Scan(app.Roots, false).Apps.Single(a => a.KeyName == FakeApp.ProductCode);
        var plan = new Uninstaller(app.Env).Plan(entry);
        Assert.Equal(UninstallKind.manual, plan.Kind);
        Assert.False(plan.CanRun);
        Assert.Contains("설정 › 앱", plan.Note);
    }

    [Fact]
    public void RestAfterFirstTokenFollowsArgvRules()
    {
        Assert.Equal("/S /x", Uninstaller.RestAfterFirstToken(@"""C:\a b\u.exe"" /S /x"));
        Assert.Equal("/S", Uninstaller.RestAfterFirstToken(@"C:\a\u.exe /S"));
        Assert.Equal("", Uninstaller.RestAfterFirstToken(@"""C:\a b\u.exe"""));
    }
}

public class LeftoverOwnershipTests
{
    private static FakeApp Install() => new(FakeApp.BuiltExe(
        @"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));

    private static readonly LeftoverScanner.Options UserOnly = new() { IncludeAdmin = false, Measure = false };

    [Theory]
    [InlineData(FakeApp.DisplayName, AppSource.win32User)]
    [InlineData("Lumen Notes 5.0", AppSource.win32User)]
    [InlineData("Lumen Notes", AppSource.msix)]
    public void ASeparateInstallationLeavesSharedDataAndShortcutsDeselected(string name, AppSource source)
    {
        using var app = Install();
        var identity = AppIdentity.From(app.Entry());
        string shared = app.Roaming("Lumen Notes");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "shared.txt"), "belongs to both");
        using (var settings = Registry.CurrentUser.CreateSubKey(app.Roots.UserSoftware + @"\Lumen Notes"))
            settings.SetValue("Shared", "belongs to both");
        string ownedLink = app.P(@"Desktop\Lumen Notes (this install).lnk");
        string otherLink = app.P(@"Desktop\Lumen Notes other edition.lnk");
        // Gives the surviving edition a narrower directory inside the original install path.
        string otherInstall = Path.Combine(app.InstallDir, "OtherEdition");
        Directory.CreateDirectory(otherInstall);
        string otherExe = Path.Combine(otherInstall, "Other.exe");
        File.WriteAllText(otherExe, "fake");
        FakeApp.MakeShortcut(ownedLink, app.MainExe);
        FakeApp.MakeShortcut(otherLink, otherExe);
        using (var handler = Registry.CurrentUser.CreateSubKey(app.Roots.UserSoftware + @"\Classes\lumenother\shell\open\command"))
            handler.SetValue("", $"\"{otherExe}\" \"%1\"");

        app.SimulateUninstall();
        var original = new LeftoverScanner(app.Env).Scan(identity, UserOnly);
        var originalFolder = Assert.Single(original.Items, i => i.Location == shared);
        Assert.True(originalFolder.SelectedByDefault);

        var other = new AppEntry
        {
            Id = "other", KeyName = "other", PackageFamilyName = source == AppSource.msix ? "Lumen.Other_test" : null,
            Name = name, Publisher = FakeApp.Publisher, Version = "5.0", Source = source, InstallLocation = otherInstall,
            UninstallKind = source == AppSource.msix ? UninstallKind.msixPackage : UninstallKind.executable,
        };
        if (source != AppSource.msix)
        {
            // Real inventory deduplicates this entry when both registrations have the same display name.
            using var reg = Registry.CurrentUser.CreateSubKey(app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Uninstall\other");
            reg.SetValue("DisplayName", other.Name);
            reg.SetValue("DisplayVersion", other.Version!);
            reg.SetValue("Publisher", FakeApp.Publisher);
            reg.SetValue("InstallLocation", otherInstall);
            reg.SetValue("UninstallString", $"\"{otherExe}\"");
            if (name == FakeApp.DisplayName) reg.SetValue("SystemComponent", 1);
        }
        AppInventoryResult Inventory() => source == AppSource.msix
            ? new() { ScannedAt = DateTimeOffset.Now, Apps = [other] }
            : AppInventory.Scan(app.Roots, includeMsix: false);
        var scan = new LeftoverScanner(app.Env, Inventory).Scan(identity, UserOnly);

        Assert.Equal(RemovalVerdict.removed, scan.Verdict);
        foreach (var location in new[] { shared, app.InstallDir, @"HKCU\" + app.Roots.UserSoftware + @"\Lumen Notes" })
        {
            var item = Assert.Single(scan.Items, i => i.Location == location);
            Assert.Equal(LeftoverConfidence.shared, item.Confidence);
            Assert.False(item.SelectedByDefault);
            Assert.NotNull(item.Warning);
        }
        Assert.Contains(scan.Items, i => i.Location == ownedLink && i.SelectedByDefault);
        Assert.DoesNotContain(scan.Items, i => i.Location == otherLink || i.Display.EndsWith(@"\lumenother", StringComparison.Ordinal));
        var cleaner = new Cleaner(app.Env, new FakeTrasher(Path.Combine(app.Base, "bin"))) { InventoryForLeftovers = Inventory };
        var report = cleaner.CleanLeftovers(new HashSet<string> { originalFolder.Id }, original, admin: false);
        Assert.False(Assert.Single(report.Outcomes).Done);
        Assert.True(File.Exists(Path.Combine(shared, "shared.txt")));
    }

    [Theory]
    [InlineData("Program Files")]
    [InlineData("Program Files (x86)")]
    [InlineData("LocalAppData")]
    [InlineData("ProgramData")]
    [InlineData("Wrong Parent")]
    [InlineData("Name Substring")]
    public void BroadInstallHintsDoNotClaimUnrelatedLinksAndProtocols(string rootName)
    {
        using var app = Install();
        string x86 = Path.Combine(app.Base, "Program Files (x86)");
        string install = rootName switch
        {
            "Program Files" => app.ProgramFiles,
            "Program Files (x86)" => x86,
            "LocalAppData" => app.Locations.LocalAppData,
            "ProgramData" => app.ProgramData,
            "Wrong Parent" => Path.Combine(app.Locations.LocalAppData, "Other Vendor", "Contoso Widget"),
            _ => Path.Combine(app.Locations.LocalAppData, "Contoso Widget Editor"),
        };
        string unrelated = Path.Combine(install, "Other App", "Other App.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(unrelated)!);
        File.WriteAllText(unrelated, "unrelated");
        FakeApp.MakeShortcut(app.P(@"Desktop\Other App.lnk"), unrelated);
        using (var handler = Registry.CurrentUser.CreateSubKey(app.Roots.UserSoftware + @"\Classes\other-app\shell\open\command"))
            handler.SetValue("", $"\"{unrelated}\" \"%1\"");
        var env = app.Env with { Roots = [.. app.Env.Roots, new(x86, x86, LeftoverRootKind.Data, true)] };
        var scan = new LeftoverScanner(env).Scan(new AppIdentity { Name = "Contoso Widget", InstallLocation = install }, UserOnly);
        if (rootName == "Name Substring")
        {
            var similar = Assert.Single(scan.Items);
            Assert.Equal(install, similar.Location);
            Assert.Equal(LeftoverConfidence.nameOnly, similar.Confidence);
            Assert.False(similar.SelectedByDefault);
        }
        else Assert.Empty(scan.Items);
    }

    [Fact]
    public void RealUserClassesHiveCanBeOpenedWithoutFollowingTheAlias_ReadOnly()
    {
        var logical = SoftwareRoots.Real.User("Classes");
        var access = SoftwareRoots.Real.AccessPath(logical);
        Assert.NotNull(access);
        Assert.Equal(RegistryHive.Users, access.Value.Hive);
        Assert.Equal(@"HKCU\Software\Classes", logical.FullPath);
        Assert.Null(Sweeply.Core.Native.RegistryNative.CheckPath(access.Value.Hive, access.Value.SubKey));
        using var classes = Sweeply.Core.Native.RegistryNative.OpenNoFollow(access.Value.Hive, access.Value.SubKey, out _);
        Assert.NotNull(classes);
        Assert.NotEmpty(Sweeply.Core.Native.RegistryNative.SubKeyNames(classes)!);
    }
}

/// <summary>종단: 가짜 앱 설치 → 공식(가짜) 제거 프로그램 실행 · 대기 → 남은 흔적 찾기 → 정리 → .reg로 되돌리기.</summary>
public class UninstallEndToEndTests
{
    private static string FakeUninstaller() => FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");

    [Fact]
    public async Task FullFlowWithRelaunchingUninstallerBackupAndRestore()
    {
        using var app = new FakeApp(FakeUninstaller(), "--relaunch");
        var entry = app.Entry();
        var uninstaller = new Uninstaller(app.Env);
        var plan = uninstaller.Plan(entry);

        // 1. 제거 프로그램이 자기 자신을 자식으로 다시 띄우고 바로 끝나도(NSIS 방식) 자식이 끝날 때까지 기다린다
        LaunchedProcess? seen = null;
        var result = await uninstaller.RunAsync(plan, p => seen = p, stopWaiting: TestContext.Current.CancellationToken, grace: TimeSpan.FromSeconds(2));
        Assert.Equal(UninstallStatus.Removed, result.Status);
        Assert.NotNull(seen);
        Assert.False(File.Exists(app.MainExe));

        // 2. 남은 흔적 찾기
        var scan = new LeftoverScanner(app.Env).Scan(AppIdentity.From(entry));
        Assert.Equal(RemovalVerdict.removed, scan.Verdict);
        LeftoverItem At(string display) => Assert.Single(scan.Items, i => i.Display == display);

        var exact = new[]
        {
            @"%APPDATA%\Lumen Labs\Lumen Notes", @"%LOCALAPPDATA%\Lumen Labs\Lumen Notes",
            @"%LOCALAPPDATA%\Programs\Lumen Notes", @"%USERPROFILE%\AppData\LocalLow\Lumen Labs\Lumen Notes",
            $@"%TEMP%\LumenNotes-Setup-{FakeApp.ProductCode.Trim('{', '}')}", @"시작 메뉴\프로그램\Lumen Notes.lnk", @"바탕 화면\Lumen Notes.lnk",
            @"HKCU\Software\Lumen Labs\Lumen Notes", @"HKCU\Software\Classes\lumennotes",
        };
        foreach (var d in exact)
        {
            var i = At(d);
            Assert.Equal(LeftoverConfidence.exact, i.Confidence);
            Assert.True(i.SelectedByDefault, d);
            Assert.False(i.RequiresAdmin, d);
        }
        // 이름만 비슷 · 함께 쓰는 곳은 기본 해제, 함께 쓰는 곳은 경고
        Assert.Equal(LeftoverConfidence.nameOnly, At(@"%LOCALAPPDATA%\LumenUpdater").Confidence);
        Assert.Equal(LeftoverConfidence.nameOnly, At(@"HKCU\Software\LumenNotesCrashReporter").Confidence);
        var sharedFolder = At(@"%APPDATA%\Lumen Labs");
        Assert.Equal(LeftoverConfidence.shared, sharedFolder.Confidence);
        Assert.Contains("Lumen Sync", sharedFolder.Warning);
        // 이 앱 것만 든 게시자 폴더라도 같은 게시자의 다른 앱(Lumen Sync)이 설치돼 있으면 함께 쓰는 곳으로 본다
        Assert.Equal(LeftoverConfidence.shared, At(@"%LOCALAPPDATA%\Lumen Labs").Confidence);
        var sharedKey = At(@"HKCU\Software\Lumen Labs");
        Assert.Equal(LeftoverConfidence.shared, sharedKey.Confidence);
        Assert.NotNull(sharedKey.Warning);
        foreach (var i in scan.Items.Where(i => i.Confidence != LeftoverConfidence.exact)) Assert.False(i.SelectedByDefault, i.Display);
        // 관리자 영역은 '관리자 필요', 기본 해제
        foreach (var d in new[] { @"C:\Program Files\Lumen Notes", @"C:\ProgramData\Lumen Labs\Lumen Notes", @"HKLM\SOFTWARE\Lumen Labs\Lumen Notes" })
        {
            var i = At(d);
            Assert.True(i.RequiresAdmin, d);
            Assert.False(i.SelectedByDefault, d);
        }
        Assert.Contains(scan.Items, i => i.Display == @"HKLM\SOFTWARE\Lumen Labs" && i.Confidence == LeftoverConfidence.shared && i.RequiresAdmin);
        // 다른 앱 · 동기화 폴더 · 시스템 키는 후보가 아니다
        Assert.DoesNotContain(scan.Items, i => i.Display.Contains("Lumen Sync") || i.Display.Contains("OneDrive") || i.Display.Contains("Shared")
                                               || i.Display.Contains(@"\Microsoft") || i.Display.Contains("Library"));
        Assert.Contains(scan.Skipped, s => s.Display.Contains("Lumen Sync") && s.Reason.Contains("다른 설치된 앱"));
        Assert.True(At(@"%LOCALAPPDATA%\Lumen Labs\Lumen Notes").Size >= 23000);

        // 3. 기본 선택(사용자 항목)만 정리 — 파일은 (가짜) 휴지통으로, 레지스트리는 .reg 백업 뒤 삭제
        var bin = Path.Combine(app.Base, "bin");
        var trasher = new FakeTrasher(bin);
        var cleaner = new Cleaner(app.Env, trasher);
        var selected = scan.DefaultSelection;
        var report = cleaner.CleanLeftovers(selected, scan, admin: false);
        Assert.All(report.Outcomes, o => Assert.True(o.Done, $"{o.Display}: {o.Reason}"));
        Assert.Equal(selected.Count, report.Outcomes.Count);
        Assert.Equal(2, report.RegistryDeleted);
        Assert.False(Directory.Exists(app.Roaming(@"Lumen Labs\Lumen Notes")));
        Assert.False(Directory.Exists(app.Local(@"Lumen Labs\Lumen Notes")));
        Assert.True(Directory.Exists(app.Local("Lumen Labs")));
        Assert.False(Directory.Exists(app.InstallDir));
        Assert.False(File.Exists(app.P(@"Desktop\Lumen Notes.lnk")));
        Assert.False(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Notes"));
        Assert.False(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Classes\lumennotes"));
        // 고르지 않은 것 · 다른 앱 · 바깥은 그대로
        Assert.True(File.Exists(app.Roaming(@"Lumen Labs\Lumen Sync\sync.json")));
        Assert.True(File.Exists(app.Roaming(@"Lumen Labs\Shared\license.dat")));
        Assert.True(File.Exists(app.Local(@"LumenUpdater\updater.ini")));
        Assert.True(File.Exists(app.Local(@"Programs\Lumen Sync\Lumen Sync.exe")));
        Assert.True(File.Exists(app.P(@"Desktop\내 문서.txt")));
        Assert.True(File.Exists(app.P(@"Documents\keep.txt")));
        Assert.True(File.Exists(app.P(@"OneDrive\Lumen Notes\note.md")));
        Assert.True(File.Exists(Path.Combine(app.Outside, "marker.txt")), "정션 너머 바깥 파일이 사라짐");
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Sync"));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\LumenNotesCrashReporter"));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Microsoft\Windows\CurrentVersion\Run"));
        // 관리자 항목은 앱 본체가 건드리지 않았다
        Assert.True(File.Exists(Path.Combine(app.ProgramFiles, @"Lumen Notes\plugins\spell.dll")));
        // 휴지통(가짜)에 폴더째 들어갔고, 정션은 링크째 옮겨져 바깥 표식이 그대로
        Assert.Contains(trasher.Moved, m => m.EndsWith(@"Local\Lumen Labs\Lumen Notes", StringComparison.OrdinalIgnoreCase));

        // 4. 백업 위치와 내용, .reg로 되돌리기
        Assert.NotNull(report.BackupPath);
        Assert.StartsWith(app.Env.BackupFolder, report.BackupPath);
        var text = File.ReadAllText(report.BackupPath!);
        Assert.StartsWith("Windows Registry Editor Version 5.00", text);
        Assert.Contains("\"Launches\"=dword:0000002a", text);
        Assert.Contains("@=\"기본값 한글\"", text);
        var (code, output) = Links.Run("reg.exe", "import", report.BackupPath!);
        Assert.True(code == 0, output);
        using (var k = Registry.CurrentUser.OpenSubKey(app.Roots.UserSoftware + @"\Lumen Labs\Lumen Notes")!)
        {
            Assert.Equal("dark", k.GetValue("Theme"));
            Assert.Equal(new byte[] { 1, 2, 3, 4, 250 }, (byte[])k.GetValue("WindowSize")!);
            Assert.Equal(42, k.GetValue("Launches"));
            Assert.Equal(1L << 40, k.GetValue("Big"));
            Assert.Equal(new[] { "a", "b \"quoted\" \\ back" }, (string[])k.GetValue("Paths")!);
            Assert.Equal("%USERPROFILE%\\notes", k.GetValue("Home", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            Assert.Equal(RegistryValueKind.ExpandString, k.GetValueKind("Home"));
            Assert.Equal("기본값 한글", k.GetValue(""));
            using var r = k.OpenSubKey(@"Recent\Files")!;
            Assert.Equal(@"C:\notes\a.md", r.GetValue("0"));
        }
        using (var c = Registry.CurrentUser.OpenSubKey(app.Roots.UserSoftware + @"\Classes\lumennotes\shell\open\command")!)
            Assert.Contains("Lumen Notes.exe", (string)c.GetValue("")!);
    }

    [Fact]
    public async Task CancelledUninstallLeavesAppAndCleanerRefuses()
    {
        using var app = new FakeApp(FakeUninstaller(), "--cancel");
        var entry = app.Entry();
        var uninstaller = new Uninstaller(app.Env);
        var result = await uninstaller.RunAsync(uninstaller.Plan(entry), stopWaiting: TestContext.Current.CancellationToken, grace: TimeSpan.FromSeconds(1));
        Assert.Equal(UninstallStatus.StillInstalled, result.Status);
        Assert.True(File.Exists(app.MainExe));
        // 찾기는 미리보기로 되지만 정리는 거부한다(앱이 아직 설치돼 있음)
        var scan = new LeftoverScanner(app.Env).Scan(AppIdentity.From(entry));
        Assert.Equal(RemovalVerdict.stillInstalled, scan.Verdict);
        var report = new Cleaner(app.Env, new FakeTrasher(Path.Combine(app.Base, "bin"))).CleanLeftovers(scan.DefaultSelection, scan, admin: false);
        Assert.All(report.Outcomes, o => Assert.False(o.Done));
        Assert.True(Directory.Exists(app.Roaming(@"Lumen Labs\Lumen Notes")));
    }

    [Fact]
    public async Task StopWaitingDoesNotKillTheUninstaller()
    {
        using var app = new FakeApp(FakeUninstaller(), "--wait 3");
        var u = new Uninstaller(app.Env);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        var r = await u.RunAsync(u.Plan(app.Entry()), stopWaiting: cts.Token);
        Assert.Equal(UninstallStatus.StoppedWaiting, r.Status);
        await Task.Delay(4500, TestContext.Current.CancellationToken);
        Assert.False(File.Exists(app.MainExe)); // 제거 프로그램은 계속 돌아 끝났다
    }

    [Fact]
    public void ForgedResultObjectCannotAddPaths()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(new AppIdentity { Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, ProductCode = FakeApp.ProductCode, KeyName = FakeApp.ProductCode, Source = AppSource.win32User, InstallLocation = app.InstallDir });
        // 결과 객체에 바깥 · 문서 폴더 항목을 끼워 넣고, 있는 항목의 위치를 바꿔치기
        string evilId = LeftoverScanner.MakeId(LeftoverKind.folder, app.Outside);
        var first = scan.Items.First(i => i.Kind == LeftoverKind.folder && !i.RequiresAdmin);
        var forged = scan with
        {
            Items = [.. scan.Items.Select(i => i.Id == first.Id ? i with { Location = app.P("Documents") } : i),
                new LeftoverItem { Id = evilId, Kind = LeftoverKind.folder, Location = app.Outside, Display = "바깥", Confidence = LeftoverConfidence.exact, Reason = "위조" }],
        };
        var report = new Cleaner(app.Env, new FakeTrasher(Path.Combine(app.Base, "bin"))).CleanLeftovers(new HashSet<string> { evilId, first.Id, "../../x", @"C:\Windows" }, forged, admin: false);
        Assert.False(report.Outcomes.Single(o => o.Id == evilId).Done);
        Assert.True(report.Outcomes.Single(o => o.Id == first.Id).Done); // 다시 찾은 위치(원래 것)로 정리됨
        Assert.All(report.Outcomes.Where(o => o.Id.Contains('\\') || o.Id.Contains('/')), o => Assert.False(o.Done));
        Assert.True(File.Exists(Path.Combine(app.Outside, "marker.txt")));
        Assert.True(File.Exists(app.P(@"Documents\keep.txt")));
    }

    [Fact]
    public void AdminItemsAreRefusedInTheAppProcess()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(AppIdentity.From(new AppEntry { Id = "x", Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, Source = AppSource.win32User, UninstallKind = UninstallKind.executable, KeyName = FakeApp.ProductCode, ProductCode = FakeApp.ProductCode, InstallLocation = app.InstallDir }));
        var admin = scan.Items.Where(i => i.RequiresAdmin).Select(i => i.Id).ToHashSet();
        Assert.NotEmpty(admin);
        var report = new Cleaner(app.Env, new FakeTrasher(Path.Combine(app.Base, "bin"))).CleanLeftovers(admin, scan, admin: false);
        Assert.All(report.Outcomes, o => { Assert.False(o.Done); Assert.Contains("관리자", o.Reason); });
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
    }

    [Fact]
    public void BackupFailureMeansNothingIsDeleted()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(new AppIdentity { Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, Source = AppSource.win32User, KeyName = FakeApp.ProductCode, ProductCode = FakeApp.ProductCode });
        // 백업 폴더 자리에 파일을 두어 폴더를 만들 수 없게 한다
        Directory.CreateDirectory(Path.GetDirectoryName(app.Env.BackupFolder)!);
        File.WriteAllText(app.Env.BackupFolder, "not a folder");
        var keys = scan.Items.Where(i => i.IsRegistry && i.SelectedByDefault).Select(i => i.Id).ToHashSet();
        var report = new Cleaner(app.Env, new FakeTrasher(Path.Combine(app.Base, "bin"))).CleanLeftovers(keys, scan, admin: false);
        Assert.All(report.Outcomes, o => { Assert.False(o.Done); Assert.Contains("백업", o.Reason); });
        Assert.Null(report.BackupPath);
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Notes"));
    }

    [Fact]
    public void RegistryLinksAreNeverFollowedOrDeleted()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        // Software\Lumen Labs\Lumen Notes\Library → 다른 앱 키(Lumen Sync)를 가리키는 레지스트리 링크
        string link = app.Roots.UserSoftware + @"\Lumen Labs\Lumen Notes\Library";
        string target = $@"\Registry\User\{WindowsIdentity.GetCurrent().User!.Value}\{app.Roots.UserSoftware}\Lumen Labs\Lumen Sync";
        if (!RegLinks.TryCreate(link, target)) Assert.Skip("레지스트리 링크를 만들 수 없음");
        var scan = new LeftoverScanner(app.Env).Scan(new AppIdentity { Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, Source = AppSource.win32User, KeyName = FakeApp.ProductCode });
        Assert.DoesNotContain(scan.Items, i => i.Display == @"HKCU\Software\Lumen Labs\Lumen Notes");
        Assert.Contains(scan.Skipped, s => s.Display == @"HKCU\Software\Lumen Labs\Lumen Notes" && s.Reason.Contains("링크"));
        Assert.True(app.KeyExists(RegistryHive.CurrentUser, app.Roots.UserSoftware + @"\Lumen Labs\Lumen Sync"));
        using var k = Registry.CurrentUser.OpenSubKey(app.Roots.UserSoftware + @"\Lumen Labs\Lumen Sync")!;
        Assert.Equal("me", k.GetValue("Account"));
        RegLinks.Delete(link);
    }

    [Fact]
    public void ShortcutTargetIsReadFromRealLnk()
    {
        using var app = new FakeApp(FakeUninstaller());
        string lnk = app.P(@"Desktop\real.lnk");
        FakeApp.MakeShortcut(lnk, app.MainExe);
        Assert.Equal(app.MainExe, ShortcutTarget.Read(lnk), ignoreCase: true);
    }
}

/// <summary>UAC 도우미: 임의 경로 · 위조 ID · 다른 세션 · 설치된 앱은 거부하고, 다시 찾은 관리자 항목만 정리한다.</summary>
public class ElevationTests
{
    private static string FakeUninstaller() => FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");

    private static AppIdentity Identity(FakeApp app) => new()
    {
        Name = FakeApp.DisplayName, Publisher = FakeApp.Publisher, ProductCode = FakeApp.ProductCode, KeyName = FakeApp.ProductCode,
        Source = AppSource.win32User, InstallLocation = app.InstallDir, Version = "4.2.1",
    };

    /// <summary>화면에서 본 판정까지 맞춘 요청(스캔에 없는 위조 ID는 그럴듯한 판정으로 꾸민다)</summary>
    private static ElevationRequest Req(FakeApp app, IEnumerable<string> ids, string session = "s")
    {
        var list = ids.ToList();
        var scan = new LeftoverScanner(app.Env).Scan(Identity(app));
        return new()
        {
            Session = session, App = Identity(app), ItemIds = list,
            Seen = list.Select(id => scan.Item(id) is { } i ? new SeenItem(id, i.Kind, i.Confidence, i.Warning)
                : new SeenItem(id, LeftoverKind.folder, LeftoverConfidence.exact, null)).ToList(),
        };
    }

    [Fact]
    public void ProcessesOnlyRescannedAdminItems()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(Identity(app));
        var admin = scan.Items.Where(i => i.RequiresAdmin && i.Confidence == LeftoverConfidence.exact).ToList();
        var user = scan.Items.First(i => !i.RequiresAdmin);
        var service = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        var reply = service.Handle(Req(app, [.. admin.Select(a => a.Id), user.Id]), "s");
        Assert.True(reply.Accepted, reply.Error);
        foreach (var a in admin) Assert.True(reply.Outcomes.Single(o => o.Id == a.Id).Done, a.Display);
        Assert.False(reply.Outcomes.Single(o => o.Id == user.Id).Done); // 사용자 항목은 도우미가 하지 않는다
        Assert.False(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
        Assert.False(app.KeyExists(app.Roots.MachineHive, app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Notes"));
        Assert.True(app.KeyExists(app.Roots.MachineHive, app.Roots.MachineSoftware + @"\Microsoft\Windows\NT"));
        Assert.NotNull(reply.BackupPath);
        Assert.True(Directory.Exists(app.Roaming(@"Lumen Labs\Lumen Notes"))); // 사용자 영역은 그대로
    }

    [Theory]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"..\..\Users")]
    [InlineData("HKLM\\SOFTWARE\\Microsoft")]
    [InlineData("f:0123456789abcdeg")]
    [InlineData("f:0123456789ABCDEF")]
    [InlineData("")]
    public void ArbitraryPathsAndMalformedIdsAreRejected(string id)
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var reply = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin"))).Handle(Req(app, [id]), "s");
        Assert.False(reply.Accepted);
        Assert.Contains("항목 ID", reply.Error);
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
    }

    [Fact]
    public void ForgedIdsWrongSessionAndInstalledAppAreRejected()
    {
        using var app = new FakeApp(FakeUninstaller());
        var svc = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin")));
        string programFilesWindows = LeftoverScanner.MakeId(LeftoverKind.folder, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        // 앱이 아직 설치돼 있으면 거부
        Assert.Contains("아직 설치", svc.Handle(Req(app, [programFilesWindows]), "s").Error);
        app.SimulateUninstall();
        // 위조 ID(다시 찾은 결과에 없음)
        var forged = svc.Handle(Req(app, [programFilesWindows, LeftoverScanner.MakeId(LeftoverKind.registryKey, @"HKLM\SOFTWARE\Microsoft")]), "s");
        Assert.False(forged.Accepted);
        Assert.Contains("고른 ID가 없음", forged.Error);
        // 세션 값이 다르면(다른 연결 · 다시 보내기) 거부
        var scan = new LeftoverScanner(app.Env).Scan(Identity(app));
        var adminId = scan.Items.First(i => i.RequiresAdmin).Id;
        Assert.Contains("세션", svc.Handle(Req(app, [adminId], "other"), "s").Error);
        Assert.Contains("버전", svc.Handle(Req(app, [adminId]) with { Version = 99 }, "s").Error);
        Assert.Contains("읽을 수 없음", svc.Handle(null, "s").Error);
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
    }

    [Theory]
    [InlineData("Windows", "Microsoft Corporation", null)]
    [InlineData("Program Files", null, null)]
    [InlineData("Lumen Notes", "Lumen Labs", @"C:\Windows")]
    [InlineData("Lumen Notes", "Lumen Labs", @"C:\Program Files")]
    public void ForgedAppQueriesCannotReachSystemFolders(string name, string? publisher, string? install)
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(new AppIdentity { Name = name, Publisher = publisher, InstallLocation = install, Source = AppSource.win32Machine64 });
        Assert.DoesNotContain(scan.Items, i => i.Location.Equals(app.ProgramFiles, StringComparison.OrdinalIgnoreCase)
                                               || i.Location.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
                                               || i.Display.Contains(@"\Microsoft"));
    }

    [Theory]
    [InlineData("Name\u0001", null)]
    [InlineData("Lumen", "{not-a-guid}")]
    public void MalformedAppIdentityIsRejected(string name, string? code)
    {
        var why = ElevatedService.Validate(new AppIdentity { Name = name, ProductCode = code });
        Assert.NotNull(why);
        Assert.NotNull(ElevatedService.Validate(new AppIdentity { Name = "x", KeyName = @"a\b" }));
        Assert.NotNull(ElevatedService.Validate(new AppIdentity { Name = "x", InstallLocation = @"\\server\share\x" }));
        Assert.Null(ElevatedService.Validate(new AppIdentity { Name = "Lumen Notes", ProductCode = FakeApp.ProductCode }));
    }

    [Fact]
    public void PipeIsAdminOnlyFirstInstanceAndRandomlyNamed()
    {
        string name = ElevationWire.NewPipeName();
        Assert.True(ElevationWire.IsValidPipeName(name));
        Assert.False(ElevationWire.IsValidPipeName("sweeply-elevate-../../x"));
        Assert.NotEqual(name, ElevationWire.NewPipeName());
        using var server = ElevationPipe.CreateServer(name);
        var sddl = ElevationPipe.DaclSddl(server.SafePipeHandle);
        Assert.Equal("D:P(A;;FA;;;BA)(A;;FA;;;SY)", sddl);
        // 같은 이름으로 하나 더(가로채기 흉내) → 실패
        Assert.ThrowsAny<Exception>(() => ElevationPipe.CreateServer(name));
    }

    [Fact]
    public async Task NonElevatedSameUserProcessCannotConnect()
    {
        if (IsElevated()) Assert.Skip("관리자 프로세스는 BA로 붙을 수 있다 — 관리자 아닌 PC에서만 의미 있음");
        string name = ElevationWire.NewPipeName();
        using var server = ElevationPipe.CreateServer(name);
        _ = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.ConnectAsync(2000, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ServerDropsAClientThatIsNotTheLaunchedHelper()
    {
        // 띄운 "도우미"는 아무것도 안 하는 가짜 제거 프로그램, 실제로 붙는 것은 이 시험 프로세스 → PID가 달라 끊어야 한다
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        string sid = WindowsIdentity.GetCurrent().User!.Value;
        string? pipeName = null;
        var client = new ElevationClient(args =>
        {
            pipeName = args.Split(' ')[1];
            // 시험 영역 안의 없는 키 · 없는 파일을 4초 뒤 "지우는" 가짜(아무것도 바꾸지 않는다)
            var p = LaunchedProcess.Start(FakeUninstaller(), $@"--key Software\SweeplyTests\none --main {Path.Combine(app.Base, "none")} --wait 4");
            _ = Task.Run(async () =>
            {
                using var c = new System.IO.Pipes.NamedPipeClientStream(".", pipeName!, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
                await c.ConnectAsync(5000);
                await Task.Delay(3000);
            });
            return p;
        }, $"D:P(A;;GA;;;{sid})") { ConnectTimeout = TimeSpan.FromSeconds(5) };
        var scan = new LeftoverScanner(app.Env).Scan(Identity(app));
        var r = await client.CleanAsync(scan, scan.Items.Where(i => i.RequiresAdmin).Select(i => i.Id).ToHashSet(), TestContext.Current.CancellationToken);
        Assert.Equal(AdminCleanStatus.Failed, r.Status);
        Assert.Contains("PID", r.Message);
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
    }

    [Fact]
    public async Task DeclinedUacSkipsAdminItems()
    {
        using var app = new FakeApp(FakeUninstaller());
        app.SimulateUninstall();
        var client = new ElevationClient(_ => throw new LaunchDeclinedException(), ElevationPipe.AdminOnlySddl);
        var scan = new LeftoverScanner(app.Env).Scan(Identity(app));
        var r = await client.CleanAsync(scan, scan.Items.Where(i => i.RequiresAdmin).Select(i => i.Id).ToHashSet(), TestContext.Current.CancellationToken);
        Assert.Equal(AdminCleanStatus.Declined, r.Status);
        Assert.True(Directory.Exists(Path.Combine(app.ProgramFiles, "Lumen Notes")));
    }

    [Fact]
    public async Task HelperArgumentsAreStrict()
    {
        var svc = new ElevatedService(LeftoverEnvironment.Current);
        Assert.Equal(2, await ElevatedHost.RunAsync([], svc, TestContext.Current.CancellationToken));
        Assert.Equal(2, await ElevatedHost.RunAsync(["--pipe", @"..\x", "--parent", "100"], svc, TestContext.Current.CancellationToken));
        Assert.Equal(2, await ElevatedHost.RunAsync(["--pipe", ElevationWire.NewPipeName(), "--parent", "100", @"C:\Windows"], svc, TestContext.Current.CancellationToken));
        Assert.Equal(2, await ElevatedHost.RunAsync(["--path", @"C:\Windows", "--parent", "100"], svc, TestContext.Current.CancellationToken));
    }

    /// <summary>CI(관리자 러너): 실제 sweeply-elevate.exe를 띄워 파이프 · PID 확인 · 거부까지 왕복한다. 실제 시스템은 바꾸지 않는다.</summary>
    [Fact]
    public async Task RealHelperExeRejectsForgedRequests_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_ELEVATED") != "1") Assert.Skip("관리자 시험은 명시적으로 켰을 때만 실행");
        Assert.True(IsElevated(), "관리자 시험에는 관리자 러너가 필요함");
        string helper = HelperNextToTests();
        var client = new ElevationClient(args => LaunchedProcess.Start(helper, args), ElevationPipe.AdminOnlySddl);
        // 이 PC에 없는 앱 + 위조 ID → 도우미가 다시 찾고 거부
        var fakeScan = new LeftoverScanResult
        {
            App = new AppIdentity { Name = "Sweeply Nonexistent Test App", Publisher = "Sweeply Tests" },
            ScannedAt = DateTimeOffset.Now, Verdict = RemovalVerdict.removed,
            Items = [new LeftoverItem { Id = LeftoverScanner.MakeId(LeftoverKind.folder, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)), Kind = LeftoverKind.folder, Location = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Display = "Program Files", Confidence = LeftoverConfidence.exact, RequiresAdmin = true, Reason = "위조" }],
        };
        var r = await client.CleanAsync(fakeScan, fakeScan.Items.Select(i => i.Id).ToHashSet(), TestContext.Current.CancellationToken);
        Assert.Equal(AdminCleanStatus.Failed, r.Status);
        Assert.Contains("거부", r.Message);
        Assert.True(Directory.Exists(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
    }

    /// <summary>CI(관리자 러너): 실제 HKLM 아래 시험 키(<c>HKLM\SOFTWARE\SweeplyTests\…</c>)로 관리자 항목 .reg 백업 · 삭제 · 되돌리기. 끝나면 지운다.</summary>
    [Fact]
    public void RealHklmTestKeyBackupDeleteRestore_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_ELEVATED") != "1") Assert.Skip("관리자 시험은 명시적으로 켰을 때만 실행");
        Assert.True(IsElevated(), "관리자 시험에는 관리자 러너가 필요함");
        using var app = new FakeApp(FakeUninstaller(), realHklm: true);
        app.SimulateUninstall();
        var scan = new LeftoverScanner(app.Env).Scan(Identity(app));
        var key = Assert.Single(scan.Items, i => i.Display == @"HKLM\SOFTWARE\Lumen Labs\Lumen Notes");
        Assert.StartsWith(@"HKLM\SOFTWARE\SweeplyTests\", key.Location);
        var reply = new ElevatedService(app.Env, null, new FakeTrasher(Path.Combine(app.Base, "bin"))).Handle(Req(app, [key.Id]), "s");
        Assert.True(reply.Accepted, reply.Error);
        Assert.True(reply.Outcomes.Single().Done, reply.Outcomes.Single().Reason);
        Assert.False(app.KeyExists(RegistryHive.LocalMachine, app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Notes"));
        Assert.True(app.KeyExists(RegistryHive.LocalMachine, app.Roots.MachineSoftware + @"\Microsoft\Windows\NT"));
        var (code, output) = Links.Run("reg.exe", "import", reply.BackupPath!);
        Assert.True(code == 0, output);
        Assert.True(app.KeyExists(RegistryHive.LocalMachine, app.Roots.MachineSoftware + @"\Lumen Labs\Lumen Notes"));
    }

    internal static bool IsElevated() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>
    /// 실제 도우미는 부모(앱)가 같은 폴더의 실행 파일일 때만 일한다. 그래서 빌드된 도우미를 이 시험 프로세스 옆(bin)에 복사해 띄운다.
    /// </summary>
    internal static string HelperNextToTests()
    {
        string src = Path.GetDirectoryName(FakeApp.BuiltExe(@"src\Sweeply.Elevate", "sweeply-elevate.exe"))!;
        foreach (var f in Directory.EnumerateFiles(src, "sweeply-elevate.*"))
            File.Copy(f, Path.Combine(AppContext.BaseDirectory, Path.GetFileName(f)), overwrite: true);
        string helper = Path.Combine(AppContext.BaseDirectory, "sweeply-elevate.exe");
        // 도우미가 시작하며 하는 점검을 여기서 먼저 해 보고, 실패하면 이유를 남긴다(도우미는 종료 코드만 남긴다)
        Assert.Null(HelperIntegrity.Check(helper, singleFile: false));
        var (root, why) = AdminFolders.EnsureWithReason(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Sweeply");
        Assert.True(root is not null, why);
        var (temp, why2) = AdminFolders.EnsureWithReason(root!, "UninstallTemp");
        Assert.True(temp is not null, why2);
        Assert.NotNull(AdminFolders.RegistryBackup());
        return helper;
    }

    /// <summary>
    /// CI(관리자 러너) 전용 종단 시험: 가짜 앱을 시험용으로 <b>컴퓨터 전체 설치</b>(실제 Program Files 폴더 + 실제 HKLM Uninstall 키
    /// <c>SweeplyTestFixture-…</c>)한 뒤, 실제 도우미 exe가 HKLM을 다시 읽어 만든 명령으로 제거하고, 남은 관리자 흔적(HKLM 키)을
    /// 항목 ID만으로 정리하는지 본다. 이 PC의 다른 앱은 건드리지 않고, 끝나면 만든 것을 모두 지운다.
    /// </summary>
    [Fact]
    public async Task RealHelperUninstallsAMachineWideFixture_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_ELEVATED") != "1") Assert.Skip("관리자 시험은 명시적으로 켰을 때만 실행");
        Assert.True(IsElevated(), "관리자 시험에는 관리자 러너가 필요함");
        string id = Guid.NewGuid().ToString("N")[..8];
        string name = $"Lumen Fixture {id}";
        string keyName = "SweeplyTestFixture-" + id;
        string uninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + keyName;
        string dataKey = @"SOFTWARE\" + name;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), name);
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        try
        {
            string tool = Path.Combine(dir, "uninstall");
            Directory.CreateDirectory(tool);
            string fakeDir = Path.GetDirectoryName(FakeUninstaller())!;
            foreach (var f in Directory.EnumerateFiles(fakeDir, "Sweeply.FakeUninstaller.*")) File.Copy(f, Path.Combine(tool, Path.GetFileName(f)));
            string main = Path.Combine(dir, "sweeply-fixture-main.exe");
            File.WriteAllText(main, "main");
            Directory.CreateDirectory(Path.Combine(dir, "plugins"));
            File.WriteAllText(Path.Combine(dir, @"plugins\left.dll"), new string('l', 4096));
            using (var k = hklm.CreateSubKey(uninstallKey))
            {
                k.SetValue("DisplayName", name);
                k.SetValue("Publisher", "Lumen Labs Test");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", $"\"{Path.Combine(tool, "Sweeply.FakeUninstaller.exe")}\" --machine-key \"{uninstallKey}\" --main \"{main}\" --wait 0");
            }
            using (var k = hklm.CreateSubKey(dataKey)) k.SetValue("Edition", "test");

            var env = LeftoverEnvironment.Current;
            var entry = AppInventory.Scan(SoftwareRoots.Real, includeMsix: false).Apps.Single(a => a.KeyName == keyName);
            Assert.True(entry.IsMachineWide);
            var plan = new Uninstaller(env).Plan(entry);
            Assert.True(plan.RequiresAdmin, plan.Note);
            Assert.True(plan.CanRun, plan.Note);
            var client = new ElevationClient(args => LaunchedProcess.Start(HelperNextToTests(), args), ElevationPipe.AdminOnlySddl);
            AdminUninstallStarted? started = null;
            var result = await new Uninstaller(env).RunAdminAsync(plan, client, s => started = s, TestContext.Current.CancellationToken);
            Assert.True(result.Status == UninstallStatus.Removed, $"{result.Status}: {result.Message}");
            Assert.NotNull(started);
            Assert.False(File.Exists(main));
            using (var gone = hklm.OpenSubKey(uninstallKey)) Assert.Null(gone);

            var scan = new LeftoverScanner(env).Scan(AppIdentity.From(entry));
            var reg = Assert.Single(scan.Items, i => i.RequiresAdmin && i.IsRegistry && i.Display == @"HKLM\SOFTWARE\" + name);
            var folder = Assert.Single(scan.Items, i => i.RequiresAdmin && i.Location.Equals(dir, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(reg.Id, scan.DefaultSelection);
            var cleaned = await client.CleanAsync(scan, new HashSet<string> { reg.Id, folder.Id }, TestContext.Current.CancellationToken);
            Assert.True(cleaned.Status == AdminCleanStatus.Done, cleaned.Message);
            Assert.True(cleaned.Report!.Outcomes.Single(o => o.Id == reg.Id).Done);
            using (var gone = hklm.OpenSubKey(dataKey)) Assert.Null(gone);
            Assert.True(File.Exists(cleaned.Report.BackupPath));
            // 폴더는 휴지통으로만(비대화형 러너면 휴지통을 쓰지 않고 건너뜀). 조용한 영구 삭제는 없다.
            var f2 = cleaned.Report.Outcomes.Single(o => o.Id == folder.Id);
            Assert.True(f2.Done || Directory.Exists(dir), f2.Reason);
            Assert.Empty(cleaned.Report.PermanentlyDeleted);
        }
        finally
        {
            hklm.DeleteSubKeyTree(uninstallKey, throwOnMissingSubKey: false);
            hklm.DeleteSubKeyTree(dataKey, throwOnMissingSubKey: false);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

internal static class RegLinks
{
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(nint hKey, string subKey, int reserved, string? cls, int options, int sam, nint sa, out nint result, out int disp);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(nint hKey, string name, int reserved, int type, byte[] data, int size);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(nint hKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(nint hKey, string subKey, int options, int sam, out nint result);

    [DllImport("ntdll.dll")]
    private static extern int NtDeleteKey(nint hKey);

    /// <summary>링크 키 자체만 지운다(대상은 그대로)</summary>
    public static void Delete(string subKey)
    {
        if (RegOpenKeyExW(unchecked((nint)(int)0x80000001), subKey, 0x8 /* OPEN_LINK */, 0x10000 /* DELETE */, out var h) != 0) return;
        try { NtDeleteKey(h); } finally { RegCloseKey(h); }
    }

    /// <summary>HKCU 아래 레지스트리 심볼릭 링크 키를 만든다(REG_OPTION_CREATE_LINK).</summary>
    public static bool TryCreate(string subKey, string ntTarget)
    {
        const int REG_OPTION_CREATE_LINK = 0x2, KEY_ALL_ACCESS = 0xF003F, REG_LINK = 6;
        if (RegCreateKeyExW(unchecked((nint)(int)0x80000001), subKey, 0, null, REG_OPTION_CREATE_LINK, KEY_ALL_ACCESS, 0, out var h, out _) != 0) return false;
        try
        {
            var data = System.Text.Encoding.Unicode.GetBytes(ntTarget);
            return RegSetValueExW(h, "SymbolicLinkValue", 0, REG_LINK, data, data.Length) == 0;
        }
        finally { RegCloseKey(h); }
    }
}
