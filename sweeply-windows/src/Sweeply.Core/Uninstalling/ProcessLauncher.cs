using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sweeply.Core;

/// <summary>
/// 프로세스를 띄우는 유일한 곳(저장소 시험이 다른 파일의 <c>CreateProcess</c> · <c>ShellExecute</c>를 막는다).
/// <list type="bullet">
/// <item>셸을 거치지 않는다: <c>CreateProcessW</c>에 실행 파일 절대 경로를 <c>lpApplicationName</c>으로 따로 준다(검색 경로 · 확장자 연결 · <c>cmd</c> 해석 없음).</item>
/// <item>실행 파일은 실제로 있는 <c>.exe</c> 절대 경로여야 한다.</item>
/// <item>관리자 권한이 필요하면 Windows 오류를 반환한다.</item>
/// <item>작업 개체(Job)에 넣어 제거 프로그램이 띄운 자식(NSIS · Inno가 임시 폴더로 복사해 다시 띄우는 것)이 끝날 때까지 기다린다.</item>
/// </list>
/// </summary>
public sealed partial class LaunchedProcess : IDisposable
{
    private readonly SafeWaitHandle? _process;
    private readonly nint _job;
    public int ProcessId { get; }
    private LaunchedProcess(SafeWaitHandle process, int pid, nint job)
    {
        _process = process;
        ProcessId = pid;
        _job = job;
    }

    /// <summary>
    /// <paramref name="exe"/>를 셸 없이 띄운다. <paramref name="arguments"/>는 명령 줄 뒷부분 그대로(실행 파일이 직접 해석한다).
    /// </summary>
    public static LaunchedProcess Start(string exe, string arguments)
    {
        CheckExecutable(exe);
        string cmdLine = "\"" + exe + "\"" + (arguments.Length > 0 ? " " + arguments : "");
        string? dir = Path.GetDirectoryName(exe);
        var si = new STARTUPINFOW { cb = Marshal.SizeOf<STARTUPINFOW>() };
        var chars = (cmdLine + "\0").ToCharArray();
        bool ok;
        PROCESS_INFORMATION pi;
        unsafe
        {
            fixed (char* p = chars)
                ok = CreateProcessW(exe, p, 0, 0, false, CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | CREATE_NEW_PROCESS_GROUP,
                    0, dir, ref si, out pi);
        }
        if (!ok) throw new Win32Exception(Marshal.GetLastPInvokeError());
        nint job = CreateJobObjectW(0, null);
        if (job != 0 && !AssignProcessToJobObject(job, pi.hProcess))
        {
            CloseHandle(job);
            job = 0;
        }
        ResumeThread(pi.hThread);
        CloseHandle(pi.hThread);
        return new LaunchedProcess(new SafeWaitHandle(pi.hProcess, ownsHandle: true), pi.dwProcessId, job);
    }

    private static void CheckExecutable(string exe)
    {
        if (!Path.IsPathFullyQualified(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || exe.Contains('"') || !PathSyntax.TryNormalize(exe, out _, out _))
            throw new ArgumentException("실행 파일은 .exe 절대 경로여야 한다", nameof(exe));
        if (!File.Exists(exe)) throw new FileNotFoundException("실행 파일이 없음", exe);
    }

    /// <summary>첫 프로세스와(작업 개체가 있으면) 그 자식이 모두 끝났는지</summary>
    public bool HasExited
    {
        get
        {
            if (_job != 0)
            {
                if (QueryInformationJobObject(_job, 1 /* JobObjectBasicAccountingInformation */, out var acc,
                        Marshal.SizeOf<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), 0))
                    return acc.ActiveProcesses == 0;
            }
            return _process is null || WaitForSingleObject(_process, 0) == 0;
        }
    }

    public int? ExitCode => _process is not null && GetExitCodeProcess(_process, out int code) && code != STILL_ACTIVE ? code : null;

    /// <summary>모두 끝날 때까지 기다린다(취소하면 기다리기만 그만둔다 — 프로세스를 끝내지 않는다).</summary>
    public async Task WaitAsync(CancellationToken cancel)
    {
        while (!HasExited)
            await Task.Delay(250, cancel).ConfigureAwait(false);
    }

