using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sweeply.Core.Native;

/// <summary>
/// 읽기 전용 Win32 호출. 지우기 · 옮기기 · 휴지통 호출은 여기 두지 않는다(그것은 <c>Cleaning/Cleaner*.cs</c>에만 있다).
/// </summary>
internal static unsafe partial class Win32
{
    public const uint FILE_READ_ATTRIBUTES = 0x0080;
    public const uint FILE_WRITE_ATTRIBUTES = 0x0100;
    public const uint DELETE = 0x00010000;
    public const uint FILE_LIST_DIRECTORY = 0x0001;
    public const uint SYNCHRONIZE = 0x00100000;

    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint FILE_SHARE_DELETE = 0x4;

    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    public const uint FILE_ATTRIBUTE_READONLY = 0x1;
    public const uint FILE_ATTRIBUTE_HIDDEN = 0x2;
    public const uint FILE_ATTRIBUTE_SYSTEM = 0x4;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    public const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
    public const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x40000;
    public const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x400000;
    /// <summary>클라우드 동기화 파일의 "항상 이 기기에 유지"(내려받은 placeholder에도 붙는다)</summary>
    public const uint FILE_ATTRIBUTE_PINNED = 0x80000;
    /// <summary>클라우드 동기화 파일의 "공간 확보 가능"</summary>
    public const uint FILE_ATTRIBUTE_UNPINNED = 0x100000;
    /// <summary>열면 내려받기를 일으키거나 클라우드 동기화 대상임을 뜻하는 속성 묶음.</summary>
    public const uint CloudAttributes = FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_OFFLINE
                                        | FILE_ATTRIBUTE_PINNED | FILE_ATTRIBUTE_UNPINNED;
    public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

    /// <summary>클라우드 파일 reparse tag 묶음(IO_REPARSE_TAG_CLOUD ~ CLOUD_F). 아래 12비트를 지우고 비교한다.</summary>
    public const uint IO_REPARSE_TAG_CLOUD = 0x9000001A;
    public const uint IO_REPARSE_TAG_CLOUD_MASK = 0x0000F000;
    public const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
    public const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C;

    public const uint FILE_NAME_NORMALIZED = 0x0;
    public const uint VOLUME_NAME_DOS = 0x0;

    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_PATH_NOT_FOUND = 3;
    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_INVALID_NAME = 123;
    public const int ERROR_SHARING_VIOLATION = 32;
    public const int ERROR_LOCK_VIOLATION = 33;
    public const int ERROR_DIR_NOT_EMPTY = 145;
    public const int ERROR_FILENAME_EXCED_RANGE = 206;
    public const int ERROR_CANT_ACCESS_FILE = 1920;
    public const int ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING = 362;

    public const uint DRIVE_UNKNOWN = 0, DRIVE_NO_ROOT_DIR = 1, DRIVE_REMOVABLE = 2, DRIVE_FIXED = 3,
        DRIVE_REMOTE = 4, DRIVE_CDROM = 5, DRIVE_RAMDISK = 6;

    public const int FileBasicInfo = 0;
    public const int FileStandardInfo = 1;
    public const int FileAttributeTagInfo = 9;
    public const int FileIdInfo = 18;
    private const int FileCaseSensitiveInformation = 71;

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_STATUS_BLOCK
    {
        public nint Status;
        public nuint Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public Guid FileId; // FILE_ID_128 — 16바이트, 비교만 한다
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_BASIC_INFO
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    // FILETIME은 DWORD 둘이라 4바이트 정렬이다(long으로 두면 8바이트 정렬로 밀린다)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    public struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public long ftCreationTime;
        public long ftLastAccessTime;
        public long ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0; // reparse point이면 reparse tag
        public uint dwReserved1;
        public fixed char cFileName[260];
        public fixed char cAlternateFileName[14];
        public uint dwFileType;
        public uint dwCreatorType;
        public ushort wFinderFlags;
    }

