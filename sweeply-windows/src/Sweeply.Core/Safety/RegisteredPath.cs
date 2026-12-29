using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>
/// 다른 프로그램이 등록해 둔 경로(동기화 폴더 · 알려진 폴더 · 다른 앱의 설치 위치)를 비교할 수 있는 꼴로 푼 것.
/// <b>보호할 곳을 알아낼 때만</b> 쓴다 — 정리할 대상은 여기를 거치지 않고 <see cref="PathGuard"/>가 링크를 따라가지 않고 연다.
/// <list type="bullet">
/// <item><see cref="Forms"/>: 적힌 그대로(<c>/</c> → <c>\</c>, <c>..</c> 정리), 그 자리의 최종 경로(8.3 · 상위 정션 · subst가 풀림),
///   링크를 따라간 실제 위치. 아직 없는 폴더는 있는 데까지 풀고 나머지를 붙인다.</item>
/// <item><see cref="Unresolved"/>: 어디를 가리키는지 확인하지 못함. 부르는 쪽은 무시하지 말고 거부하거나 기본 해제로 다룬다.</item>
/// </list>
/// 원격 서버와 지금 없는 드라이브는 이 PC에서 정리하는 폴더 안일 수 없으므로 확인하지 못한 것으로 보지 않는다(네트워크에 접속하지도 않는다).
/// </summary>
internal sealed record RegisteredPath(IReadOnlyList<string> Forms, bool Unresolved)
{
    private static readonly RegisteredPath Elsewhere = new([], false);
    private static readonly RegisteredPath Unknown = new([], true);

    /// <summary><paramref name="roots"/> 가운데 하나라도 <paramref name="paths"/> 가운데 하나와 같거나 그 위인지.</summary>
    public static bool AnySameOrUnder(IEnumerable<string> paths, IEnumerable<string> roots) =>
        paths.Any(p => roots.Any(r => PathSyntax.IsSameOrUnder(p, r)));

    public static RegisteredPath Of(string? registered)
    {
        string s = Environment.ExpandEnvironmentVariables((registered ?? "").Trim().Trim('"').Trim()).Replace('/', '\\');
        if (s.Length == 0) return Elsewhere;
        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = @"\\?\" + s[4..];
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s[8..];
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            if (s[4..].StartsWith("Volume{", StringComparison.OrdinalIgnoreCase))
            {
                using var volume = Win32.OpenFollowForAttributes(@"\\?\" + s[4..], out _);
                return !volume.IsInvalid && Win32.FinalPath(volume) is { } f && PathSyntax.TryNormalize(f, out var vn, out _) ? new([vn], false) : Unknown;
            }
            s = s[4..];
        }
        if (s.StartsWith(@"\\", StringComparison.Ordinal)) return IsThisPc(HostOf(s)) ? Unknown : Elsewhere;

        // 드라이브 문자로 시작하는 절대 경로만 푼다(C:foo · foo · \foo는 기준 폴더를 알 수 없다)
        if (s.Length == 2 && s[1] == ':') s += "\\";
        if (s.Length < 3 || !char.IsAsciiLetter(s[0]) || s[1] != ':' || s[2] != '\\') return Unknown;
        try { s = Path.GetFullPath(s); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return Unknown; }
        return PathSyntax.TryNormalize(s, out var normalized, out _) ? Resolve(normalized) : Unknown;
    }

    private static RegisteredPath Resolve(string normalized)
    {
        var forms = new List<string> { normalized };
        void Add(string path)
        {
            if (!forms.Contains(path, StringComparer.OrdinalIgnoreCase)) forms.Add(path);
        }
        RegisteredPath Result(bool unresolved) => new(forms, unresolved);

        string root = PathSyntax.DriveRoot(normalized);
        switch (Win32.GetDriveType(root))
        {
            case Win32.DRIVE_NO_ROOT_DIR: return Result(false);
            case Win32.DRIVE_REMOTE: return Result((Win32.DosDevice(root) ?? "").Split('\\').Any(IsThisPc));
        }

        // 그 자리(링크이면 링크 자체)의 최종 경로
        using (var here = Win32.OpenNoFollow(PathSyntax.ToExtended(normalized), Win32.FILE_READ_ATTRIBUTES,
                   Win32.FILE_SHARE_READ | Win32.FILE_SHARE_WRITE | Win32.FILE_SHARE_DELETE, out _))
            if (!here.IsInvalid && Win32.FinalPath(here) is { } f && PathSyntax.TryNormalize(f, out var hn, out _)) Add(hn);

        // 링크를 따라간 실제 위치. 열리지 않으면 열리는 상위 폴더까지 올라가 나머지 이름을 붙인다
        string probe = normalized, tail = "";
        while (true)
        {
            using var h = Win32.OpenFollowForAttributes(PathSyntax.ToExtended(probe), out var error);
            if (!h.IsInvalid)
            {
                if (Win32.FinalPath(h) is not { } final) return Result(true);
                if (final.StartsWith(@"\\", StringComparison.Ordinal)) return Result(IsThisPc(HostOf(final)));
                if (!PathSyntax.TryNormalize(final, out var fn, out _)) return Result(true);
                Add(fn.TrimEnd('\\') + (tail.Length == 0 && fn.Length <= 3 ? "\\" : tail));
                return Result(false);
            }
            // 드라이브 자체를 열 수 없음(잠김 · 빠짐): 지금 정리하는 폴더와 겹칠 수 없다. subst면 어느 폴더인지 모르는 것이다
            if (probe.Length <= 3) return Result(Win32.IsSubstDrive(root));
            string name = Path.GetFileName(probe);
            if (PathGuard.MapError(error) != PathRejection.NotFound)
            {
                if (Win32.TryFindName(PathSyntax.ToExtended(probe), out var attributes, out var tag, out var realName, out _))
                {
                    if ((attributes & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0 && Win32.IsNameSurrogate(tag)) return Result(true); // 링크인데 따라갈 수 없음
                    name = realName;
                }
                else if (!IsInAnotherUsersProfile(probe)) return Result(true);
            }
            tail = "\\" + name + tail;
            probe = Path.GetDirectoryName(probe)!;
        }
    }

    /// <summary>
    /// 이 계정이 들여다볼 수 없는 다른 사용자의 프로필 안인지. 동기화 루트 목록에는 다른 사용자의 것도 적혀 있어, 이것까지
    /// '확인하지 못함'으로 보면 여러 사람이 쓰는 PC에서는 아무것도 정리할 수 없다.
    /// </summary>
    private static bool IsInAnotherUsersProfile(string path)
    {
        string mine = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.GetDirectoryName(mine) is { Length: > 3 } users && PathSyntax.IsStrictlyUnder(path, users) && !PathSyntax.IsSameOrUnder(path, mine);
    }

    private static string HostOf(string unc) => unc.TrimStart('\\').Split('\\')[0];

    private static bool IsThisPc(string host) =>
        host is "." or "?" || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.StartsWith("127.", StringComparison.Ordinal)
        || host is "[::1]" or "::1" || host.Equals("--1.ipv6-literal.net", StringComparison.OrdinalIgnoreCase)
        || host.Split('.')[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
}
