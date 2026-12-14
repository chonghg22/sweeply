using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Sweeply.Core.PcCare;

/// <summary>이벤트 하나(필요한 것만)</summary>
public sealed record LogEvent(DateTimeOffset Time, string Provider, int Id, IReadOnlyDictionary<string, string> Data, IReadOnlyList<string> UnnamedData);

/// <summary>
/// 이벤트 로그 읽기(wevtapi, 읽기 전용 질의). 로그를 지우거나 쓰는 API는 선언하지 않는다.
/// </summary>
public static partial class EventLogReader
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>XPath 질의(최신 것부터, 최대 <paramref name="max"/>개). 못 읽으면 예외(<see cref="UnauthorizedAccessException"/> · <see cref="IOException"/>).</summary>
    public static List<LogEvent> Query(string channel, string xpath, int max = 500)
    {
        var list = new List<LogEvent>();
        nint q = EvtQuery(0, channel, xpath, EvtQueryChannelPath | EvtQueryReverseDirection);
        if (q == 0)
        {
            int err = Marshal.GetLastPInvokeError();
            if (err == 5) throw new UnauthorizedAccessException($"{channel} 로그를 읽을 권한이 없음");
            throw new IOException($"{channel} 로그 질의 실패(오류 {err})");
        }
        try
        {
            var handles = new nint[32];
            while (list.Count < max)
            {
                if (!EvtNext(q, handles.Length, handles, 5000, 0, out int got))
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err is 259 or 0 or 15007) break; // ERROR_NO_MORE_ITEMS · 결과 없음
                    throw new IOException($"{channel} 로그 읽기 실패(오류 {err})");
                }
                for (int i = 0; i < got; i++)
                {
                    try { if (list.Count < max && Render(handles[i]) is { } e) list.Add(e); }
                    finally { EvtClose(handles[i]); }
                }
                if (got == 0) break;
            }
        }
        finally { EvtClose(q); }
        return list;
    }

    private static unsafe LogEvent? Render(nint ev)
    {
        EvtRender(0, ev, EvtRenderEventXml, 0, null, out int used, out _);
        if (used <= 0) return null;
        var buf = new char[used / 2 + 1];
        fixed (char* p = buf)
        {
            if (!EvtRender(0, ev, EvtRenderEventXml, buf.Length * 2, p, out used, out _)) return null;
        }
        return Parse(new string(buf, 0, Math.Max(0, used / 2 - 1)));
    }

    internal static LogEvent? Parse(string xml)
    {
        XElement root;
        try { root = XElement.Parse(xml); } catch (System.Xml.XmlException) { return null; }
        var sys = root.Element(Ns + "System");
        if (sys is null) return null;
        string provider = sys.Element(Ns + "Provider")?.Attribute("Name")?.Value ?? "";
        int id = int.TryParse(sys.Element(Ns + "EventID")?.Value, out var i) ? i : 0;
        var t = sys.Element(Ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
        if (t is null || !DateTimeOffset.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var time))
            return null;
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unnamed = new List<string>();
        foreach (var d in (root.Element(Ns + "EventData")?.Elements(Ns + "Data") ?? []).Concat(root.Element(Ns + "UserData")?.Descendants() ?? []))
        {
            if (d.Attribute("Name")?.Value is { } n) data[n] = d.Value;
            else if (d.Name.LocalName == "Data") unnamed.Add(d.Value);
            else if (!d.HasElements) data[d.Name.LocalName] = d.Value;
        }
        return new LogEvent(time.ToLocalTime(), provider, id, data, unnamed);
    }

    private const int EvtQueryChannelPath = 0x1;
    private const int EvtQueryReverseDirection = 0x200;
    private const int EvtRenderEventXml = 1;

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint EvtQuery(nint session, string path, string query, int flags);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtNext(nint resultSet, int eventsSize, [Out] nint[] events, int timeout, int flags, out int returned);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EvtRender(nint context, nint fragment, int flags, int bufferSize, char* buffer, out int bufferUsed, out int propertyCount);

    [LibraryImport("wevtapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtClose(nint handle);
}

/// <summary>블루스크린 한 번</summary>
public sealed record CrashRecord
{
    public required DateTimeOffset Time { get; init; }
    /// <summary>0x00000034 같은 원인 코드</summary>
    public string? Code { get; init; }
    /// <summary>원인 코드 이름(알려진 것만)</summary>
    public string? CodeName { get; init; }
    public IReadOnlyList<string> Parameters { get; init; } = [];
    public string? DumpPath { get; init; }
    /// <summary>WER 1001(BugCheck) · Kernel-Power 41(예기치 않은 재시작, 원인 코드가 있을 때)</summary>
    public required string Source { get; init; }
}

public sealed record DumpFile(string Path, long Size, DateTimeOffset Modified);

public sealed record CrashHistory
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required IReadOnlyList<CrashRecord> Crashes { get; init; }
    /// <summary>원인 코드 없이 갑자기 꺼진 횟수(Kernel-Power 41, 전원 끊김 등)</summary>
    public IReadOnlyList<DateTimeOffset> UnexpectedRestarts { get; init; } = [];
    public IReadOnlyList<DumpFile> Minidumps { get; init; } = [];
    public string? MinidumpNote { get; init; }
    public DumpFile? MemoryDump { get; init; }
    public string? Error { get; init; }
}

