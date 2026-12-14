using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace Sweeply.Core.PcCare;

[JsonConverter(typeof(JsonStringEnumConverter<PowerEventKind>))]
public enum PowerEventKind { boot, shutdown, unexpectedShutdown, sleep, wake }

public sealed record PowerEvent(DateTimeOffset Time, PowerEventKind Kind, string Source);

/// <summary>켜져 있던 구간(부팅 · 깨어남 → 종료 · 절전). 끝을 모르면(갑자기 꺼짐) <see cref="End"/>는 null.</summary>
public sealed record UsageSession(DateTimeOffset Start, DateTimeOffset? End, PowerEventKind StartedBy, PowerEventKind? EndedBy, bool Ongoing)
{
    public TimeSpan? Duration => End is { } e ? e - Start : null;
}

public sealed record DailyUsage(DateOnly Date, TimeSpan OnTime);

public sealed record UsageHistory
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required int Days { get; init; }
    /// <summary>마지막 부팅(또는 빠른 시작 · 최대 절전에서 깨어남) 이후 시간</summary>
    public required TimeSpan SinceBoot { get; init; }
    public required IReadOnlyList<PowerEvent> Events { get; init; }
    public required IReadOnlyList<UsageSession> Sessions { get; init; }
    public required IReadOnlyList<DailyUsage> Daily { get; init; }
    public string Note => "이벤트 로그(부팅 · 종료 · 절전 · 깨어남)로 어림한 값입니다. 갑자기 꺼진 구간은 끝을 몰라 합계에서 뺍니다.";
    public string? Error { get; init; }
}

/// <summary>
/// 컴퓨터 사용 시간: System 로그의 Kernel-General 12(부팅) · 13(종료), EventLog 6008(예기치 않은 종료), Kernel-Power 41(갑자기 꺼진 뒤 재시작) ·
/// 42(절전) · 506/507(모던 스탠바이 들어감 · 나옴), Power-Troubleshooter 1(깨어남). 읽기 전용.
/// </summary>
public static class UsageHistoryReader
{
    public static UsageHistory Read(int days = 30, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.Now;
        long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        string time = $"TimeCreated[timediff(@SystemTime) <= {ms}]";
        string q = "*[System[(" +
                   "(Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12 or EventID=13)) or " +
                   "(Provider[@Name='EventLog'] and EventID=6008) or " +
                   "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41 or EventID=42 or EventID=506 or EventID=507)) or " +
                   "(Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1)" +
                   $") and {time}]]";
        var events = new List<PowerEvent>();
        string? error = null;
        try
        {
            foreach (var e in EventLogReader.Query("System", q, 5000))
            {
                var kind = (e.Provider, e.Id) switch
                {
                    ("Microsoft-Windows-Kernel-General", 12) => PowerEventKind.boot,
                    ("Microsoft-Windows-Kernel-General", 13) => PowerEventKind.shutdown,
                    ("EventLog", 6008) or ("Microsoft-Windows-Kernel-Power", 41) => PowerEventKind.unexpectedShutdown,
                    ("Microsoft-Windows-Kernel-Power", 42) or ("Microsoft-Windows-Kernel-Power", 506) => PowerEventKind.sleep,
                    _ => PowerEventKind.wake,
                };
                // 깨어남 이벤트는 실제로 깨어난 시각(WakeTime)을 쓴다
                var t = e.Time;
                if (kind == PowerEventKind.wake && e.Data.TryGetValue("WakeTime", out var w)
                    && DateTimeOffset.TryParse(w, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var wt))
                    t = wt.ToLocalTime();
                events.Add(new PowerEvent(t, kind, $"{e.Provider} {e.Id}"));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { error = e.Message; }
        events.Sort((a, b) => a.Time.CompareTo(b.Time));
        var sessions = BuildSessions(events, at);
        return new UsageHistory
        {
            ScannedAt = at, Days = days, SinceBoot = TimeSpan.FromMilliseconds(Environment.TickCount64),
            Events = events.AsEnumerable().Reverse().ToList(),
            Sessions = sessions.AsEnumerable().Reverse().ToList(),
            Daily = Daily(sessions, at, days),
            Error = error,
        };
    }

    /// <summary>시간순 이벤트 → 켜져 있던 구간</summary>
    internal static List<UsageSession> BuildSessions(IReadOnlyList<PowerEvent> events, DateTimeOffset now)
    {
        var list = new List<UsageSession>();
        (DateTimeOffset Start, PowerEventKind By)? open = null;
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case PowerEventKind.boot or PowerEventKind.wake:
                    // 닫히지 않은 구간이 있는데 다시 켜졌으면 끝을 모른다(갑자기 꺼짐 · 기록 없음)
                    if (open is { } o && e.Kind == PowerEventKind.boot) list.Add(new(o.Start, null, o.By, null, false));
                    if (open is null || e.Kind == PowerEventKind.boot) open = (e.Time, e.Kind);
                    break;
                case PowerEventKind.shutdown or PowerEventKind.sleep:
                    if (open is { } s) list.Add(new(s.Start, e.Time, s.By, e.Kind, false));
                    open = null;
                    break;
                case PowerEventKind.unexpectedShutdown:
                    // 다음 부팅 뒤에 남는 '지난번에 갑자기 꺼졌음' 기록이다. 끝을 모르는 지난 구간은 부팅 때 이미 닫았다.
                    if (list.Count > 0 && list[^1].End is null && list[^1].EndedBy is null) list[^1] = list[^1] with { EndedBy = PowerEventKind.unexpectedShutdown };
                    break;
            }
        }
        if (open is { } last) list.Add(new(last.Start, now, last.By, null, true));
        return list;
    }

