using Microsoft.Win32;
using Sweeply.Core.Native;

namespace Sweeply.Core.PcCare;

/// <summary>물리 디스크 하나의 건강 상태(읽기 전용)</summary>
public sealed record DiskHealth
{
    public required string DeviceId { get; init; }
    public required string Name { get; init; }
    /// <summary>SSD · HDD · 알 수 없음</summary>
    public required string MediaType { get; init; }
    /// <summary>NVMe · SATA · USB …</summary>
    public required string BusType { get; init; }
    public long? SizeBytes { get; init; }
    /// <summary>정상 · 경고 · 비정상 · 알 수 없음(MSFT_PhysicalDisk.HealthStatus)</summary>
    public required string Health { get; init; }
    public IReadOnlyList<string> OperationalStatus { get; init; } = [];
    /// <summary>전원 켜진 시간(시간). 못 읽으면 null(관리자 권한 필요 등)</summary>
    public long? PowerOnHours { get; init; }
    /// <summary>SSD 마모(%) — 드라이브가 알려 줄 때만</summary>
    public long? WearPercent { get; init; }
    public long? ReadErrorsTotal { get; init; }
    public long? WriteErrorsTotal { get; init; }
    /// <summary>신뢰성 카운터를 못 읽은 이유</summary>
    public string? CountersNote { get; init; }
}

public sealed record DiskHealthReport
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required IReadOnlyList<DiskHealth> Disks { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// 디스크 건강: <c>root\Microsoft\Windows\Storage</c>의 <c>MSFT_PhysicalDisk</c>(건강 · 종류)와 <c>MSFT_StorageReliabilityCounter</c>
/// (전원 켜진 시간 · 마모 · 오류). 신뢰성 카운터는 보통 관리자 권한이 필요하다 — 못 읽으면 '알 수 없음'.
/// 온도는 읽지 않는다(범위 밖).
/// </summary>
public static class DiskHealthReader
{
    private const string Ns = @"root\Microsoft\Windows\Storage";

    public static DiskHealthReport Read()
    {
        List<Wmi.Row> disks;
        try
        {
            disks = Wmi.Query(Ns, "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, OperationalStatus, Size FROM MSFT_PhysicalDisk",
                "DeviceId", "FriendlyName", "MediaType", "BusType", "HealthStatus", "OperationalStatus", "Size");
        }
        catch (ComCallException e)
        {
            return new DiskHealthReport { ScannedAt = DateTimeOffset.Now, Disks = [], Error = $"디스크 정보를 읽을 수 없음: {e.Message}" };
        }

        Dictionary<string, Wmi.Row>? counters = null;
        string? counterNote = null;
        try
        {
            counters = Wmi.Query(Ns, "SELECT DeviceId, PowerOnHours, Wear, ReadErrorsTotal, WriteErrorsTotal FROM MSFT_StorageReliabilityCounter",
                    "DeviceId", "PowerOnHours", "Wear", "ReadErrorsTotal", "WriteErrorsTotal")
                .Where(r => r.Str("DeviceId") is not null).GroupBy(r => r.Str("DeviceId")!).ToDictionary(g => g.Key, g => g.First());
        }
        catch (ComCallException e)
        {
            counterNote = e.IsAccessDenied || e.HResult2 == unchecked((int)0x80041003) // WBEM_E_ACCESS_DENIED
                ? "알 수 없음 — 전원 켜진 시간 · 마모는 관리자 권한이 있어야 읽을 수 있습니다."
                : $"알 수 없음 — {e.Message}";
        }

        var list = disks.Select(d =>
        {
            string id = d.Str("DeviceId") ?? "?";
            Wmi.Row? c = null;
            counters?.TryGetValue(id, out c);
            return new DiskHealth
            {
                DeviceId = id,
                Name = d.Str("FriendlyName") ?? "디스크 " + id,
                MediaType = d.Long("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "알 수 없음" },
                BusType = BusName(d.Long("BusType")),
                SizeBytes = d.Long("Size"),
                Health = d.Long("HealthStatus") switch { 0 => "정상", 1 => "경고", 2 => "비정상", _ => "알 수 없음" },
                OperationalStatus = d.Longs("OperationalStatus").Select(OpName).ToList(),
                PowerOnHours = c?.Long("PowerOnHours"),
                WearPercent = c?.Long("Wear"),
                ReadErrorsTotal = c?.Long("ReadErrorsTotal"),
                WriteErrorsTotal = c?.Long("WriteErrorsTotal"),
                CountersNote = c is not null ? (c.Long("PowerOnHours") is null ? "드라이브가 전원 켜진 시간을 알려 주지 않음" : null)
                    : counterNote ?? "알 수 없음 — 이 디스크의 신뢰성 카운터가 없음",
            };
        }).ToList();
        return new DiskHealthReport { ScannedAt = DateTimeOffset.Now, Disks = list };
    }

    private static string BusName(long? b) => b switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "IEEE 1394", 5 => "SSA", 6 => "Fibre Channel", 7 => "USB", 8 => "RAID", 9 => "iSCSI",
        10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 15 => "File Backed Virtual", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => "알 수 없음",
    };

    private static string OpName(long s) => s switch
    {
        2 => "정상(OK)", 3 => "성능 저하", 5 => "예측된 오류", 6 => "오류", 10 => "멈춤", 11 => "복구 중", 13 => "통신 끊김",
        0xD00C => "오프라인", 0xD00D => "실패 임박(SMART)", 0xD012 => "중복 경로 없음", _ => $"상태 {s}",
    };
}

/// <summary>시스템 정보(읽기 전용)</summary>
public sealed record SystemInfo
{
    public required string OsName { get; init; }
    public string? OsVersion { get; init; }
    public string? OsBuild { get; init; }
    public string? OsEdition { get; init; }
    public DateTimeOffset? InstalledAt { get; init; }
    public required string Architecture { get; init; }
    public string? ComputerName { get; init; }
    public string? Cpu { get; init; }
    public int LogicalProcessors { get; init; }
    public long? CpuMhz { get; init; }
    public long? RamBytes { get; init; }
    public long? RamAvailableBytes { get; init; }
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];
    public string? SystemManufacturer { get; init; }
    public string? SystemModel { get; init; }
    public string? BoardManufacturer { get; init; }
    public string? BoardProduct { get; init; }
    public string? BiosVendor { get; init; }
    public string? BiosVersion { get; init; }
    public string? BiosDate { get; init; }
}

