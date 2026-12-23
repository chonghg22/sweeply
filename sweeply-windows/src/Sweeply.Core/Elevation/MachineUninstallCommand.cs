using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Sweeply.Core.Elevation;

/// <summary>관리자 도우미가 실행할 제거 명령(레지스트리에서 다시 읽은 값으로 도우미가 직접 만든 것).</summary>
public sealed record MachineUninstallCommand(string Executable, string Arguments, string Display, bool Quiet, bool Msi)
{
    /// <summary>
    /// 모든 사용자 설치 앱의 Uninstall 키 값에서 관리자 권한으로 실행할 명령을 만든다. 만들 수 없으면 이유를 돌려준다(→ 안내만).
    /// <list type="number">
    /// <item>명령은 <c>UninstallString</c>. 없을 때만 <c>QuietUninstallString</c>(창 없이 진행됨을 화면에 밝힌다).</item>
    /// <item>MSI(<c>WindowsInstaller=1</c> 또는 첫 토큰이 msiexec): 키 이름 · 명령에서 <b>GUID만</b> 뽑아
    ///   <c>%SystemRoot%\System32\msiexec.exe /x {GUID}</c>를 새로 만든다. 레지스트리의 나머지 인자(<c>/i</c> · <c>TRANSFORMS=</c> …)는 버린다.</item>
    /// <item>exe: 첫 토큰(<c>CommandLineToArgvW</c> 규칙)이 실제로 있는 <c>.exe</c> 절대 경로여야 한다. 따옴표가 닫히지 않음 · 따옴표 없는
    ///   공백 경로 · 해석기(cmd · rundll32 · powershell · 스크립트 호스트) · 허용하지 않은 환경 변수는 거부.
    ///   환경 변수는 정해진 몇 개(<c>%ProgramFiles%</c> …)만, 프로세스 환경이 아닌 Windows 알려진 폴더 값으로 바꾼다.</item>
    /// <item>exe 위치: Program Files · Program Files (x86) · <c>ProgramData\Package Cache</c> · <c>Windows\Installer</c> · 앱의 설치 폴더 아래만.</item>
    /// <item>exe 파일과 그 폴더를 관리자 아닌 사용자가 바꿀 수 있으면(소유자 · 쓰기 권한) 거부 — 관리자 권한으로 남이 바꿔 둔 exe를 띄우지 않는다.</item>
    /// <item>나머지 인자는 레지스트리 원문 그대로 그 exe에 넘긴다(셸 해석 · 환경 변수 확장 없음).</item>
    /// </list>
    /// </summary>
    public static (MachineUninstallCommand? Command, string? Error) Build(UninstallRecord rec, MachineUninstallPolicy policy)
    {
        string? raw = rec.UninstallString?.Trim();
        bool quiet = false;
        if (string.IsNullOrEmpty(raw))
        {
            raw = rec.QuietUninstallString?.Trim();
            quiet = true;
        }
        if (string.IsNullOrEmpty(raw)) return (null, "제거 명령이 레지스트리에 없음");
        if (raw.Length > 4096 || raw.Any(char.IsControl)) return (null, "제거 명령에 제어 문자가 있거나 너무 김");

        var (token, rest, splitError) = SplitFirst(raw);
        if (splitError is not null) return (null, splitError);
        string firstName = FileNameOf(token!);
        bool msi = rec.WindowsInstaller == 1 || firstName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
                   || firstName.Equals("msiexec", StringComparison.OrdinalIgnoreCase);
        if (msi)
        {
            var code = AppInventory.ProductCodeOf(rec.KeyName, raw);
            if (code is null) return (null, "Windows Installer 앱인데 제품 코드(GUID)를 찾을 수 없음");
            // 키 이름이 GUID가 아니면 명령의 GUID가 정말 이 앱의 것인지 Windows Installer에 이름을 물어 확인한다(다른 제품 제거 방지)
            if (AppInventory.ProductCodeOf(rec.KeyName, null) is null
                && !string.Equals(policy.MsiProductName(code)?.Trim(), rec.DisplayName?.Trim(), StringComparison.Ordinal))
                return (null, "제거 명령의 제품 코드가 이 앱의 Windows Installer 제품과 맞지 않음");
            string args = "/x " + code;
            return (new MachineUninstallCommand(policy.MsiExec, args, $"\"{policy.MsiExec}\" {args}", Quiet: false, Msi: true), null);
        }

        if (!token!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return (null, raw.StartsWith('"') ? "실행 파일(.exe)이 아님" : "따옴표 없는 경로이거나 실행 파일(.exe)이 아님");
        if (Interpreters.Contains(firstName, StringComparer.OrdinalIgnoreCase))
            return (null, $"해석이 필요한 형식({firstName})이라 관리자 권한으로 실행하지 않음");
        if (ExpandTrusted(token, policy.Variables) is not { } expanded)
            return (null, "허용하지 않은 환경 변수가 든 경로(%…%)");
        if (!Path.IsPathFullyQualified(expanded) || !PathSyntax.TryNormalize(expanded, out var exe, out var rej))
            return (null, "실행 파일 경로가 절대 경로가 아님");
        _ = rej;
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return (null, "실행 파일(.exe)이 아님");
        if (Interpreters.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase))
            return (null, "해석이 필요한 형식이라 관리자 권한으로 실행하지 않음");
        if (!policy.FileExists(exe)) return (null, "제거 프로그램 파일이 없음");
        if (!policy.IsAllowedLocation(exe, rec.InstallLocation))
            return (null, "제거 프로그램이 Program Files · 설치 폴더 같은 정해진 곳에 있지 않음(관리자 권한으로 실행하지 않음)");
        if (policy.UserArgumentPath(rest!) is { } userPath)
            return (null, $"인자에 사용자가 바꿀 수 있는 위치의 경로가 있어 관리자 권한으로 실행하지 않음({userPath})");
        if (policy.WritableByNonAdmin(exe) is { } writable) return (null, writable);
        return (new MachineUninstallCommand(exe, rest!, rest!.Length > 0 ? $"\"{exe}\" {rest}" : $"\"{exe}\"", quiet, Msi: false), null);
    }