    internal static List<DailyUsage> Daily(IReadOnlyList<UsageSession> sessions, DateTimeOffset now, int days)
    {
        var totals = new SortedDictionary<DateOnly, TimeSpan>();
        var first = DateOnly.FromDateTime(now.LocalDateTime).AddDays(-(days - 1));
        for (var d = first; d <= DateOnly.FromDateTime(now.LocalDateTime); d = d.AddDays(1)) totals[d] = TimeSpan.Zero;
        foreach (var s in sessions.Where(s => s.End is not null))
        {
            var start = s.Start.LocalDateTime;
            var end = s.End!.Value.LocalDateTime;
            while (start < end)
            {
                var dayEnd = start.Date.AddDays(1);
                var cut = end < dayEnd ? end : dayEnd;
                var key = DateOnly.FromDateTime(start);
                if (totals.ContainsKey(key)) totals[key] += cut - start;
                start = cut;
            }
        }
        return totals.Select(kv => new DailyUsage(kv.Key, kv.Value)).Reverse().ToList();
    }
}

/// <summary>어댑터 하나의 DNS 설정</summary>
public sealed record AdapterDns
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public IReadOnlyList<string> Gateways { get; init; } = [];
    public required IReadOnlyList<DnsServerCheck> Servers { get; init; }
}

public sealed record DnsServerCheck(string Address, string Kind, string? Provider);

public sealed record HostsEntry(int Line, string Address, IReadOnlyList<string> Names, string Note);

public sealed record DnsReport
{
    public required DateTimeOffset ScannedAt { get; init; }
    public required IReadOnlyList<AdapterDns> Adapters { get; init; }
    public required string HostsPath { get; init; }
    /// <summary>Windows 기본 hosts에 없는 항목(주석 · 빈 줄 · localhost 제외)</summary>
    public required IReadOnlyList<HostsEntry> HostsEntries { get; init; }
    public string? HostsError { get; init; }
    public string Note => "점검만 합니다. DNS 설정과 hosts 파일은 바꾸지 않습니다.";
}

