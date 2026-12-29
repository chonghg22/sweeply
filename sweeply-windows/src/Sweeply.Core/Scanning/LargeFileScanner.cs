using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>
/// 프로필에서 큰 파일을 찾는다. 읽기만 하고 파일은 열지 않는다(열거 정보의 크기만 쓴다).
/// 들어가지 않는 곳: <c>AppData</c>, 숨김 · 시스템 항목, 모든 reparse point(정션 · 링크 · OneDrive 폴더), OneDrive 루트.
/// 클라우드 placeholder · 오프라인 파일은 목록에 넣지 않는다.
/// </summary>
public sealed class LargeFileScanner
{
    public UserLocations Locations { get; }
    public string Root { get; }
    public long MinimumSize { get; }

    public LargeFileScanner(UserLocations locations, string? root = null, long minimumSize = 100L * 1000 * 1000)
    {
        Locations = locations;
        Root = root ?? locations.Profile;
        MinimumSize = minimumSize;
    }

    public LargeFileScanResult Scan(Func<bool>? isCancelled = null)
    {
        var files = new List<LargeFile>();
        var skipped = new List<SkippedRoot>();
        bool unreadable = false;
        var unreadableDirs = new List<string>();

        if (!PathSyntax.TryNormalize(Root, out var root, out var rej))
            throw new ArgumentException($"살펴볼 폴더가 올바르지 않음: {rej.Describe()}", nameof(Root));
        if (!PathSyntax.IsSameOrUnder(root, Locations.Profile))
            throw new ArgumentException("살펴볼 폴더는 프로필 안이어야 합니다.", nameof(Root));
        // 동기화 폴더는 등록된 꼴 · 실제 위치를 모두 본다. 걷는 경로도 실제 위치로 바꿔 견준다
        var cloudRoots = Locations.CloudRoots.SelectMany(o => RegisteredPath.Of(o).Forms).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rootForms = RegisteredPath.Of(root).Forms;
        bool InCloud(string path) => RegisteredPath.AnySameOrUnder(rootForms.Select(f => f.TrimEnd('\\') + path[root.TrimEnd('\\').Length..]), cloudRoots);
        if (InCloud(root))
            throw new ArgumentException("클라우드 동기화 폴더(OneDrive · Dropbox …)는 살펴보지 않습니다.", nameof(Root));
        var probe = new PathGuard([], [], Locations.CloudRoots);
        if (!probe.IsUsableRoot(root))
            throw new ArgumentException("살펴볼 폴더가 없거나, 그 폴더 · 상위 폴더가 정션 · 링크입니다.", nameof(Root));

        string appData = Path.Combine(Locations.Profile, "AppData");
        bool ShouldRecurse(WalkEntry e)
        {
            if ((e.Attributes & (Win32.FILE_ATTRIBUTE_HIDDEN | Win32.FILE_ATTRIBUTE_SYSTEM)) != 0) return false;
            if (string.Equals(e.FullPath, appData, StringComparison.OrdinalIgnoreCase)) return false;
            if (InCloud(e.FullPath))
            {
                skipped.Add(new(Locations.Display(e.FullPath), "클라우드 동기화 폴더(OneDrive · Dropbox …)는 건너뜀"));
                return false;
            }
            if (e.Name.StartsWith('.')) return false; // .gradle · .cache 등 도구 폴더(정크 스캔이 따로 본다)
            return true;
        }

        foreach (var e in FileWalker.Walk(root, ShouldRecurse, b => unreadable |= b, isCancelled))
        {
            if (e.IsReparsePoint)
            {
                bool cloudDir = InCloud(e.FullPath);
                skipped.Add(new(Locations.Display(e.FullPath), cloudDir ? "클라우드 동기화 폴더(OneDrive · Dropbox …)는 건너뜀" : "정션 · 링크라 들어가지 않음"));
                continue;
            }
            if (e.IsDirectory) continue;
            if ((e.Attributes & (Win32.FILE_ATTRIBUTE_HIDDEN | Win32.FILE_ATTRIBUTE_SYSTEM)) != 0) continue;
            if (e.IsCloudOrOffline) continue;
            if (e.Length < MinimumSize) continue;
            string display = Locations.Display(e.FullPath);
            files.Add(new LargeFile { Id = display, Path = e.FullPath, Name = e.Name, Size = e.Length, Modified = e.LastWriteTime });
        }
        if (unreadable) unreadableDirs.Add(Locations.Display(root) + " 안의 일부 폴더");
        files.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
        return new LargeFileScanResult
        {
            ScannedAt = DateTimeOffset.Now,
            Root = Locations.Display(root),
            MinimumSize = MinimumSize,
            Files = files,
            Unreadable = unreadableDirs,
            Skipped = skipped.DistinctBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }
}
