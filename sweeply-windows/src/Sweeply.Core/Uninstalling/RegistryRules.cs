namespace Sweeply.Core;

/// <summary>
/// 지워도 되는 레지스트리 키의 <b>허용 목록</b>(Software 뿌리 기준 상대 경로). 여기에 맞지 않는 키는 남은 흔적으로 보여 주지도,
/// 지우지도 않는다. 판정은 문자열로만 하고, 실제로 지울 때 <see cref="Cleaner"/>가 한 번 더 부른다.
/// <list type="bullet">
/// <item><c>&lt;게시자 또는 앱&gt;</c>, <c>&lt;게시자&gt;\&lt;앱&gt;</c> — 두 단계까지만. 첫 성분이 시스템 · 공용 키(<see cref="DeniedTopLevel"/>)이면 안 됨.</item>
/// <item><c>Microsoft\Windows\CurrentVersion\Uninstall\&lt;키&gt;</c> — 그 앱의 Uninstall 키 하나.</item>
/// <item>(모든 사용자) <c>WOW6432Node\&lt;게시자 또는 앱&gt;[\&lt;앱&gt;]</c>, <c>WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\&lt;키&gt;</c>.</item>
/// <item>(사용자) <c>Classes\&lt;ProgID 또는 프로토콜&gt;</c> 한 단계 — 확장자(<c>.xxx</c>)와 COM · 셸 공용 키(<see cref="DeniedClasses"/>)는 안 됨.</item>
/// </list>
/// 뿌리 자체, <c>Microsoft</c> · <c>Windows</c> · <c>Classes</c> · <c>Policies</c> 전체, <c>SYSTEM</c> 등 그 밖의 모든 곳은 거부한다.
/// </summary>
public static class RegistryRules
{
    /// <summary>Software 바로 아래에서 통째로든 그 아래든 지우지 않는 키(Compact가 아니라 원래 이름, 대소문자 무시).</summary>
    public static readonly IReadOnlySet<string> DeniedTopLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Windows NT", "Classes", "Policies", "WOW6432Node", "Wow6432Node", "Clients",
        "RegisteredApplications", "AppDataLow", "Intel", "Khronos", "ODBC", "Sweeply", "SweeplyTests", "Partner", "OEM",
        "DefaultUserEnvironment", "Description", "Setup", "Licenses", "MozillaPlugins", "NVIDIA Corporation", "Realtek",
        "Wow6432", "Program Groups", "Secure", "Volatile Environment",
    };

    /// <summary><c>Classes</c> 바로 아래에서 지우지 않는 키(COM · 셸 · 공용 프로토콜).</summary>
    public static readonly IReadOnlySet<string> DeniedClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "*", "AllFilesystemObjects", "AppID", "Applications", "AudioCD", "CLSID", "DesktopBackground", "Directory", "Drive",
        "Folder", "Interface", "Local Settings", "MIME", "Protocols", "SystemFileAssociations", "TypeLib", "Unknown",
        "WOW6432Node", "Wow6432Node", "batfile", "cmdfile", "comfile", "exefile", "lnkfile", "piffile", "regfile", "scrfile",
        "txtfile", "htmlfile", "http", "https", "ftp", "file", "mailto", "ms-settings", "microsoft-edge", "InternetShortcut",
        "Network", "Printers", "PackagedCom", "ActivatableClasses", "Extensions", "AppX", "AppXManifest", "Launcher.SystemSettings",
    };

    /// <summary>
    /// 그 위치가 허용 목록에 맞으면 null, 아니면 거부 이유.
    /// </summary>
    public static string? Check(RegistryLocation location)
    {
        var parts = location.Relative.Split('\\');
        if (parts.Any(p => p.Length == 0 || p.Trim() != p || p is "." or "..")) return "키 이름이 올바르지 않음";
        if (parts.Length == 0) return "Software 뿌리 자체";

        // Uninstall 키 하나
        if (IsUninstallKey(parts, 0)) return null;
        if (location.Scope == RegistryScope.Machine && parts[0].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))
        {
            if (IsUninstallKey(parts, 1)) return null;
            return VendorKey(parts.AsSpan(1)) ? null : "허용 목록 밖(WOW6432Node)";
        }
        if (parts[0].Equals("Classes", StringComparison.OrdinalIgnoreCase))
        {
            if (location.Scope != RegistryScope.User) return "모든 사용자 Classes는 다루지 않음";
            if (parts.Length != 2) return "Classes 안은 한 단계만";
            string progId = parts[1];
            if (progId.StartsWith('.')) return "파일 확장자 연결은 다루지 않음";
            if (DeniedClasses.Contains(progId)) return "공용 Classes 키";
            if (progId.Contains('{') || progId.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase)
                || progId.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)) return "시스템 Classes 키";
            return null;
        }
        return VendorKey(parts) ? null : "허용 목록 밖";
    }

    public static bool IsAllowed(RegistryLocation location) => Check(location) is null;

    /// <summary><c>&lt;게시자 또는 앱&gt;[\&lt;앱&gt;]</c>: 두 단계까지, 첫 성분이 공용 키가 아님.</summary>
    private static bool VendorKey(ReadOnlySpan<string> parts)
    {
        if (parts.Length is < 1 or > 2) return false;
        if (DeniedTopLevel.Contains(parts[0])) return false;
        if (!AppNames.IsUsable(parts[0], 2)) return false;
        return true;
    }

    private static bool IsUninstallKey(string[] parts, int start)
    {
        // Microsoft\Windows\CurrentVersion\Uninstall\<키>
        if (parts.Length - start != 5) return false;
        return parts[start].Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
               && parts[start + 1].Equals("Windows", StringComparison.OrdinalIgnoreCase)
               && parts[start + 2].Equals("CurrentVersion", StringComparison.OrdinalIgnoreCase)
               && parts[start + 3].Equals("Uninstall", StringComparison.OrdinalIgnoreCase)
               && parts[start + 4].Length > 0;
    }
}