/// <summary>
/// DNS · hosts 점검(읽기 전용): 켜진 어댑터의 DNS 서버를 알려진 공용 DNS · 공유기(기본 게이트웨이) · 사설 주소로 나누고,
/// hosts 파일에서 Windows 기본 외 항목을 보여 준다. 고치지 않는다.
/// </summary>
public static class DnsChecker
{
    private static readonly Dictionary<string, string> PublicDns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["8.8.8.8"] = "Google", ["8.8.4.4"] = "Google", ["2001:4860:4860::8888"] = "Google", ["2001:4860:4860::8844"] = "Google",
        ["1.1.1.1"] = "Cloudflare", ["1.0.0.1"] = "Cloudflare", ["2606:4700:4700::1111"] = "Cloudflare", ["2606:4700:4700::1001"] = "Cloudflare",
        ["1.1.1.2"] = "Cloudflare(보안)", ["1.0.0.2"] = "Cloudflare(보안)", ["1.1.1.3"] = "Cloudflare(가족)", ["1.0.0.3"] = "Cloudflare(가족)",
        ["9.9.9.9"] = "Quad9", ["149.112.112.112"] = "Quad9", ["2620:fe::fe"] = "Quad9", ["2620:fe::9"] = "Quad9",
        ["208.67.222.222"] = "OpenDNS", ["208.67.220.220"] = "OpenDNS", ["94.140.14.14"] = "AdGuard", ["94.140.15.15"] = "AdGuard",
        ["168.126.63.1"] = "KT", ["168.126.63.2"] = "KT", ["210.220.163.82"] = "SK브로드밴드", ["219.250.36.130"] = "SK브로드밴드",
        ["164.124.101.2"] = "LG U+", ["203.248.252.2"] = "LG U+", ["164.124.107.9"] = "LG U+",
    };

    public static DnsReport Read(string? hostsPath = null)
    {
        var adapters = new List<AdapterDns>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            var gateways = props.GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any)).ToList();
            var servers = props.DnsAddresses.Select(a => Classify(a, gateways)).ToList();
            if (servers.Count == 0 && gateways.Count == 0) continue;
            adapters.Add(new AdapterDns { Name = nic.Name, Description = nic.Description, Gateways = gateways.Select(g => g.ToString()).ToList(), Servers = servers });
        }
        hostsPath ??= Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
        List<HostsEntry> entries = [];
        string? hostsError = null;
        try { entries = ParseHosts(File.ReadAllLines(hostsPath)); }
        catch (FileNotFoundException) { hostsError = "hosts 파일이 없음"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { hostsError = e.Message; }
        return new DnsReport { ScannedAt = DateTimeOffset.Now, Adapters = adapters, HostsPath = hostsPath, HostsEntries = entries, HostsError = hostsError };
    }

    internal static DnsServerCheck Classify(IPAddress a, IReadOnlyList<IPAddress> gateways)
    {
        if (a.IsIPv6LinkLocal || a.IsIPv6SiteLocal) a = new IPAddress(a.GetAddressBytes()); // 범위 ID 떼기
        string s = a.ToString();
        // fec0:0:0:ffff::1~3 — IPv6 DNS를 받지 못한 어댑터에 Windows가 채워 두는 옛 기본값(보통 실제로는 쓰이지 않는다)
        if (s is "fec0:0:0:ffff::1" or "fec0:0:0:ffff::2" or "fec0:0:0:ffff::3") return new(s, "Windows 기본 자리(IPv6, 보통 쓰이지 않음)", null);
        if (PublicDns.TryGetValue(s, out var name)) return new(s, "공용 DNS", name);
        if (gateways.Any(g => g.Equals(a))) return new(s, "공유기(기본 게이트웨이)", null);
        if (IPAddress.IsLoopback(a)) return new(s, "이 컴퓨터(로컬 프록시 · 필터)", null);
        if (IsPrivate(a)) return new(s, "내부 네트워크(공유기 · 회사 DNS 등)", null);
        return new(s, "알 수 없는 외부 DNS(통신사 DNS일 수 있음)", null);
    }

    private static bool IsPrivate(IPAddress a)
    {
        if (a.AddressFamily == AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal;
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    /// <summary>주석 · 빈 줄 · Windows 기본(localhost) 줄을 뺀 실제 항목</summary>
    internal static List<HostsEntry> ParseHosts(IReadOnlyList<string> lines)
    {
        var list = new List<HostsEntry>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash];
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var names = parts.Skip(1).ToList();
            if (names.All(n => n.Equals("localhost", StringComparison.OrdinalIgnoreCase)) && parts[0] is "127.0.0.1" or "::1") continue;
            string note = parts[0] is "0.0.0.0" or "127.0.0.1" or "::1" or "::" ? "차단(접속 막음)" : "다른 주소로 연결";
            if (!IPAddress.TryParse(parts[0], out _)) note = "주소 형식이 아님";
            list.Add(new HostsEntry(i + 1, parts[0], names, note));
        }
        return list;
    }
}
