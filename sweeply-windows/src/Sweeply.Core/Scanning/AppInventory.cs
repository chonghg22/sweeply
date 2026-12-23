using Microsoft.Win32;
using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>레지스트리 Uninstall 키 하나에서 읽은 값(시험에서 가짜로 넣을 수 있게 분리).</summary>
public sealed record UninstallRecord
{
    public required AppSource Source { get; init; }
    public required string KeyName { get; init; }
    public string? DisplayName { get; init; }
    public string? DisplayVersion { get; init; }
    public string? Publisher { get; init; }
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public int SystemComponent { get; init; }
    public string? ParentKeyName { get; init; }
    public string? ReleaseType { get; init; }
    public int? EstimatedSizeKb { get; init; }
    public int WindowsInstaller { get; init; }
    /// <summary>InstallDate(yyyyMMdd 문자열)</summary>
    public string? InstallDate { get; init; }
}

public sealed record PackageRecord
{
    public required string FullName { get; init; }
    public required string FamilyName { get; init; }
    public required string DisplayName { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public string? InstallLocation { get; init; }
    public bool IsFramework { get; init; }
    public bool IsResourcePackage { get; init; }
    /// <summary>Windows 구성 요소로 서명된 패키지(<c>SignatureKind == System</c>)</summary>
    public bool IsSystemSigned { get; init; }
    /// <summary>Windows의 제거 차단 목록에 있는 패키지 패밀리(<c>IsPackageFamilyInUninstallBlocklist</c>)</summary>
    public bool InUninstallBlocklist { get; init; }
    /// <summary>
    /// <c>Get-AppxPackage</c>의 <c>NonRemovable</c>과 같은 판정: 시스템 서명이거나 제거 차단 목록에 있다.
    /// (Windows의 PowerShell 모듈 <c>Microsoft.Windows.Appx.PackageManager.Commands</c>가 정확히 이 두 조건을 쓴다.)
    /// </summary>
    public bool NonRemovable => IsSystemSigned || InUninstallBlocklist;
}

/// <summary>
/// 설치된 앱 목록(읽기 전용). Win32: HKLM 64 · HKLM 32(WOW6432Node) · HKCU의 Uninstall 키. MSIX: 현재 사용자 패키지.
/// 아무것도 실행하지 않는다 — 제거 명령은 어떻게 실행할 수 있는지만 분류한다.
/// </summary>
public enum UninstallTargetState { Exists, Missing, Unknown }

public static partial class AppInventory
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static AppInventoryResult Scan(bool includeMsix = true) => Scan(SoftwareRoots.Real, includeMsix);

