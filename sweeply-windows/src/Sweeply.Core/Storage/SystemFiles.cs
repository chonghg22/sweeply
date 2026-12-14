using Microsoft.Win32;
using Sweeply.Core.PcCare;

namespace Sweeply.Core.Storage;

/// <summary>
/// 페이지 파일 · 최대 절전 파일 · 스왑 파일 · 복원 지점 크기를 관리자 없이 구한다(읽기만).
/// <list type="number">
/// <item>디렉터리 항목 크기: 드라이브 루트 목록에 있는 <c>pagefile.sys</c> 등의 할당 크기(파일을 열지 않는다). 가장 정확하다.</item>
/// <item>없으면 추정: 페이지 파일은 WMI <c>Win32_PageFileUsage.AllocatedBaseSize</c> 또는 레지스트리 <c>PagingFiles</c>의 크기,
///   최대 절전 파일은 레지스트리 <c>HibernateEnabled</c> · <c>HiberFileSizePercent</c> × 메모리 크기.</item>
/// <item>복원 지점(섀도 복사본)은 WMI <c>Win32_ShadowStorage</c>를 읽을 수 있을 때만. 보통 관리자가 필요해 '크기 모름'이 된다.</item>
/// </list>
/// </summary>
public static class SystemFiles
{
    public sealed record Sources
    {
        public Func<long?> PageFileUsageMb { get; init; } = ReadPageFileUsageMb;
        public Func<string?[]?> PagingFilesSetting { get; init; } = ReadPagingFiles;
        public Func<(bool? Enabled, int? Percent)> Hibernate { get; init; } = ReadHibernate;
        public Func<long?> Memory { get; init; } = StorageNative.PhysicalMemory;
        public Func<string, long?> ShadowStorage { get; init; } = ReadShadowStorage;

        public static Sources Real { get; } = new();
        /// <summary>시험: 시스템 설정을 읽지 않는다</summary>
        public static Sources None { get; } = new()
        {
            PageFileUsageMb = () => null, PagingFilesSetting = () => null, Hibernate = () => (null, null), Memory = () => null, ShadowStorage = _ => null,
        };
    }

