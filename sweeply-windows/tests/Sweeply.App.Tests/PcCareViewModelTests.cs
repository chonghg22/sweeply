using System.Text.RegularExpressions;
using Microsoft.Win32;
using Sweeply.App.Services;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using Sweeply.Core.PcCare;
using Sweeply.Core.Tests;

namespace Sweeply.App.Tests;

/// <summary>PC 관리 뷰모델(가짜 엔진). 바꿀 수 없는 항목은 엔진까지 가지 않고, 바꾼 뒤 '원래대로 되돌리기'가 그 기록으로 간다.</summary>
public class PcCareViewModelTests
{
    private static async Task<StartupViewModel> Startup(FakePcCare engine)
    {
        var vm = new StartupViewModel(engine);
        await vm.LoadAsync();
        Assert.Equal(PageState.Results, vm.State);
        return vm;
    }

    [Fact]
    public async Task StartupLockedItemsShowReasonAndNeverReachTheEngine()
    {
        var engine = new FakePcCare();
        var vm = await Startup(engine);
        var machine = vm.All.Single(e => e.Item.Source == StartupSource.machineRun);
        var once = vm.All.Single(e => e.Item.Source == StartupSource.userRunOnce);
        Assert.False(machine.CanToggle);
        Assert.Equal("관리자 필요", machine.LockTag);
        Assert.Contains("관리자 권한", machine.LockNote);
        Assert.False(once.CanToggle);
        Assert.Equal("한 번만 실행", once.LockTag);

        Assert.False(await vm.SetEnabledAsync(machine, false));
        Assert.False(await vm.SetEnabledAsync(once, false));
        Assert.Empty(engine.StartupCalls);
        Assert.Equal("neutral", vm.Notice!.Kind);
        Assert.Null(vm.Notice.UndoId);
    }