    /// <summary>이 프로세스(와 작업 개체의 자식)의 보이는 창을 앞으로 가져온다.</summary>
    public bool BringToFront()
    {
        var pids = new HashSet<int> { ProcessId };
        if (_job != 0) foreach (var p in JobProcessIds()) pids.Add(p);
        nint found = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out int pid);
            if (!pids.Contains(pid)) return true;
            found = hwnd;
            return false;
        }, 0);
        if (found == 0) return false;
        ShowWindow(found, 9); // SW_RESTORE
        return SetForegroundWindow(found);
    }

    private unsafe List<int> JobProcessIds()
    {
        const int max = 64;
        int size = 8 + max * IntPtr.Size;
        byte* buf = stackalloc byte[size];
        if (!QueryInformationJobObjectRaw(_job, 3 /* JobObjectBasicProcessIdList */, buf, size, 0)) return [];
        int count = *(int*)(buf + 4);
        var list = new List<int>();
        for (int i = 0; i < Math.Min(count, max); i++) list.Add((int)*(nint*)(buf + 8 + i * IntPtr.Size));
        return list;
    }

    public void Dispose()
    {
        _process?.Dispose();
        if (_job != 0) CloseHandle(_job);
    }

    /// <summary>실행 중인 프로세스 가운데 실행 파일이 그 폴더 안인 것(이미지 이름만 읽는다). 제거 전에 "먼저 종료하세요" 안내용.</summary>
    public static List<string> RunningUnder(string folder)
    {
        var found = new List<string>();
        if (!PathSyntax.TryNormalize(folder, out var root, out _) || root.Length <= 3) return found;
        foreach (var pid in AllProcessIds())
        {
            nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == 0) continue;
            try
            {
                string? image = ImageName(h);
                if (image is not null)
                {
                    if (PathSyntax.TryNormalize(image, out var n, out _) && PathSyntax.IsStrictlyUnder(n, root))
                        found.Add(Path.GetFileName(n));
                }
            }
            finally { CloseHandle(h); }
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static unsafe string? ImageName(nint h)
    {
        char* buf = stackalloc char[1024];
        int len = 1024;
        return QueryFullProcessImageNameW(h, 0, buf, ref len) ? new string(buf, 0, len) : null;
    }

    private static int[] AllProcessIds()
    {
        var ids = new int[4096];
        unsafe
        {
            fixed (int* p = ids)
                return EnumProcesses(p, ids.Length * 4, out int needed) ? ids.Take(needed / 4).Where(i => i > 4).ToArray() : [];
        }
    }

    /// <summary>탐색기로 폴더를 연다(그 폴더가 있는 디렉터리일 때만). 셸 없이 <c>%WINDIR%\explorer.exe</c>를 띄운다.</summary>
    public static void OpenFolderInExplorer(string folder)
    {
        if (!PathSyntax.TryNormalize(folder, out var n, out _) || !Directory.Exists(n)) throw new DirectoryNotFoundException(folder);
        using var launched = Start(ExplorerPath, "\"" + n + "\"");
    }

    /// <summary>탐색기로 휴지통을 연다.</summary>
    public static void OpenRecycleBin()
    {
        using var launched = Start(ExplorerPath, "shell:RecycleBinFolder");
    }

    private static string ExplorerPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    // ---- 네이티브 ----

    private const uint CREATE_SUSPENDED = 0x4;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x400;
    private const uint CREATE_NEW_PROCESS_GROUP = 0x200;
    private const int STILL_ACTIVE = 259;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public nint lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern unsafe bool CreateProcessW(string lpApplicationName, char* lpCommandLine, nint lpProcessAttributes,
        nint lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, nint lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint hJob, nint hProcess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(nint hJob, int infoClass, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info, int length, nint returnLength);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryInformationJobObjectRaw(nint hJob, int infoClass, byte* info, int length, nint returnLength);

    [LibraryImport("kernel32.dll")]
    private static partial uint ResumeThread(nint hThread);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(SafeWaitHandle h, uint ms);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeWaitHandle h, out int code);

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(nint h, uint flags, char* name, ref int size);

    [LibraryImport("psapi.dll", EntryPoint = "EnumProcesses")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumProcesses(int* ids, int cb, out int needed);

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowThreadProcessId(nint hwnd, out int pid);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);
}
