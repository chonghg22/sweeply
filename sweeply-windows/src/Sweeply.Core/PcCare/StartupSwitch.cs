using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Sweeply.Core.Native;

namespace Sweeply.Core.PcCare;

// 시작 프로그램 켬/끔 값을 쓰는 유일한 곳. 쓰는 것은 HKCU의 Explorer\StartupApproved\{Run, StartupFolder} 아래
// REG_BINARY 12바이트(02 · 06 = 켬, 03 · 07 = 끔) 하나뿐이다. Run 키 · 시작 폴더의 항목은 바꾸거나 지우지 않는다.
// 저장소 시험(SafetyRulesTests)이 레지스트리 쓰기 API가 Cleaner와 이 파일에만 있는지, 이 파일에 지우기 API가 없는지 확인한다.
internal static partial class StartupSwitch
{
    private static readonly Regex AllowedKey = new(@"\\Explorer\\StartupApproved\\(Run|StartupFolder)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// 값을 쓴다. 지금 값이 <paramref name="expected"/>(null = 값 없음)와 다르면 쓰지 않는다. 성공이면 null, 아니면 이유.
    /// </summary>
    public static string? Write(RegistryHive hive, string approvedKey, string valueName, byte[]? expected, byte[] value)
    {
        if (hive != RegistryHive.CurrentUser) return "모든 사용자 항목은 관리자 권한이 필요해 바꾸지 않음";
        if (!AllowedKey.IsMatch(approvedKey) || approvedKey.Contains("..", StringComparison.Ordinal)) return "StartupApproved 키가 아님";
        if (value.Length != 12 || value[0] is not (0x02 or 0x03 or 0x06 or 0x07)) return "켬/끔 값의 모양이 아님";
        if (string.IsNullOrEmpty(valueName)) return "값 이름이 없음";
        if (RegistryNative.CheckPath(hive, approvedKey, mustExist: false) is { } bad) return bad;

        int rc = RegCreateKeyEx(RegistryNative.HiveHandle(hive), approvedKey, 0, null, REG_OPTION_NON_VOLATILE,
            KEY_QUERY_VALUE | KEY_SET_VALUE | RegistryNative.KEY_WOW64_64KEY, 0, out var h, out _);
        using (h)
        {
            if (rc != RegistryNative.ERROR_SUCCESS) return rc == 5 ? "권한 없음" : $"키를 열 수 없음(오류 {rc})";
            // 만들거나 연 뒤에도 경로에 링크가 없어야 한다
            if (RegistryNative.CheckPath(hive, approvedKey) is { } bad2) return bad2;
            if (!SameAsExpected(h, valueName, expected)) return "그 사이 켬/끔 상태가 바뀌어 건드리지 않음";
            unsafe
            {
                fixed (byte* p = value)
                {
                    rc = RegSetValueEx(h, valueName, 0, REG_BINARY, p, value.Length);
                }
            }
            return rc == RegistryNative.ERROR_SUCCESS ? null : rc == 5 ? "권한 없음" : $"값을 쓸 수 없음(오류 {rc})";
        }
    }

    private static unsafe bool SameAsExpected(SafeRegistryHandle h, string name, byte[]? expected)
    {
        int size = 0;
        int rc = RegQueryValueEx(h, name, 0, out int type, null, ref size);
        if (rc == RegistryNative.ERROR_FILE_NOT_FOUND) return expected is null;
        if ((rc != RegistryNative.ERROR_SUCCESS && rc != RegistryNative.ERROR_MORE_DATA) || expected is null || type != REG_BINARY) return false;
        var buf = new byte[size];
        fixed (byte* p = buf)
        {
            if (RegQueryValueEx(h, name, 0, out type, p, ref size) != RegistryNative.ERROR_SUCCESS) return false;
        }
        return buf.AsSpan(0, size).SequenceEqual(expected);
    }

    private const uint REG_OPTION_NON_VOLATILE = 0;
    private const uint KEY_QUERY_VALUE = 0x0001;
    private const uint KEY_SET_VALUE = 0x0002;
    private const int REG_BINARY = 3;

    [LibraryImport("advapi32.dll", EntryPoint = "RegCreateKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegCreateKeyEx(nint hKey, string lpSubKey, uint reserved, string? lpClass, uint dwOptions, uint samDesired,
        nint lpSecurityAttributes, out SafeRegistryHandle phkResult, out uint lpdwDisposition);

    [LibraryImport("advapi32.dll", EntryPoint = "RegSetValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int RegSetValueEx(SafeRegistryHandle hKey, string lpValueName, uint reserved, int dwType, byte* lpData, int cbData);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int RegQueryValueEx(SafeRegistryHandle hKey, string? lpValueName, nint lpReserved, out int lpType, byte* lpData, ref int lpcbData);
}