    /// <summary>주어진 레지스트리 뿌리에서 읽는다(시험은 <c>HKCU\Software\SweeplyTests\…</c> 아래 가짜 뿌리).</summary>
    public static AppInventoryResult Scan(SoftwareRoots roots, bool includeMsix)
    {
        var errors = new List<string>();
        var records = ReadUninstallRecords(roots, errors);
        var packages = includeMsix ? ReadPackages(errors) : [];
        return new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = Build(records, packages), Errors = errors, UninstallRecords = records };
    }

    /// <summary>Uninstall 키 셋을 모두 읽는다(걸러 내기 전).</summary>
    public static List<UninstallRecord> ReadUninstallRecords(SoftwareRoots roots, List<string>? errors = null)
    {
        errors ??= [];
        var records = new List<UninstallRecord>();
        foreach (var (source, key) in roots.UninstallKeys())
            records.AddRange(ReadUninstallKeys(key, source, errors));
        return records;
    }

    /// <summary>Uninstall 키 하나를 다시 읽는다(제거를 실행하기 직전, 화면이 넘긴 값을 믿지 않으려고). 없으면 null.</summary>
    public static UninstallRecord? ReadOne(SoftwareRoots roots, AppSource source, string keyName)
    {
        if (keyName.Length == 0 || keyName.Contains('\\')) return null;
        if (roots.UninstallKeyOf(source, keyName) is not { } loc) return null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(loc.Hive, RegistryView.Registry64);
            using var k = baseKey.OpenSubKey(loc.SubKey);
            return k is null ? null : ToRecord(k, source, keyName);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>걸러 내고(시스템 구성 요소 · 업데이트 · 제거 명령 없음) 같은 이름을 묶는다.</summary>
    public static List<AppEntry> Build(IEnumerable<UninstallRecord> records, IEnumerable<PackageRecord> packages)
    {
        var apps = new List<AppEntry>();
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in records)
        {
            if (string.IsNullOrWhiteSpace(r.DisplayName)) continue;
            if (r.SystemComponent == 1) continue;
            if (!string.IsNullOrEmpty(r.ParentKeyName)) continue;
            if (r.ReleaseType is { } rt && (rt.Contains("Update", StringComparison.OrdinalIgnoreCase)
                                            || rt.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)
                                            || rt.Contains("Security", StringComparison.OrdinalIgnoreCase))) continue;
            if (string.IsNullOrWhiteSpace(r.UninstallString)) continue;

            var (kind, note) = ClassifyUninstall(r.UninstallString!, r.WindowsInstaller == 1);
            string? productCode = ProductCodeOf(r.KeyName, r.UninstallString);
            if (kind == UninstallKind.msiexec && productCode is null)
                (kind, note) = (UninstallKind.manual, "msiexec 명령에서 제품 코드를 찾을 수 없음");
            string dedupeKey = r.DisplayName!.Trim() + "\u0000" + (r.Publisher ?? "").Trim();
            if (byName.TryGetValue(dedupeKey, out var idx))
            {
                // 64/32비트 양쪽(또는 HKLM · HKCU)에 같은 이름: 하나로 묶고 출처만 더한다
                var existing = apps[idx];
                apps[idx] = existing with { AlsoIn = existing.AlsoIn.Append(r.Source).Distinct().ToList() };
                continue;
            }
            byName[dedupeKey] = apps.Count;
            apps.Add(new AppEntry
            {
                Id = $"{r.Source}:{r.KeyName}",
                Name = r.DisplayName!.Trim(),
                Publisher = r.Publisher?.Trim(),
                Version = r.DisplayVersion?.Trim(),
                Source = r.Source,
                InstallLocation = string.IsNullOrWhiteSpace(r.InstallLocation) ? null : r.InstallLocation.Trim().Trim('"'),
                EstimatedSize = r.EstimatedSizeKb is > 0 ? r.EstimatedSizeKb.Value * 1024L : null,
                UninstallKind = kind,
                UninstallNote = note,
                KeyName = r.KeyName,
                ProductCode = productCode,
                UninstallCommand = r.UninstallString!.Trim(),
                InstallDate = ParseInstallDate(r.InstallDate?.Trim()),
                BrokenUninstaller = kind == UninstallKind.manual && MissingUninstaller(r),
            });
        }
        foreach (var p in packages)
        {
            // 프레임워크 · 리소스 패키지는 앱이 아니다(다른 앱이 쓴다) — 목록에 넣지 않는다
            if (p.IsFramework || p.IsResourcePackage) continue;
            apps.Add(new AppEntry
            {
                Id = $"msix:{p.FullName}",
                Name = p.DisplayName,
                Publisher = p.Publisher,
                Version = p.Version,
                Source = AppSource.msix,
                InstallLocation = p.InstallLocation,
                // 시스템 · 제거 차단 패키지는 제거 대상이 아니다(보여 주기만 하고 제거 단추를 주지 않는다)
                UninstallKind = p.NonRemovable ? UninstallKind.none : UninstallKind.msixPackage,
                UninstallNote = p.IsSystemSigned ? "Windows 구성 요소(시스템 서명)라 제거할 수 없음"
                    : p.InUninstallBlocklist ? "Windows가 제거를 막은 앱(제거 차단 목록)" : null,
                PackageFullName = p.FullName,
                PackageFamilyName = p.FamilyName,
            });
        }
        apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return apps;
    }

    /// <summary>
    /// 제거 명령을 셸 없이 실행할 수 있는지 분류한다(실행은 하지 않는다).
    /// <c>CommandLineToArgvW</c> 규칙으로 실행 파일과 인자로 나누고, 실제로 있는 <c>.exe</c>이거나 msiexec이면 실행 가능.
    /// <c>cmd</c> · <c>rundll32</c> · <c>powershell</c> · 스크립트처럼 해석이 필요한 형식은 직접 제거 안내만.
    /// </summary>
    public static (UninstallKind Kind, string? Note) ClassifyUninstall(string uninstallString, bool windowsInstaller,
        Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var s = Environment.ExpandEnvironmentVariables(uninstallString.Trim());
        var args = Win32.SplitCommandLine(s);
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0])) return (UninstallKind.manual, "제거 명령을 해석할 수 없음");
        var exe = args[0];
        var file = Path.GetFileName(exe);
        if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            return (UninstallKind.msiexec, null);
        string[] interpreters = ["cmd.exe", "cmd", "rundll32.exe", "rundll32", "powershell.exe", "powershell", "pwsh.exe", "pwsh",
            "wscript.exe", "cscript.exe", "mshta.exe", "regsvr32.exe"];
        if (interpreters.Contains(file, StringComparer.OrdinalIgnoreCase))
            return (UninstallKind.manual, $"해석이 필요한 형식({file})이라 직접 제거하세요");
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return (UninstallKind.manual, "실행 파일(.exe)이 아님");
        if (!Path.IsPathFullyQualified(exe)) return (UninstallKind.manual, "실행 파일 경로가 절대 경로가 아님");
        if (!fileExists(exe)) return (UninstallKind.manual, "제거 프로그램 파일이 없음");
        _ = windowsInstaller;
        return (UninstallKind.executable, null);
    }

    private static List<UninstallRecord> ReadUninstallKeys(RegistryLocation location, AppSource source, List<string> errors)
    {
        var list = new List<UninstallRecord>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(location.SubKey);
            if (key is null) return list;
            foreach (var name in key.GetSubKeyNames())
            {
                try
                {
                    using var k = key.OpenSubKey(name);
                    if (k is null) continue;
                    list.Add(ToRecord(k, source, name));
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    errors.Add($"{source}\\{name}: 읽을 수 없음");
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            errors.Add($"{source}: {e.Message}");
        }
        return list;
    }

    private static UninstallRecord ToRecord(RegistryKey k, AppSource source, string name) => new()
    {
        Source = source,
        KeyName = name,
        DisplayName = k.GetValue("DisplayName") as string,
        DisplayVersion = k.GetValue("DisplayVersion") as string,
        Publisher = k.GetValue("Publisher") as string,
        InstallLocation = k.GetValue("InstallLocation") as string,
        UninstallString = k.GetValue("UninstallString") as string,
        QuietUninstallString = k.GetValue("QuietUninstallString") as string,
        SystemComponent = k.GetValue("SystemComponent") is int sc ? sc : 0,
        ParentKeyName = k.GetValue("ParentKeyName") as string,
        ReleaseType = k.GetValue("ReleaseType") as string,
        EstimatedSizeKb = k.GetValue("EstimatedSize") is int es ? es : null,
        WindowsInstaller = k.GetValue("WindowsInstaller") is int wi ? wi : 0,
        InstallDate = k.GetValue("InstallDate") as string,
    };

    /// <summary>InstallDate 값(<c>yyyyMMdd</c>)을 날짜로. 없거나 꼴이 다르면 null.</summary>
    public static DateOnly? ParseInstallDate(string? s) =>
        s is { Length: 8 } && DateOnly.TryParseExact(s, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) && d.Year >= 1990 ? d : null;

    /// <summary>제거 명령의 실행 파일(.exe 절대 경로)이 없는지(고장 난 설치). MSI · 해석기 명령은 false.</summary>
    public static bool MissingUninstaller(UninstallRecord r)
    {
        if (r.WindowsInstaller == 1 || string.IsNullOrWhiteSpace(r.UninstallString)) return false;
        return ResolveUninstallTarget(r.UninstallString).State == UninstallTargetState.Missing;
    }

    /// <summary>
    /// 제거 명령이 실제로 가리키는 파일을 찾는다(실행하지 않는다). 살아 있는지 · 고장인지 판정에 쓴다.
    /// <list type="bullet">
    /// <item>따옴표로 시작하면 따옴표 안의 경로.</item>
    /// <item>따옴표 없는 공백 경로(<c>C:\Program Files\App\unins.exe /S</c>)는 공백마다 잘라 <c>.exe</c>로 끝나는 앞부분을 차례로 본다.</item>
    /// <item><c>rundll32</c> · <c>regsvr32</c>는 인자의 DLL(쉼표 앞 · 스위치 뒤).</item>
    /// <item>msiexec · 그 밖의 해석기(cmd · PowerShell …) · 상대 경로는 <see cref="UninstallTargetState.Unknown"/> — 부르는 쪽은 '살아 있음'으로 본다.</item>
    /// </list>
    /// 파일이 있다고 확인하면 <see cref="UninstallTargetState.Exists"/>, 절대 경로를 정확히 알았는데 없으면 <see cref="UninstallTargetState.Missing"/>.
    /// </summary>
    public static (UninstallTargetState State, string? Path) ResolveUninstallTarget(string uninstallString, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        string s = Environment.ExpandEnvironmentVariables(uninstallString.Trim());
        if (s.Length == 0) return (UninstallTargetState.Unknown, null);
        string first, rest;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end < 0) return (UninstallTargetState.Unknown, null);
            first = s[1..end];
            rest = s[(end + 1)..].Trim();
        }
        else
        {
            // 따옴표 없는 경로: 공백마다 잘라 .exe로 끝나는 앞부분 중 있는 파일
            string? firstExe = null;
            for (int i = 0; i <= s.Length; i++)
            {
                if (i < s.Length && s[i] is not (' ' or '\t')) continue;
                string candidate = s[..i];
                if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!System.IO.Path.IsPathFullyQualified(candidate)) { firstExe ??= candidate; continue; }
                if (fileExists(candidate)) return Classify(candidate, s[i..].Trim(), fileExists);
                firstExe ??= candidate;
            }
            // 해석기 이름만 적힌 경우(rundll32.exe x.dll,Entry · regsvr32 /u x.dll)는 아래에서 인자를 본다
            int sp = s.IndexOfAny([' ', '\t']);
            first = sp < 0 ? s : s[..sp];
            rest = sp < 0 ? "" : s[sp..].Trim();
            if (firstExe is null) return IsDllHost(System.IO.Path.GetFileName(first)) ? Classify(first, rest, fileExists) : (UninstallTargetState.Unknown, null);
            if (!IsDllHost(System.IO.Path.GetFileName(first)))
                return System.IO.Path.IsPathFullyQualified(firstExe) ? (UninstallTargetState.Missing, firstExe) : (UninstallTargetState.Unknown, null);
        }
        if (IsDllHost(System.IO.Path.GetFileName(first)) || first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || IsDllHost(first))
            return Classify(first, rest, fileExists);
        return (UninstallTargetState.Unknown, null);
    }

    private static bool IsDllHost(string file) => file.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("rundll32", StringComparison.OrdinalIgnoreCase)
        || file.Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("regsvr32", StringComparison.OrdinalIgnoreCase);

    private static (UninstallTargetState, string?) Classify(string exe, string rest, Func<string, bool> fileExists)
    {
        string file = System.IO.Path.GetFileName(exe);
        if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            return (UninstallTargetState.Unknown, null);
        if (IsDllHost(file))
        {
            // 인자에서 DLL: 스위치(/u /s …)를 건너뛴 첫 인자, 쉼표 앞
            // 스위치(/u /s …)를 건너뛴 나머지. 따옴표면 따옴표 안, 아니면 쉼표 앞까지(공백이 든 경로일 수 있음)
            string r = rest;
            while (r.Length > 1 && (r[0] is '/' or '-'))
            {
                int sp2 = r.IndexOf(' ');
                r = sp2 < 0 ? "" : r[sp2..].TrimStart();
            }
            if (r.Length == 0) return (UninstallTargetState.Unknown, null);
            bool quoted = r.StartsWith('"');
            string dll;
            if (quoted)
            {
                int end = r.IndexOf('"', 1);
                if (end < 0) return (UninstallTargetState.Unknown, null);
                dll = r[1..end];
            }
            else dll = r.Split(',')[0].Trim();
            if (!System.IO.Path.IsPathFullyQualified(dll)) return (UninstallTargetState.Unknown, null);
            if (fileExists(dll)) return (UninstallTargetState.Exists, dll);
            // 따옴표 없는 공백 경로는 어디서 끊기는지 확실하지 않다 → 모름(살아 있음 쪽)
            return !quoted && dll.Contains(' ') ? (UninstallTargetState.Unknown, null) : (UninstallTargetState.Missing, dll);
        }
        string[] interpreters = ["cmd.exe", "cmd", "powershell.exe", "powershell", "pwsh.exe", "pwsh", "wscript.exe", "cscript.exe", "mshta.exe"];
        if (interpreters.Contains(file, StringComparer.OrdinalIgnoreCase)) return (UninstallTargetState.Unknown, null);
        if (!System.IO.Path.IsPathFullyQualified(exe)) return (UninstallTargetState.Unknown, null);
        return fileExists(exe) ? (UninstallTargetState.Exists, exe) : (UninstallTargetState.Missing, exe);
    }

    /// <summary>제품 코드: 키 이름이 <c>{GUID}</c>이면 그것, 아니면 msiexec 명령의 <c>/X{GUID}</c> · <c>/I{GUID}</c>. 없으면 null.</summary>
    public static string? ProductCodeOf(string? keyName, string? uninstallString)
    {
        if (keyName is not null && TryGuid(keyName, out var g)) return g;
        if (uninstallString is null) return null;
        var m = ProductCodePattern().Match(uninstallString);
        return m.Success && TryGuid(m.Groups[1].Value, out var g2) ? g2 : null;
    }

    private static bool TryGuid(string s, out string normalized)
    {
        s = s.Trim();
        normalized = "";
        if (s.Length != 38 || s[0] != '{' || s[^1] != '}' || !Guid.TryParseExact(s, "B", out var g)) return false;
        normalized = g.ToString("B").ToUpperInvariant();
        return true;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\})")]
    private static partial System.Text.RegularExpressions.Regex ProductCodePattern();

    internal static List<PackageRecord> ReadPackages(List<string> errors)
    {
        var list = new List<PackageRecord>();
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var p in pm.FindPackagesForUser(""))
            {
                try
                {
                    var v = p.Id.Version;
                    string? location = null;
                    try { location = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? p.InstalledPath : null; }
                    catch (Exception) { /* 설치 위치를 못 읽는 패키지가 있다 */ }
                    list.Add(new PackageRecord
                    {
                        FullName = p.Id.FullName,
                        FamilyName = p.Id.FamilyName,
                        DisplayName = SafeDisplayName(p),
                        Publisher = SafePublisher(p),
                        Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                        InstallLocation = location,
                        IsFramework = p.IsFramework,
                        IsResourcePackage = p.IsResourcePackage,
                        IsSystemSigned = SafeIsSystemSigned(p),
                        InUninstallBlocklist = IsInUninstallBlocklist(p.Id.FamilyName),
                    });
                }
                catch (Exception e)
                {
                    errors.Add($"msix: {e.GetType().Name}");
                }
            }
        }
        catch (Exception e)
        {
            errors.Add($"msix 목록을 읽을 수 없음: {e.Message}");
        }
        return list;
    }

    private static string SafeDisplayName(Windows.ApplicationModel.Package p)
    {
        try { if (!string.IsNullOrWhiteSpace(p.DisplayName)) return p.DisplayName; }
        catch (Exception) { }
        return p.Id.Name;
    }

    private static string? SafePublisher(Windows.ApplicationModel.Package p)
    {
        try { return string.IsNullOrWhiteSpace(p.PublisherDisplayName) ? null : p.PublisherDisplayName; }
        catch (Exception) { return null; }
    }

    private static bool SafeIsSystemSigned(Windows.ApplicationModel.Package p)
    {
        try { return p.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System; }
        catch (Exception) { return true; } // 확인할 수 없으면 제거하지 않는 쪽으로
    }

    /// <summary>
    /// Windows의 MSIX 제거 차단 목록에 있는지(읽기 전용 질의, <c>appxalluserstore.dll</c>). 확인할 수 없으면 true(제거하지 않는 쪽).
    /// </summary>
    public static bool IsInUninstallBlocklist(string packageFamilyName)
    {
        try
        {
            int hr = IsPackageFamilyInUninstallBlocklist(packageFamilyName, out int present);
            return hr < 0 || present != 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    [System.Runtime.InteropServices.LibraryImport("appxalluserstore.dll", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
    private static partial int IsPackageFamilyInUninstallBlocklist(string packageFamilyName, out int isPresent);
}
