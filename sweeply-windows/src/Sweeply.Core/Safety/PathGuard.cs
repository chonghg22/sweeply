using Microsoft.Win32.SafeHandles;
using Sweeply.Core.Native;

namespace Sweeply.Core;

public enum GuardedKind { File, Directory, ReparsePoint }

/// <summary>PathGuard가 열어서 확인한 항목. 핸들은 확인한 그 항목을 가리킨다(Cleaner는 이 핸들로 지운다).</summary>
public sealed class GuardedItem : IDisposable
{
    internal GuardedItem(SafeFileHandle handle, string finalPath, GuardedKind kind, uint attributes, uint reparseTag,
        ulong volumeSerial, Guid fileId, string root, IReadOnlyList<PathGuard.ResolvedRoot> roots)
    {
        RootsSnapshot = roots;
        Handle = handle;
        FinalPath = finalPath;
        Kind = kind;
        Attributes = attributes;
        ReparseTag = reparseTag;
        VolumeSerial = volumeSerial;
        FileId = fileId;
        Root = root;
    }

    internal SafeFileHandle Handle { get; }
    /// <summary>핸들로 얻은 최종 경로(<c>C:\…</c>). 8.3 · 대소문자 · subst가 모두 풀린 꼴.</summary>
    public string FinalPath { get; }
    public GuardedKind Kind { get; }
    public uint Attributes { get; }
    public uint ReparseTag { get; }
    public ulong VolumeSerial { get; }
    public Guid FileId { get; }
    /// <summary>이 항목이 들어 있는 허용 루트(최종 경로)</summary>
    public string Root { get; }
    /// <summary>이 항목을 열 때 확인한 허용 루트들(재귀 삭제 중 자식마다 루트를 다시 열지 않으려고 쓴다)</summary>
    internal IReadOnlyList<PathGuard.ResolvedRoot> RootsSnapshot { get; }

    public void Dispose() => Handle.Dispose();
}

public readonly record struct GuardResult(bool Ok, string? FinalPath, GuardedKind? Kind, PathRejection Rejection)
{
    public static GuardResult Fail(PathRejection r) => new(false, null, null, r);
}

/// <summary>열 때 요청할 권한.</summary>
internal enum GuardAccess
{
    /// <summary>속성만 읽는다(검사 · 시험용).</summary>
    ReadAttributes,
    /// <summary>지울 수 있게 연다(DELETE + 속성 쓰기). Cleaner만 쓴다.</summary>
    Delete,
}

/// <summary>
/// 지우거나 옮기기 전에 경로를 검사한다(Windows). 규칙은 <c>sweeply-windows/README.md</c>와 계획 보고서 3.2.
/// <list type="number">
/// <item>문자열 검사(<see cref="PathSyntax"/>): 드라이브 문자 절대 경로만. UNC · 장치 경로 · ADS · <c>..</c> · 예약 이름 거부. 259자 넘으면 건너뜀.</item>
/// <item>표준화는 핸들로: 링크를 따라가지 않고 열어(<c>FILE_FLAG_OPEN_REPARSE_POINT</c>) <c>GetFinalPathNameByHandleW</c>로 최종 경로를 얻는다(8.3 · 대소문자 · subst · <c>\\?\</c>가 풀린다).</item>
/// <item>조상 폴더(입력 경로와 최종 경로 양쪽)에 reparse point가 하나라도 있으면 거부. 항목 자체가 reparse point이면 링크로 다룬다(따라가지 않음).</item>
/// <item>허용 루트도 매번 같은 방식으로 확인하고, 루트나 그 조상이 reparse point이면 그 루트를 쓰지 않는다.</item>
/// <item>루트 안인지는 최종 경로의 대소문자 무시 비교 + 그 자리 폴더의 (볼륨 일련번호, 파일 ID)가 루트와 같은지로 본다. 다른 볼륨 · 고정 드라이브 아님은 거부.</item>
/// <item>대소문자 구분을 사용하거나 그 상태를 확인할 수 없는 폴더의 경로는 거부한다.</item>
/// <item>OneDrive 루트 아래, 클라우드 placeholder · 오프라인 속성 파일은 열지 않고 거부한다.</item>
/// <item>보호 폴더(드라이브 루트, 프로필, AppData, 알려진 폴더, 허용 루트 자체 …)는 거부, Windows 폴더 · System Volume Information · $Recycle.Bin 아래는 무조건 거부.</item>
/// <item>보호 폴더나 클라우드 동기화 루트를 <b>품고 있는</b> 상위 폴더도 거부한다(통째로 옮기면 함께 사라지므로).</item>
/// </list>
/// </summary>
public sealed class PathGuard
{
    private readonly string[] _rootCandidates;
    private readonly string[] _protected;
    private readonly string[] _cloudRoots;
    private readonly string[] _excluded;
    private readonly string _systemRoot;