public sealed record GpuInfo(string Name, string? DriverVersion, string? DriverDate, long? MemoryBytes);

/// <summary>
/// 시스템 정보: 레지스트리(<c>CurrentVersion</c> · <c>HARDWARE\DESCRIPTION</c> · 디스플레이 장치 클래스 키)와 <c>GlobalMemoryStatusEx</c>.
/// 모두 일반 사용자가 읽을 수 있는 곳만 읽는다.
/// </summary>
public static class SystemInfoReader
{
    private const string DisplayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static SystemInfo Read()
    {
        var cv = Values(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string? build = Str(cv, "CurrentBuild") ?? Str(cv, "CurrentBuildNumber");
        long? ubr = Dword(cv, "UBR");
        string product = Str(cv, "ProductName") ?? "Windows";
        // Windows 11도 ProductName이 "Windows 10 …"으로 남아 있다 — 빌드 22000 이상이면 11로 고친다
        if (int.TryParse(build, out int b) && b >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            product = "Windows 11" + product["Windows 10".Length..];
        var cpu = Values(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var bios = Values(RegistryHive.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS");
        var (total, avail) = Memory();
        long? installed = Dword(cv, "InstallDate");
        return new SystemInfo
        {
            OsName = product,
            OsVersion = Str(cv, "DisplayVersion") ?? Str(cv, "ReleaseId"),
            OsBuild = build is null ? null : ubr is null ? build : $"{build}.{ubr}",
            OsEdition = Str(cv, "EditionID"),
            InstalledAt = installed is > 0 ? DateTimeOffset.FromUnixTimeSeconds(installed.Value).ToLocalTime() : null,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            ComputerName = Environment.MachineName,
            Cpu = Str(cpu, "ProcessorNameString")?.Trim(),
            CpuMhz = Dword(cpu, "~MHz"),
            LogicalProcessors = Environment.ProcessorCount,
            RamBytes = total,
            RamAvailableBytes = avail,
            Gpus = Gpus(),
            SystemManufacturer = Str(bios, "SystemManufacturer"),
            SystemModel = Str(bios, "SystemProductName"),
            BoardManufacturer = Str(bios, "BaseBoardManufacturer"),
            BoardProduct = Str(bios, "BaseBoardProduct"),
            BiosVendor = Str(bios, "BIOSVendor"),
            BiosVersion = Str(bios, "BIOSVersion"),
            BiosDate = Str(bios, "BIOSReleaseDate"),
        };
    }

    private static List<GpuInfo> Gpus()
    {
        var list = new List<GpuInfo>();
        using var cls = RegistryNative.OpenNoFollow(RegistryHive.LocalMachine, DisplayClass, out _);
        if (cls is null || RegistryNative.SubKeyNames(cls) is not { } names) return list;
        foreach (var n in names.Where(n => n.Length == 4 && n.All(char.IsDigit)))
        {
            var v = Values(RegistryHive.LocalMachine, DisplayClass + "\\" + n);
            if (Str(v, "DriverDesc") is not { } name) continue;
            long? mem = v.TryGetValue("HardwareInformation.qwMemorySize", out var q) && q.Data.Length >= 8 ? BitConverter.ToInt64(q.Data, 0)
                : Dword(v, "HardwareInformation.MemorySize");
            list.Add(new GpuInfo(name, Str(v, "DriverVersion"), Str(v, "DriverDate"), mem is > 0 ? mem : null));
        }
        return list.DistinctBy(g => g.Name + g.DriverVersion).ToList();
    }

    private static Dictionary<string, RegistryNative.RawValue> Values(RegistryHive hive, string key)
    {
        using var h = RegistryNative.OpenNoFollow(hive, key, out _);
        var vals = h is null ? null : RegistryNative.Values(h);
        return vals?.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)
            ?? new(StringComparer.OrdinalIgnoreCase);
    }

    private static string? Str(Dictionary<string, RegistryNative.RawValue> v, string name) =>
        v.TryGetValue(name, out var r) && r.Type is 1 or 2 ? StartupScanner.DecodeString(r.Data) is { Length: > 0 } s ? s : null
        : v.TryGetValue(name, out r) && r.Type == 7 ? StartupScanner.DecodeString(r.Data) : null;

    private static long? Dword(Dictionary<string, RegistryNative.RawValue> v, string name) =>
        v.TryGetValue(name, out var r) && r.Type == 4 && r.Data.Length >= 4 ? BitConverter.ToUInt32(r.Data, 0)
        : v.TryGetValue(name, out r) && r.Type == 11 && r.Data.Length >= 8 ? BitConverter.ToInt64(r.Data, 0) : null;

    private static (long?, long?) Memory()
    {
        var m = new Win32Mem.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32Mem.MEMORYSTATUSEX>() };
        return Win32Mem.GlobalMemoryStatusEx(ref m) ? ((long)m.ullTotalPhys, (long)m.ullAvailPhys) : (null, null);
    }
}

internal static partial class Win32Mem
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}