    internal static readonly string[] Interpreters =
    [
        "cmd.exe", "cmd", "rundll32.exe", "rundll32", "powershell.exe", "powershell", "pwsh.exe", "pwsh", "wscript.exe", "cscript.exe",
        "mshta.exe", "regsvr32.exe", "conhost.exe", "explorer.exe", "msbuild.exe", "installutil.exe", "regasm.exe", "regsvcs.exe",
        "forfiles.exe", "wmic.exe", "bash.exe", "wsl.exe", "wslhost.exe", "node.exe", "python.exe", "pythonw.exe", "py.exe", "pyw.exe",
        "java.exe", "javaw.exe", "perl.exe", "ruby.exe", "rubyw.exe", "php.exe", "autohotkey.exe", "autohotkey64.exe", "autohotkeyu64.exe",
        "autohotkeyu32.exe", "autoit3.exe", "autoit3_x64.exe", "tclsh.exe", "wish.exe", "lua.exe", "deno.exe", "bun.exe", "dotnet.exe",
        "msiexec.exe", "hh.exe", "control.exe", "certutil.exe", "bitsadmin.exe", "schtasks.exe", "sc.exe", "reg.exe", "regedit.exe",
    ];

    /// <summary><c>CommandLineToArgvW</c>의 첫 인자 규칙으로 (첫 토큰, 나머지)를 나눈다. 따옴표가 닫히지 않거나 토큰 안에 따옴표가 있으면 오류.</summary>
    internal static (string? Token, string? Remainder, string? Error) SplitFirst(string raw)
    {
        string s = raw.TrimStart();
        string token, rest;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end < 0) return (null, null, "제거 명령의 따옴표가 닫히지 않음");
            token = s[1..end];
            rest = s[(end + 1)..].Trim();
        }
        else
        {
            int end = s.IndexOfAny([' ', '\t']);
            token = end < 0 ? s : s[..end];
            rest = end < 0 ? "" : s[end..].Trim();
            if (token.Contains('"')) return (null, null, "실행 파일 경로 안에 따옴표가 있음");
        }
        if (token.Length == 0) return (null, null, "제거 명령을 해석할 수 없음");
        return (token, rest, null);
    }

    private static string FileNameOf(string token)
    {
        int slash = token.LastIndexOfAny(['\\', '/']);
        return slash < 0 ? token : token[(slash + 1)..];
    }

    /// <summary>허용 목록의 <c>%이름%</c>만 정해진 값으로 바꾼다. 다른 <c>%</c>가 남으면 null.</summary>
    internal static string? ExpandTrusted(string s, IReadOnlyDictionary<string, string> variables)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            int start = s.IndexOf('%', i);
            if (start < 0) { sb.Append(s, i, s.Length - i); break; }
            int end = s.IndexOf('%', start + 1);
            if (end < 0) return null;
            sb.Append(s, i, start - i);
            string name = s[(start + 1)..end];
            if (!variables.TryGetValue(name, out var value)) return null;
            sb.Append(value);
            i = end + 1;
        }
        return sb.ToString();
    }
}

