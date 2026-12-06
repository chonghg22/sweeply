using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Sweeply.Core.Native;

/// <summary>
/// 레지스트리 읽기(읽기 전용). 키를 <b>링크를 따라가지 않고</b>(<c>REG_OPTION_OPEN_LINK</c>) 열어, 레지스트리 심볼릭 링크를
/// 알아본다(같은 사용자는 관리자 없이 HKCU 안에 링크 키를 만들 수 있다). 여는 권한은 <c>KEY_READ</c>로 고정 —
/// 지우기 권한으로 여는 곳은 <c>Cleaner.Registry.cs</c> 하나다.
/// </summary>
internal static unsafe partial class RegistryNative
{
    public const uint REG_OPTION_OPEN_LINK = 0x8;
    public const uint KEY_READ = 0x20019;
    public const uint KEY_WOW64_64KEY = 0x0100;
    public const int REG_LINK = 6;
    public const int ERROR_SUCCESS = 0;
    public const int ERROR_FILE_NOT_FOUND = 2;
    public const int ERROR_MORE_DATA = 234;
    public const int ERROR_NO_MORE_ITEMS = 259;

    public static nint HiveHandle(RegistryHive hive) => hive switch
    {
        RegistryHive.CurrentUser => unchecked((nint)(int)0x80000001),
        RegistryHive.LocalMachine => unchecked((nint)(int)0x80000002),
        RegistryHive.Users => unchecked((nint)(int)0x80000003),
        _ => throw new ArgumentOutOfRangeException(nameof(hive)),
    };

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegOpenKeyEx(nint hKey, string? lpSubKey, uint ulOptions, uint samDesired, out SafeRegistryHandle phkResult);

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegOpenKeyExRel(SafeRegistryHandle hKey, string? lpSubKey, uint ulOptions, uint samDesired, out SafeRegistryHandle phkResult);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryValueExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegQueryValueEx(SafeRegistryHandle hKey, string? lpValueName, nint lpReserved, out int lpType, byte* lpData, ref int lpcbData);

    [LibraryImport("advapi32.dll", EntryPoint = "RegQueryInfoKeyW")]
    private static partial int RegQueryInfoKey(SafeRegistryHandle hKey, char* lpClass, nint lpcchClass, nint lpReserved,
        out int lpcSubKeys, out int lpcbMaxSubKeyLen, nint lpcbMaxClassLen, out int lpcValues, out int lpcbMaxValueNameLen,
        out int lpcbMaxValueLen, nint lpcbSecurityDescriptor, nint lpftLastWriteTime);

    [LibraryImport("advapi32.dll", EntryPoint = "RegEnumKeyExW")]
    private static partial int RegEnumKeyEx(SafeRegistryHandle hKey, int dwIndex, char* lpName, ref int lpcchName, nint lpReserved,
        nint lpClass, nint lpcchClass, nint lpftLastWriteTime);

    [LibraryImport("advapi32.dll", EntryPoint = "RegEnumValueW")]
    private static partial int RegEnumValue(SafeRegistryHandle hKey, int dwIndex, char* lpValueName, ref int lpcchValueName,
        nint lpReserved, out int lpType, byte* lpData, ref int lpcbData);

    /// <summary>링크를 따라가지 않고 읽기 권한으로 연다. 없으면 null과 오류 코드.</summary>
    public static SafeRegistryHandle? OpenNoFollow(RegistryHive hive, string subKey, out int error)
    {
        error = RegOpenKeyEx(HiveHandle(hive), subKey, REG_OPTION_OPEN_LINK, KEY_READ | KEY_WOW64_64KEY, out var h);
        if (error == ERROR_SUCCESS) return h;
        h.Dispose();
        return null;
    }

    /// <summary>열린 키 안의 하위 키를 링크를 따라가지 않고 읽기 권한으로 연다.</summary>
    public static SafeRegistryHandle? OpenChildNoFollow(SafeRegistryHandle parent, string name, out int error)
    {
        error = RegOpenKeyExRel(parent, name, REG_OPTION_OPEN_LINK, KEY_READ | KEY_WOW64_64KEY, out var h);
        if (error == ERROR_SUCCESS) return h;
        h.Dispose();
        return null;
    }

    /// <summary>그 키가 레지스트리 심볼릭 링크인지(<c>SymbolicLinkValue</c> 값이 <c>REG_LINK</c>).</summary>
    public static bool IsLink(SafeRegistryHandle h)
    {
        int size = 0;
        int rc = RegQueryValueEx(h, "SymbolicLinkValue", 0, out int type, null, ref size);
        return (rc == ERROR_SUCCESS || rc == ERROR_MORE_DATA) && type == REG_LINK;
    }