    internal sealed record ResolvedRoot(string Path, ulong Volume, Guid FileId);

    /// <param name="allowedRoots">이 폴더들 안만 허용한다. 없는 폴더 · 링크를 거치는 폴더는 쓰지 않는다.</param>
    /// <param name="protectedPaths">그 폴더 자체를 거부할 목록.</param>
    /// <param name="cloudRoots">그 아래 전체를 거부할 클라우드 동기화 루트(OneDrive · Dropbox · Google Drive · iCloud · Box …, 열지도 않는다).</param>
    /// <param name="excludedRoots">그 아래 전체를 거부할 다른 영역(예: 휴지통 모드의 AppData).</param>
    public PathGuard(IEnumerable<string> allowedRoots, IEnumerable<string>? protectedPaths = null,
        IEnumerable<string>? cloudRoots = null, IEnumerable<string>? excludedRoots = null)
    {
        _rootCandidates = allowedRoots.Select(r => PathSyntax.TryNormalize(r, out var n, out _) ? n : null)
            .Where(n => n is not null).Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _systemRoot = PathSyntax.TryNormalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out var w, out _)
            ? w : @"C:\Windows";

        var prot = new List<string>();
        foreach (var p in (protectedPaths ?? []).Concat(AlwaysProtected()))
            AddBothForms(prot, p);
        _protected = prot.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var od = new List<string>();
        foreach (var p in cloudRoots ?? []) AddBothForms(od, p);
        _cloudRoots = od.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var excl = new List<string>();
        foreach (var p in excludedRoots ?? []) AddBothForms(excl, p);
        _excluded = excl.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> AlwaysProtected()
    {
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
                     Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.LocalApplicationData,
                 })
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p)) yield return p;
        }
        var users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!string.IsNullOrEmpty(users)) yield return users;
        var temp = Environment.GetEnvironmentVariable("TEMP");
        if (!string.IsNullOrEmpty(temp)) yield return temp;
    }

    /// <summary>문자열 그대로의 꼴과(있으면) 핸들로 푼 최종 경로 둘 다 넣는다.</summary>
    private static void AddBothForms(List<string> list, string path)
    {
        if (!PathSyntax.TryNormalize(path, out var n, out _)) return;
        list.Add(n);
        using var h = Win32.OpenNoFollow(PathSyntax.ToExtended(n), Win32.FILE_READ_ATTRIBUTES,
            Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out _);
        if (!h.IsInvalid && Win32.FinalPath(h) is { } final && PathSyntax.TryNormalize(final, out var fn, out _))
            list.Add(fn);
    }

    /// <summary>지금 쓸 수 있는 허용 루트(최종 경로). 디스크를 그때그때 다시 읽는다.</summary>
    public IReadOnlyList<string> UsableRoots => ResolveRoots().Select(r => r.Path).ToArray();

    internal List<ResolvedRoot> ResolveRoots()
    {
        var list = new List<ResolvedRoot>();
        foreach (var candidate in _rootCandidates)
        {
            if (ResolveRoot(candidate) is { } r && !list.Any(x => x.FileId == r.FileId && x.Volume == r.Volume))
                list.Add(r);
        }
        return list;
    }

    /// <summary>그 폴더를 허용 루트로 쓸 수 있는지(있는 폴더, 자신 · 조상이 reparse point 아님, 고정 드라이브, OneDrive · 시스템 영역 밖).</summary>
    public bool IsUsableRoot(string path) =>
        PathSyntax.TryNormalize(path, out var n, out _) && ResolveRoot(n) is not null;

    private ResolvedRoot? ResolveRoot(string candidate)
    {
        if (candidate.Length <= 3) return null; // 드라이브 루트는 허용 루트가 될 수 없다
        if (AncestorCheck(candidate) != PathRejection.None) return null;
        using var h = Win32.OpenNoFollow(PathSyntax.ToExtended(candidate), Win32.FILE_READ_ATTRIBUTES,
            Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out _);
        if (h.IsInvalid) return null;
        if (!Win32.TryGetAttributeTag(h, out var tag)) return null;
        if ((tag.FileAttributes & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0) return null;
        if ((tag.FileAttributes & Win32.FILE_ATTRIBUTE_DIRECTORY) == 0) return null;
        var final = Win32.FinalPath(h);
        if (final is null || !PathSyntax.TryNormalize(final, out var fn, out _)) return null;
        if (fn.Length <= 3) return null;
        if (AncestorCheck(fn) != PathRejection.None) return null;
        if (Win32.GetDriveType(PathSyntax.DriveRoot(fn)) != Win32.DRIVE_FIXED) return null;
        if (IsSystemArea(fn) || IsCloudRoot(fn) || IsExcluded(fn)) return null;
        if (!Win32.TryGetId(h, out var id)) return null;
        return new ResolvedRoot(fn, id.VolumeSerialNumber, id.FileId);
    }

    /// <summary>검사만 한다(속성 읽기 권한으로 열고 바로 닫는다).</summary>
    public GuardResult Check(string path)
    {
        using var item = Open(path, GuardAccess.ReadAttributes, out var rejection);
        return item is null ? GuardResult.Fail(rejection) : new GuardResult(true, item.FinalPath, item.Kind, PathRejection.None);
    }

    /// <summary>
    /// 검사를 통과하면 그 항목을 연 핸들을 돌려준다(링크를 따라가지 않는다). 실패하면 null과 이유.
    /// </summary>
    internal GuardedItem? Open(string path, GuardAccess access, out PathRejection rejection)
    {
        if (!PathSyntax.TryNormalize(path, out var normalized, out rejection)) return null;
        if (normalized.Length <= 3) { rejection = PathRejection.ProtectedPath; return null; }
        if (normalized.Length > PathSyntax.MaxPathLength) { rejection = PathRejection.PathTooLong; return null; }

        // 문자열 단계에서 미리 거르는 것(디스크를 읽기 전에)
        if (IsCloudRoot(normalized)) { rejection = PathRejection.CloudSyncFolder; return null; }
        if (IsExcluded(normalized)) { rejection = PathRejection.ExcludedArea; return null; }
        if (IsSystemArea(normalized)) { rejection = PathRejection.SystemArea; return null; }

        // 입력 경로의 조상에 정션 · 링크가 있으면 거부(그 너머는 다른 드라이브 · 사용자 자료일 수 있다)
        rejection = AncestorCheck(normalized);
        if (rejection != PathRejection.None) return null;

        // 항목 자체를 열기 전에, 열거 정보만으로 클라우드 파일인지 본다(열면 내려받기가 일어날 수 있다)
        if (!Win32.TryGetEntryInfo(PathSyntax.ToExtended(normalized), out var attrs, out var tagValue, out var err))
        {
            rejection = MapError(err);
            return null;
        }
        if (Win32.IsCloudOrOffline(attrs, tagValue)) { rejection = PathRejection.CloudFile; return null; }

        return OpenVerified(normalized, access, expectedFinal: null, out rejection);
    }

    /// <summary>
    /// 이미 확인한 폴더 <paramref name="parent"/> 안의 항목 <paramref name="childName"/>을 연다(재귀 삭제용).
    /// 긴 경로도 받는다(<c>\\?\</c>). 열고 나서 최종 경로가 "부모의 지금 최종 경로 + 이름"과 같은지 확인한다 —
    /// 그 사이에 부모 경로에 정션이 끼어들었으면 거부한다.
    /// </summary>
    internal GuardedItem? OpenChild(GuardedItem parent, string childName, GuardAccess access, out PathRejection rejection)
    {
        rejection = PathRejection.InvalidComponent;
        if (childName.Length == 0 || childName is "." or ".." || childName.IndexOfAny(['\\', '/', ':']) >= 0) return null;
        var parentNow = Win32.FinalPath(parent.Handle);
        if (parentNow is null || !PathSyntax.TryNormalize(parentNow, out var parentFinal, out _)
            || !string.Equals(parentFinal, parent.FinalPath, StringComparison.OrdinalIgnoreCase))
        {
            rejection = PathRejection.IdentityMismatch;
            return null;
        }
        string childPath = parentFinal + "\\" + childName;
        if (!Win32.TryGetEntryInfo(PathSyntax.ToExtended(childPath), out var attrs, out var tagValue, out var err))
        {
            rejection = MapError(err);
            return null;
        }
        if (Win32.IsCloudOrOffline(attrs, tagValue)) { rejection = PathRejection.CloudFile; return null; }
        return OpenVerified(childPath, access, expectedFinal: childPath, out rejection, allowLong: true, rootHint: parent);
    }

    private GuardedItem? OpenVerified(string normalized, GuardAccess access, string? expectedFinal,
        out PathRejection rejection, bool allowLong = false, GuardedItem? rootHint = null)
    {
        uint desired = Win32.FILE_READ_ATTRIBUTES | Win32.SYNCHRONIZE;
        if (access == GuardAccess.Delete) desired |= Win32.DELETE | Win32.FILE_WRITE_ATTRIBUTES;
        var h = Win32.OpenNoFollow(PathSyntax.ToExtended(normalized), desired,
            Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out var err);
        if (h.IsInvalid)
        {
            h.Dispose();
            rejection = MapError(err);
            return null;
        }
        bool keep = false;
        try
        {
            if (!Win32.TryGetAttributeTag(h, out var tag)) { rejection = PathRejection.Unverifiable; return null; }
            if (Win32.IsCloudOrOffline(tag.FileAttributes, tag.ReparseTag)) { rejection = PathRejection.CloudFile; return null; }

            var finalRaw = Win32.FinalPath(h);
            if (finalRaw is null || !PathSyntax.TryNormalize(finalRaw, out var final, out _))
            {
                // 최종 경로 성분에 끝의 점 같은 것이 있으면 여기서 실패한다 — 확인 못 한 것은 지우지 않는다
                rejection = PathRejection.Unverifiable;
                return null;
            }
            if (!allowLong && final.Length > PathSyntax.MaxPathLength) { rejection = PathRejection.PathTooLong; return null; }
            if (expectedFinal is not null && !string.Equals(final, expectedFinal, StringComparison.OrdinalIgnoreCase))
            {
                rejection = PathRejection.IdentityMismatch;
                return null;
            }

            if (Win32.GetDriveType(PathSyntax.DriveRoot(final)) != Win32.DRIVE_FIXED) { rejection = PathRejection.NotFixedDrive; return null; }
            if (IsSystemArea(final)) { rejection = PathRejection.SystemArea; return null; }
            if (IsCloudRoot(final)) { rejection = PathRejection.CloudSyncFolder; return null; }
            if (IsExcluded(final)) { rejection = PathRejection.ExcludedArea; return null; }

            // 최종 경로(subst · 8.3이 풀린 꼴)의 조상에도 reparse point가 없어야 한다.
            // 자식은 "확인한 부모의 지금 최종 경로 + 이름"과 같음을 위에서 확인했으므로 다시 걷지 않는다.
            if (rootHint is null)
            {
                rejection = AncestorCheck(final);
                if (rejection != PathRejection.None) return null;
            }

            if (!Win32.TryGetId(h, out var id)) { rejection = PathRejection.Unverifiable; return null; }

            var roots = rootHint?.RootsSnapshot ?? ResolveRoots();
            if (roots.Any(r => (r.Volume == id.VolumeSerialNumber && r.FileId == id.FileId)
                               || string.Equals(r.Path, final, StringComparison.OrdinalIgnoreCase)))
            {
                rejection = PathRejection.IsAllowedRoot;
                return null;
            }
            if (_protected.Any(p => string.Equals(p, final, StringComparison.OrdinalIgnoreCase)))
            {
                rejection = PathRejection.ProtectedPath;
                return null;
            }

            var root = roots.Where(r => PathSyntax.IsStrictlyUnder(final, r.Path)).MaxBy(r => r.Path.Length);
            if (root is null)
            {
                rejection = roots.Any(r => r.Volume != id.VolumeSerialNumber) && !roots.Any(r => r.Volume == id.VolumeSerialNumber)
                    ? PathRejection.OtherVolume : PathRejection.OutsideAllowedRoots;
                if (roots.Count == 0) rejection = PathRejection.OutsideAllowedRoots;
                return null;
            }
            if (root.Volume != id.VolumeSerialNumber) { rejection = PathRejection.OtherVolume; return null; }

            // 대소문자만 다른 이름(대소문자 구분 폴더) 함정: 그 자리의 폴더가 정말 루트와 같은 폴더인지 ID로 본다
            if (rootHint is null)
            {
                string prefix = final[..root.Path.Length];
                using var rh = Win32.OpenNoFollow(PathSyntax.ToExtended(prefix), Win32.FILE_READ_ATTRIBUTES,
                    Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out _);
                if (rh.IsInvalid || !Win32.TryGetId(rh, out var rid)) { rejection = PathRejection.Unverifiable; return null; }
                if (rid.VolumeSerialNumber != root.Volume || rid.FileId != root.FileId)
                {
                    rejection = PathRejection.IdentityMismatch;
                    return null;
                }
            }

            GuardedKind kind = (tag.FileAttributes & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? GuardedKind.ReparsePoint
                : (tag.FileAttributes & Win32.FILE_ATTRIBUTE_DIRECTORY) != 0 ? GuardedKind.Directory : GuardedKind.File;
            rejection = rootHint is null
                ? CheckAncestorCaseSensitivity(final)
                : DirectoryCaseRejection(Win32.DirectoryCaseFlags(rootHint.Handle));
            if (rejection != PathRejection.None) return null;
            if (kind == GuardedKind.Directory)
            {
                rejection = DirectoryCaseRejection(Win32.DirectoryCaseFlags(h));
                if (rejection != PathRejection.None) return null;
                if (HoldsProtected(final)) { rejection = PathRejection.HoldsProtected; return null; }
            }

            keep = true;
            rejection = PathRejection.None;
            return new GuardedItem(h, final, kind, tag.FileAttributes, tag.ReparseTag, id.VolumeSerialNumber, id.FileId, root.Path, roots);
        }
        finally
        {
            if (!keep) h.Dispose();
        }
    }

    /// <summary>드라이브 루트 아래부터 자기 바로 위까지 각 폴더를 열지 않고 열거 정보로 본다.</summary>
    internal static PathRejection AncestorCheck(string normalized)
    {
        foreach (var ancestor in PathSyntax.Ancestors(normalized))
        {
            if (!Win32.TryGetEntryInfo(PathSyntax.ToExtended(ancestor), out var a, out _, out var err))
                return MapError(err);
            if ((a & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0) return PathRejection.AncestorReparsePoint;
            if ((a & Win32.FILE_ATTRIBUTE_DIRECTORY) == 0) return PathRejection.NotFound;
        }
        return PathRejection.None;
    }

    private static PathRejection CheckAncestorCaseSensitivity(string final)
    {
        foreach (var ancestor in PathSyntax.Ancestors(final).Prepend(PathSyntax.DriveRoot(final)))
        {
            using var directory = Win32.OpenNoFollow(PathSyntax.ToExtended(ancestor), Win32.FILE_READ_ATTRIBUTES,
                Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out _);
            if (directory.IsInvalid || !Win32.TryGetAttributeTag(directory, out var tag))
                return PathRejection.Unverifiable;
            if ((tag.FileAttributes & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return PathRejection.AncestorReparsePoint;
            if ((tag.FileAttributes & Win32.FILE_ATTRIBUTE_DIRECTORY) == 0)
                return PathRejection.Unverifiable;
            var rejection = DirectoryCaseRejection(Win32.DirectoryCaseFlags(directory));
            if (rejection != PathRejection.None) return rejection;
        }
        return PathRejection.None;
    }

    internal static PathRejection DirectoryCaseRejection(uint? flags) => flags switch
    {
        0 => PathRejection.None,
        null => PathRejection.Unverifiable,
        _ => PathRejection.CaseSensitiveDirectory,
    };

    private bool IsSystemArea(string normalized)
    {
        if (PathSyntax.IsSameOrUnder(normalized, _systemRoot)) return true;
        var parts = normalized[3..].Split('\\');
        return parts.Length > 0 && (parts[0].Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
                                    || parts[0].Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                                    || parts[0].Equals("$RECYCLER", StringComparison.OrdinalIgnoreCase)
                                    || parts[0].Equals("Recovery", StringComparison.OrdinalIgnoreCase));
    }

    private bool IsCloudRoot(string normalized) => _cloudRoots.Any(e => PathSyntax.IsSameOrUnder(normalized, e));

    /// <summary>이 폴더 안에 보호 폴더 · 동기화 루트가 (지금 실제로) 있는지. 없는지 확실하지 않으면 있는 것으로 본다.</summary>
    private bool HoldsProtected(string final) => _protected.Concat(_cloudRoots).Any(p => PathSyntax.IsStrictlyUnder(p, final)
        && (Win32.TryGetEntryInfo(PathSyntax.ToExtended(p), out _, out _, out var err) || MapError(err) != PathRejection.NotFound));

    private bool IsExcluded(string normalized) => _excluded.Any(e => PathSyntax.IsSameOrUnder(normalized, e));

    internal static PathRejection MapError(int err) => err switch
    {
        Win32.ERROR_FILE_NOT_FOUND or Win32.ERROR_PATH_NOT_FOUND => PathRejection.NotFound,
        Win32.ERROR_ACCESS_DENIED => PathRejection.AccessDenied,
        Win32.ERROR_SHARING_VIOLATION or Win32.ERROR_LOCK_VIOLATION => PathRejection.InUse,
        Win32.ERROR_FILENAME_EXCED_RANGE => PathRejection.PathTooLong,
        Win32.ERROR_INVALID_NAME => PathRejection.InvalidComponent,
        Win32.ERROR_CANT_ACCESS_FILE or Win32.ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING => PathRejection.CloudFile,
        _ => PathRejection.Unverifiable,
    };
}
