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
        + @"File\.Delete|Directory\.Delete|File\.Move|Directory\.Move|\.MoveTo\(|File\.Replace|DeleteOnClose|DELETE_ON_CLOSE|0x0?4000000|RemovePackageAsync|"
        + @"DeprovisionPackage|Process\.Start|FileIO\.FileSystem|NtSetInformationFile|ZwSetInformationFile|MoveFileWithProgress|ReplaceFile|"
        + @"ShellExecute|CreateProcess|StorageFile|StorageFolder|IStorageItem|DeleteAsync|MoveAsync|RenameAsync|MoveAndReplaceAsync",
        RegexOptions.Compiled);

    [Fact]
    public void DeletingApisAppearOnlyInCleanerFiles()
    {
        var offenders = Sources("src")
            .Where(s => !Regex.IsMatch(s.Rel, @"^src[\\/]Sweeply\.Core[\\/]Cleaning[\\/]Cleaner[^\\/]*\.cs$"))
            // 유일한 예외: AI 설정 파일의 원자적 쓰기(ReplaceFileW · MoveFileExW, 실패 때 자기 임시 파일만 DeleteFileW). 아래 시험이 범위를 고정한다.
            .Where(s => !Regex.IsMatch(s.Rel, @"^src[\\/]Sweeply\.Connect[\\/]AtomicConfigWrite\.cs$"))
            .SelectMany(s => s.Text.Split('\n').Select((line, i) => (s.Rel, Line: i + 1, Text: line)))
            .Where(x => !x.Text.TrimStart().StartsWith("//") && !x.Text.TrimStart().StartsWith("///") && DeletingApis.IsMatch(x.Text))
            .Select(x => $"{x.Rel}:{x.Line}: {x.Text.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "Cleaner 밖에서 지우기 · 옮기기 API:\n" + string.Join('\n', offenders));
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