    /// <summary>
    /// 뿌리 아래부터 그 키까지 경로의 각 키가 링크가 아닌지(조상을 거쳐 다른 곳으로 가지 않는지). 문제없으면 null, 아니면 이유.
    /// <paramref name="mustExist"/>가 false이면 끝 키가 없어도 통과.
    /// </summary>
    public static string? CheckPath(RegistryHive hive, string subKey, bool mustExist = true)
    {
        var parts = subKey.Split('\\');
        for (int i = 1; i <= parts.Length; i++)
        {
            string prefix = string.Join('\\', parts, 0, i);
            using var h = OpenNoFollow(hive, prefix, out int err);
            if (h is null)
            {
                if (err == ERROR_FILE_NOT_FOUND) return mustExist || i < parts.Length ? "키가 없음" : null;
                return err == 5 ? "권한 없음" : $"키를 열 수 없음(오류 {err})";
            }
            if (IsLink(h)) return "레지스트리 링크라 따라가지 않음";
        }
        return null;
    }

    public static bool Exists(RegistryHive hive, string subKey)
    {
        using var h = OpenNoFollow(hive, subKey, out _);
        return h is not null;
    }

    public static (int SubKeys, int Values) Counts(SafeRegistryHandle h)
    {
        return RegQueryInfoKey(h, null, 0, 0, out int sub, out _, 0, out int values, out _, out _, 0, 0) == ERROR_SUCCESS
            ? (sub, values) : (0, 0);
    }

    public static List<string>? SubKeyNames(SafeRegistryHandle h)
    {
        var list = new List<string>();
        if (RegQueryInfoKey(h, null, 0, 0, out _, out int maxLen, 0, out _, out _, out _, 0, 0) != ERROR_SUCCESS) return null;
        var buf = new char[Math.Max(maxLen, 255) + 2];
        fixed (char* p = buf)
        {
            for (int i = 0; ; i++)
            {
                int len = buf.Length;
                int rc = RegEnumKeyEx(h, i, p, ref len, 0, 0, 0, 0);
                if (rc == ERROR_NO_MORE_ITEMS) break;
                if (rc != ERROR_SUCCESS || i > 100_000) return null;
                list.Add(new string(p, 0, len));
            }
        }
        return list;
    }

    public sealed record RawValue(string Name, int Type, byte[] Data);

    public static List<RawValue>? Values(SafeRegistryHandle h)
    {
        if (RegQueryInfoKey(h, null, 0, 0, out _, out _, 0, out int count, out int maxName, out int maxData, 0, 0) != ERROR_SUCCESS)
            return null;
        var list = new List<RawValue>(count);
        var name = new char[maxName + 2];
        var data = new byte[Math.Max(maxData, 1)];
        fixed (char* pn = name)
        fixed (byte* pd = data)
        {
            for (int i = 0; ; i++)
            {
                int nameLen = name.Length, dataLen = data.Length;
                int rc = RegEnumValue(h, i, pn, ref nameLen, 0, out int type, pd, ref dataLen);
                if (rc == ERROR_NO_MORE_ITEMS) break;
                if (rc != ERROR_SUCCESS) return null; // 그 사이에 바뀌었으면 백업을 믿을 수 없다
                list.Add(new RawValue(new string(pn, 0, nameLen), type, data.AsSpan(0, dataLen).ToArray()));
            }
        }
        return list;
    }

    /// <summary>문자열 값 하나(<c>REG_SZ</c> · <c>REG_EXPAND_SZ</c>, 펼치지 않음). 없으면 null.</summary>
    public static string? StringValue(SafeRegistryHandle h, string? name)
    {
        int size = 0;
        int rc = RegQueryValueEx(h, name, 0, out int type, null, ref size);
        if (rc != ERROR_SUCCESS || (type != 1 && type != 2) || size <= 0 || size > 64 * 1024) return null;
        var buf = new byte[size];
        fixed (byte* p = buf)
        {
            if (RegQueryValueEx(h, name, 0, out type, p, ref size) != ERROR_SUCCESS) return null;
        }
        var s = System.Text.Encoding.Unicode.GetString(buf, 0, size & ~1);
        int nul = s.IndexOf('\0');
        return nul >= 0 ? s[..nul] : s;
    }

    /// <summary>키 트리(백업용). 링크가 하나라도 있으면 실패.</summary>
    public sealed record KeyTree(string Path, List<RawValue> Values, List<KeyTree> Children);

    public static KeyTree? ReadTree(SafeRegistryHandle h, string path, out string? failure, int depth = 0)
    {
        failure = null;
        if (depth > 64) { failure = "키가 너무 깊음"; return null; }
        if (IsLink(h)) { failure = "레지스트리 링크가 들어 있음"; return null; }
        var values = Values(h);
        if (values is null) { failure = "값을 읽을 수 없음"; return null; }
        var children = new List<KeyTree>();
        if (SubKeyNames(h) is not { } names) { failure = "하위 키를 모두 읽을 수 없음"; return null; }
        foreach (var name in names)
        {
            using var c = OpenChildNoFollow(h, name, out int err);
            if (c is null) { failure = err == 5 ? $"하위 키 '{name}'을(를) 읽을 권한이 없음" : $"하위 키 '{name}'을(를) 열 수 없음"; return null; }
            var t = ReadTree(c, path + "\\" + name, out failure, depth + 1);
            if (t is null) return null;
            children.Add(t);
        }
        return new KeyTree(path, values, children);
    }

    public static int CountEntries(KeyTree t) => t.Values.Count + t.Children.Sum(c => 1 + CountEntries(c));
}
