using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Sweeply.Core.Elevation;

/// <summary>
/// UAC로 관리자 도우미를 띄우는 유일한 곳. 제거 프로그램 · 다른 exe는 여기서 띄우지 않는다(그건 도우미가 관리자 상태에서
/// <see cref="LaunchedProcess.Start"/>로 셸 없이 띄운다).
/// <list type="bullet">
/// <item>실행 파일은 고정: 앱 실행 파일과 같은 폴더의 <c>sweeply-elevate.exe</c>(경로를 바깥에서 받지 않는다).</item>
/// <item>인자는 정확히 <c>--pipe sweeply-elevate-&lt;32자리 16진수&gt; --parent &lt;PID&gt;</c> 꼴만.</item>
/// <item>UAC에서 '아니요'(<c>ERROR_CANCELLED</c> 1223)는 <see cref="LaunchDeclinedException"/>.</item>
/// </list>
/// </summary>
public static partial class HelperLauncher
{
    public const string HelperFileName = "sweeply-elevate.exe";

    /// <summary>도우미 경로: 이 앱 실행 파일이 있는 폴더(단일 exe면 그 exe의 폴더)</summary>
    public static string HelperPath => Path.Combine(AppContext.BaseDirectory, HelperFileName);

    public static bool IsAvailable => File.Exists(HelperPath);

    internal static LaunchedProcess Launch(string args)
    {
        if (!ArgsPattern().IsMatch(args)) throw new ArgumentException("도우미 인자 꼴이 아님", nameof(args));
        string exe = HelperPath;
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) throw new FileNotFoundException("관리자 도우미가 앱 옆에 없음", exe);
        // UAC 창이 뜨고 도우미가 시작될 때까지 도우미 파일과 폴더를 핸들로 고정한다(그사이 바꿔치기 · 이름 바꾸기 불가, 정션 거부).
        // 사용자 폴더라 권한 검사는 하지 않는다 — 같은 사용자 권한의 공격자가 미리 바꿔 둔 경우는 막지 못한다(README 안전 절).
        var (pin, pinError) = PinnedExecutable.Open(exe, checkAcl: false);
        if (pin is null) throw new FileNotFoundException("관리자 도우미를 고정할 수 없음: " + pinError, exe);
        using var pinned = pin;
        exe = pin.FinalPath;
        var info = new SHELLEXECUTEINFOW
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFOW>(),
            fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
            hwnd = LaunchedProcess.OwnWindow(),
            lpVerb = "runas",
            lpFile = exe,
            lpParameters = args,
            lpDirectory = Path.GetDirectoryName(exe),
            nShow = 1, // SW_SHOWNORMAL
        };
        if (!ShellExecuteExW(ref info))
        {
            int err = Marshal.GetLastPInvokeError();
            if (err == ErrorCancelled) throw new LaunchDeclinedException();
            throw new Win32Exception(err);
        }
        if (info.hProcess == 0) throw new Win32Exception("도우미 프로세스 핸들을 받지 못함");
        return LaunchedProcess.Adopt(info.hProcess);
    }

    private const int ErrorCancelled = 1223;
    private const uint SEE_MASK_NOCLOSEPROCESS = 0x40, SEE_MASK_NOASYNC = 0x100, SEE_MASK_FLAG_NO_UI = 0x400;

    [GeneratedRegex(@"^--pipe sweeply-elevate-[0-9a-f]{32} --parent [1-9][0-9]{0,9}$")]
    private static partial Regex ArgsPattern();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFOW
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public nint hInstApp, lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIconOrMonitor, hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteExW(ref SHELLEXECUTEINFOW info);
}
