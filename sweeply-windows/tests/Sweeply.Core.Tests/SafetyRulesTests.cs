using System.Text.RegularExpressions;

namespace Sweeply.Core.Tests;

/// <summary>저장소 규칙: 지우는 코드는 Cleaner 한 곳, CLI는 읽기 전용. (빌드 단계 강제는 BannedApiAnalyzers + CI 카나리아)</summary>
public class SafetyRulesTests
{
    private static string WindowsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sweeply.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("sweeply-windows 폴더를 찾지 못함");
    }

    private static IEnumerable<(string Rel, string Text)> Sources(string sub)
    {
        var root = WindowsDir();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(root, sub), "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            yield return (Path.GetRelativePath(root, f), File.ReadAllText(f));
        }
    }

    private static readonly Regex DeletingApis = new(
        @"SetFileInformationByHandle|DeleteFile|RemoveDirectory|IFileOperation\b|SHFileOperation|SHEmptyRecycleBin|MoveFileEx|MoveFileW|FileDisposition|"
        + @"File\.Delete|Directory\.Delete|File\.Move|Directory\.Move|\.MoveTo\(|File\.Replace|DeleteOnClose|DELETE_ON_CLOSE|0x0?4000000\b|"
        + @"FileIO\.FileSystem|NtSetInformationFile|ZwSetInformationFile|MoveFileWithProgress|ReplaceFile|"
        + @"StorageFile|StorageFolder|IStorageItem|DeleteAsync|MoveAsync|RenameAsync|MoveAndReplaceAsync|"
        // 레지스트리 지우기 · 쓰기
        + @"RegDelete|NtDeleteKey|ZwDeleteKey|SHDeleteKey|SHDeleteValue|SHDeleteEmptyKey|DeleteSubKey|DeleteValue|RegSetValue|RegSetKeyValue|SHSetValue|"
        + @"RegCreateKey|RegRestoreKey|RegReplaceKey|RegLoadKey|RegRenameKey|RegCopyTree|RegSaveKey|NtSetValueKey|NtRenameKey|\.SetValue\(|CreateSubKey",
        RegexOptions.Compiled);

    /// <summary>프로세스를 띄우는 API — Uninstalling/ProcessLauncher.cs 하나만</summary>
    private static readonly Regex ProcessApis = new(
        @"CreateProcess|ShellExecute|\bProcess\.Start|WinExec|NtCreateUserProcess",
        RegexOptions.Compiled);

    /// <summary>스토어 앱 제거 — Uninstalling/AppRemover.Msix.cs 하나만</summary>
    private static readonly Regex PackageRemovalApis = new(@"RemovePackage|DeprovisionPackage", RegexOptions.Compiled);

    private static List<string> Offenders(Regex api, string allowedFile)
    {
        return Sources("src")
            .Where(s => !Regex.IsMatch(s.Rel.Replace(Path.DirectorySeparatorChar, '/'), allowedFile))
            .SelectMany(s => s.Text.Split('\n').Select((line, i) => (s.Rel, Line: i + 1, Text: line)))
            .Where(x => !x.Text.TrimStart().StartsWith("//") && !x.Text.TrimStart().StartsWith("///") && api.IsMatch(x.Text))
            .Select(x => $"{x.Rel}:{x.Line}: {x.Text.Trim()}")
            .ToList();
    }

    [Fact]
    public void DeletingApisAppearOnlyInCleanerFiles()
    {
        var offenders = Offenders(DeletingApis, @"^src/Sweeply\.Core/Cleaning/Cleaner[^/]*\.cs$|^src/Sweeply\.Connect/AtomicConfigWrite\.cs$|^src/Sweeply\.Core/PcCare/StartupSwitch\.cs$");
        Assert.True(offenders.Count == 0, "Cleaner 밖에서 지우기 · 옮기기 · 레지스트리 쓰기 API:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void ProcessLaunchingAppearsOnlyInTheLauncher()
    {
        var offenders = Offenders(ProcessApis, @"^src/Sweeply\.Core/Uninstalling/ProcessLauncher\.cs$|^src/Sweeply\.Core/Elevation/HelperLauncher\.cs$");
        Assert.True(offenders.Count == 0, "ProcessLauncher 밖에서 프로세스 실행:\n" + string.Join('\n', offenders));
        var removal = Offenders(PackageRemovalApis, @"^src/Sweeply\.Core/Uninstalling/AppRemover\.Msix\.cs$");
        Assert.True(removal.Count == 0, "AppRemover.Msix 밖에서 스토어 앱 제거:\n" + string.Join('\n', removal));
        // 사용자 범위 런처에는 관리자 승격과 셸 호출이 없다.
        var launcher = Sources("src").Single(s => s.Rel.EndsWith("ProcessLauncher.cs")).Text;
        Assert.DoesNotContain("\"open\"", launcher);
        Assert.DoesNotContain("runas", launcher, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ShellExecuteExW", launcher);
        Assert.Contains("CheckExecutable(exe);", launcher);
        Assert.DoesNotContain("cmd.exe", launcher);
        // UAC 런처는 고정 경로의 도우미 하나만 runas로 띄운다(경로 · 인자를 바깥에서 받지 않는다)
        var helper = Sources("src").Single(s => s.Rel.Replace('\\', '/').EndsWith("Elevation/HelperLauncher.cs")).Text;
        Assert.Contains("public const string HelperFileName = \"sweeply-elevate.exe\";", helper);
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, HelperFileName)", helper);
        Assert.Contains("lpFile = exe,", helper);
        Assert.Contains("string exe = HelperPath;", helper);
        Assert.Contains("return Execute(pin.FinalPath, args, \"runas\");", helper);
        Assert.Contains("fMask = SEE_MASK_CLASSKEY |", helper);
        Assert.DoesNotContain(Sources("src"), s => !s.Rel.EndsWith("HelperLauncher.cs") && s.Text.Contains("HelperLauncher.Execute", StringComparison.Ordinal));
        Assert.Contains("if (!ArgsPattern().IsMatch(args))", helper);
        Assert.Contains("--pipe sweeply-elevate-[0-9a-f]{32} --parent [1-9][0-9]{0,9}$", helper);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(helper, @"ShellExecuteExW\(ref info\)").Cast<Match>());
        // MCP(AI 도구)는 관리자 도우미를 부르지 않는다
        var mcp = Sources("src").Where(s => s.Rel.Replace('\\', '/').StartsWith("src/Sweeply.Mcp/")).ToList();
        Assert.NotEmpty(mcp);
        Assert.DoesNotContain(mcp, m => m.Text.Contains("Elevation", StringComparison.Ordinal) || m.Text.Contains("HelperLauncher", StringComparison.Ordinal));
    }

    [Fact]
    public void BannedApiExceptionIsOnlyTheMsixRemoverInEditorConfig()
    {
        var cfg = File.ReadAllLines(Path.Combine(WindowsDir(), ".editorconfig"));
        var sections = new List<string>();
        string? current = null;
        foreach (var line in cfg.Select(l => l.Trim()))
        {
            if (line.StartsWith('[')) current = line;
            else if (line.Contains("RS0030", StringComparison.Ordinal) && !line.StartsWith('#')) sections.Add(current ?? "(전역)");
        }
        Assert.Equal(["[src/Sweeply.Core/Uninstalling/AppRemover.Msix.cs]"], sections);
        // 그 파일은 다른 금지 API를 부르지 않는다
        var msix = Sources("src").Single(s => s.Rel.EndsWith("AppRemover.Msix.cs")).Text;
        foreach (var banned in File.ReadAllLines(Path.Combine(WindowsDir(), "BannedSymbols.txt")).Where(l => l.Length > 2 && !l.Contains("RemovePackageAsync")))
        {
            var member = banned.Split(';')[0][2..].Split('(')[0];
            var name = member[(member.LastIndexOf('.') + 1)..];
            if (name is "Start" or "Delete" or "Move" or "Copy" or "Replace") Assert.DoesNotContain("." + name + "(", msix);
        }
        foreach (var other in Directory.EnumerateFiles(WindowsDir(), ".editorconfig", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
            if (!string.Equals(other, Path.Combine(WindowsDir(), ".editorconfig"), StringComparison.OrdinalIgnoreCase))
                Assert.DoesNotContain("RS0030", File.ReadAllText(other));
    }

    [Fact]
    public void AtomicConfigWriteOnlyReplacesAndCleansItsOwnTempFile()
    {
        var (_, text) = Sources("src").Single(s => s.Rel.Replace('\\', '/') == "src/Sweeply.Connect/AtomicConfigWrite.cs");
        var code = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
        Assert.Equal(["DeleteFile", "MoveFileEx", "ReplaceFile"], DeletingApis.Matches(code).Select(m => m.Value).Distinct().Order().ToList());
        // DeleteFile은 이 호출이 만든 임시 파일(*.sweeply-tmp-*)에만
        var deletes = code.Split('\n').Where(l => l.Contains("DeleteFile(") && !l.Contains("static partial")).ToList();
        var only = Assert.Single(deletes);
        Assert.Contains("temp.Contains(TempMarker", only);
        Assert.Contains("DeleteFile(temp)", only);
    }

    [Fact]
    public void StartupSwitchOnlySetsStartupApprovedBinaryValues()
    {
        // 시작 프로그램 켬/끔: 레지스트리 쓰기는 RegCreateKeyEx(StartupApproved 키 열기) · RegSetValueEx(REG_BINARY)뿐, 지우기 없음
        var (_, text) = Sources("src").Single(s => s.Rel.Replace('\\', '/') == "src/Sweeply.Core/PcCare/StartupSwitch.cs");
        var code = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
        Assert.Equal(["RegCreateKey", "RegSetValue"], DeletingApis.Matches(code).Select(m => m.Value).Distinct().Order().ToList());
        Assert.Contains("RegSetValueEx(h, valueName, 0, REG_BINARY, p, value.Length)", code);
        Assert.Single(code.Split('\n'), l => l.Contains("RegSetValueEx(h,"));
        Assert.Contains(@"StartupApproved\\(Run|StartupFolder)$", code);
        Assert.Contains("if (hive != RegistryHive.CurrentUser)", code);
        Assert.DoesNotContain("Cleaner", code);
        // Sweeply.Core 밖(앱 · CLI · MCP)에서는 부를 수 없다
        Assert.False(typeof(PathGuard).Assembly.GetType("Sweeply.Core.PcCare.StartupSwitch")!.IsPublic);
        // CLI는 켜고 끄지 않는다
        foreach (var (rel, all) in Sources(Path.Combine("src", "Sweeply.Scan")))
            foreach (var api in new[] { "StartupManager", "ScheduledTaskManager", "SetEnabled", "StartupSwitch", "PutEnabled", ".Undo(" })
                Assert.False(all.Contains(api, StringComparison.Ordinal), $"{rel}: {api}");
    }

    [Fact]
    public void PcCareComInteropExposesOnlyReadsAndTaskEnabled()
    {
        // 작업 스케줄러 · WMI COM 선언: 쓸 수 있는 메서드 이름에 만들기 · 지우기 · 실행 · 멈추기 · 쓰기가 없다(자리 표시 _slotNN만)
        var asm = typeof(PathGuard).Assembly;
        var banned = new Regex(@"Delete|Register|Create|Run$|RunEx|Stop|Put(?!Enabled)|Exec(?!Query)|Method|Set", RegexOptions.IgnoreCase);
        foreach (var name in new[] { "ITaskService", "ITaskFolder", "ITaskFolderCollection", "IRegisteredTaskCollection", "IRegisteredTask",
                     "IWbemLocator", "IWbemServices", "IEnumWbemClassObject", "IWbemClassObject" })
        {
            var t = asm.GetType("Sweeply.Core.PcCare." + name) ?? throw new InvalidOperationException(name);
            foreach (var m in t.GetMethods().Where(m => !m.Name.StartsWith("_slot", StringComparison.Ordinal)))
                Assert.False(banned.IsMatch(m.Name), $"{name}.{m.Name}");
        }
        // 바꾸는 호출은 PutEnabled 하나, ScheduledTasks.cs 안에서만
        var put = Sources("src").Where(s => s.Text.Contains(".PutEnabled(")).Select(s => s.Rel.Replace('\\', '/')).ToList();
        Assert.Equal(["src/Sweeply.Core/PcCare/ScheduledTasks.cs"], put);
        // 이벤트 로그는 읽기만
        Assert.DoesNotContain(Sources("src"), s => Regex.IsMatch(s.Text, @"EvtClearLog|ClearEventLog|EvtExportLog|BackupEventLog|ReportEvent"));
    }

    [Fact]
    public void DeleteAccessIsRequestedOnlyByPathGuardForCleaner()
    {
        // DELETE 접근으로 여는 곳은 PathGuard(Cleaner가 부르는 GuardAccess.Delete 경로) 하나. CreateFile은 private.
        var hits = Sources("src").Where(s => s.Text.Contains("Win32.DELETE") || s.Text.Contains("GuardAccess.Delete"))
            .Select(s => s.Rel.Replace('\\', '/')).OrderBy(x => x).ToList();
        Assert.All(hits, h => Assert.Matches(@"^src/Sweeply\.Core/(Safety/PathGuard\.cs|Cleaning/Cleaner[^/]*\.cs)$", h));
        var win32 = Sources("src").Single(s => s.Rel.EndsWith("Win32.cs")).Text;
        Assert.Contains("private static partial SafeFileHandle CreateFile(", win32);
        Assert.DoesNotContain("public static partial SafeFileHandle CreateFile(", win32);
        // 열기 입구들은 public으로 열려 있지 않다(Check만 public)
        Assert.False(typeof(PathGuard).GetMethod("Open")?.IsPublic ?? false);
        Assert.False(typeof(Cleaner).Assembly.GetType("Sweeply.Core.ITrasher")!.IsPublic);
    }

    [Fact]
    public void BannedApiRuleIsNeverSuppressedInSources()
    {
        var hits = Sources("src").Where(s => s.Text.Contains("RS0030")).Select(s => s.Rel).ToList();
        foreach (var s in new[] { "M:Microsoft.Win32.RegistryKey.DeleteSubKeyTree(System.String)", "M:Microsoft.Win32.RegistryKey.DeleteValue(System.String)",
                     "M:Microsoft.Win32.RegistryKey.SetValue(System.String,System.Object)", "M:Microsoft.Win32.RegistryKey.CreateSubKey(System.String)",
                     "M:Microsoft.Win32.RegistryKey.OpenSubKey(System.String,System.Boolean)" })
            Assert.Contains(s, File.ReadAllText(Path.Combine(WindowsDir(), "BannedSymbols.txt")));
        Assert.Empty(hits);
        var props = File.ReadAllText(Path.Combine(WindowsDir(), "Directory.Build.props"));
        Assert.Contains("Microsoft.CodeAnalysis.BannedApiAnalyzers", props);
        Assert.Contains("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", props);
        Assert.DoesNotContain("NoWarn", props);
        var banned = File.ReadAllText(Path.Combine(WindowsDir(), "BannedSymbols.txt"));
        foreach (var s in new[] { "M:System.IO.File.Delete(System.String)", "M:System.IO.Directory.Delete(System.String,System.Boolean)",
                     "M:System.IO.FileInfo.Delete", "M:System.IO.File.Move(System.String,System.String)", "T:Microsoft.VisualBasic.FileIO.FileSystem",
                     "M:System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo)", "T:Windows.Storage.StorageFile",
                     "T:Windows.Storage.StorageFolder", "M:Windows.Management.Deployment.PackageManager.RemovePackageAsync(System.String)" })
            Assert.Contains(s, banned);
    }

    [Fact]
    public void ScanCliNeverReferencesTheCleaner()
    {
        foreach (var (rel, all) in Sources(Path.Combine("src", "Sweeply.Scan")))
        {
            var text = string.Join('\n', all.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
            Assert.DoesNotContain("Cleaner", text);
            Assert.DoesNotContain("Trasher", text);
            Assert.DoesNotContain("GuardAccess.Delete", text);
        }
        // 어셈블리 수준으로도: CLI가 Cleaner 형식을 참조하지 않는다
        var cli = typeof(Sweeply.Scan.Program).Assembly;
        var refsCleaner = cli.GetTypes().SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                                                                         | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
            .Any(m => m.ReturnType == typeof(Cleaner) || m.GetParameters().Any(p => p.ParameterType == typeof(Cleaner)));
        Assert.False(refsCleaner);
    }
}