    [Fact]
    public async Task StartupToggleGoesThroughScanAndIdThenOffersUndo()
    {
        var engine = new FakePcCare();
        var vm = await Startup(engine);
        Assert.Equal((4, 3, 1, 2), (vm.Total, vm.OnCount, vm.OffCount, vm.LockedCount));
        Assert.False(vm.CanUndo);
        var discord = vm.All.Single(e => e.Name == "Discord");
        Assert.Null(discord.LockTag);

        Assert.True(await vm.SetEnabledAsync(discord, false));
        Assert.Equal([("userRun:Discord", false)], engine.StartupCalls);
        Assert.False(vm.All.Single(e => e.Name == "Discord").IsOn); // 다시 스캔한 값
        Assert.Equal("info", vm.Notice!.Kind);
        Assert.Contains("껐어요", vm.Notice.Title);
        Assert.Contains("다음에 PC를 켤 때부터", vm.Notice.Message);
        Assert.Equal(engine.Records[0].Id, vm.Notice.UndoId);
        Assert.True(vm.CanUndo);
        Assert.Contains("Discord", vm.UndoHint);
        Assert.Equal("2개 켜짐", vm.Badge);

        // 안내줄의 '원래대로 되돌리기'
        Assert.True(await vm.UndoAsync(vm.Notice.UndoId!), vm.Notice?.Message);
        Assert.Equal(["chg_0"], engine.UndoCalls);
        Assert.True(vm.All.Single(e => e.Name == "Discord").IsOn);
        Assert.Contains("원래대로 되돌렸어요", vm.Notice!.Title);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task HeaderUndoTakesTheLatestChange()
    {
        var engine = new FakePcCare();
        var vm = await Startup(engine);
        await vm.SetEnabledAsync(vm.All.Single(e => e.Name == "Discord"), false);
        await vm.SetEnabledAsync(vm.All.Single(e => e.Name == "Slack"), true); // 시작 폴더 바로 가기는 .lnk를 뗀 이름
        Assert.True(await vm.UndoLatestAsync());
        Assert.Equal(["chg_1"], engine.UndoCalls);
        Assert.False(vm.All.Single(e => e.Name == "Slack").IsOn);
    }

    [Fact]
    public async Task RefusedChangeShowsTheEngineReasonWithoutUndo()
    {
        var engine = new FakePcCare { RefuseWith = "그 사이 켬/끔 상태가 바뀜(다시 스캔하세요)" };
        var vm = await Startup(engine);
        Assert.False(await vm.SetEnabledAsync(vm.All.Single(e => e.Name == "Discord"), false));
        Assert.Equal("caution", vm.Notice!.Kind);
        Assert.Contains("그 사이", vm.Notice.Message);
        Assert.Null(vm.Notice.UndoId);
        Assert.True(vm.All.Single(e => e.Name == "Discord").IsOn);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task StartupFilters()
    {
        var vm = await Startup(new FakePcCare());
        vm.Filter = StartupFilter.Locked;
        Assert.Equal(["Realtek HD Audio", "Setup cleanup"], vm.Shown.Select(e => e.Name).Order());
        vm.Filter = StartupFilter.Off;
        Assert.Equal(["Slack"], vm.Shown.Select(e => e.Name));
        Assert.Equal(1, vm.Count(StartupFilter.Off));
    }

    [Fact]
    public async Task TasksLockSystemOtherUserAndAdminTasks()
    {
        var engine = new FakePcCare();
        var vm = new ScheduledTasksViewModel(engine);
        await vm.LoadAsync();
        Assert.Equal(PageState.Results, vm.State);
        Assert.Equal((3, 1, 1), (vm.AppCount, vm.SystemCount, vm.ToggleableCount));
        var tags = vm.All.ToDictionary(e => e.Name, e => e.LockTag);
        Assert.Null(tags["GoogleUpdateTaskUser"]);
        Assert.Equal("관리자 필요", tags["Updater"]);
        Assert.Equal("다른 사용자", tags["Backup"]);
        Assert.Equal("Windows 시스템", tags["ScheduledDefrag"]);
        Assert.DoesNotContain(vm.Shown, e => e.Task.IsSystem); // 기본은 앱 작업만
        vm.Filter = TaskFilter.Windows;
        Assert.Single(vm.Shown);

        foreach (var locked in vm.All.Where(e => !e.CanToggle).ToList())
            Assert.False(await vm.SetEnabledAsync(locked, false));
        Assert.Empty(engine.TaskCalls);

        Assert.True(await vm.SetEnabledAsync(vm.All.Single(e => e.Name == "GoogleUpdateTaskUser"), false));
        Assert.Equal([(@"\GoogleUpdateTaskUser", false)], engine.TaskCalls);
        Assert.Contains("지우지 않고", vm.Notice!.Message);
        Assert.True(await vm.UndoLatestAsync());
        Assert.True(vm.All.Single(e => e.Name == "GoogleUpdateTaskUser").IsOn);
    }

    [Fact]
    public async Task HealthShowsUnknownPowerOnHoursKindly()
    {
        var engine = new FakePcCare();
        var vm = new PcHealthViewModel(engine);
        await vm.LoadAsync();
        var d = Assert.Single(vm.Disks);
        Assert.Equal("ok", d.HealthKind);
        Assert.False(d.PowerOnKnown);
        Assert.Equal("알 수 없음", d.PowerOnText);
        Assert.Contains("관리자 권한", d.PowerOnNote);
        Assert.DoesNotContain("—", d.PowerOnNote);
        Assert.Null(vm.MaxPowerOnHours);
        Assert.Equal("1일 3시간", vm.SinceBootText);
        Assert.Equal(7, vm.Week.Count);

        engine.Disks = engine.Disks with { Disks = [engine.Disks.Disks[0] with { PowerOnHours = 1234, CountersNote = null, WearPercent = 2 }] };
        await vm.LoadAsync();
        Assert.Equal(1234, vm.MaxPowerOnHours);
        Assert.Equal("1,234시간 · 약 51일", vm.Disks[0].PowerOnText);
        Assert.Equal("2% 닳았어요", vm.Disks[0].WearText);
    }

    [Fact]
    public async Task CrashDnsAndSystemInfoAreReadOnlySummaries()
    {
        var engine = new FakePcCare();
        var crashes = new CrashHistoryViewModel(engine);
        await crashes.LoadAsync();
        Assert.Equal(1, crashes.CrashCount);
        Assert.Equal(1, crashes.UnexpectedCount);
        Assert.Contains("그래픽 드라이버", PcCareTexts.CrashHint(crashes.Latest!.Code));

        var dns = new DnsViewModel(engine);
        await dns.LoadAsync();
        Assert.Equal("ok", dns.Verdict);
        Assert.Contains("차단 항목", dns.VerdictText);
        Assert.Equal(2, dns.Servers.Count());

        var info = new SystemInfoViewModel(engine);
        await info.LoadAsync();
        Assert.DoesNotContain(info.Groups.SelectMany(g => g.Rows), r => string.IsNullOrWhiteSpace(r.Value));
        Assert.Contains(info.Groups, g => g.Group == "그래픽카드");
        Assert.Contains("RAM 16 GB", info.Short);
        Assert.Contains("[프로세서]", info.AsText);
    }

    [Fact]
    public void DnsRedirectIsFlaggedButNothingIsFixed()
    {
        var vm = new DnsViewModel(new FakePcCare());
        vm.Load(new DnsReport
        {
            ScannedAt = DateTimeOffset.Now, Adapters = [], HostsPath = "hosts",
            HostsEntries = [new(3, "203.0.113.5", ["bank.example.com"], "다른 주소로 연결")],
        });
        Assert.Equal("warn", vm.Verdict);
        Assert.Contains("다른 곳으로", vm.VerdictText);
    }

    [Fact]
    public void IsOnValueReadsJournalValues()
    {
        Assert.True(PcCareTexts.IsOnValue("absent"));
        Assert.True(PcCareTexts.IsOnValue("enabled"));
        Assert.True(PcCareTexts.IsOnValue("020000000000000000000000"));
        Assert.True(PcCareTexts.IsOnValue("060000000000000000000000"));
        Assert.False(PcCareTexts.IsOnValue("030000000000000000000000"));
        Assert.False(PcCareTexts.IsOnValue("disabled"));
        Assert.False(PcCareTexts.IsOnValue("zz"));
    }

    [Fact]
    public async Task HomeTilesUseRealValues()
    {
        var s = new AppServices
        {
            Engine = new FakeEngine(), Confirm = new FakeConfirm(false), Links = new NoLinks(), SettingsStore = new MemorySettings(),
            Updates = new FakeUpdates(null), PcCare = new FakePcCare(),
        };
        await s.WarmUpPcCareOnce();
        string Status(string key) => Sweeply.App.Views.HomeView.Status(Pages.Get(key), s).Text;
        Assert.Equal("4개 중 3개 켜져 있어요", Status("startup"));
        Assert.Equal("앱 작업 3개 · 켜진 것 3개", Status("tasks"));
        Assert.Equal("디스크 정상", Status("health"));
        Assert.StartsWith("1번 · 마지막", Status("bsod"));
        Assert.StartsWith("평소와 같아요", Status("dns"));
        Assert.Contains("RAM 16 GB", Status("sysinfo"));
        Assert.DoesNotContain(Pages.All, p => !p.Ready);
        Assert.Equal(("3개 켜짐", "muted"), Sweeply.App.Views.HomeView.TileBadge(Pages.Get("startup"), s));
        Assert.Equal(("1번", "bad"), Sweeply.App.Views.HomeView.TileBadge(Pages.Get("bsod"), s));
    }
}

/// <summary>큰 파일 찾기의 동영상 필터: 확장자로만 거르고, 숨긴 파일은 휴지통으로 옮길 것에서도 빠진다.</summary>
public class LargeFilesVideoFilterTests
{
    private const long MB = 1024 * 1024;

    [Fact]
    public async Task VideoOnlyHidesOtherFilesAndTheirSelection()
    {
        var engine = new FakeEngine
        {
            Large = new LargeFileScanResult
            {
                ScannedAt = DateTimeOffset.Now, Root = "%USERPROFILE%", MinimumSize = 0,
                Files =
                [
                    new() { Id = @"%USERPROFILE%\Downloads\a.iso", Path = @"C:\Users\시험\Downloads\a.iso", Name = "a.iso", Size = 900 * MB },
                    new() { Id = @"%USERPROFILE%\Videos\b.MP4", Path = @"C:\Users\시험\Videos\b.MP4", Name = "b.MP4", Size = 800 * MB },
                    new() { Id = @"%USERPROFILE%\Videos\c.mkv", Path = @"C:\Users\시험\Videos\c.mkv", Name = "c.mkv", Size = 120 * MB },
                ],
            },
        };
        var confirm = new FakeConfirm(true);
        var vm = new LargeFilesViewModel(engine, confirm) { OtherDrives = () => [] };
        await vm.ScanAsync();
        vm.ThresholdIndex = 0;
        Assert.Equal(2, vm.VideoCount);
        foreach (var f in vm.Files) f.IsSelected = true;
        Assert.Equal(3, vm.SelectedCount);

        vm.VideoOnly = true;
        Assert.Equal(["b.MP4", "c.mkv"], vm.Files.Select(f => f.Name));
        Assert.Equal(2, vm.SelectedCount);
        Assert.True(await vm.RequestTrashAsync());
        Assert.Equal([@"%USERPROFILE%\Videos\b.MP4", @"%USERPROFILE%\Videos\c.mkv"], engine.Trashed.Single().Order());

        await vm.ScanAsync();
        vm.ThresholdIndex = 1; // 500 MB 이상: 동영상은 b 하나
        Assert.Equal(1, vm.VideoCount);
        Assert.Equal(["b.MP4"], vm.Files.Select(f => f.Name));
        vm.VideoOnly = false;
        Assert.Equal(2, vm.Files.Count);
    }
}

/// <summary>
/// 실제 엔진(CorePcCare)을 가짜 뿌리로 돌린다: <c>HKCU\Software\SweeplyTests\&lt;id&gt;</c> 아래 가짜 Run · StartupApproved 키와
/// 작업 스케줄러 <c>\SweeplyTests\&lt;id&gt;</c> 폴더의 시험 작업. 실제 시작 프로그램 · 예약 작업은 건드리지 않는다.
/// </summary>
public class PcCareFakeRootTests
{
    [Fact]
    public async Task StartupSwitchWritesOnlyStartupApprovedAndUndoRestores()
    {
        using var fake = new FakeStartupRoots();
        fake.Value(@"User\CurrentVersion\Run", "Lumen Notes", @"C:\Program Files\Lumen\lumen.exe --tray");
        fake.Value(@"Machine\CurrentVersion\Run", "Vendor Agent", @"C:\Program Files\Vendor\agent.exe");
        fake.Key(@"User\CurrentVersion\Explorer\StartupApproved"); // 실제 PC처럼 Explorer가 만들어 둔 키(엔진은 그 아래 Run만 만든다)
        var engine = new CorePcCare(fake.Roots, journal: fake.Journal);
        var vm = new StartupViewModel(engine);
        await vm.LoadAsync();
        var lumen = vm.All.Single(e => e.Name == "Lumen Notes");
        var vendor = vm.All.Single(e => e.Name == "Vendor Agent");
        Assert.True(lumen.CanToggle);
        Assert.False(vendor.CanToggle);
        Assert.Equal("관리자 필요", vendor.LockTag);

        Assert.True(await vm.SetEnabledAsync(lumen, false), vm.Notice?.Message);
        Assert.Equal(0x03, fake.Approved(@"User\CurrentVersion\Explorer\StartupApproved\Run", "Lumen Notes")![0]);
        Assert.Equal(@"C:\Program Files\Lumen\lumen.exe --tray", fake.Get(@"User\CurrentVersion\Run", "Lumen Notes")); // Run 값은 그대로
        Assert.False(vm.All.Single(e => e.Name == "Lumen Notes").IsOn);
        Assert.NotNull(vm.Notice!.UndoId);

        // 화면이 막는 항목을 엔진에 바로 보내도 엔진이 거부한다(모든 사용자 항목)
        var refused = engine.SetStartupEnabled(vm.Result!, vendor.Item.Id, false);
        Assert.False(refused.Changed);
        Assert.Null(fake.Approved(@"Machine\CurrentVersion\Explorer\StartupApproved\Run", "Vendor Agent"));

        Assert.True(await vm.UndoAsync(vm.Notice.UndoId!), vm.Notice?.Message);
        Assert.Equal(0x02, fake.Approved(@"User\CurrentVersion\Explorer\StartupApproved\Run", "Lumen Notes")![0]);
        Assert.True(vm.All.Single(e => e.Name == "Lumen Notes").IsOn);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task TaskSwitchDisablesWithoutDeletingAndUndoRestores()
    {
        using var folder = new FakeTasks();
        string path = folder.Create("Lumen Updater");
        var engine = new CorePcCare(taskRoot: folder.Folder, journal: folder.Journal);
        var vm = new ScheduledTasksViewModel(engine);
        await vm.LoadAsync();
        Assert.Equal(PageState.Results, vm.State);
        var entry = vm.All.Single(e => e.Task.Path == path);
        Assert.True(entry.CanToggle, entry.LockNote);

        Assert.True(await vm.SetEnabledAsync(entry, false), vm.Notice?.Message);
        Assert.False(folder.Enabled(path));
        Assert.NotNull(vm.All.SingleOrDefault(e => e.Task.Path == path)); // 지우지 않았다
        Assert.True(await vm.UndoLatestAsync());
        Assert.True(folder.Enabled(path));
    }

    private sealed class FakeStartupRoots : IDisposable
    {
        private readonly TempArea _temp = new();
        public string RegRoot { get; } = @"Software\SweeplyTests\App-" + Guid.NewGuid().ToString("N")[..10];
        public StartupRoots Roots { get; }
        public ChangeJournal Journal { get; }

        public FakeStartupRoots()
        {
            Roots = new StartupRoots
            {
                User = new(RegistryHive.CurrentUser, RegRoot + @"\User\CurrentVersion"),
                Machine = new(RegistryHive.CurrentUser, RegRoot + @"\Machine\CurrentVersion"),
                Machine32 = new(RegistryHive.CurrentUser, RegRoot + @"\Machine32\CurrentVersion"),
                UserStartupFolder = _temp.Dir("UserStartup"),
                CommonStartupFolder = _temp.Dir("CommonStartup"),
            };
            Journal = new ChangeJournal(Path.Combine(_temp.Base, "journal", "pc-care.jsonl"));
        }

        public void Value(string key, string name, string value)
        {
            using var k = Registry.CurrentUser.CreateSubKey(RegRoot + "\\" + key);
            k.SetValue(name, value);
        }

        public void Key(string key) => Registry.CurrentUser.CreateSubKey(RegRoot + "\\" + key).Dispose();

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
            _temp.Dispose();
        }
    }

    private sealed class FakeTasks : IDisposable
    {
        private readonly dynamic _service;
        private readonly TempArea _temp = new();
        public string Name { get; } = "App-" + Guid.NewGuid().ToString("N")[..10];
        public string Folder => @"\SweeplyTests\" + Name;
        public ChangeJournal Journal { get; }

        public FakeTasks()
        {
            _service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            _service.Connect();
            _service.GetFolder("\\").CreateFolder(Folder.TrimStart('\\'));
            Journal = new ChangeJournal(Path.Combine(_temp.Base, "journal", "pc-care.jsonl"));
        }

        public string Create(string name)
        {
            string xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo><Author>Sweeply tests</Author></RegistrationInfo>
                  <Triggers><TimeTrigger><StartBoundary>2099-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>
                  <Settings><Enabled>true</Enabled></Settings>
                  <Actions><Exec><Command>%windir%\system32\cmd.exe</Command><Arguments>/c exit 0</Arguments></Exec></Actions>
                </Task>
                """;
            dynamic t = _service.GetFolder(Folder).RegisterTask(name, xml, 6, null, null, 3);
            return (string)t.Path;
        }

        public bool Enabled(string path) => (bool)_service.GetFolder("\\").GetTask(path).Enabled;

        public void Dispose()
        {
            dynamic f = _service.GetFolder(Folder);
            foreach (dynamic t in f.GetTasks(1)) { try { f.DeleteTask(t.Name, 0); } catch (Exception) { } }
            try { _service.GetFolder(@"\SweeplyTests").DeleteFolder(Name, 0); } catch (Exception) { }
            try { _service.GetFolder("\\").DeleteFolder("SweeplyTests", 0); } catch (Exception) { }
            _temp.Dispose();
        }
    }
}

/// <summary>PC 관리 쓰기 경로 규칙: 앱은 엔진 입구 한 곳으로만, AI 도구(MCP)와 읽기 전용 화면은 바꾸는 입구를 쓰지 않는다.</summary>
public class PcCareSourceRulesTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sweeply.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static IEnumerable<(string Rel, string Text)> Sources(string sub) =>
        Directory.EnumerateFiles(Path.Combine(Root(), sub), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(f => (Path.GetRelativePath(Path.Combine(Root(), sub), f).Replace('\\', '/'), File.ReadAllText(f)));

    [Fact]
    public void OnlyTheAppEngineAdapterCallsTheCoreManagers()
    {
        var hits = Sources(Path.Combine("src", "Sweeply.App")).Where(s => Regex.IsMatch(s.Text, @"\b(StartupManager|ScheduledTaskManager|StartupSwitch|PutEnabled|ChangeJournal\.Default)\b")).Select(s => s.Rel).ToList();
        Assert.Equal(["Services/PcCare.cs"], hits);
    }

    [Fact]
    public void McpDoesNotExposePcCareWrites()
    {
        foreach (var (rel, text) in Sources(Path.Combine("src", "Sweeply.Mcp")))
            foreach (var api in new[] { "StartupManager", "ScheduledTaskManager", "SetEnabled", "StartupSwitch", "PutEnabled", "IPcCareEngine", "CorePcCare", "ChangeJournal", ".Undo(" })
                Assert.False(text.Contains(api, StringComparison.Ordinal), $"{rel}: {api}");
    }

    [Fact]
    public void ReadOnlyScreensHaveNoWritePath()
    {
        // PC 상태 · 블루스크린 · DNS · 시스템 정보 화면과 뷰모델은 엔진의 바꾸는 입구를 부르지 않는다(hosts 고치기 단추 없음)
        var views = Sources(Path.Combine("src", "Sweeply.App")).Single(s => s.Rel == "Views/ReportPages.cs").Text;
        foreach (var api in new[] { "SetStartupEnabled", "SetTaskEnabled", "Undo", "SetEnabledAsync", "File.", "Registry" })
            Assert.DoesNotContain(api, views);
        var vms = Sources(Path.Combine("src", "Sweeply.App")).Single(s => s.Rel == "ViewModels/PcCareViewModels.cs").Text;
        foreach (var cls in new[] { "PcHealthViewModel", "CrashHistoryViewModel", "DnsViewModel", "SystemInfoViewModel" })
        {
            int start = vms.IndexOf($"public sealed class {cls}", StringComparison.Ordinal);
            int end = vms.IndexOf("\n}", start, StringComparison.Ordinal);
            string body = vms[start..end];
            Assert.DoesNotContain("Set", Regex.Replace(body, @"\bSet(\w*)Text\b|Sizes|Reset", ""));
            Assert.DoesNotContain("Undo", body);
        }
        // 엔진 입구에서 바꾸는 메서드는 시작 프로그램 · 예약 작업 켬/끔과 되돌리기 셋뿐
        var writes = typeof(IPcCareEngine).GetMethods().Select(m => m.Name).Where(n => !n.StartsWith("Scan", StringComparison.Ordinal) && !n.StartsWith("Read", StringComparison.Ordinal) && n != "Undoable").Order().ToList();
        Assert.Equal(["SetStartupEnabled", "SetTaskEnabled", "Undo"], writes);
    }
}
