using Microsoft.Win32;
using System.Security.Principal;

namespace Sweeply.Core;

/// <summary>
/// 레지스트리의 "Software" 뿌리 두 개. 실제로는 <c>HKCU\Software</c>와 <c>HKLM\SOFTWARE</c>(64비트 보기, 32비트 앱은
/// <c>SOFTWARE\WOW6432Node</c>로 직접 적는다)이고, 시험은 <c>HKCU\Software\SweeplyTests\…</c> 아래 가짜 뿌리를 쓴다.
/// 앱 목록 · 남은 흔적 찾기 · 레지스트리 허용 목록이 모두 이 뿌리 기준으로 움직인다 — 그래서 시험은 실제 키를 건드리지 않고
/// 같은 길을 탄다.
/// </summary>
public sealed record SoftwareRoots
{
    /// <summary>사용자 뿌리(보통 <c>HKCU</c> + <c>Software</c>)</summary>
    public required RegistryHive UserHive { get; init; }
    public required string UserSoftware { get; init; }
    /// <summary>모든 사용자 뿌리(보통 <c>HKLM</c> + <c>SOFTWARE</c>). 미리보기 · 시험에서는 HKCU 아래 가짜를 쓸 수 있다.</summary>
    public required RegistryHive MachineHive { get; init; }
    public required string MachineSoftware { get; init; }
    /// <summary>실제 뿌리이면 true</summary>
    public bool IsReal { get; init; }

    public static SoftwareRoots Real { get; } = new()
    {
        UserHive = RegistryHive.CurrentUser,
        UserSoftware = "Software",
        MachineHive = RegistryHive.LocalMachine,
        MachineSoftware = "SOFTWARE",
        IsReal = true,
    };

    public const string UninstallRelative = @"Microsoft\Windows\CurrentVersion\Uninstall";

    public RegistryLocation User(string relative) => new(UserHive, Join(UserSoftware, relative), RegistryScope.User, relative);
    public RegistryLocation Machine(string relative) => new(MachineHive, Join(MachineSoftware, relative), RegistryScope.Machine, relative);
    public RegistryLocation Of(RegistryScope scope, string relative) => scope == RegistryScope.User ? User(relative) : Machine(relative);

    // HKCU\Software\Classes aliases the current user's Classes hive. Open that hive directly,
    // keeping the HKCU path for display and .reg restoration.
    internal (RegistryHive Hive, string SubKey)? AccessPath(RegistryLocation location)
    {
        if (!IsReal || location.Scope != RegistryScope.User
            || !location.Relative.Split('\\', 2)[0].Equals("Classes", StringComparison.OrdinalIgnoreCase))
            return (location.Hive, location.SubKey);

        using var user = WindowsIdentity.GetCurrent();
        if (user.User is not { } sid) return null;
        return (RegistryHive.Users, sid.Value + "_Classes" + location.Relative["Classes".Length..]);
    }

    /// <summary>앱 목록을 읽을 Uninstall 키 셋(출처, 위치)</summary>
    public IEnumerable<(AppSource Source, RegistryLocation Key)> UninstallKeys()
    {
        yield return (AppSource.win32Machine64, Machine(UninstallRelative));
        yield return (AppSource.win32Machine32, Machine(@"WOW6432Node\" + UninstallRelative));
        yield return (AppSource.win32User, User(UninstallRelative));
    }

    /// <summary>출처와 키 이름으로 그 앱의 Uninstall 키 위치</summary>
    public RegistryLocation? UninstallKeyOf(AppSource source, string keyName) => source switch
    {
        AppSource.win32Machine64 => Machine(UninstallRelative + "\\" + keyName),
        AppSource.win32Machine32 => Machine(@"WOW6432Node\" + UninstallRelative + "\\" + keyName),
        AppSource.win32User => User(UninstallRelative + "\\" + keyName),
        _ => null,
    };

    /// <summary>위치가 어느 뿌리 아래인지 찾아 상대 경로를 돌려준다(아니면 null).</summary>
    public RegistryLocation? Classify(RegistryHive hive, string subKey)
    {
        string s = subKey.Trim('\\');
        if (hive == UserHive && Relative(s, UserSoftware) is { } u) return new(hive, s, RegistryScope.User, u);
        if (hive == MachineHive && Relative(s, MachineSoftware) is { } m) return new(hive, s, RegistryScope.Machine, m);
        return null;
    }

    private static string? Relative(string subKey, string root)
    {
        if (subKey.Length <= root.Length + 1) return null;
        if (!subKey.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return subKey[(root.Length + 1)..];
    }

    private static string Join(string a, string b) => b.Length == 0 ? a : a + "\\" + b.Trim('\\');
}

public enum RegistryScope { User, Machine }

/// <summary>레지스트리 키 하나의 위치. <see cref="Relative"/>는 Software 뿌리 기준 상대 경로(허용 목록 판정에 쓴다).</summary>
public sealed record RegistryLocation(RegistryHive Hive, string SubKey, RegistryScope Scope, string Relative)
{
    public string HiveName => Hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";
    public string HiveShort => Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
    /// <summary>실제 위치(<c>HKCU\Software\…</c>)</summary>
    public string FullPath => HiveShort + "\\" + SubKey;
    /// <summary>표시용: 뿌리를 실제 이름(<c>HKCU\Software</c> · <c>HKLM\SOFTWARE</c>)으로 바꿔 쓴 꼴. 실제 뿌리면 <see cref="FullPath"/>와 같다.</summary>
    public string Display => (Scope == RegistryScope.User ? @"HKCU\Software\" : @"HKLM\SOFTWARE\") + Relative;
    public override string ToString() => FullPath;
}
