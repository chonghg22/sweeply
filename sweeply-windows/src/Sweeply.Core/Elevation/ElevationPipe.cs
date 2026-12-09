using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sweeply.Core.Elevation;

/// <summary>
/// 앱과 도우미 사이 이름 있는 파이프(만들기 · 상대 확인).
/// <list type="bullet">
/// <item>이름: <c>sweeply-elevate-</c> + 128비트 난수. 앱(관리자 아님)이 <b>먼저</b> 만든다 — <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c>라 같은 이름이
///   이미 있으면(다른 프로세스가 가로채려고 먼저 만들었으면) 실패한다. 인스턴스는 1개.</item>
/// <item>DACL: <c>D:P(A;;GA;;;BA)(A;;GA;;;SY)</c> — 관리자 그룹(BA)과 SYSTEM만 연결할 수 있다. 관리자 아닌 프로세스의 토큰에서 BA는
///   "거부 전용"이라 허용 항목에 맞지 않는다. 그래서 <b>같은 사용자의 다른 (올리지 않은) 프로세스는 이 파이프에 붙을 수 없다</b>.
///   상속 없음(P). 원격 클라이언트 거부(<c>PIPE_REJECT_REMOTE_CLIENTS</c>).</item>
/// <item>상대 확인: 앱은 <c>GetNamedPipeClientProcessId</c>가 자기가 띄운 도우미 PID인지, 도우미는 <c>GetNamedPipeServerProcessId</c>가
///   명령 줄의 부모 PID인지 본다.</item>
/// </list>
/// </summary>
public static partial class ElevationPipe
{
    /// <summary>실제 DACL: 관리자 · SYSTEM만</summary>
    public const string AdminOnlySddl = "D:P(A;;GA;;;BA)(A;;GA;;;SY)";

    /// <summary>앱 쪽 파이프를 만든다. <paramref name="sddl"/>은 시험에서만 바꾼다(관리자 아닌 개발 PC의 시험).</summary>
    public static NamedPipeServerStream CreateServer(string name, string sddl = AdminOnlySddl)
    {
        if (!ElevationWire.IsValidPipeName(name)) throw new ArgumentException("파이프 이름 꼴이 아님", nameof(name));
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out nint sd, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd, bInheritHandle = 0 };
            var h = CreateNamedPipeW(@"\\.\pipe\" + name,
                PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | FILE_FLAG_OVERLAPPED,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                1, 64 * 1024, 64 * 1024, 0, ref sa);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastPInvokeError();
                h.Dispose();
                throw new Win32Exception(err, err == 5 || err == 231 ? "같은 이름의 파이프가 이미 있음(가로채기 의심)" : "파이프를 만들 수 없음");
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, h);
        }
        finally
        {
            LocalFree(sd);
        }
    }

    public static int ClientProcessId(NamedPipeServerStream s) =>
        GetNamedPipeClientProcessId(s.SafePipeHandle, out uint pid) ? (int)pid : -1;

    public static int ServerProcessId(NamedPipeClientStream s) =>
        GetNamedPipeServerProcessId(s.SafePipeHandle, out uint pid) ? (int)pid : -1;

    /// <summary>파이프의 지금 DACL을 SDDL로(시험용)</summary>
    public static string? DaclSddl(SafePipeHandle h)
    {
        if (GetSecurityInfo(h, 6 /* SE_KERNEL_OBJECT */, 4 /* DACL_SECURITY_INFORMATION */, 0, 0, 0, 0, out nint sd) != 0) return null;
        try
        {
            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(sd, 1, 4, out nint str, 0)) return null;
            try { return Marshal.PtrToStringUni(str); }
            finally { LocalFree(str); }
        }
        finally { LocalFree(sd); }
    }

    private const uint PIPE_ACCESS_DUPLEX = 0x3;
    private const uint FILE_FLAG_FIRST_PIPE_INSTANCE = 0x00080000;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint PIPE_TYPE_BYTE = 0, PIPE_READMODE_BYTE = 0, PIPE_WAIT = 0;
    private const uint PIPE_REJECT_REMOTE_CLIENTS = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public nint lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outSize, uint inSize, uint timeout, ref SECURITY_ATTRIBUTES sa);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out nint sd, nint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertSecurityDescriptorToStringSecurityDescriptorW(nint sd, uint revision, uint info, out nint str, nint len);

    [LibraryImport("advapi32.dll")]
    private static partial uint GetSecurityInfo(SafePipeHandle h, int type, uint info, nint owner, nint group, nint dacl, nint sacl, out nint sd);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint h);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
}
