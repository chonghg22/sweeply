using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Sweeply.Core.Tests;

/// <summary>
/// 시험용 임시 폴더. 모든 쓰기 · 지우기는 이 폴더(<c>%TEMP%\sweeply-tests-…</c>) 안에서만 한다.
/// 정리할 때 정션 · 링크를 먼저 링크만 지워서, 링크 너머(바깥 표식 · 다른 드라이브)를 절대 건드리지 않는다.
/// </summary>
public sealed class TempArea : IDisposable
{
    public string Base { get; }

    public TempArea()
    {
        Base = Path.Combine(Path.GetTempPath(), "sweeply-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Base);
    }

    public string Dir(params string[] parts)
    {
        var p = Path.Combine([Base, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string relative, string content = "x", DateTime? lastWrite = null)
    {
        var p = Path.Combine(Base, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        if (lastWrite is { } t) System.IO.File.SetLastWriteTime(p, t);
        return p;
    }

    public void Dispose() => SafeDeleteTree(Base, Base);

    /// <summary>
    /// <paramref name="mustBeUnder"/> 안만 지운다. reparse point는 따라가지 않고 링크만 지운다.
    /// </summary>
    public static void SafeDeleteTree(string path, string mustBeUnder)
    {
        string tempRoot = Path.GetFullPath(Path.GetTempPath());
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(mustBeUnder), StringComparison.OrdinalIgnoreCase)
            || !full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !full.Contains("sweeply-tests-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"시험 정리가 임시 폴더 밖을 지우려 함: {full}");
        try
        {
            var info = new DirectoryInfo(full);
            if (!info.Exists) return;
            UnlinkAll(info);
            foreach (var f in info.EnumerateFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
            info.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 잠긴 파일 등은 남겨 둔다(임시 폴더라 OS가 나중에 치운다)
        }
    }

    private static void UnlinkAll(DirectoryInfo dir)
    {
        foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (e is DirectoryInfo d) d.Delete(false); // 링크만 지운다(RemoveDirectory는 정션을 따라가지 않는다)
                else e.Delete();
                continue;
            }
            if (e is DirectoryInfo sub) UnlinkAll(sub);
        }
    }
}

/// <summary>공백 · 한글이 든 가짜 프로필(<c>Users\홍 길동 test</c>)과 그 바깥 폴더.</summary>
public sealed class FakeProfile : IDisposable
{
    public TempArea Area { get; } = new();
    public string Profile { get; }
    public string Outside { get; }
    public UserLocations Locations { get; }

    public FakeProfile()
    {
        Profile = Area.Dir("Users", "홍 길동 test");
        Outside = Area.Dir("outside");
        foreach (var d in new[] { @"AppData\Local\Temp", @"AppData\Roaming", @"AppData\LocalLow", "Documents", "Desktop", "Downloads", "OneDrive" })
            Directory.CreateDirectory(Path.Combine(Profile, d));
        Locations = UserLocations.Fake(Profile);
    }

    public string Local(string rel) => Path.Combine(Profile, "AppData", "Local", rel);
    public string Roaming(string rel) => Path.Combine(Profile, "AppData", "Roaming", rel);
    public string P(string rel) => Path.Combine(Profile, rel);

    public string Write(string fullPath, string content = "data", DateTime? lastWrite = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        if (lastWrite is { } t) File.SetLastWriteTime(fullPath, t);
        return fullPath;
    }

    public void Dispose() => Area.Dispose();
}

public static class Links
{
    /// <summary>정션 만들기(<c>mklink /J</c>, 관리자 불필요). 실패하면 예외.</summary>
    public static void Junction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.Default,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0 || !Directory.Exists(link))
            throw new InvalidOperationException($"정션을 만들지 못함: {p.StandardError.ReadToEnd()}");
    }

    private const int SYMBOLIC_LINK_FLAG_DIRECTORY = 0x1;
    private const int SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE = 0x2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern byte CreateSymbolicLinkW(string lpSymlinkFileName, string lpTargetFileName, int dwFlags);

    /// <summary>심볼릭 링크(개발자 모드 또는 관리자 필요). 못 만들면 false.</summary>
    public static bool TrySymlink(string link, string target, bool directory)
    {
        int flags = SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE | (directory ? SYMBOLIC_LINK_FLAG_DIRECTORY : 0);
        return CreateSymbolicLinkW(link, target, flags) != 0;
    }

    /// <summary>CI(관리자)에서는 심볼릭 링크 시험을 건너뛰지 않는다.</summary>
    public static bool SymlinksRequired => Environment.GetEnvironmentVariable("SWEEPLY_REQUIRE_SYMLINKS") == "1";

    public static void RequireSymlink(string link, string target, bool directory)
    {
        if (TrySymlink(link, target, directory)) return;
        if (SymlinksRequired) Assert.Fail($"심볼릭 링크를 만들지 못함(오류 {Marshal.GetLastWin32Error()})");
        Assert.Skip("심볼릭 링크를 만들 권한이 없음(개발자 모드 또는 관리자 필요). CI에서는 필수.");
    }

    public static (int ExitCode, string Output) Run(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o);
    }
}

/// <summary>휴지통 대신 시험 폴더로 옮기는 가짜(맥 시험과 같은 방식).</summary>
internal sealed class FakeTrasher(string bin) : ITrasher
{
    public TrashOutcome Outcome { get; set; } = TrashOutcome.Recycled;
    public string? Refuse { get; set; }
    public List<string> Moved { get; } = [];

    public string? CanRecycle(string finalPath, long size) => Refuse;

    public TrashResult MoveToRecycleBin(GuardedItem item)
    {
        Directory.CreateDirectory(bin);
        if (Outcome == TrashOutcome.Failed) return new(TrashOutcome.Failed, "가짜 실패");
        string dest = Path.Combine(bin, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(item.FinalPath));
        if (item.Kind == GuardedKind.Directory) Directory.Move(item.FinalPath, dest); // 같은 볼륨 이름 바꾸기: 안의 정션은 링크째 옮겨진다
        else File.Move(item.FinalPath, dest);
        Moved.Add(item.FinalPath);
        return new(Outcome);
    }
}