    public static IReadOnlyList<SystemFileSize> Read(string root, IReadOnlyList<StorageRootFile> rootFiles, Sources? sources = null)
    {
        var s = sources ?? Sources.Real;
        var list = new List<SystemFileSize>();
        bool isSystemDrive = string.Equals(root, Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)), StringComparison.OrdinalIgnoreCase);
        StorageRootFile? Entry(string name) => rootFiles.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

        // 페이지 파일
        if (Entry("pagefile.sys") is { } pf && pf.Bytes + pf.Length > 0)
            list.Add(new("pagefile.sys", "페이지 파일", Math.Max(pf.Bytes, pf.Length), "디렉터리 항목 크기", false));
        else if (isSystemDrive && Try(s.PageFileUsageMb) is { } mb && mb > 0)
            list.Add(new("pagefile.sys", "페이지 파일", mb * (1L << 20), "WMI 페이지 파일 할당 크기", true));
        else if (isSystemDrive && Try(s.PagingFilesSetting) is { } setting && PagingFileSize(setting, root) is { } bytes)
            list.Add(new("pagefile.sys", "페이지 파일", bytes, "레지스트리 PagingFiles 설정", true));

        // 최대 절전 파일
        if (Entry("hiberfil.sys") is { } hf && hf.Bytes + hf.Length > 0)
            list.Add(new("hiberfil.sys", "최대 절전 파일", Math.Max(hf.Bytes, hf.Length), "디렉터리 항목 크기", false));
        else if (isSystemDrive)
        {
            var (enabled, percent) = TryPair(s.Hibernate);
            if (enabled == true && Try(s.Memory) is { } ram && ram > 0)
                list.Add(new("hiberfil.sys", "최대 절전 파일", ram * Math.Clamp(percent is > 0 ? percent.Value : 40, 1, 100) / 100,
                    $"메모리 × {(percent is > 0 ? percent.Value : 40)}%(레지스트리 HiberFileSizePercent)", true));
        }

        // 스왑 파일(스토어 앱용). 디렉터리 항목에만 있다.
        if (Entry("swapfile.sys") is { } sf && sf.Bytes + sf.Length > 0)
            list.Add(new("swapfile.sys", "스왑 파일", Math.Max(sf.Bytes, sf.Length), "디렉터리 항목 크기", false));

        // 복원 지점 · 섀도 복사본(System Volume Information 안 — 일반 권한으로는 보통 못 읽는다)
        long? shadow = null;
        try { shadow = s.ShadowStorage(root); } catch (Exception e) when (e is not OutOfMemoryException) { }
        list.Add(shadow is { } sb
            ? new("shadow", "복원 지점 · 섀도 복사본", sb, "WMI Win32_ShadowStorage", false)
            : new("shadow", "복원 지점 · 섀도 복사본", null, "관리자 권한이 있어야 읽혀요(크기 모름)", true));
        return list;
    }

    private static T? Try<T>(Func<T> f)
    {
        try { return f(); } catch (Exception e) when (e is not OutOfMemoryException) { return default; }
    }

    private static (bool?, int?) TryPair(Func<(bool?, int?)> f)
    {
        try { return f(); } catch (Exception e) when (e is not OutOfMemoryException) { return (null, null); }
    }

    /// <summary>
    /// <c>PagingFiles</c> 값(예: <c>C:\pagefile.sys 4096 8192</c>, <c>?:\pagefile.sys</c>)에서 이 드라이브의 처음 크기(MB).
    /// '시스템이 관리'(0 0 또는 크기 없음)면 null.
    /// </summary>
    internal static long? PagingFileSize(IEnumerable<string?> setting, string root)
    {
        foreach (var line in setting)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            bool here = parts[0].StartsWith(root[..2], StringComparison.OrdinalIgnoreCase) || parts[0].StartsWith("?:", StringComparison.Ordinal);
            if (here && long.TryParse(parts[1], out var initial) && initial > 0) return initial * (1L << 20);
        }
        return null;
    }

    private const string MemoryManagement = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
    private const string Power = @"SYSTEM\CurrentControlSet\Control\Power";

    private static string?[]? ReadPagingFiles()
    {
        using var k = Registry.LocalMachine.OpenSubKey(MemoryManagement);
        return k?.GetValue("PagingFiles") as string[];
    }

    private static (bool? Enabled, int? Percent) ReadHibernate()
    {
        using var k = Registry.LocalMachine.OpenSubKey(Power);
        if (k is null) return (null, null);
        bool? enabled = k.GetValue("HibernateEnabled") is int e ? e != 0 : null;
        int? percent = k.GetValue("HiberFileSizePercent") is int p ? p : null;
        return (enabled, percent);
    }

    private static long? ReadPageFileUsageMb()
    {
        var rows = Wmi.Query(@"root\cimv2", "SELECT AllocatedBaseSize, Name FROM Win32_PageFileUsage", "AllocatedBaseSize", "Name");
        long sum = 0;
        foreach (var r in rows)
            if (r.Long("AllocatedBaseSize") is { } mb) sum += mb;
        return sum > 0 ? sum : null;
    }

    private static long? ReadShadowStorage(string root)
    {
        string? guid = Native.Win32.VolumeGuidPath(root);
        var rows = Wmi.Query(@"root\cimv2", "SELECT UsedSpace, Volume FROM Win32_ShadowStorage", "UsedSpace", "Volume");
        long? sum = null;
        int open = guid?.IndexOf('{') ?? -1, close = guid?.IndexOf('}') ?? -1;
        string id = guid is not null && open >= 0 && close > open ? guid[open..(close + 1)] : "\0";
        foreach (var r in rows)
        {
            string vol = r.Str("Volume") ?? "";
            if (rows.Count == 1 || vol.Contains(id, StringComparison.OrdinalIgnoreCase))
                sum = (sum ?? 0) + (r.Long("UsedSpace") ?? 0);
        }
        return sum;
    }
}