/// <summary>관리자 제거 명령을 만들 때 쓰는 이 PC의 사실(시험에서 바꿔 넣는다).</summary>
public sealed record MachineUninstallPolicy
{
    public required string MsiExec { get; init; }
    public required IReadOnlyDictionary<string, string> Variables { get; init; }
    /// <summary>제거 프로그램이 있어도 되는 곳(설치 폴더는 따로 확인)</summary>
    public required IReadOnlyList<string> TrustedRoots { get; init; }
    public Func<string, bool> FileExists { get; init; } = File.Exists;
    /// <summary>관리자 아닌 사용자가 바꿀 수 있으면 이유, 아니면 null(exe와 경로의 모든 상위 폴더, 핸들로 검사)</summary>
    public Func<string, string?> WritableByNonAdmin { get; init; } = ExeAcl.WritableByNonAdmin;
    /// <summary>실행 직전 exe 고정(핸들 + 검사). 시험은 권한 검사만 끈 같은 고정을 쓴다.</summary>
    public Func<string, (PinnedExecutable? Pin, string? Error)> Pin { get; init; } = p => PinnedExecutable.Open(p, checkAcl: true);
    /// <summary>제거 프로그램에 줄 TEMP 폴더(관리자 · SYSTEM만 쓸 수 있는 곳). 만들 수 없으면 null.</summary>
    public Func<string?> ChildTemp { get; init; } = AdminFolders.UninstallTemp;
    /// <summary>MSI 제품 이름(<c>MsiGetProductInfo</c>). 등록되지 않았으면 null.</summary>
    public Func<string, string?> MsiProductName { get; init; } = Msi.ProductName;
    /// <summary>사용자가 쓸 수 있는 곳(인자에 이 아래 경로가 있으면 거부): 사용자 폴더 · 임시 폴더</summary>
    public IReadOnlyList<string> UserWritableRoots { get; init; } = [];

    /// <summary>인자 안에 사용자가 쓸 수 있는 곳의 절대 경로가 있으면 그 경로</summary>
    public string? UserArgumentPath(string arguments)
    {
        // 표기를 맞춘다: '/' → '\', 겹친 '\' 하나로. ".."가 든 경로 인자는 어디를 가리킬지 몰라 거부한다.
        string a = arguments.Replace('/', '\\');
        while (a.Contains("\\\\", StringComparison.Ordinal)) a = a.Replace("\\\\", "\\", StringComparison.Ordinal);
        if (a.Contains("\\..\\", StringComparison.Ordinal) || a.Contains("\\..\"", StringComparison.Ordinal)
            || a.Contains("\\.. ", StringComparison.Ordinal) || a.EndsWith("\\..", StringComparison.Ordinal))
            return "..가 든 경로";
        foreach (var root in UserWritableRoots)
        {
            if (root.Length <= 3) continue;
            string r = root.TrimEnd('\\');
            for (int i = a.IndexOf(r, StringComparison.OrdinalIgnoreCase); i >= 0; i = a.IndexOf(r, i + 1, StringComparison.OrdinalIgnoreCase))
                if (i + r.Length == a.Length || a[i + r.Length] is '\\' or '"' or ' ') return r;
        }
        return null;
    }
    /// <summary>설치 폴더로 받아 주지 않는 곳(드라이브 루트 · Windows · 사용자 폴더 루트 …)</summary>
    public IReadOnlyList<string> NeverInstallRoots { get; init; } = [];

