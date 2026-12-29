using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Sweeply.Core.Elevation;

/// <summary>도우미의 내용이 이 앱과 함께 빌드한 것과 다름(바꿔치기 · 섞인 배포 파일 · 백신의 수정). UAC는 띄우지 않았다.</summary>
internal sealed class HelperMismatchException(string expected, string actual)
    : Exception("관리자 도우미 파일이 이 Sweeply와 함께 만든 것이 아니라서 권한 요청을 띄우지 않았어요. 최신 버전을 새로 받아 설치해 주세요.")
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}

/// <summary>
/// UAC로 관리자 도우미를 띄우는 유일한 곳. 제거 프로그램 · 다른 exe는 여기서 띄우지 않는다(그건 도우미가 관리자 상태에서
/// <see cref="LaunchedProcess.Start"/>로 셸 없이 띄운다).
/// <list type="bullet">
/// <item>실행 파일은 고정: 앱 실행 파일과 같은 폴더의 <c>sweeply-elevate.exe</c>(경로를 바깥에서 받지 않는다).</item>
/// <item>게시한 앱에는 함께 빌드한 도우미의 SHA-256이 들어 있다. 도우미를 핸들로 고정하고 그 핸들에서 읽은 해시가 같을 때만,
///   고정한 채로 UAC를 띄운다. 도우미만 바꿔치기했으면 UAC 창이 뜨기 전에 멈춘다.</item>
/// <item>exe를 여는 방법(<c>exefile</c>의 명령)은 HKLM에서만 읽는다. 사용자가 <c>HKCU\Software\Classes</c>에서 바꾼 연결로 다른 exe가 뜨지 않는다.</item>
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

    /// <summary>앱 어셈블리 메타데이터 이름(Sweeply.App.csproj의 <c>EmbedHelperHash</c>가 넣는다)</summary>
    internal const string HashMetadataKey = "SweeplyHelperSha256";

    /// <summary>이 앱과 함께 빌드한 도우미의 SHA-256(16진). 게시하지 않은 개발 빌드에는 없다(null) — 게시는 이 값 없이는 실패한다.</summary>
    internal static string? ExpectedSha256 { get; } = ExpectedFrom(Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>() ?? []);

    internal static string? ExpectedFrom(IEnumerable<AssemblyMetadataAttribute> metadata) =>
        metadata.FirstOrDefault(m => m.Key == HashMetadataKey) is { } m ? m.Value ?? "" : null;

    /// <summary>
    /// 도우미를 고정하고 내용을 확인한다. 돌려준 고정을 쥐고 있는 동안에는 확인한 내용이 바뀌지 않는다.
    /// 사용자 폴더라 권한 검사는 하지 않는다(대신 해시로 본다). <paramref name="expected"/>가 null이면(개발 빌드) 고정만 한다.
    /// </summary>
    internal static PinnedExecutable PinVerified(string exe, string? expected)
    {
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) throw new FileNotFoundException("관리자 도우미가 앱 옆에 없음", exe);
        var (pin, error) = PinnedExecutable.Open(exe, checkAcl: false, what: "관리자 도우미");
        if (pin is null) throw new IOException(error);
        try
        {
            if (expected is null) return pin;
            string actual = Convert.ToHexString(pin.Sha256());
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) throw new HelperMismatchException(expected, actual);
            return pin;
        }
        catch
        {
            pin.Dispose();
            throw;
        }
    }

    /// <summary>
    /// UAC 없이 설치된 도우미만 확인한다(<c>Sweeply.exe --check-helper</c>의 종료 코드: 배포 ZIP · CI 점검용).
    /// 0 맞음, 10 없거나 읽을 수 없음, 11 해시가 다름, 12 앱에 해시가 없음(개발 빌드).
    /// </summary>
    public static int CheckInstalled()
    {
        if (ExpectedSha256 is null) return 12;
        try
        {
            using var pin = PinVerified(HelperPath, ExpectedSha256);
            return 0;
        }
        catch (HelperMismatchException) { return 11; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 10; }
    }

    internal static LaunchedProcess Launch(string args)
    {
        if (!ArgsPattern().IsMatch(args)) throw new ArgumentException("도우미 인자 꼴이 아님", nameof(args));
        string exe = HelperPath;
        // UAC 창이 뜨고 도우미가 시작될 때까지 도우미 파일과 폴더를 핸들로 고정한다(그사이 바꿔치기 · 이름 바꾸기 불가, 정션 거부).
        // 미리 바꿔 둔 도우미는 해시가 달라 여기서 멈춘다(앱 본체까지 바꾼 경우는 막지 못한다 — README 안전 절).
        try
        {
            using var pin = PinVerified(exe, ExpectedSha256);
            return Execute(pin.FinalPath, args, "runas");
        }
        catch (HelperMismatchException e)
        {
            LogMismatch(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweeply"), exe, e);
            throw;
        }
    }

    /// <summary>거부한 이유를 앱의 error.log에 남긴다(바꿔치기인지, 잘못 묶은 배포 파일인지 나중에 구별). 못 적어도 거부는 그대로다.</summary>
    internal static void LogMismatch(string folder, string exe, HelperMismatchException e)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "error.log"),
                $"[{DateTimeOffset.Now:O}] 관리자 도우미 거부(UAC 띄우지 않음): {exe} · 기대 SHA-256 {e.Expected} · 실제 SHA-256 {e.Actual}{Environment.NewLine}");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// exe를 띄운다. ShellExecuteEx는 파일을 바로 실행하지 않고 <c>exefile</c> 클래스의 동사 명령을 쓰는데, 보통 보는 HKCR은 사용자의
    /// <c>HKCU\Software\Classes</c>가 우선이라 관리자 권한 없이 바꿀 수 있다. 그래서 HKLM의 키를 직접 준다(<c>SEE_MASK_CLASSKEY</c>). 못 열면 띄우지 않는다.
    /// </summary>
    internal static LaunchedProcess Execute(string exe, string args, string verb)
    {
        using var exeClass = OpenMachineExeClass() ?? throw new Win32Exception(2, "Windows의 exe 실행 등록을 읽지 못함");
        var info = new SHELLEXECUTEINFOW
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFOW>(),
            fMask = SEE_MASK_CLASSKEY | SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
            hwnd = LaunchedProcess.OwnWindow(),
            lpVerb = verb,
            lpFile = exe,
            lpParameters = args,
            lpDirectory = Path.GetDirectoryName(exe),
            nShow = 1, // SW_SHOWNORMAL
            hkeyClass = exeClass.Handle.DangerousGetHandle(),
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

    private static RegistryKey? OpenMachineExeClass()
    {
        try { return Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\exefile"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private const int ErrorCancelled = 1223;
    private const uint SEE_MASK_CLASSKEY = 0x3, SEE_MASK_NOCLOSEPROCESS = 0x40, SEE_MASK_NOASYNC = 0x100, SEE_MASK_FLAG_NO_UI = 0x400;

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
