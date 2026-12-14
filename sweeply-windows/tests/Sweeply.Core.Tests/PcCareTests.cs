using System.Net;
using Microsoft.Win32;
using Sweeply.Core.PcCare;

namespace Sweeply.Core.Tests;

/// <summary>
/// 가짜 시작 프로그램 뿌리: <c>HKCU\Software\SweeplyTests\&lt;id&gt;\{User,Machine,Machine32}\CurrentVersion</c>과 임시 폴더.
/// 실제 Run · StartupApproved 키는 건드리지 않는다. 끝나면 시험 키를 지운다.
/// </summary>
public sealed class FakeStartup : IDisposable
{
    public string RegRoot { get; }
    public TempArea Temp { get; } = new();
    public StartupRoots Roots { get; }
    public ChangeJournal Journal { get; }

    public FakeStartup()
    {
        RegRoot = @"Software\SweeplyTests\" + Guid.NewGuid().ToString("N")[..10];
        Roots = new StartupRoots
        {
            User = new(RegistryHive.CurrentUser, RegRoot + @"\User\CurrentVersion"),
            Machine = new(RegistryHive.CurrentUser, RegRoot + @"\Machine\CurrentVersion"),
            Machine32 = new(RegistryHive.CurrentUser, RegRoot + @"\Machine32\CurrentVersion"),
            UserStartupFolder = Temp.Dir("UserStartup"),
            CommonStartupFolder = Temp.Dir("CommonStartup"),
        };
        Journal = new ChangeJournal(Path.Combine(Temp.Base, "journal", "pc-care.jsonl"));
    }

    public void Value(string key, string name, object value, RegistryValueKind kind = RegistryValueKind.String)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RegRoot + "\\" + key);
        k.SetValue(name, value, kind);
    }

    public byte[]? Approved(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RegRoot + "\\" + key);
        return k?.GetValue(name) as byte[];
    }

    public string? Get(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RegRoot + "\\" + key);
        return k?.GetValue(name) as string;
    }

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(RegRoot, throwOnMissingSubKey: false); } catch (Exception) { }
        using (var t = Registry.CurrentUser.OpenSubKey(@"Software\SweeplyTests"))
            if (t is not null && t.SubKeyCount == 0 && t.ValueCount == 0)
                try { Registry.CurrentUser.DeleteSubKey(@"Software\SweeplyTests", false); } catch (Exception) { }
        Temp.Dispose();
    }
}

public class StartupTests
{
    private const string UserRun = @"User\CurrentVersion\Run";
    private const string UserApproved = @"User\CurrentVersion\Explorer\StartupApproved\Run";
    private const string FolderApproved = @"User\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    private const string MachineApproved = @"Machine\CurrentVersion\Explorer\StartupApproved\Run";

