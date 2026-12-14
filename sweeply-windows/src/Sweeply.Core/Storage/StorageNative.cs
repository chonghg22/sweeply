using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sweeply.Core.Storage;

/// <summary>
/// 저장 공간 분석이 쓰는 네이티브 호출. 모두 읽기만 한다.
/// 폴더는 목록을 읽으려고만 연다(<c>FILE_LIST_DIRECTORY</c>, reparse point는 따라가지 않게 <c>FILE_FLAG_OPEN_REPARSE_POINT</c>).
/// 파일은 열지 않는다: 크기 · 디스크에서 차지하는 크기 · 파일 ID는 디렉터리 항목(<c>NtQueryDirectoryFile</c>)에서 읽는다.
/// </summary>
internal static unsafe partial class StorageNative
{
    private const uint FILE_LIST_DIRECTORY = 0x0001;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint FILE_SHARE_ALL = 0x7;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    public const int FileDirectoryInformation = 1;
    public const int FileIdBothDirectoryInformation = 37;

    public const uint STATUS_NO_MORE_FILES = 0x80000006;
    public const uint STATUS_NO_SUCH_FILE = 0xC000000F;
    public const uint STATUS_INVALID_INFO_CLASS = 0xC0000003;
    public const uint STATUS_INVALID_PARAMETER = 0xC000000D;
    public const uint STATUS_NOT_SUPPORTED = 0xC00000BB;
    public const uint STATUS_ACCESS_DENIED = 0xC0000022;

    public const int ERROR_ACCESS_DENIED = 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_STATUS_BLOCK
    {
        public nint Status;
        public nint Information;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        nint lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [LibraryImport("ntdll.dll")]
    public static partial uint NtQueryDirectoryFile(SafeFileHandle fileHandle, nint evt, nint apcRoutine, nint apcContext,
        out IO_STATUS_BLOCK ioStatusBlock, void* fileInformation, uint length, int fileInformationClass,
        [MarshalAs(UnmanagedType.U1)] bool returnSingleEntry, nint fileName, [MarshalAs(UnmanagedType.U1)] bool restartScan);

    /// <summary>폴더를 목록 읽기로만 연다. reparse point면 링크 자체를 연다(따라가지 않음).</summary>
    public static SafeFileHandle OpenDirectoryForListing(string extendedPath, out int error)
    {
        var h = CreateFile(extendedPath, FILE_LIST_DIRECTORY | SYNCHRONIZE, FILE_SHARE_ALL, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);
        error = h.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        return h;
    }

    // ---- 디스크 공간 ----

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpaceEx(string lpDirectoryName, out ulong freeBytesAvailable, out ulong totalBytes, out ulong totalFreeBytes);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformation(string lpRootPathName, char* lpVolumeNameBuffer, uint nVolumeNameSize,
        out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags, char* lpFileSystemNameBuffer, uint nFileSystemNameSize);

    public static (string Label, string FileSystem, uint Serial)? VolumeInfo(string root)
    {
        char* label = stackalloc char[261];
        char* fs = stackalloc char[261];
        if (!GetVolumeInformation(root, label, 261, out uint serial, out _, out _, fs, 261)) return null;
        return (new string(label), new string(fs), serial);
    }

    // ---- 메모리(최대 절전 파일 추정) ----

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    public static long? PhysicalMemory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)sizeof(MEMORYSTATUSEX) };
        return GlobalMemoryStatusEx(ref m) ? (long)m.ullTotalPhys : null;
    }

    // ---- 백그라운드 I/O 우선순위 ----

    private const int THREAD_MODE_BACKGROUND_BEGIN = 0x00010000;
    private const int THREAD_MODE_BACKGROUND_END = 0x00020000;

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadPriority(nint hThread, int nPriority);

    /// <summary>지금 스레드를 백그라운드 모드(낮은 I/O · 메모리 우선순위)로. 끝나면 반드시 <see cref="EndBackground"/>.</summary>
    public static bool BeginBackground() => SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN);
    public static void EndBackground() => SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_END);

    // ---- SSD / HDD(탐색 지연이 있는가) ----

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, void* lpInBuffer, uint nInBufferSize,
        void* lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, nint lpOverlapped);

    /// <summary>드라이브가 HDD(탐색 지연 있음)이면 true, SSD면 false, 모르면 null. 볼륨을 접근 권한 0으로 열어 묻기만 한다.</summary>
    public static bool? IncursSeekPenalty(char driveLetter)
    {
        using var h = CreateFile($@"\\.\{driveLetter}:", 0, FILE_SHARE_ALL, 0, OPEN_EXISTING, 0, 0);
        if (h.IsInvalid) return null;
        var q = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = 0 };
        DEVICE_SEEK_PENALTY_DESCRIPTOR d;
        if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, &q, (uint)sizeof(STORAGE_PROPERTY_QUERY), &d, (uint)sizeof(DEVICE_SEEK_PENALTY_DESCRIPTOR), out _, 0))
            return null;
        return d.IncursSeekPenalty != 0;
    }
}
