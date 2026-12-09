using System.Text;
using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>
/// 바로가기(.lnk)가 가리키는 로컬 경로를 파일 형식([MS-SHLLINK])에서 직접 읽는다. 셸(COM)을 부르지 않고, 대상을 열거나
/// 따라가지도 않는다. 64KB 넘는 파일 · 클라우드 파일 · 형식이 다르면 null.
/// </summary>
public static partial class ShortcutTarget
{
    public static string? Read(string lnkPath)
    {
        if (!Win32.TryGetEntryInfo(PathSyntax.ToExtended(lnkPath), out var attrs, out var tag, out _)) return null;
        if (Win32.IsCloudOrOffline(attrs, tag) || (attrs & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0) return null;
        try
        {
            using var fs = new FileStream(PathSyntax.ToExtended(lnkPath), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None);
            if (fs.Length is < 0x4C or > 64 * 1024) return null;
            var data = new byte[fs.Length];
            fs.ReadExactly(data);
            return Parse(data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 0x4C || BitConverter.ToUInt32(d[..4]) != 0x4C) return null;
        uint flags = BitConverter.ToUInt32(d.Slice(0x14, 4));
        int pos = 0x4C;
        if ((flags & 0x1) != 0) // HasLinkTargetIDList
        {
            if (pos + 2 > d.Length) return null;
            pos += 2 + BitConverter.ToUInt16(d.Slice(pos, 2));
        }
        if ((flags & 0x2) == 0) return null; // HasLinkInfo 없음
        if (pos + 0x1C > d.Length) return null;
        var info = d[pos..];
        int infoSize = (int)BitConverter.ToUInt32(info[..4]);
        int headerSize = (int)BitConverter.ToUInt32(info.Slice(4, 4));
        uint infoFlags = BitConverter.ToUInt32(info.Slice(8, 4));
        if (infoSize > info.Length || infoSize < 0x1C || (infoFlags & 0x1) == 0) return null;
        info = info[..infoSize];
        int baseOff = (int)BitConverter.ToUInt32(info.Slice(0x10, 4));
        int suffixOff = (int)BitConverter.ToUInt32(info.Slice(0x18, 4));
        string? basePath = null, suffix = null;
        if (headerSize >= 0x24 && info.Length >= 0x24)
        {
            int ubase = (int)BitConverter.ToUInt32(info.Slice(0x1C, 4));
            int usuffix = (int)BitConverter.ToUInt32(info.Slice(0x20, 4));
            basePath = ReadUtf16(info, ubase);
            suffix = ReadUtf16(info, usuffix);
        }
        basePath ??= ReadAnsi(info, baseOff);
        suffix ??= ReadAnsi(info, suffixOff);
        if (string.IsNullOrEmpty(basePath)) return null;
        string full = string.IsNullOrEmpty(suffix) ? basePath : basePath.TrimEnd('\\') + "\\" + suffix;
        return PathSyntax.TryNormalize(full, out var n, out _) ? n : null;
    }

    private static string? ReadAnsi(ReadOnlySpan<byte> s, int off)
    {
        if (off <= 0 || off >= s.Length) return null;
        int end = s[off..].IndexOf((byte)0);
        if (end < 0) return null;
        var bytes = s.Slice(off, end);
        bool ascii = true;
        foreach (var b in bytes) if (b > 0x7F) { ascii = false; break; }
        if (ascii) return Encoding.ASCII.GetString(bytes);
        // 시스템 ANSI 코드 페이지(바로가기를 만든 PC와 같다고 본다 — 틀리면 경로가 맞지 않아 일치로 보지 않을 뿐)
        unsafe
        {
            fixed (byte* p = bytes)
            {
                int n = MultiByteToWideChar(0 /* CP_ACP */, 0, p, bytes.Length, null, 0);
                if (n <= 0 || n > 4096) return null;
                var buf = new char[n];
                fixed (char* q = buf)
                    return MultiByteToWideChar(0, 0, p, bytes.Length, q, n) == n ? new string(buf) : null;
            }
        }
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    private static unsafe partial int MultiByteToWideChar(uint codePage, uint flags, byte* src, int srcLen, char* dst, int dstLen);

    private static string? ReadUtf16(ReadOnlySpan<byte> s, int off)
    {
        if (off <= 0 || off >= s.Length - 1) return null;
        var rest = s[off..];
        for (int i = 0; i + 1 < rest.Length; i += 2)
            if (rest[i] == 0 && rest[i + 1] == 0) return Encoding.Unicode.GetString(rest[..i]);
        return null;
    }
}
