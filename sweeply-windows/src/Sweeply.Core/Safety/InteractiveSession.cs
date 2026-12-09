using System.Runtime.InteropServices;

namespace Sweeply.Core;

/// <summary>
/// 이 프로세스가 <b>사람이 보고 있는 화면</b>에 창을 띄울 수 있는지 판정한다(읽기만 한다).
/// 지우기 전 확인 창(MCP)과 휴지통 이동의 셸 경고 정책이 같은 판정을 쓴다.
/// <para>
/// 다음 중 하나라도 해당하거나 확인하지 못하면 "비대화형"이다(fail-closed):
/// 세션 0(서비스), SSH로 들어온 세션, 연결되지 않은(끊긴 원격) 세션, 보이는 창 스테이션(<c>WinSta0</c>)이 아님,
/// 입력 데스크톱을 열 수 없음(잠금 화면 · UAC 보안 데스크톱 포함), 이 프로세스의 데스크톱이 입력 데스크톱이 아님.
/// </para>
/// </summary>
public static partial class InteractiveSession
{
    /// <summary>판정에 쓰는 사실들. 시험은 이것을 직접 만들어 <see cref="Evaluate"/>를 본다.</summary>
    public readonly record struct Facts
    {
        /// <summary>이 프로세스의 세션 ID(<c>ProcessIdToSessionId</c>). 모르면 null.</summary>
        public uint? SessionId { get; init; }
        /// <summary>세션 연결 상태가 Active인지(<c>WTSConnectState == WTSActive</c>). 모르면 null.</summary>
        public bool? SessionActive { get; init; }
        /// <summary>이 프로세스의 창 스테이션 이름(보통 <c>WinSta0</c>)</summary>
        public string? WindowStation { get; init; }
        /// <summary>창 스테이션이 보이는지(<c>WSF_VISIBLE</c>)</summary>
        public bool? WindowStationVisible { get; init; }
        /// <summary>입력 데스크톱 이름(열 수 없으면 null — 잠금 화면 · 보안 데스크톱 · 권한 없음)</summary>
        public string? InputDesktop { get; init; }
        /// <summary>이 스레드의 데스크톱 이름</summary>
        public string? ThreadDesktop { get; init; }
        /// <summary>SSH로 들어온 세션의 흔적(<c>SSH_CONNECTION</c> · <c>SSH_CLIENT</c> · <c>SSH_TTY</c>)</summary>
        public bool SshEnvironment { get; init; }
    }

    /// <summary>창을 띄울 수 있으면 null, 아니면 사람이 읽을 이유(한국어).</summary>
    public static string? Evaluate(Facts f)
    {
        if (f.SessionId is not { } session) return "세션을 확인할 수 없음";
        if (session == 0) return "서비스 세션(세션 0)이라 화면이 없음";
        if (f.SshEnvironment) return "SSH로 연결된 세션이라 이 PC 화면을 볼 사람이 없음";
        if (f.SessionActive != true) return "화면에 연결된 세션이 아님(끊긴 원격 세션 등)";
        if (!string.Equals(f.WindowStation, "WinSta0", StringComparison.OrdinalIgnoreCase)) return $"보이는 창 스테이션이 아님({f.WindowStation ?? "알 수 없음"})";
        if (f.WindowStationVisible != true) return "보이지 않는 창 스테이션";
        if (f.InputDesktop is null) return "입력 화면을 열 수 없음(잠금 화면 · 보안 데스크톱 등)";
        if (!string.Equals(f.InputDesktop, "Default", StringComparison.OrdinalIgnoreCase)) return $"지금 입력 화면이 보통 바탕 화면이 아님({f.InputDesktop})";
        if (!string.Equals(f.ThreadDesktop, f.InputDesktop, StringComparison.OrdinalIgnoreCase)) return $"이 프로그램의 데스크톱({f.ThreadDesktop ?? "알 수 없음"})이 지금 보이는 화면이 아님";
        return null;
    }

    /// <summary>지금 이 프로세스의 사실을 읽는다. 무엇이든 실패하면 그 값은 null(→ 비대화형).</summary>
    public static Facts Read()
    {
        uint? session = null;
        try { if (ProcessIdToSessionId((uint)Environment.ProcessId, out var s)) session = s; } catch (Exception) { }
        bool? active = null;
        if (session is { } sid)
        {
            try
            {
                if (WTSQuerySessionInformation(0, sid, WTSConnectState, out var buf, out var bytes) && buf != 0)
                {
                    try { active = bytes >= 4 && Marshal.ReadInt32(buf) == WTSActive; }
                    finally { WTSFreeMemory(buf); }
                }
            }
            catch (Exception) { }
        }
        string? station = null;
        bool? visible = null;
        try
        {
            nint ws = GetProcessWindowStation();
            if (ws != 0)
            {
                station = ObjectName(ws);
                visible = ObjectFlags(ws) is { } flags ? (flags & WSF_VISIBLE) != 0 : null;
            }
        }
        catch (Exception) { }
        string? input = null;
        try
        {
            nint desk = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
            if (desk != 0)
            {
                try { input = ObjectName(desk); }
                finally { CloseDesktop(desk); }
            }
        }
        catch (Exception) { }
        string? mine = null;
        try
        {
            nint td = GetThreadDesktop(GetCurrentThreadId());
            if (td != 0) mine = ObjectName(td);
        }
        catch (Exception) { }
        bool ssh = new[] { "SSH_CONNECTION", "SSH_CLIENT", "SSH_TTY" }
            .Any(v => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v)));
        return new Facts
        {
            SessionId = session, SessionActive = active, WindowStation = station, WindowStationVisible = visible,
            InputDesktop = input, ThreadDesktop = mine, SshEnvironment = ssh,
        };
    }

    /// <summary>지금 창을 띄울 수 있으면 null, 아니면 이유.</summary>
    public static string? UnavailableReason() => Evaluate(Read());

    private static unsafe string? ObjectName(nint handle)
    {
        char* buf = stackalloc char[256];
        return GetUserObjectInformation(handle, UOI_NAME, buf, 256 * sizeof(char), out _) ? new string(buf) : null;
    }

    private static unsafe uint? ObjectFlags(nint handle)
    {
        USEROBJECTFLAGS flags;
        return GetUserObjectInformation(handle, UOI_FLAGS, &flags, (uint)sizeof(USEROBJECTFLAGS), out _) ? flags.dwFlags : null;
    }

    private const int UOI_FLAGS = 1;
    private const int UOI_NAME = 2;
    private const uint WSF_VISIBLE = 0x0001;
    private const uint DESKTOP_READOBJECTS = 0x0001;
    private const int WTSConnectState = 8;
    private const int WTSActive = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct USEROBJECTFLAGS
    {
        public int fInherit;
        public int fReserved;
        public uint dwFlags;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformation(nint hServer, uint sessionId, int wtsInfoClass, out nint ppBuffer, out uint pBytesReturned);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint pMemory);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetProcessWindowStation();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetThreadDesktop(uint dwThreadId);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint OpenInputDesktop(uint dwFlags, [MarshalAs(UnmanagedType.Bool)] bool fInherit, uint dwDesiredAccess);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseDesktop(nint hDesktop);

    [LibraryImport("user32.dll", EntryPoint = "GetUserObjectInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserObjectInformation(nint hObj, int nIndex, void* pvInfo, uint nLength, out uint lpnLengthNeeded);
}