    public const int FindExInfoBasic = 1;
    public const int FindExSearchNameMatch = 0;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    public static partial uint GetFinalPathNameByHandle(SafeFileHandle hFile, char* lpszFilePath, uint cchFilePath, uint dwFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, void* lpFileInformation, uint dwBufferSize);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindFirstFileEx(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATAW lpFindFileData,
        int fSearchOp, nint lpSearchFilter, uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(nint hFindFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetDriveType(string lpRootPathName);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeNameForVolumeMountPoint(string lpszVolumeMountPoint, char* lpszVolumeName, uint cchBufferLength);

    [LibraryImport("kernel32.dll", EntryPoint = "GetShortPathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetShortPathName(string lpszLongPath, char* lpszShortPath, uint cchBuffer);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpaceEx(string lpDirectoryName, out ulong freeBytesAvailable, out ulong totalBytes, out ulong totalFreeBytes);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint QueryDosDevice(string lpDeviceName, char* lpTargetPath, uint ucchMax);

    /// <summary><c>subst</c>로 만든 드라이브(다른 폴더를 드라이브처럼 보이게 한 것)이면 true. 읽기만 한다.</summary>
    public static bool IsSubstDrive(string driveRoot)
    {
        return DosDevice(driveRoot)?.StartsWith(@"\??\", StringComparison.Ordinal) == true;
    }

    /// <summary>드라이브 문자가 가리키는 장치 이름(<c>\Device\HarddiskVolume3</c>, subst면 <c>\??\C:\…</c>). 없으면 null.</summary>
    public static string? DosDevice(string driveRoot)
    {
        string name = driveRoot.TrimEnd('\\');
        if (name.Length != 2 || name[1] != ':') return null;
        char* buffer = stackalloc char[1024];
        return QueryDosDevice(name, buffer, 1024) > 0 ? new string(buffer) : null;
    }

    /// <summary>휴지통을 보고 비울 수 있는 드라이브 루트(예: <c>C:\</c>): 고정 드라이브이고 <c>subst</c>가 아닌 것.</summary>
    public static IEnumerable<string> RecycleBinDriveRoots() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && !IsSubstDrive(d.Name)).Select(d => d.Name);

    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    /// <summary>휴지통 용량 · 개수 읽기(읽기 전용).</summary>
    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [LibraryImport("shell32.dll")]
    public static partial int SHGetKnownFolderPath(in Guid rfid, uint dwFlags, nint hToken, out nint ppszPath);

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(nint pv);

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CommandLineToArgv(string lpCmdLine, out int pNumArgs);

    [LibraryImport("kernel32.dll")]
    public static partial nint LocalFree(nint hMem);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationFile(SafeFileHandle handle, out IO_STATUS_BLOCK status,
        out uint flags, uint length, int informationClass);

    public static uint? DirectoryCaseFlags(SafeFileHandle handle)
    {
        int status = NtQueryInformationFile(handle, out _, out uint flags, sizeof(uint), FileCaseSensitiveInformation);
        return status == 0 ? flags : null;
    }

    // ---- 도우미 ----

    /// <summary>링크를 따라가지 않고 연다(FILE_FLAG_OPEN_REPARSE_POINT). 실패하면 Win32 오류 코드.</summary>
    /// <remarks>플래그는 고정(FILE_FLAG_DELETE_ON_CLOSE 같은 것을 넣을 수 없다). CreateFile은 private이라 이 입구와 <see cref="OpenFollowForAttributes"/>만 쓴다.</remarks>
    public static SafeFileHandle OpenNoFollow(string extendedPath, uint access, uint share, out int error)
    {
        var h = CreateFile(extendedPath, access, share, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);
        error = h.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return h;
    }

    /// <summary>
    /// 링크를 따라가 실제 대상을 연다. 속성 읽기 권한만으로 열어 지우거나 바꿀 수 없다. 보호할 곳의 실제 위치를 알아낼 때만 쓰고
    /// (<see cref="RegisteredPath"/>), 정리할 대상에는 쓰지 않는다.
    /// </summary>
    public static SafeFileHandle OpenFollowForAttributes(string extendedPath, out int error)
    {
        var h = CreateFile(extendedPath, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS, 0);
        error = h.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return h;
    }

    /// <summary>핸들의 최종 경로(<c>\\?\C:\…</c> 꼴을 걷어 낸 <c>C:\…</c>). 실패하면 null.</summary>
    public static string? FinalPath(SafeFileHandle h)
    {
        const int initial = 512;
        char* buf = stackalloc char[initial];
        uint n = GetFinalPathNameByHandle(h, buf, initial, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
        string raw;
        if (n == 0) return null;
        if (n >= initial)
        {
            var big = new char[n + 1];
            fixed (char* p = big)
            {
                uint m = GetFinalPathNameByHandle(h, p, (uint)big.Length, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
                if (m == 0 || m >= big.Length) return null;
                raw = new string(p, 0, (int)m);
            }
        }
        else
        {
            raw = new string(buf, 0, (int)n);
        }
        return PathSyntax.StripExtendedPrefix(raw);
    }

    public static bool TryGetId(SafeFileHandle h, out FILE_ID_INFO id)
    {
        FILE_ID_INFO info;
        bool ok = GetFileInformationByHandleEx(h, FileIdInfo, &info, (uint)sizeof(FILE_ID_INFO));
        id = info;
        return ok;
    }

    public static bool TryGetAttributeTag(SafeFileHandle h, out FILE_ATTRIBUTE_TAG_INFO tag)
    {
        FILE_ATTRIBUTE_TAG_INFO info;
        bool ok = GetFileInformationByHandleEx(h, FileAttributeTagInfo, &info, (uint)sizeof(FILE_ATTRIBUTE_TAG_INFO));
        tag = info;
        return ok;
    }

    public static bool TryGetStandard(SafeFileHandle h, out FILE_STANDARD_INFO std)
    {
        FILE_STANDARD_INFO info;
        bool ok = GetFileInformationByHandleEx(h, FileStandardInfo, &info, (uint)sizeof(FILE_STANDARD_INFO));
        std = info;
        return ok;
    }

    /// <summary>
    /// 파일을 열지 않고 디렉터리 열거 정보만으로 속성 · reparse tag를 읽는다(클라우드 파일을 내려받게 하지 않는다).
    /// 없으면 false와 오류 코드.
    /// </summary>
    public static bool TryGetEntryInfo(string extendedPath, out uint attributes, out uint reparseTag, out int error)
    {
        bool ok = TryFind(extendedPath, out var data, out error);
        attributes = ok ? data.dwFileAttributes : 0;
        reparseTag = ok && (attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? data.dwReserved0 : 0;
        return ok;
    }

    /// <summary><see cref="TryGetEntryInfo"/>에 더해 디스크에 적힌 긴 이름까지.</summary>
    public static bool TryFindName(string extendedPath, out uint attributes, out uint reparseTag, out string name, out int error)
    {
        bool ok = TryFind(extendedPath, out var data, out error);
        attributes = ok ? data.dwFileAttributes : 0;
        reparseTag = ok && (attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 ? data.dwReserved0 : 0;
        name = ok ? new string(data.cFileName) : "";
        return ok;
    }

    /// <summary>다른 곳을 가리키는 reparse tag(정션 · 심볼릭 링크)인지. 클라우드 폴더의 tag는 아니다.</summary>
    public static bool IsNameSurrogate(uint tag) => (tag & 0x20000000) != 0;

    public static bool TryFind(string extendedPath, out WIN32_FIND_DATAW data, out int error)
    {
        // 와일드카드가 섞이면 다른 항목이 잡힐 수 있다
        if (extendedPath.AsSpan(4).IndexOfAny('*', '?') >= 0)
        {
            data = default;
            error = ERROR_INVALID_NAME;
            return false;
        }
        nint h = FindFirstFileEx(extendedPath, FindExInfoBasic, out data, FindExSearchNameMatch, 0, 0);
        if (h == -1)
        {
            error = Marshal.GetLastPInvokeError();
            return false;
        }
        FindClose(h);
        error = 0;
        return true;
    }

    public static bool IsCloudTag(uint tag) => (tag & ~IO_REPARSE_TAG_CLOUD_MASK) == IO_REPARSE_TAG_CLOUD;

    /// <summary>
    /// 열면 내려받기를 일으키거나 내용이 로컬에 없는 파일, 또는 클라우드 동기화 대상 파일(placeholder · 오프라인 · 고정/고정 해제 · 클라우드 reparse tag).
    /// 내려받기를 마친 placeholder도 클라우드 reparse tag가 남아 있어 여기서 걸린다.
    /// </summary>
    public static bool IsCloudOrOffline(uint attributes, uint reparseTag) =>
        (attributes & CloudAttributes) != 0
        || ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 && IsCloudTag(reparseTag));

    public static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, 0, out var p) != 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { CoTaskMemFree(p); }
    }

    public static string? VolumeGuidPath(string driveRoot)
    {
        char* buf = stackalloc char[64];
        return GetVolumeNameForVolumeMountPoint(driveRoot, buf, 64) ? new string(buf) : null;
    }

    public static string? ShortPath(string longPath)
    {
        char* buf = stackalloc char[1024];
        uint n = GetShortPathName(longPath, buf, 1024);
        return n == 0 || n >= 1024 ? null : new string(buf, 0, (int)n);
    }

    public static string[] SplitCommandLine(string commandLine)
    {
        nint argv = CommandLineToArgv(commandLine, out int argc);
        if (argv == 0) return [];
        try
        {
            var result = new string[argc];
            for (int i = 0; i < argc; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { LocalFree(argv); }
    }

    public static readonly Guid FOLDERID_Desktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    public static readonly Guid FOLDERID_Documents = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    public static readonly Guid FOLDERID_Downloads = new("374DE290-123F-4565-9164-39C4925E467B");
    public static readonly Guid FOLDERID_Pictures = new("33E28130-4E1E-4676-835A-98395C3BC3BB");
    public static readonly Guid FOLDERID_Music = new("4BD8D571-6D19-48D3-BE97-422220080E43");
    public static readonly Guid FOLDERID_Videos = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC");
    public static readonly Guid FOLDERID_SkyDrive = new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6");
}
