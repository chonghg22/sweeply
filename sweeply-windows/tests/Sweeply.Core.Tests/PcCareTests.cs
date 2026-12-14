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

    private static void ForgeStartup(FakeStartup f, string target, string valueName, string before, string after, string id = "chg_s", bool done = true)
    {
        var r = new ChangeRecord
        {
            Id = id, At = DateTimeOffset.Now, Kind = ChangeKind.startup, Target = target, Display = valueName,
            Location = "HKCU\\" + f.RegRoot + "\\" + UserApproved, ValueName = valueName, Before = before, After = after,
        };
        f.Journal.Append(r);
        if (done) f.Journal.Append(r with { Status = "done" });
    }

    [Fact]
    public void ForgedStartupRecordsFailSafely()
    {
        using var f = Seed();
        var off = StartupApprovedValue.ToHex(StartupApprovedValue.Disabled(DateTimeOffset.Now));
        f.Value(UserApproved, "Alpha", StartupApprovedValue.FromHex(off)!, RegistryValueKind.Binary);
        var mgr = new StartupManager(f.Journal);
        // 원래 값이 16진이 아님 → 예외 없이 거부
        ForgeStartup(f, "userRun:Alpha", "Alpha", before: "zz-not-hex", after: off, id: "chg_hex");
        Assert.Contains("손상", mgr.Undo("chg_hex", f.Roots).Reason);
        // 기록의 값 이름을 다른 값으로 바꿔도 그 값에 쓰지 않는다
        ForgeStartup(f, "userRun:Alpha", "Evil", before: "absent", after: off, id: "chg_name");
        Assert.Contains("이름", mgr.Undo("chg_name", f.Roots).Reason);
        Assert.Null(f.Approved(UserApproved, "Evil"));
        Assert.Equal(off, StartupApprovedValue.ToHex(f.Approved(UserApproved, "Alpha")));
        // 관리자 항목을 가리키는 기록
        ForgeStartup(f, "machineRun:MachineApp", "MachineApp", before: "absent", after: "absent", id: "chg_m");
        Assert.False(mgr.Undo("chg_m", f.Roots).Changed);
    }

    [Fact]
    public void UndoWritesTheScannedValueName()
    {
        using var f = Seed();
        var mgr = new StartupManager(f.Journal);
        var scan = new StartupScanner(f.Roots).Scan();
        var off = mgr.SetEnabled(scan, "userRun:Alpha", false);
        // 대소문자만 다른 이름으로 기록이 바뀌어도 실제 값 이름(Alpha)에 쓴다
        var rec = f.Journal.Undoable().Single();
        f.Journal.Append(rec with { ValueName = "ALPHA" });
        Assert.True(mgr.Undo(off.ChangeId!, f.Roots).Changed);
        using var k = Registry.CurrentUser.OpenSubKey(f.RegRoot + "\\" + UserApproved)!;
        Assert.Equal(["Alpha", "Beta"], k.GetValueNames().Order(StringComparer.Ordinal));
        Assert.Equal(StartupApprovedValue.Enabled(), (byte[])k.GetValue("Alpha")!);
    }

    [Fact]
    public void PendingStartupRecordIsReconciledSoItCanBeUndone()
    {
        using var f = Seed();
        var off = StartupApprovedValue.Disabled(DateTimeOffset.Now);
        f.Value(UserApproved, "Alpha", off, RegistryValueKind.Binary);
        ForgeStartup(f, "userRun:Alpha", "Alpha", before: "absent", after: StartupApprovedValue.ToHex(off), id: "chg_p", done: false);
        ForgeStartup(f, "userRun:Beta", "Beta", before: "absent", after: "020000000000000000000000", id: "chg_q", done: false); // 지금 값이 기록의 어느 쪽도 아님 → 그대로 둠
        Assert.Empty(f.Journal.Undoable());
        var mgr = new StartupManager(f.Journal);
        Assert.Equal(1, mgr.Reconcile(f.Roots));
        Assert.Equal("chg_p", Assert.Single(f.Journal.Undoable()).Id);
        Assert.True(mgr.Undo("chg_p", f.Roots).Changed);
        Assert.Equal(StartupApprovedValue.Enabled(), f.Approved(UserApproved, "Alpha"));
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

    public string Create(string name, string folder = "", bool enabled = true, string? principal = null, int logonType = 3)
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
              {(principal is null ? "" : $"<Principals><Principal id=\"Author\">{principal}</Principal></Principals>")}
              <Settings><Enabled>{(enabled ? "true" : "false")}</Enabled><Hidden>true</Hidden></Settings>
              <Actions{(principal is null ? "" : " Context=\"Author\"")}><Exec><Command>%windir%\system32\cmd.exe</Command><Arguments>/c exit 0</Arguments></Exec></Actions>
            </Task>
            """;
        dynamic t = f.RegisterTask(name, xml, 6, null, null, logonType);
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

    private static void Forge(ChangeJournal j, string target, string before = "disabled", string after = "enabled", string id = "chg_forged")
    {
        var r = new ChangeRecord { Id = id, At = DateTimeOffset.Now, Kind = ChangeKind.scheduledTask, Target = target, Display = "x", Location = target, Before = before, After = after };
        j.Append(r);
        j.Append(r with { Status = "done" });
    }

    [Theory]
    [InlineData(@"Microsoft\Windows\Defrag\ScheduledDefrag")]           // 상대 경로 — GetTask가 \Microsoft\…로 해석한다
    [InlineData(@"\MICROSOFT\Windows\Defrag\ScheduledDefrag")]          // 대소문자 변형
    [InlineData(@"\microsoft\windows\defrag\scheduleddefrag")]
    [InlineData(@"\SweeplyTests\..\Microsoft\Windows\Defrag\ScheduledDefrag")]
    [InlineData(@"\\Microsoft\Windows\Defrag\ScheduledDefrag")]
    [InlineData(@"/Microsoft/Windows/Defrag/ScheduledDefrag")]
    public void ForgedUndoRecordsForSystemTasksAreRefused(string target)
    {
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        Forge(journal, target);
        var r = new ScheduledTaskManager(journal).Undo("chg_forged");
        Assert.False(r.Changed);
        Assert.True(r.Reason!.Contains("시스템") || r.Reason.Contains("경로"), r.Reason);
        Assert.Single(journal.Undoable()); // 새 기록을 남기지 않았다
    }

    [Fact]
    public void ForgedUndoRecordWithInjectedSystemPrefixIsRefusedByOpenedPath()
    {
        using var tf = new FakeTaskFolder();
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        string sys = tf.Create("Sys", folder: "Microsoft");
        tf.SetEnabled(sys, false);
        // 기록은 대문자로 바꾼 경로 — 연 작업의 실제 경로(대소문자 무시)로 시스템 폴더 아래인지 다시 본다
        Forge(journal, sys.ToUpperInvariant());
        var r = new ScheduledTaskManager(journal).Undo("chg_forged", systemPrefix: tf.Folder + @"\Microsoft\");
        Assert.Contains("시스템", r.Reason);
        Assert.False(tf.Enabled(sys));
        // 손상된 상태 값
        Forge(journal, sys, before: "on", after: "off", id: "chg_bad");
        Assert.Contains("손상", new ScheduledTaskManager(journal).Undo("chg_bad").Reason);
    }

    [Fact]
    public void ForgedScanWithCaseVariantOfSystemTaskIsRefused()
    {
        using var tf = new FakeTaskFolder();
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        string sys = tf.Create("Sys", folder: "Microsoft");
        string prefix = tf.Folder + @"\Microsoft\";
        var real = new ScheduledTaskScanner(tf.Folder, prefix).Scan();
        var item = real.Task(sys)!;
        // 결과 객체를 위조: 경로를 소문자로 바꾸고 시스템 표시를 지움
        string lower = tf.Folder + @"\microsoft\Sys".ToLowerInvariant().Replace("\\microsoft\\sys", "\\microsoft\\sys");
        // 시스템 폴더 표시(SystemPrefix)는 internal이라 결과를 받는 쪽이 바꿀 수 없다 — 경로 · 표시만 꾸민다
        var forged = real with
        {
            Tasks = [item with { Id = tf.Folder + @"\microsoft\sys", Path = tf.Folder + @"\microsoft\sys", IsSystem = false, CanToggle = true }],
        };
        var r = new ScheduledTaskManager(journal).SetEnabled(forged, tf.Folder + @"\microsoft\sys", false);
        Assert.False(r.Changed);
        Assert.True(tf.Enabled(sys));
        Assert.Empty(journal.Undoable());
    }

    [Fact]
    public void ForgedScanClaimingToggleableForeignTaskIsRefused()
    {
        // 실제 \Microsoft\ 작업(SYSTEM 계정)을 사용자 작업처럼 꾸민 결과 — 연 작업의 실제 경로 · 계정으로 거부
        var real = new ScheduledTaskScanner().Scan();
        var sys = real.Tasks.First(t => t.Path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase));
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        string fake = sys.Path.ToUpperInvariant();
        var forged = real with { Tasks = [sys with { Id = fake, Path = fake, IsSystem = false, CanToggle = true }], SystemPrefix = @"\NotThere\" };
        var r = new ScheduledTaskManager(journal).SetEnabled(forged, fake, !sys.Enabled);
        Assert.False(r.Changed);
        Assert.False(File.Exists(journal.FilePath));
    }

    [Fact]
    public void OwnershipRequiresCurrentUserSidWithoutHighestOrGroup()
    {
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        var sid = me.User!;
        string name = me.Name;
        Assert.True(TaskOwnership.Check(new(sid.Value, null, null, "InteractiveToken"), sid).Mine);
        Assert.True(TaskOwnership.Check(new(name, null, "LeastPrivilege", null), sid).Mine);          // 이름도 SID로 풀어 비교
        Assert.True(TaskOwnership.Check(new(name.ToUpperInvariant(), null, null, null), sid).Mine);   // 계정 이름 대소문자
        Assert.Contains("최고 권한", TaskOwnership.Check(new(sid.Value, null, "HighestAvailable", null), sid).Reason);
        Assert.Contains("그룹", TaskOwnership.Check(new(null, "S-1-5-32-545", null, "Group"), sid).Reason);
        Assert.Contains("그룹", TaskOwnership.Check(new(sid.Value, "S-1-5-32-544", null, null), sid).Reason);
        Assert.Contains("시스템", TaskOwnership.Check(new("S-1-5-18", null, "HighestAvailable", "ServiceAccount"), sid).Reason);
        Assert.Contains("시스템", TaskOwnership.Check(new("NT AUTHORITY\\SYSTEM", null, null, null), sid).Reason);
        Assert.Contains("다른 사용자", TaskOwnership.Check(new("S-1-5-21-1-2-3-1001", null, null, "InteractiveToken"), sid).Reason);
        Assert.Contains("서비스 계정", TaskOwnership.Check(new(sid.Value, null, null, "ServiceAccount"), sid).Reason);
        Assert.Contains("알 수 없", TaskOwnership.Check(new(null, null, null, null), sid).Reason);
        Assert.Contains("알 수 없", TaskOwnership.Check(new("no-such-user-zz9", null, null, null), sid).Reason);
        Assert.False(TaskOwnership.Check(new(sid.Value, null, null, null), null).Mine);
    }

    [Fact]
    public void TaskPrincipalIsReadFromXmlByActionContext()
    {
        var d = TaskXml.Parse("""
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Principals>
                <Principal id="Other"><UserId>S-1-5-21-9</UserId></Principal>
                <Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel><LogonType>ServiceAccount</LogonType></Principal>
              </Principals>
              <Actions Context="Author"><Exec><Command>x.exe</Command></Exec></Actions>
            </Task>
            """);
        Assert.Equal(new TaskPrincipalInfo("S-1-5-18", null, "HighestAvailable", "ServiceAccount"), d.Principal);
    }

    [Fact]
    public void TasksOfOtherPrincipalsAreShownButNotToggled()
    {
        // 최고 권한 · 그룹 작업은 관리자만 등록할 수 있다(CI 러너). 일반 사용자 PC에서는 건너뛴다.
        using var tf = new FakeTaskFolder();
        string high, group;
        try
        {
            high = tf.Create("High", principal: $"<UserId>{System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value}</UserId><RunLevel>HighestAvailable</RunLevel><LogonType>InteractiveToken</LogonType>");
            group = tf.Create("Group", principal: "<GroupId>S-1-5-32-545</GroupId>", logonType: 4);
        }
        catch (UnauthorizedAccessException) when (Environment.GetEnvironmentVariable("SWEEPLY_REQUIRE_ADMIN_TASKS") != "1")
        {
            Assert.Skip("관리자 권한이 없어 최고 권한 · 그룹 작업을 만들 수 없음");
            return;
        }
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        var scan = new ScheduledTaskScanner(tf.Folder).Scan();
        var mgr = new ScheduledTaskManager(journal);
        foreach (var (path, word) in new[] { (high, "최고 권한"), (group, "그룹") })
        {
            var t = scan.Task(path)!;
            Assert.False(t.CanToggle);
            Assert.False(t.OwnedByCurrentUser);
            Assert.Contains(word, t.Note);
            Assert.Contains(word, mgr.SetEnabled(scan, path, false).Reason);
            // 결과 객체를 꾸며도 연 작업의 실행 계정으로 다시 거부
            var forged = scan with { Tasks = [t with { CanToggle = true, OwnedByCurrentUser = true, Note = null }] };
            Assert.Contains(word, mgr.SetEnabled(forged, path, false).Reason);
            Assert.True(tf.Enabled(path));
        }
        Assert.False(File.Exists(journal.FilePath));
    }

    [Fact]
    public void PendingTaskRecordIsReconciledSoItCanBeUndone()
    {
        using var tf = new FakeTaskFolder();
        using var temp = new TempArea();
        var journal = new ChangeJournal(Path.Combine(temp.Base, "j.jsonl"));
        string path = tf.Create("Alpha");
        tf.SetEnabled(path, false);
        // 바꾼 뒤 done 줄을 못 쓴 상황
        journal.Append(new ChangeRecord { Id = "chg_pending", At = DateTimeOffset.Now, Kind = ChangeKind.scheduledTask, Target = path, Display = "Alpha", Location = path, Before = "enabled", After = "disabled" });
        Assert.Empty(journal.Undoable());
        var mgr = new ScheduledTaskManager(journal);
        Assert.Equal(1, mgr.Reconcile());
        Assert.Single(journal.Undoable());
        Assert.True(mgr.Undo("chg_pending").Changed);
        Assert.True(tf.Enabled(path));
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
