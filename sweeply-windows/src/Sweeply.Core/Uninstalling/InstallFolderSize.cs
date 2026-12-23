namespace Sweeply.Core;

/// <summary>
/// 레지스트리에 크기(EstimatedSize)가 없는 앱의 설치 폴더를 직접 잰다(읽기만 — 파일을 열지 않는다).
/// 안전할 때만 잰다: 정규화되는 절대 경로, 드라이브 루트 아님, 폴더 자체가 정션 · 링크가 아님, Windows · 사용자 폴더 루트 ·
/// Program Files 루트 · ProgramData 루트 같은 넓은 곳이 아님. 안의 정션 · 링크는 따라가지 않는다(<see cref="FileWalker"/>).
/// </summary>
public static class InstallFolderSize
{
    /// <summary>재지 않는 넓은 폴더(그 자체이거나 그 위면 거부)</summary>
    public static IReadOnlyList<string> BroadFolders { get; } = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "",
    }.Where(p => p.Length > 3).ToList();

    /// <summary>잴 수 있는 설치 폴더면 정규화한 경로, 아니면 null.</summary>
    public static string? SafeFolder(string? installLocation, IReadOnlyList<string>? broad = null)
    {
        if (string.IsNullOrWhiteSpace(installLocation)) return null;
        if (!PathSyntax.TryNormalize(installLocation.Trim().Trim('"'), out var path, out _)) return null;
        if (path.TrimEnd('\\').Length <= 3) return null; // 드라이브 루트
        foreach (var b in broad ?? BroadFolders)
            if (PathSyntax.TryNormalize(b, out var n, out _) && PathSyntax.IsSameOrUnder(n, path)) return null; // 넓은 폴더 자체이거나 그 위
        if (FileWalker.Stat(path) is not { IsDirectory: true } stat || stat.IsReparsePoint) return null;
        return path;
    }

    /// <summary>설치 폴더 크기(바이트). 안전하지 않거나 못 읽으면 null.</summary>
    public static long? Measure(string? installLocation, Func<bool>? isCancelled = null, IReadOnlyList<string>? broad = null)
    {
        if (SafeFolder(installLocation, broad) is not { } path) return null;
        var m = FileWalker.Measure(path, isCancelled);
        return m.FileCount == 0 && m.Bytes == 0 ? null : m.Bytes;
    }
}