/// <summary>블루스크린 기록: System 로그의 BugCheck(WER-SystemErrorReporting 1001) · Kernel-Power 41, <c>%SystemRoot%\Minidump</c> 목록(읽기만).</summary>
public static class CrashHistoryReader
{
    public static CrashHistory Read(int maxEvents = 200)
    {
        var crashes = new List<CrashRecord>();
        var unexpected = new List<DateTimeOffset>();
        string? error = null;
        try
        {
            foreach (var e in EventLogReader.Query("System",
                         "*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and (EventID=1001)]]", maxEvents))
            {
                string? p1 = e.Data.GetValueOrDefault("param1") ?? e.UnnamedData.ElementAtOrDefault(0);
                var (code, args) = ParseBugcheck(p1);
                crashes.Add(new CrashRecord
                {
                    Time = e.Time, Code = code, CodeName = Name(code), Parameters = args,
                    DumpPath = e.Data.GetValueOrDefault("param2") ?? e.UnnamedData.ElementAtOrDefault(1), Source = "BugCheck(1001)",
                });
            }
            foreach (var e in EventLogReader.Query("System",
                         "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41)]]", maxEvents))
            {
                long.TryParse(e.Data.GetValueOrDefault("BugcheckCode"), out long bc);
                if (bc == 0) { unexpected.Add(e.Time); continue; }
                string code = $"0x{bc:X8}";
                // 같은 사고를 1001이 이미 적었으면(몇 분 안) 겹치지 않게 넘어간다
                if (crashes.Any(c => c.Code == code && Math.Abs((c.Time - e.Time).TotalMinutes) < 15)) continue;
                crashes.Add(new CrashRecord { Time = e.Time, Code = code, CodeName = Name(code), Source = "Kernel-Power(41)" });
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { error = e.Message; }

        var dumps = new List<DumpFile>();
        string? note = null;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        try
        {
            var dir = new DirectoryInfo(Path.Combine(win, "Minidump"));
            if (dir.Exists)
                dumps.AddRange(dir.EnumerateFiles("*.dmp").Select(f => new DumpFile(f.FullName, f.Length, f.LastWriteTime)).OrderByDescending(f => f.Modified));
        }
        catch (UnauthorizedAccessException) { note = "Minidump 폴더는 관리자 권한이 있어야 볼 수 있습니다(이벤트 기록의 덤프 경로만 표시)."; }
        catch (IOException e) { note = e.Message; }
        DumpFile? memory = null;
        try
        {
            var m = new FileInfo(Path.Combine(win, "MEMORY.DMP"));
            if (m.Exists) memory = new DumpFile(m.FullName, m.Length, m.LastWriteTime);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }

        return new CrashHistory
        {
            ScannedAt = DateTimeOffset.Now,
            Crashes = crashes.OrderByDescending(c => c.Time).ToList(),
            UnexpectedRestarts = unexpected.OrderByDescending(t => t).ToList(),
            Minidumps = dumps, MinidumpNote = note, MemoryDump = memory, Error = error,
        };
    }

    /// <summary>"0x00000034 (0x…, 0x…, …)" → (코드, 인자)</summary>
    internal static (string? Code, List<string> Args) ParseBugcheck(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, []);
        var t = text.Trim();
        int open = t.IndexOf('(');
        string head = (open >= 0 ? t[..open] : t).Trim();
        var args = open >= 0 && t.LastIndexOf(')') is int close && close > open
            ? t[(open + 1)..close].Split(',').Select(a => a.Trim()).Where(a => a.Length > 0).ToList() : [];
        if (head.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(head[2..], System.Globalization.NumberStyles.HexNumber, null, out long v))
            return ($"0x{v:X8}", args);
        return (head, args);
    }

    private static readonly Dictionary<long, string> Names = new()
    {
        [0x0A] = "IRQL_NOT_LESS_OR_EQUAL", [0x19] = "BAD_POOL_HEADER", [0x1A] = "MEMORY_MANAGEMENT", [0x1E] = "KMODE_EXCEPTION_NOT_HANDLED",
        [0x24] = "NTFS_FILE_SYSTEM", [0x34] = "CACHE_MANAGER", [0x3B] = "SYSTEM_SERVICE_EXCEPTION", [0x3D] = "INTERRUPT_EXCEPTION_NOT_HANDLED",
        [0x50] = "PAGE_FAULT_IN_NONPAGED_AREA", [0x77] = "KERNEL_STACK_INPAGE_ERROR", [0x7A] = "KERNEL_DATA_INPAGE_ERROR",
        [0x7E] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", [0x7F] = "UNEXPECTED_KERNEL_MODE_TRAP", [0x9C] = "MACHINE_CHECK_EXCEPTION",
        [0x9F] = "DRIVER_POWER_STATE_FAILURE", [0xA0] = "INTERNAL_POWER_ERROR", [0xBE] = "ATTEMPTED_WRITE_TO_READONLY_MEMORY",
        [0xC2] = "BAD_POOL_CALLER", [0xC4] = "DRIVER_VERIFIER_DETECTED_VIOLATION", [0xD1] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
        [0xEF] = "CRITICAL_PROCESS_DIED", [0xF4] = "CRITICAL_OBJECT_TERMINATION", [0x101] = "CLOCK_WATCHDOG_TIMEOUT",
        [0x10D] = "WDF_VIOLATION", [0x113] = "VIDEO_DXGKRNL_FATAL_ERROR", [0x116] = "VIDEO_TDR_FAILURE", [0x119] = "VIDEO_SCHEDULER_INTERNAL_ERROR",
        [0x124] = "WHEA_UNCORRECTABLE_ERROR", [0x133] = "DPC_WATCHDOG_VIOLATION", [0x139] = "KERNEL_SECURITY_CHECK_FAILURE",
        [0x154] = "UNEXPECTED_STORE_EXCEPTION", [0x18B] = "SECURE_KERNEL_ERROR", [0x1A1] = "WIN32K_CALLOUT_WATCHDOG_BUGCHECK",
        [0xC000021A] = "STATUS_SYSTEM_PROCESS_TERMINATED",
    };

    internal static string? Name(string? code) =>
        code is not null && code.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        && long.TryParse(code[2..], System.Globalization.NumberStyles.HexNumber, null, out long v) && Names.TryGetValue(v, out var n) ? n : null;
}
