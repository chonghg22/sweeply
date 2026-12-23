using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Sweeply.Core.Elevation;

/// <summary>
/// 관리자 권한으로 띄우는 제거 프로그램에 주는 <b>최소 · 고정 환경</b>. 사용자 프로필(<c>HKCU\Environment</c>)에서 온 값은 하나도 넣지 않는다.
/// <list type="bullet">
/// <item>경로 값은 프로세스 환경이 아니라 Windows 알려진 폴더 · 시스템 디렉터리에서 읽는다.</item>
/// <item>PATH는 시스템 폴더만(System32 · Windows · Wbem · WindowsPowerShell). 사용자 PATH 항목은 없다.</item>
/// <item>TEMP · TMP는 관리자 · SYSTEM만 쓸 수 있는 폴더(<see cref="AdminFolders.UninstallTemp"/>) — NSIS · Inno가 거기에 자신을 복사해 다시 띄워도
///   같은 사용자의 다른 프로세스가 DLL을 심거나 exe를 바꿔칠 수 없다.</item>
/// </list>
/// </summary>
public static class ChildEnvironment
{
    public static SortedDictionary<string, string> Build(string temp)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Environment.SystemDirectory;
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string cpf = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        string cpf86 = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string drive = Path.GetPathRoot(windows)?.TrimEnd('\\') ?? "C:";
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = windows, ["windir"] = windows, ["SystemDrive"] = drive,
            ["ComSpec"] = Path.Combine(system, "cmd.exe"),
            ["PATH"] = string.Join(';', system, windows, Path.Combine(system, "Wbem"), Path.Combine(system, @"WindowsPowerShell\v1.0")),
            ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC",
            ["ProgramFiles"] = pf, ["ProgramW6432"] = pf, ["ProgramFiles(x86)"] = pf86,
            ["CommonProgramFiles"] = cpf, ["CommonProgramW6432"] = cpf, ["CommonProgramFiles(x86)"] = cpf86,
            ["ProgramData"] = pd, ["ALLUSERSPROFILE"] = pd,
            ["TEMP"] = temp, ["TMP"] = temp,
            ["OS"] = "Windows_NT",
            ["PROCESSOR_ARCHITECTURE"] = Environment.Is64BitOperatingSystem ? (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "ARM64" : "AMD64") : "x86",
            ["NUMBER_OF_PROCESSORS"] = Environment.ProcessorCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        foreach (var k in env.Where(kv => kv.Value.Length == 0).Select(kv => kv.Key).ToList()) env.Remove(k);
        return env;
    }

    /// <summary><c>CreateProcessW</c>의 유니코드 환경 블록(정렬, 각 항목 뒤 NUL, 끝에 NUL 하나 더)</summary>
    public static string ToBlock(IReadOnlyDictionary<string, string> env)
    {
        var sb = new StringBuilder();
        foreach (var (k, v) in env.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (k.Contains('=') || k.Contains('\0') || v.Contains('\0')) throw new ArgumentException("환경 변수 이름 · 값이 올바르지 않음");
            sb.Append(k).Append('=').Append(v).Append('\0');
        }
        return sb.Append('\0').ToString();
    }

    /// <summary>
    /// 관리자 도우미 자신의 환경도 같은 값으로 바꾼다(사용자 환경 변수 제거). 그래야 도우미 안의 <c>%변수%</c> 확장(설치 판정 등)이
    /// 사용자가 바꿀 수 있는 값에 기대지 않는다.
    /// </summary>
    public static void ApplyToCurrentProcess(string temp)
    {
        var wanted = Build(temp);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && !wanted.ContainsKey(k)) Environment.SetEnvironmentVariable(k, null);
        foreach (var (k, v) in wanted) Environment.SetEnvironmentVariable(k, v);
    }
}

/// <summary>관리자 도우미가 쓰는 폴더: 관리자 · SYSTEM만 쓸 수 있게(상속 끊음) 만들고, 이미 있으면 핸들로 다시 확인한다.</summary>
public static class AdminFolders
{
    /// <summary>
    /// 제거 프로그램 TEMP: <c>%ProgramData%\Sweeply\UninstallTemp</c>(영문 이름: 한국어가 아닌 시스템 로캘의 ANSI 제거 프로그램도 읽게)(확인 실패 시 새 난수 이름).
    /// <c>%SystemRoot%\Temp</c>는 PC에 따라 Users가 자식을 지울 수 있어(우리 폴더를 치우고 바꿔 둘 수 있음) 쓰지 않는다.
    /// </summary>
    public static string? UninstallTemp() => Root() is { } root ? Ensure(root, "UninstallTemp") : null;

    // 프로세스에서 한 번만 정한다(사용자가 먼저 만든 Sweeply 폴더 때문에 난수 폴더로 넘어가도 TEMP · 백업이 같은 곳을 쓰고, 폴더가 여러 개 생기지 않게)
    private static readonly Lazy<string?> RootOnce = new(() => Ensure(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Sweeply"));
    private static string? Root() => RootOnce.Value;

    /// <summary>관리자 영역 레지스트리 .reg 백업: <c>%ProgramData%\Sweeply\RegistryBackup</c>(사용자 쓰기 위치 · 정션을 쓰지 않음)</summary>
    public static string? RegistryBackup()
    {
        return Root() is { } root ? Ensure(root, "RegistryBackup") : null;
    }

    /// <summary><paramref name="parent"/> 아래 <paramref name="name"/> 폴더를 보호된 권한으로 준비한다. 쓸 수 없으면 null.</summary>
    public static string? Ensure(string parent, string name) => EnsureWithReason(parent, name).Path;

    /// <summary><see cref="Ensure"/>와 같고, 실패하면 마지막 이유를 함께 돌려준다(진단용).</summary>
    public static (string? Path, string? Error) EnsureWithReason(string parent, string name)
    {
        string? last = null;
        foreach (var candidate in new[] { name, name + "-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)) })
        {
            string path = System.IO.Path.Combine(parent, candidate);
            try
            {
                if (!System.IO.Directory.Exists(path) && !File.Exists(path))
                {
                    var sec = new DirectorySecurity();
                    sec.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)");
                    new DirectoryInfo(path).Create(sec);
                }
                var (pin, error) = PinnedExecutable.Open(path, checkAcl: true, folder: true);
                pin?.Dispose();
                if (error is null) return (path, null);
                last = $"{path}: {error}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or InvalidOperationException)
            {
                last = $"{path}: {e.GetType().Name} {e.Message}";
            }
        }
        return (null, last);
    }
}
