using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Sweeply.Core.Elevation;

/// <summary>
/// 관리자 권한으로 실행할 exe를 <b>핸들로 고정</b>하고 검사한다(검사와 실행 사이 바꿔치기 방지, TOCTOU).
/// <list type="number">
/// <item>드라이브 루트 아래 모든 상위 폴더와 exe를 링크를 따라가지 않고(<c>FILE_FLAG_OPEN_REPARSE_POINT</c>) 연다. 공유 모드에 DELETE가 없어
///   쥐고 있는 동안 아무도 그 폴더 · 파일의 이름을 바꾸거나 지울 수 없다. exe는 읽기 공유만 줘서 쓰기도 막는다.</item>
/// <item>정션 · 심볼릭 링크가 하나라도 있으면 거부. 각 핸들의 최종 경로(<c>GetFinalPathNameByHandle</c>)가 사슬처럼 이어지는지 확인하고,
///   실행은 그 최종 경로로 한다.</item>
/// <item>보안 설명자도 <b>그 핸들에서</b> 읽어(<c>GetKernelObjectSecurity</c>) 관리자 아닌 사용자가 바꿀 수 있는지 본다:
///   exe(쓰기 · 삭제 · 권한/소유자 변경), 바로 위 폴더(파일 추가 = DLL 심기 · 자식 삭제 · 삭제 · 권한/소유자 변경),
///   그 위 모든 폴더(자식 삭제 · 삭제 · 권한/소유자 변경). 소유자는 SYSTEM · Administrators · TrustedInstaller만.</item>
/// </list>
/// 실행이 끝날 때까지(프로세스가 이미지를 연 뒤까지) <see cref="Dispose"/>하지 않는다.
/// </summary>
public sealed partial class PinnedExecutable : IDisposable
{
    private readonly List<SafeFileHandle> _handles;
    /// <summary>핸들의 최종 경로(실행은 이 경로로)</summary>
    public string FinalPath { get; }
    /// <summary>exe가 있는 폴더(최종 경로)</summary>
    public string Directory { get; }

    private PinnedExecutable(List<SafeFileHandle> handles, string finalPath)
    {
        _handles = handles;
        FinalPath = finalPath;
        Directory = Path.GetDirectoryName(finalPath)!;
    }