    public bool IsAllowedLocation(string exe, string? installLocation)
    {
        foreach (var root in TrustedRoots)
            if (PathSyntax.TryNormalize(root, out var r, out _) && PathSyntax.IsStrictlyUnder(exe, r)) return true;
        if (string.IsNullOrWhiteSpace(installLocation)) return false;
        if (!PathSyntax.TryNormalize(installLocation.Trim().Trim('"'), out var il, out _)) return false;
        if (il.Length <= 3 || il.TrimEnd('\\').Length <= 3) return false; // 드라이브 루트
        foreach (var never in NeverInstallRoots)
            if (PathSyntax.TryNormalize(never, out var n, out _) && (PathSyntax.IsSameOrUnder(il, n) || PathSyntax.IsSameOrUnder(n, il))) return false;
        return PathSyntax.IsStrictlyUnder(exe, il);
    }

    /// <summary>이 PC의 실제 값: 경로는 프로세스 환경 변수가 아니라 Windows 알려진 폴더 · 시스템 디렉터리에서 읽는다.</summary>
    public static MachineUninstallPolicy Machine { get; } = CreateMachine();

    private static MachineUninstallPolicy CreateMachine()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Environment.SystemDirectory;
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string cpf = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        string cpf86 = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string drive = Path.GetPathRoot(windows)?.TrimEnd('\\') ?? "C:";
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ProgramFiles"] = pf, ["ProgramW6432"] = pf, ["ProgramFiles(x86)"] = pf86,
            ["CommonProgramFiles"] = cpf, ["CommonProgramW6432"] = cpf, ["CommonProgramFiles(x86)"] = cpf86,
            ["ProgramData"] = pd, ["ALLUSERSPROFILE"] = pd, ["SystemRoot"] = windows, ["windir"] = windows, ["SystemDrive"] = drive,
        };
        string users = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? drive + @"\Users";
        return new MachineUninstallPolicy
        {
            MsiExec = Path.Combine(system, "msiexec.exe"),
            Variables = vars.Where(kv => kv.Value.Length > 0).ToDictionary(StringComparer.OrdinalIgnoreCase),
            TrustedRoots = new[] { pf, pf86, Path.Combine(pd, "Package Cache"), Path.Combine(windows, "Installer") }.Where(p => p.Length > 3).ToList(),
            NeverInstallRoots = new[] { windows, users, pd, Path.GetTempPath() }.Where(p => p.Length > 3).ToList(),
            UserWritableRoots = new[] { users, Path.GetTempPath(), Path.Combine(windows, "Temp") }.Where(p => p.Length > 3).ToList(),
        };
    }
}

/// <summary>실행 파일과 경로의 모든 상위 폴더를 관리자 아닌 사용자가 바꿀 수 있는지(핸들로 고정해서 읽기만, <see cref="PinnedExecutable"/>).</summary>
public static class ExeAcl
{
    public static string? WritableByNonAdmin(string exe)
    {
        var (pin, error) = PinnedExecutable.Open(exe, checkAcl: true);
        pin?.Dispose();
        return error;
    }
}

/// <summary>Windows Installer 제품 정보(읽기만)</summary>
public static partial class Msi
{
    public static unsafe string? ProductName(string productCode)
    {
        try
        {
            char* buf = stackalloc char[512];
            int len = 512;
            return MsiGetProductInfoW(productCode, "ProductName", buf, ref len) == 0 ? new string(buf, 0, len) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [System.Runtime.InteropServices.LibraryImport("msi.dll", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
    private static unsafe partial uint MsiGetProductInfoW(string product, string property, char* value, ref int len);
}
