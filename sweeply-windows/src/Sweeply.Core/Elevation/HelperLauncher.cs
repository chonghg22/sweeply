using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Sweeply.Core.Elevation;

/// <summary>
/// UAC로 관리자 도우미를 띄우는 유일한 곳. 제거 프로그램 · 다른 exe는 여기서 띄우지 않는다(그건 도우미가 관리자 상태에서
/// <see cref="LaunchedProcess.Start"/>로 셸 없이 띄운다).
/// <list type="bullet">
/// <item>실행 파일은 고정: 앱 실행 파일과 같은 폴더의 <c>sweeply-elevate.exe</c>(경로를 바깥에서 받지 않는다).</item>
/// <item>게시한 앱에는 함께 빌드한 도우미의 SHA-256이 들어 있다. 도우미를 핸들로 고정하고 그 핸들에서 읽은 해시가 같을 때만,
///   고정한 채로 UAC를 띄운다. 도우미만 바꿔치기했으면 UAC 창이 뜨기 전에 멈춘다.</item>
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
        var (pin, error) = PinnedExecutable.Open(exe, checkAcl: false);
        if (pin is null) throw new FileNotFoundException("관리자 도우미를 고정할 수 없음: " + error, exe);
        try
        {
            if (expected is not null && !string.Equals(Convert.ToHexString(pin.Sha256()), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("관리자 도우미 파일이 이 Sweeply와 함께 설치된 것이 아니에요. 권한 요청을 띄우지 않았어요. Sweeply를 다시 설치해 주세요");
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
    /// 0 맞음, 10 없거나 고정할 수 없음, 11 해시가 다름, 12 앱에 해시가 없음(개발 빌드).
    /// </summary>
    public static int CheckInstalled()
    {
        if (ExpectedSha256 is null) return 12;
        try
        {
            using var pin = PinVerified(HelperPath, ExpectedSha256);
            return 0;
        }
        catch (InvalidDataException) { return 11; }
        catch (IOException) { return 10; }
    }

    internal static LaunchedProcess Launch(string args)
    {
        if (!ArgsPattern().IsMatch(args)) throw new ArgumentException("도우미 인자 꼴이 아님", nameof(args));
        string exe = HelperPath;
        // UAC 창이 뜨고 도우미가 시작될 때까지 도우미 파일과 폴더를 핸들로 고정한다(그사이 바꿔치기 · 이름 바꾸기 불가, 정션 거부).
        // 미리 바꿔 둔 도우미는 해시가 달라 여기서 멈춘다(앱 본체까지 바꾼 경우는 막지 못한다 — README 안전 절).
        using var pin = PinVerified(exe, ExpectedSha256);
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