    /// <summary>고정한 exe의 SHA-256. 경로를 다시 열지 않고 <b>고정한 그 핸들</b>에서 읽으므로, 쥐고 있는 동안 실행되는 내용과 같다.</summary>
    internal byte[] Sha256()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long offset = 0;
        for (int n; (n = RandomAccess.Read(_handles[^1], buffer, offset)) > 0; offset += n) hash.AppendData(buffer, 0, n);
        return hash.GetHashAndReset();
    }

    public void Dispose()
    {
        foreach (var h in _handles) h.Dispose();
        _handles.Clear();
    }

    /// <summary>exe를 고정한다. <paramref name="checkAcl"/>를 끄는 것은 시험(사용자 소유 임시 폴더)과 해시로 확인하는 도우미에서만. <paramref name="what"/>은 오류 문구의 대상 이름.</summary>
    public static (PinnedExecutable? Pin, string? Error) Open(string path, bool checkAcl = true, bool folder = false, string what = "제거 프로그램")
    {
        if (!Path.IsPathFullyQualified(path) || !PathSyntax.TryNormalize(path, out var normalized, out _))
            return (null, "실행 파일 경로가 올바르지 않음");
        if (normalized.Length < 4 || normalized[1] != ':' || normalized[2] != '\\') return (null, "로컬 드라이브의 경로가 아님");
        var parts = normalized[3..].Split('\\');
        if (parts.Length < 2 && !folder) return (null, "드라이브 루트의 exe는 실행하지 않음");
        var handles = new List<SafeFileHandle>();
        try
        {
            string current = normalized[..3];
            string? previousFinal = null;
            for (int i = 0; i < parts.Length; i++)
            {
                bool isFile = !folder && i == parts.Length - 1;
                current = Path.Combine(current, parts[i]);
                var h = CreateFileW(current, isFile ? GENERIC_READ | READ_CONTROL : FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | READ_CONTROL,
                    isFile ? FILE_SHARE_READ : FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING,
                    FILE_FLAG_OPEN_REPARSE_POINT | (isFile ? 0 : FILE_FLAG_BACKUP_SEMANTICS), 0);
                if (h.IsInvalid)
                {
                    int err = Marshal.GetLastPInvokeError();
                    h.Dispose();
                    return (null, err == 32 /* SHARING_VIOLATION */
                        ? $"{(isFile ? what : "경로의 폴더")}을(를) 다른 프로그램이 바꾸려고 열어 두고 있어 실행하지 않음"
                        : $"{(isFile ? what : "경로의 폴더")}을(를) 열 수 없음({new Win32Exception(err).Message})");
                }
                handles.Add(h);
                if (!GetFileInformationByHandle(h, out var info)) return (null, "파일 정보를 읽을 수 없음");
                if ((info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return (null, "경로에 정션 · 링크가 있어 실행하지 않음");
                bool isDir = (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
                if (isDir == isFile) return (null, isFile ? "실행 파일이 아니라 폴더임" : "경로 중간이 폴더가 아님");
                string? final = FinalPathOf(h);
                if (final is null) return (null, "최종 경로를 읽을 수 없음");
                // 사슬 확인: 이 항목의 부모가 방금 고정한 폴더와 같아야 한다(첫 폴더는 드라이브 루트 바로 아래)
                string? parent = Path.GetDirectoryName(final);
                if (previousFinal is null ? parent is null || parent.Length != 3 : !string.Equals(parent, previousFinal, StringComparison.OrdinalIgnoreCase))
                    return (null, "고정한 폴더와 실제 경로가 이어지지 않음");
                if (!string.Equals(Path.GetFileName(final), parts[i], StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Path.GetFileName(final), LongName(parts[i], final), StringComparison.OrdinalIgnoreCase))
                    return (null, "열린 항목의 이름이 경로와 다름");
                if (checkAcl)
                {
                    var role = isFile ? AclRole.Executable : i == parts.Length - (folder ? 1 : 2) ? AclRole.ParentFolder : AclRole.Ancestor;
                    if (CheckAcl(h, role, isFile ? what + " 파일" : $"상위 폴더({final})") is { } bad) return (null, bad);
                }
                previousFinal = final;
            }
            var pin = new PinnedExecutable(handles, previousFinal!);
            handles = [];
            return (pin, null);
        }
        finally
        {
            foreach (var h in handles) h.Dispose();
        }
    }

    // 8.3 짧은 이름으로 적힌 경로: 최종 경로의 긴 이름을 그대로 받아 준다(같은 핸들이므로 같은 항목)
    private static string LongName(string part, string final) => part.Contains('~') ? Path.GetFileName(final) : part;

    internal enum AclRole { Executable, ParentFolder, Ancestor }

    private static readonly HashSet<string> TrustedSids = new(StringComparer.OrdinalIgnoreCase)
    {
        "S-1-5-18",      // SYSTEM
        "S-1-5-32-544",  // Administrators
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", // TrustedInstaller
    };

    private const int DELETE = 0x10000, WRITE_DAC = 0x40000, WRITE_OWNER = 0x80000, GENERIC_ALL = 0x10000000, GENERIC_WRITE = 0x40000000,
        MAXIMUM_ALLOWED = 0x02000000, WRITE_DATA = 0x2, APPEND_DATA = 0x4, WRITE_EA = 0x10, DELETE_CHILD = 0x40, WRITE_ATTRIBUTES = 0x100;

    internal static int MaskFor(AclRole role) => role switch
    {
        AclRole.Executable => WRITE_DATA | APPEND_DATA | WRITE_EA | WRITE_ATTRIBUTES | DELETE | WRITE_DAC | WRITE_OWNER | GENERIC_ALL | GENERIC_WRITE | MAXIMUM_ALLOWED,
        // 파일 추가(DLL 심기) · 하위 폴더 추가 · 자식 삭제 · 폴더 삭제 · 권한/소유자 변경
        AclRole.ParentFolder => WRITE_DATA | APPEND_DATA | DELETE_CHILD | DELETE | WRITE_DAC | WRITE_OWNER | GENERIC_ALL | GENERIC_WRITE | MAXIMUM_ALLOWED,
        // 더 위: 새 폴더를 만드는 것(C:\의 Authenticated Users)은 괜찮고, 있는 것을 지우거나 바꾸는 권한만 막는다
        _ => DELETE_CHILD | DELETE | WRITE_DAC | WRITE_OWNER | GENERIC_ALL | MAXIMUM_ALLOWED,
    };

    /// <summary>핸들의 보안 설명자로 관리자 아닌 사용자가 바꿀 수 있는지. 문제없으면 null.</summary>
    internal static string? CheckAcl(SafeFileHandle h, AclRole role, string what)
    {
        var sd = DescriptorOf(h);
        if (sd is null) return $"{what}의 권한을 읽을 수 없음";
        return CheckDescriptor(sd, role, what);
    }

    internal static string? CheckDescriptor(RawSecurityDescriptor sd, AclRole role, string what)
    {
        if (sd.Owner is null || !TrustedSids.Contains(sd.Owner.Value))
            return $"{what}의 소유자가 관리자 · 시스템이 아니라 관리자 권한으로 실행하지 않음";
        if (sd.DiscretionaryAcl is null) return $"{what}에 권한 목록이 없어(누구나 바꿀 수 있음) 관리자 권한으로 실행하지 않음";
        int mask = MaskFor(role);
        foreach (var ace in sd.DiscretionaryAcl)
        {
            if (ace is not CommonAce a || a.AceQualifier != AceQualifier.AccessAllowed) continue;
            if ((a.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (TrustedSids.Contains(a.SecurityIdentifier.Value)) continue;
            if ((a.AccessMask & mask) != 0)
                return $"{what}을(를) 관리자 아닌 사용자({SidName(a.SecurityIdentifier)})도 바꿀 수 있어 관리자 권한으로 실행하지 않음";
        }
        return null;
    }

    private static string SidName(SecurityIdentifier sid) => sid.Value switch
    {
        "S-1-1-0" => "Everyone",
        "S-1-5-11" => "Authenticated Users",
        "S-1-5-32-545" => "Users",
        "S-1-5-4" => "INTERACTIVE",
        "S-1-3-0" => "CREATOR OWNER",
        _ => sid.Value == WindowsIdentity.GetCurrent().User?.Value ? "지금 사용자" : sid.Value,
    };

    private static unsafe RawSecurityDescriptor? DescriptorOf(SafeFileHandle h)
    {
        const uint info = 0x1 /* OWNER */ | 0x4 /* DACL */;
        GetKernelObjectSecurity(h, info, null, 0, out int needed);
        if (needed <= 0 || needed > 1 << 20) return null;
        var buf = new byte[needed];
        fixed (byte* p = buf)
            if (!GetKernelObjectSecurity(h, info, p, needed, out _)) return null;
        try { return new RawSecurityDescriptor(buf, 0); }
        catch (ArgumentException) { return null; }
    }

    private static unsafe string? FinalPathOf(SafeFileHandle h)
    {
        char* buf = stackalloc char[1024];
        int n = GetFinalPathNameByHandleW(h, buf, 1024, 0 /* FILE_NAME_NORMALIZED | VOLUME_NAME_DOS */);
        if (n <= 0 || n >= 1024) return null;
        string s = new(buf, 0, n);
        if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return null;
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    private const uint GENERIC_READ = 0x80000000, READ_CONTROL = 0x20000, FILE_READ_ATTRIBUTES = 0x80;
    // 폴더는 FILE_LIST_DIRECTORY(데이터 접근)까지 열어야 공유 모드 검사가 걸려 이름 바꾸기 · 삭제가 실제로 막힌다
    private const uint FILE_LIST_DIRECTORY = 0x1;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400, FILE_ATTRIBUTE_DIRECTORY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public long ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint dwVolumeSerialNumber, nFileSizeHigh, nFileSizeLow, nNumberOfLinks, nFileIndexHigh, nFileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint sa, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int GetFinalPathNameByHandleW(SafeFileHandle h, char* buf, int len, uint flags);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetKernelObjectSecurity(SafeFileHandle h, uint info, byte* sd, int len, out int needed);
}