    private static FakeStartup Seed()
    {
        var f = new FakeStartup();
        string exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        f.Value(UserRun, "Alpha", $"\"{exe}\" /background");
        f.Value(UserRun, "Beta", @"C:\nowhere\beta.exe -min");
        f.Value(@"User\CurrentVersion\RunOnce", "Once", $"\"{exe}\"");
        f.Value(@"Machine\CurrentVersion\Run", "MachineApp", $"\"{exe}\"");
        f.Value(@"Machine32\CurrentVersion\Run", "Machine32App", $"\"{exe}\"");
        f.Value(UserApproved, "Beta", StartupApprovedValue.Disabled(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)), RegistryValueKind.Binary);
        f.Temp.File(@"UserStartup\tool.bat", "@echo off");
        return f;
    }

    [Fact]
    public void ScanReadsRunRunOnceFoldersAndApprovedState()
    {
        using var f = Seed();
        var r = new StartupScanner(f.Roots).Scan();
        var alpha = r.Item("userRun:Alpha")!;
        Assert.Equal(StartupState.enabledByDefault, alpha.State);
        Assert.True(alpha.CanToggle);
        Assert.False(alpha.RequiresAdmin);
        Assert.True(alpha.TargetExists);
        Assert.Equal("Microsoft Corporation", alpha.Publisher);
        var beta = r.Item("userRun:Beta")!;
        Assert.Equal(StartupState.disabled, beta.State);
        Assert.Equal(2026, beta.DisabledAt!.Value.UtcDateTime.Year);
        Assert.False(beta.TargetExists);
        Assert.Contains("실행 파일이 없습니다", beta.Note);
        var once = r.Item("userRunOnce:Once")!;
        Assert.Equal(StartupState.notApplicable, once.State);
        Assert.False(once.CanToggle);
        var machine = r.Item("machineRun:MachineApp")!;
        Assert.True(machine.RequiresAdmin);
        Assert.False(machine.CanToggle);
        Assert.True(r.Item("machineRun32:Machine32App")!.RequiresAdmin);
        var folder = r.Item("userStartupFolder:tool.bat")!;
        Assert.True(folder.CanToggle);
        Assert.Null(folder.Impact);
    }

    [Fact]
    public void DisableThenUndoUsesStartupApprovedOnlyAndKeepsRunValue()
    {
        using var f = Seed();
        var mgr = new StartupManager(f.Journal);
        var scan = new StartupScanner(f.Roots).Scan();
        string? command = f.Get(UserRun, "Alpha");

        var off = mgr.SetEnabled(scan, "userRun:Alpha", enable: false);
        Assert.True(off.Changed, off.Reason);
        var raw = f.Approved(UserApproved, "Alpha")!;
        Assert.Equal(12, raw.Length);
        Assert.Equal(0x03, raw[0]);
        Assert.Equal(command, f.Get(UserRun, "Alpha")); // Run 값은 그대로
        Assert.Equal(StartupState.disabled, new StartupScanner(f.Roots).Scan().Item("userRun:Alpha")!.State);

        var rec = Assert.Single(f.Journal.Undoable());
        Assert.Equal(off.ChangeId, rec.Id);
        Assert.Equal("absent", rec.Before);

        var undo = mgr.Undo(rec.Id, f.Roots);
        Assert.True(undo.Changed, undo.Reason);
        Assert.Equal(StartupApprovedValue.Enabled(), f.Approved(UserApproved, "Alpha"));
        Assert.True(new StartupScanner(f.Roots).Scan().Item("userRun:Alpha")!.Enabled);
        Assert.Empty(f.Journal.Undoable());
        Assert.Equal(command, f.Get(UserRun, "Alpha"));
    }

    [Fact]
    public void EnableThenUndoRestoresOriginalBytesExactly()
    {
        using var f = Seed();
        var original = f.Approved(UserApproved, "Beta")!;
        var mgr = new StartupManager(f.Journal);
        var on = mgr.SetEnabled(new StartupScanner(f.Roots).Scan(), "userRun:Beta", enable: true);
        Assert.True(on.Changed, on.Reason);
        Assert.Equal(StartupApprovedValue.Enabled(), f.Approved(UserApproved, "Beta"));
        Assert.True(mgr.Undo(on.ChangeId!, f.Roots).Changed);
        Assert.Equal(original, f.Approved(UserApproved, "Beta"));
    }

    [Fact]
    public void StartupFolderItemUsesStartupFolderApprovedKeyAndKeepsFile()
    {
        using var f = Seed();
        var r = new StartupManager(f.Journal).SetEnabled(new StartupScanner(f.Roots).Scan(), "userStartupFolder:tool.bat", false);
        Assert.True(r.Changed, r.Reason);
        Assert.Equal(0x03, f.Approved(FolderApproved, "tool.bat")![0]);
        Assert.True(File.Exists(Path.Combine(f.Roots.UserStartupFolder!, "tool.bat")));
    }

    [Fact]
    public void MachineRunOnceAndUnknownItemsAreRefusedWithoutWriting()
    {
        using var f = Seed();
        var mgr = new StartupManager(f.Journal);
        var scan = new StartupScanner(f.Roots).Scan();
        Assert.Contains("관리자", mgr.SetEnabled(scan, "machineRun:MachineApp", false).Reason);
        Assert.Contains("관리자", mgr.SetEnabled(scan, "machineRun32:Machine32App", false).Reason);
        Assert.False(mgr.SetEnabled(scan, "userRunOnce:Once", false).Changed);
        Assert.False(mgr.SetEnabled(scan, "userRun:Nope", false).Changed);
        Assert.False(mgr.SetEnabled(scan, @"userRun:..\..\Run", false).Changed);
        Assert.Null(f.Approved(MachineApproved, "MachineApp"));
        Assert.Null(f.Approved(@"Machine\CurrentVersion\Explorer\StartupApproved\Run32", "Machine32App"));
        Assert.False(File.Exists(f.Journal.FilePath));
        // 이미 그 상태면 아무것도 쓰지 않는다
        Assert.False(mgr.SetEnabled(scan, "userRun:Beta", false).Changed);
        Assert.False(File.Exists(f.Journal.FilePath));
    }

    [Fact]
    public void ChangedCommandOrStateSinceScanIsRefused()
    {
        using var f = Seed();
        var mgr = new StartupManager(f.Journal);
        var scan = new StartupScanner(f.Roots).Scan();
        f.Value(UserRun, "Alpha", @"C:\evil\other.exe");
        Assert.Contains("명령이 바뀜", mgr.SetEnabled(scan, "userRun:Alpha", false).Reason);
        Assert.Null(f.Approved(UserApproved, "Alpha"));

        var scan2 = new StartupScanner(f.Roots).Scan();
        f.Value(UserApproved, "Alpha", StartupApprovedValue.Disabled(DateTimeOffset.Now), RegistryValueKind.Binary);
        Assert.Contains("상태가 바뀜", mgr.SetEnabled(scan2, "userRun:Alpha", true).Reason);
    }

    [Fact]
    public void UndoIsRefusedWhenValueChangedAfterwards()
    {
        using var f = Seed();
        var mgr = new StartupManager(f.Journal);
        var off = mgr.SetEnabled(new StartupScanner(f.Roots).Scan(), "userRun:Alpha", false);
        f.Value(UserApproved, "Alpha", new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Assert.Contains("다시 바뀌어", mgr.Undo(off.ChangeId!, f.Roots).Reason);
        Assert.Equal(6, f.Approved(UserApproved, "Alpha")![0]);
    }

    [Fact]
    public void JournalFailureMeansNoChange()
    {
        using var f = Seed();
        var blocked = new ChangeJournal(f.Temp.Dir("journal-is-a-folder")); // 폴더라 파일로 열 수 없다
        var r = new StartupManager(blocked).SetEnabled(new StartupScanner(f.Roots).Scan(), "userRun:Alpha", false);
        Assert.False(r.Changed);
        Assert.Contains("되돌리기 기록", r.Reason);
        Assert.Null(f.Approved(UserApproved, "Alpha"));
    }

    [Fact]
    public void SwitchWritesOnlyHkcuStartupApprovedBinary()
    {
        using var f = Seed();
        string key = f.RegRoot + @"\" + UserApproved;
        Assert.NotNull(StartupSwitch.Write(RegistryHive.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "x", null, StartupApprovedValue.Enabled()));
        Assert.NotNull(StartupSwitch.Write(RegistryHive.CurrentUser, f.RegRoot + @"\User\CurrentVersion\Run", "Alpha", null, StartupApprovedValue.Enabled()));
        Assert.NotNull(StartupSwitch.Write(RegistryHive.CurrentUser, key, "Alpha", null, [0x01, 2, 3]));
        Assert.NotNull(StartupSwitch.Write(RegistryHive.CurrentUser, key, "Alpha", null, [0x09, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.NotNull(StartupSwitch.Write(RegistryHive.CurrentUser, key, "Beta", null, StartupApprovedValue.Enabled())); // 기대값 다름
        Assert.Null(StartupSwitch.Write(RegistryHive.CurrentUser, key, "Alpha", null, StartupApprovedValue.Enabled()));
        Assert.Equal(f.Get(UserRun, "Alpha"), new StartupScanner(f.Roots).Scan().Item("userRun:Alpha")!.Command);
    }

    [Theory]
    [InlineData(null, StartupState.enabledByDefault)]
    [InlineData(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, StartupState.enabled)]
    [InlineData(new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, StartupState.enabled)]
    [InlineData(new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, StartupState.disabled)]
    [InlineData(new byte[] { 7, 0, 0, 0 }, StartupState.disabled)]
    public void ApprovedValueParsing(byte[]? raw, StartupState expected) => Assert.Equal(expected, StartupApprovedValue.Parse(raw).State);

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" -x", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files\App\app.exe -x", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Tools\tool.exe", @"C:\Tools\tool.exe")]
    [InlineData("\"unterminated", null)]
    public void ExecutablePathFromCommand(string command, string? expected) => Assert.Equal(expected, CommandLine.ExecutablePath(command, expand: false));
}

/// <summary>예약 작업: 시험 전용 폴더 <c>\SweeplyTests\&lt;id&gt;</c>에 만든 작업으로만. 끝나면 작업과 폴더를 지운다.</summary>
public sealed class FakeTaskFolder : IDisposable
{
    private readonly dynamic _service;
    public string Folder { get; }
    public string Name { get; }

    public FakeTaskFolder()
    {
        Name = Guid.NewGuid().ToString("N")[..10];
        Folder = @"\SweeplyTests\" + Name;
        _service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        _service.Connect();
        _service.GetFolder("\\").CreateFolder(Folder.TrimStart('\\'));
    }

    public string Create(string name, string folder = "", bool enabled = true)
    {
        dynamic f = _service.GetFolder(Folder);
        if (folder.Length > 0)
        {
            try { f = f.GetFolder(folder); } catch (Exception) { f = f.CreateFolder(folder); }
        }
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>Sweeply tests</Author><Description>시험 작업</Description></RegistrationInfo>
              <Triggers>
                <TimeTrigger><StartBoundary>2099-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger>
                <LogonTrigger><Enabled>false</Enabled><UserId>{Environment.UserDomainName}\{Environment.UserName}</UserId></LogonTrigger>
              </Triggers>
              <Settings><Enabled>{(enabled ? "true" : "false")}</Enabled><Hidden>true</Hidden></Settings>
              <Actions><Exec><Command>%windir%\system32\cmd.exe</Command><Arguments>/c exit 0</Arguments></Exec></Actions>
            </Task>
            """;
        dynamic t = f.RegisterTask(name, xml, 6, null, null, 3);
        return (string)t.Path;
    }

    public bool Enabled(string path) => (bool)_service.GetFolder("\\").GetTask(path).Enabled;

    public void SetEnabled(string path, bool on) { dynamic t = _service.GetFolder("\\").GetTask(path); t.Enabled = on; }

    public void Dispose()
    {
        Clean(_service.GetFolder(Folder));
        try { _service.GetFolder(@"\SweeplyTests").DeleteFolder(Name, 0); } catch (Exception) { }
        try { _service.GetFolder("\\").DeleteFolder("SweeplyTests", 0); } catch (Exception) { } // 다른 시험이 쓰는 중이면 남긴다
    }

    private static void Clean(dynamic folder)
    {
        foreach (dynamic sub in folder.GetFolders(0)) { Clean(sub); try { folder.DeleteFolder(sub.Name, 0); } catch (Exception) { } }
        foreach (dynamic t in folder.GetTasks(1)) { try { folder.DeleteTask(t.Name, 0); } catch (Exception) { } }
    }
}

public class ScheduledTaskTests
{
    [Fact]
    public void ScanReadsTestFolderWithTriggersActionsAndHidden()
    {
        using var tf = new FakeTaskFolder();
        string path = tf.Create("Alpha");
        tf.Create("Off", enabled: false);
        var r = new ScheduledTaskScanner(tf.Folder).Scan();
        Assert.Null(r.Error);
        var t = r.Task(path)!;
        Assert.Equal("Alpha", t.Name);
        Assert.True(t.Enabled);
        Assert.True(t.Hidden);
        Assert.False(t.IsSystem);
        Assert.True(t.CanToggle);
        Assert.Equal("Sweeply tests", t.Author);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), t.Executable, ignoreCase: true);
        Assert.Equal("Microsoft Corporation", t.Publisher);
        Assert.Contains(t.Triggers, x => x.StartsWith("한 번 2099-01-01", StringComparison.Ordinal));
        Assert.Contains(t.Triggers, x => x.Contains("로그온", StringComparison.Ordinal) && x.EndsWith("(꺼짐)", StringComparison.Ordinal));
        Assert.False(r.Task(tf.Folder + @"\Off")!.Enabled);
    }

    [Fact]
    public void DisableThenUndoTogglesOnlyEnabledAndKeepsTask()
    {
        using var tf = new FakeTaskFolder();
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        string path = tf.Create("Alpha");
        var mgr = new ScheduledTaskManager(journal);
        var off = mgr.SetEnabled(new ScheduledTaskScanner(tf.Folder).Scan(), path, false);
        Assert.True(off.Changed, off.Reason);
        Assert.False(tf.Enabled(path));
        var rec = Assert.Single(journal.Undoable());
        Assert.Equal(("enabled", "disabled"), (rec.Before, rec.After));
        var undo = mgr.Undo(rec.Id);
        Assert.True(undo.Changed, undo.Reason);
        Assert.True(tf.Enabled(path));
        Assert.Empty(journal.Undoable());
        Assert.NotNull(new ScheduledTaskScanner(tf.Folder).Scan().Task(path)); // 작업은 지워지지 않았다
    }

    [Fact]
    public void SystemTasksAndOutsideOrChangedTasksAreRefused()
    {
        using var tf = new FakeTaskFolder();
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        string sys = tf.Create("Sys", folder: "Microsoft");
        string user = tf.Create("User");
        // 시험 폴더 안의 Microsoft 폴더를 '시스템'으로 보게 뿌리를 주입한다
        var scan = new ScheduledTaskScanner(tf.Folder, systemPrefix: tf.Folder + @"\Microsoft\").Scan();
        Assert.True(scan.Task(sys)!.IsSystem);
        Assert.False(scan.Task(sys)!.CanToggle);
        var mgr = new ScheduledTaskManager(journal);
        Assert.Contains("시스템", mgr.SetEnabled(scan, sys, false).Reason);
        Assert.True(tf.Enabled(sys));
        Assert.False(mgr.SetEnabled(scan, @"\Microsoft\Windows\Defrag\ScheduledDefrag", false).Changed);
        // 스캔 뒤 다른 곳에서 상태가 바뀌었으면 건드리지 않는다
        tf.SetEnabled(user, false);
        Assert.Contains("상태가 바뀜", mgr.SetEnabled(scan, user, true).Reason);
        Assert.False(tf.Enabled(user));
        Assert.Empty(journal.Undoable());
    }

    [Fact]
    public void RealWindowsSystemTasksAreMarkedSystem()
    {
        var r = new ScheduledTaskScanner().Scan();
        Assert.Null(r.Error);
        Assert.Contains(r.Tasks, t => t.IsSystem && !t.CanToggle && t.Path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase));
        Assert.All(r.Tasks.Where(t => t.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)), t => Assert.False(t.CanToggle));
    }

    [Fact]
    public void TaskXmlParsing()
    {
        var d = TaskXml.Parse("""
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>Me</Author></RegistrationInfo>
              <Triggers><BootTrigger/><CalendarTrigger><StartBoundary>2026-01-01T09:00:00</StartBoundary><ScheduleByWeek/><Repetition><Interval>PT1H</Interval></Repetition></CalendarTrigger></Triggers>
              <Actions><ComHandler><ClassId>{AAA}</ClassId></ComHandler></Actions>
            </Task>
            """);
        Assert.Equal(["부팅할 때", "매주 2026-01-01 09:00부터, PT1H마다 반복"], d.Triggers);
        Assert.Equal("comHandler", Assert.Single(d.Actions).Kind);
        Assert.Equal("Me", d.Author);
        Assert.Empty(TaskXml.Parse("<not xml").Triggers);
    }
}

public class PcStatusTests
{
    [Fact]
    public void BugcheckParsingAndNames()
    {
        var (code, args) = CrashHistoryReader.ParseBugcheck("0x00000034 (0x0000000000000145, 0xffffffffc0000420, 0x0000000000000000, 0x0000000000000000)");
        Assert.Equal("0x00000034", code);
        Assert.Equal(4, args.Count);
        Assert.Equal("CACHE_MANAGER", CrashHistoryReader.Name(code));
        Assert.Equal("0x00000124", CrashHistoryReader.ParseBugcheck("0x124").Code);
        Assert.Null(CrashHistoryReader.ParseBugcheck(null).Code);
    }

    [Fact]
    public void EventXmlParsing()
    {
        var e = EventLogReader.Parse("""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Provider Name="Microsoft-Windows-WER-SystemErrorReporting"/><EventID Qualifiers="16384">1001</EventID>
                <TimeCreated SystemTime="2026-03-28T07:43:55.1234567Z"/></System>
              <EventData><Data Name="param1">0x00000034 (0x1, 0x2)</Data><Data Name="param2">C:\Windows\Minidump\a.dmp</Data></EventData>
            </Event>
            """)!;
        Assert.Equal(1001, e.Id);
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 7, 43, 55, TimeSpan.Zero).UtcTicks / TimeSpan.TicksPerSecond, e.Time.UtcTicks / TimeSpan.TicksPerSecond);
        Assert.Equal(@"C:\Windows\Minidump\a.dmp", e.Data["param2"]);
    }

    [Fact]
    public void UsageSessionsFromPowerEvents()
    {
        var t0 = new DateTimeOffset(new DateTime(2026, 12, 1, 22, 0, 0, DateTimeKind.Local));
        var events = new List<PowerEvent>
        {
            new(t0, PowerEventKind.boot, "12"),
            new(t0.AddHours(3), PowerEventKind.sleep, "42"),          // 22:00 → 01:00(다음 날로 넘어감)
            new(t0.AddHours(10), PowerEventKind.wake, "1"),
            new(t0.AddHours(11), PowerEventKind.shutdown, "13"),
            new(t0.AddHours(20), PowerEventKind.boot, "12"),          // 끝을 모르고 꺼짐
            new(t0.AddHours(30), PowerEventKind.boot, "12"),
            new(t0.AddHours(30).AddMinutes(1), PowerEventKind.unexpectedShutdown, "41"),
        };
        var now = t0.AddHours(32);
        var s = UsageHistoryReader.BuildSessions(events, now);
        Assert.Equal(4, s.Count);
        Assert.Equal(TimeSpan.FromHours(3), s[0].Duration);
        Assert.Equal(TimeSpan.FromHours(1), s[1].Duration);
        Assert.Null(s[2].End);
        Assert.Equal(PowerEventKind.unexpectedShutdown, s[2].EndedBy);
        Assert.True(s[3].Ongoing);
        var daily = UsageHistoryReader.Daily(s, now, 3);
        Assert.Equal(TimeSpan.FromHours(2), daily.Single(d => d.Date == new DateOnly(2026, 12, 1)).OnTime);
        // 12/2: 01:00까지 1시간 + 08:00~09:00 1시간 (끝 모르는 구간은 빼고) + 12/3 04:00 시작 구간은 12/3
        Assert.Equal(TimeSpan.FromHours(2), daily.Single(d => d.Date == new DateOnly(2026, 12, 2)).OnTime);
        Assert.Equal(TimeSpan.FromHours(2), daily.Single(d => d.Date == new DateOnly(2026, 12, 3)).OnTime);
    }

    [Fact]
    public void DnsClassification()
    {
        var gw = new[] { IPAddress.Parse("192.168.0.1") };
        Assert.Equal("Cloudflare", DnsChecker.Classify(IPAddress.Parse("1.1.1.1"), gw).Provider);
        Assert.Equal("KT", DnsChecker.Classify(IPAddress.Parse("168.126.63.1"), gw).Provider);
        Assert.StartsWith("공유기", DnsChecker.Classify(IPAddress.Parse("192.168.0.1"), gw).Kind);
        Assert.StartsWith("내부", DnsChecker.Classify(IPAddress.Parse("10.0.0.53"), gw).Kind);
        Assert.StartsWith("Windows 기본", DnsChecker.Classify(IPAddress.Parse("fec0:0:0:ffff::1"), gw).Kind);
        Assert.StartsWith("알 수 없는", DnsChecker.Classify(IPAddress.Parse("61.41.153.2"), gw).Kind);
    }

    [Fact]
    public void HostsParsingSkipsDefaults()
    {
        var e = DnsChecker.ParseHosts([
            "# Copyright (c) 1993-2009 Microsoft Corp.",
            "#      102.54.94.97     rhino.acme.com          # source server",
            "#	127.0.0.1       localhost",
            "127.0.0.1 localhost",
            "::1 localhost",
            "",
            "0.0.0.0 ads.example.com tracker.example.com # 차단",
            "203.0.113.5\tbank.example.com",
        ]);
        Assert.Equal(2, e.Count);
        Assert.Equal((7, "차단(접속 막음)"), (e[0].Line, e[0].Note));
        Assert.Equal(["ads.example.com", "tracker.example.com"], e[0].Names);
        Assert.Equal("다른 주소로 연결", e[1].Note);
    }

    [Fact]
    public void VideoFilterUsesExtensionsOnly()
    {
        Assert.True(MediaTypes.IsVideo("clip.MP4"));
        Assert.True(MediaTypes.IsVideo("movie.mkv"));
        Assert.False(MediaTypes.IsVideo("song.mp3"));
        Assert.False(MediaTypes.IsVideo("mp4"));
        Assert.True(new LargeFile { Id = "a", Path = @"C:\a.mov", Name = "a.mov", Size = 1 }.IsVideo);
    }

    [Fact]
    public void ThisPcReadersRunReadOnly()
    {
        var sys = SystemInfoReader.Read();
        Assert.StartsWith("Windows", sys.OsName);
        Assert.True(sys.RamBytes > 0);
        Assert.True(sys.LogicalProcessors > 0);
        var disks = DiskHealthReader.Read();
        Assert.Null(disks.Error);
        Assert.NotEmpty(disks.Disks);
        Assert.All(disks.Disks, d => Assert.True(d.PowerOnHours is not null || d.CountersNote is not null));
        Assert.Null(CrashHistoryReader.Read().Error);
        var usage = UsageHistoryReader.Read(7);
        Assert.Null(usage.Error);
        Assert.Equal(7, usage.Daily.Count);
        Assert.NotNull(DnsChecker.Read().HostsPath);
    }

    [Theory]
    [InlineData("startup")]
    [InlineData("tasks")]
    [InlineData("health")]
    [InlineData("sysinfo")]
    [InlineData("bsod")]
    [InlineData("uptime")]
    [InlineData("dns")]
    public void CliPcCareCommandsPrintJson(string command)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(0, Sweeply.Scan.Program.Run([command, "--json"], o, e));
        using var doc = System.Text.Json.JsonDocument.Parse(o.ToString());
        Assert.Equal(System.Text.Json.JsonValueKind.Object, doc.RootElement.ValueKind);
    }
}
