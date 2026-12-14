using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.Core;

namespace Sweeply.App.Tests;

/// <summary>확인 창 대신: 받은 계획을 적어 두고 정해 둔 답을 돌려준다.</summary>
internal sealed class FakeConfirm(bool answer) : IConfirmService
{
    public bool Answer { get; set; } = answer;
    public List<CleanPlan> CleanPlans { get; } = [];
    public List<TrashPlan> TrashPlans { get; } = [];

    public Task<bool> ConfirmCleanAsync(CleanPlan plan)
    {
        CleanPlans.Add(plan);
        return Task.FromResult(Answer);
    }

    public Task<bool> ConfirmTrashAsync(TrashPlan plan)
    {
        TrashPlans.Add(plan);
        return Task.FromResult(Answer);
    }
}

/// <summary>파일 시스템을 쓰지 않는 엔진. 받은 호출을 적어 둔다.</summary>
internal sealed class FakeEngine : ISweeplyEngine
{
    public JunkScanResult Junk { get; set; } = new() { ScannedAt = DateTimeOffset.Now, Items = [] };
    public LargeFileScanResult Large { get; set; } = new() { ScannedAt = DateTimeOffset.Now, Root = "%USERPROFILE%", MinimumSize = 0, Files = [] };
    public Exception? ScanError { get; set; }
    public List<IReadOnlySet<string>> Cleaned { get; } = [];
    public List<IReadOnlySet<string>> Trashed { get; } = [];
    public long LastMinimumSize { get; private set; }
    public string ProfilePath => @"C:\Users\시험";

    public JunkScanResult ScanJunk(Func<bool> isCancelled)
    {
        if (ScanError is not null) throw ScanError;
        return Junk;
    }

    public CleanReport Clean(IReadOnlySet<string> itemIds, JunkScanResult result, Func<bool> isCancelled)
    {
        Cleaned.Add(itemIds);
        var r = new CleanReport { ProcessedCount = itemIds.Count, FreedBytes = result.Items.Where(i => itemIds.Contains(i.Id)).Sum(i => i.Size) };
        r.SkippedItems.Add(new("a", "사용 중"));
        r.SkippedItems.Add(new("b", "사용 중"));
        r.SkippedItems.Add(new("c", "권한 없음"));
        return r;
    }

    public LargeFileScanResult ScanLargeFiles(long minimumSize, Func<bool> isCancelled)
    {
        LastMinimumSize = minimumSize;
        return Large;
    }

    public CleanReport MoveToRecycleBin(IReadOnlySet<string> fileIds, LargeFileScanResult result, Func<bool> isCancelled)
    {
        Trashed.Add(fileIds);
        return new CleanReport { ProcessedCount = fileIds.Count, TrashedBytes = result.Files.Where(f => fileIds.Contains(f.Id)).Sum(f => f.Size) };
    }

    public static JunkItem Item(JunkCategory c, string key, long size, Safety safety = Safety.safe) => new()
    {
        Id = $"{c}:{key}",
        Category = c,
        Name = key,
        DisplayPath = key,
        Safety = safety,
        Size = size,
        FileCount = 1,
        Targets = safety == Safety.infoOnly || c == JunkCategory.recycleBin ? [] : [@"C:\x\" + key],
        Root = safety == Safety.infoOnly ? null : @"C:\x",
    };
}

internal sealed class MemorySettings : ISettingsStore
{
    public AppSettings Value { get; set; } = new();
    public int Saves { get; private set; }
    public AppSettings Load() => Value;

    public void Save(AppSettings settings)
    {
        Value = settings;
        Saves++;
    }
}

internal sealed class FakeUpdates(string? version) : IUpdateSource
{
    public int Calls { get; private set; }

    public Task<ReleaseInfo?> LatestAsync(CancellationToken cancel)
    {
        Calls++;
        return Task.FromResult(version is null ? null : new ReleaseInfo(version, new Uri("https://github.com/chonghg22/sweeply/releases/tag/" + version)));
    }
}

internal sealed class ThrowingUpdates : IUpdateSource
{
    // 응답 모양이 이상할 때 GetString()이 던지는 것과 같은 예외
    public Task<ReleaseInfo?> LatestAsync(CancellationToken cancel) => throw new InvalidOperationException("tag_name이 문자열이 아님");
}

internal sealed class NoLinks : ISystemLinks
{
    public void OpenStorageSettings() { }
    public void Open(Uri uri) { }
}

/// <summary>
/// PC 관리 가짜 엔진: 레지스트리 · 작업 스케줄러 · WMI를 건드리지 않는다. 바꾸기 요청을 적어 두고, 정해 둔 결과를 돌려준다.
/// 켬/끔이 성공하면 들고 있는 스캔 결과의 그 항목 상태를 바꾸고 되돌리기 기록을 하나 만든다.
/// </summary>
internal sealed class FakePcCare : Sweeply.App.Services.IPcCareEngine
{
    public List<(string Id, bool Enable)> StartupCalls { get; } = [];
    public List<(string Id, bool Enable)> TaskCalls { get; } = [];
    public List<string> UndoCalls { get; } = [];
    public string? RefuseWith { get; set; }
    public List<Sweeply.Core.PcCare.ChangeRecord> Records { get; } = [];

    public List<Sweeply.Core.PcCare.StartupItem> StartupItems { get; set; } =
    [
        Startup("Discord", Sweeply.Core.PcCare.StartupSource.userRun),
        Startup("Slack.lnk", Sweeply.Core.PcCare.StartupSource.userStartupFolder, Sweeply.Core.PcCare.StartupState.disabled),
        Startup("Realtek HD Audio", Sweeply.Core.PcCare.StartupSource.machineRun),
        Startup("Setup cleanup", Sweeply.Core.PcCare.StartupSource.userRunOnce, Sweeply.Core.PcCare.StartupState.notApplicable),
    ];

    public List<Sweeply.Core.PcCare.ScheduledTaskItem> TaskItems { get; set; } =
    [
        Task(@"\GoogleUpdateTaskUser", owned: true),
        Task(@"\Vendor\Updater", owned: false, note: "최고 권한으로 실행되는 작업 — 관리자 필요(바꾸지 않습니다)."),
        Task(@"\Other\Backup", owned: false, note: "다른 사용자의 작업 — 바꾸지 않습니다."),
        Task(@"\Microsoft\Windows\Defrag\ScheduledDefrag", owned: false, system: true),
    ];

    public Sweeply.Core.PcCare.DiskHealthReport Disks { get; set; } = new()
    {
        ScannedAt = DateTimeOffset.Now,
        Disks =
        [
            new() { DeviceId = "0", Name = "Samsung SSD 980 1TB", MediaType = "SSD", BusType = "NVMe", SizeBytes = 1_000_204_886_016, Health = "정상",
                CountersNote = "알 수 없음 — 전원 켜진 시간 · 마모는 관리자 권한이 있어야 읽을 수 있습니다." },
        ],
    };

    public static Sweeply.Core.PcCare.StartupItem Startup(string name, Sweeply.Core.PcCare.StartupSource source,
        Sweeply.Core.PcCare.StartupState state = Sweeply.Core.PcCare.StartupState.enabledByDefault)
    {
        bool machine = source is Sweeply.Core.PcCare.StartupSource.machineRun or Sweeply.Core.PcCare.StartupSource.machineRun32 or Sweeply.Core.PcCare.StartupSource.commonStartupFolder;
        bool once = state == Sweeply.Core.PcCare.StartupState.notApplicable;
        return new()
        {
            Id = $"{source}:{name}", Name = name, Source = source, Location = "fake", Command = $@"C:\Apps\{name}.exe", TargetPath = $@"C:\Apps\{name}.exe",
            TargetExists = true, Publisher = name + " Inc.", State = state, RequiresAdmin = machine, CanToggle = !machine && !once,
        };
    }

    public static Sweeply.Core.PcCare.ScheduledTaskItem Task(string path, bool owned, bool system = false, string? note = null, bool enabled = true) => new()
    {
        Id = path, Path = path, Name = path[(path.LastIndexOf('\\') + 1)..], Folder = path[..Math.Max(1, path.LastIndexOf('\\'))], Enabled = enabled,
        State = enabled ? "ready" : "disabled", IsSystem = system, OwnedByCurrentUser = owned, CanToggle = owned && !system,
        Note = system ? "Windows 시스템 작업 — 끄지 않습니다." : note, Triggers = ["로그온할 때(모든 사용자)"],
    };

    private Sweeply.Core.PcCare.ChangeOutcome Change(Sweeply.Core.PcCare.ChangeKind kind, string id, string display, bool enable, Action apply)
    {
        if (RefuseWith is { } why) return Sweeply.Core.PcCare.ChangeOutcome.Refused(why);
        apply();
        var r = new Sweeply.Core.PcCare.ChangeRecord
        {
            Id = "chg_" + Records.Count, At = DateTimeOffset.Now.AddSeconds(Records.Count), Kind = kind, Target = id, Display = display,
            Before = kind == Sweeply.Core.PcCare.ChangeKind.startup ? (enable ? "030000000000000000000000" : "absent") : (enable ? "disabled" : "enabled"),
            After = kind == Sweeply.Core.PcCare.ChangeKind.startup ? (enable ? "020000000000000000000000" : "030000000000000000000000") : (enable ? "enabled" : "disabled"),
            Status = "done",
        };
        Records.Insert(0, r);
        return new(true, null, r.Id);
    }

    public Sweeply.Core.PcCare.StartupScanResult ScanStartup() => new() { ScannedAt = DateTimeOffset.Now, Items = StartupItems.ToList() };

    public Sweeply.Core.PcCare.ChangeOutcome SetStartupEnabled(Sweeply.Core.PcCare.StartupScanResult scan, string itemId, bool enable)
    {
        StartupCalls.Add((itemId, enable));
        var item = scan.Item(itemId)!;
        return Change(Sweeply.Core.PcCare.ChangeKind.startup, itemId, item.Name, enable, () =>
        {
            int i = StartupItems.FindIndex(x => x.Id == itemId);
            StartupItems[i] = StartupItems[i] with { State = enable ? Sweeply.Core.PcCare.StartupState.enabled : Sweeply.Core.PcCare.StartupState.disabled };
        });
    }

    public Sweeply.Core.PcCare.ScheduledTaskScanResult ScanTasks() => new() { ScannedAt = DateTimeOffset.Now, Root = "\\", Tasks = TaskItems.ToList() };

    public Sweeply.Core.PcCare.ChangeOutcome SetTaskEnabled(Sweeply.Core.PcCare.ScheduledTaskScanResult scan, string taskId, bool enable)
    {
        TaskCalls.Add((taskId, enable));
        return Change(Sweeply.Core.PcCare.ChangeKind.scheduledTask, taskId, scan.Task(taskId)!.Name, enable, () =>
        {
            int i = TaskItems.FindIndex(x => x.Id == taskId);
            TaskItems[i] = TaskItems[i] with { Enabled = enable };
        });
    }

    public IReadOnlyList<Sweeply.Core.PcCare.ChangeRecord> Undoable(Sweeply.Core.PcCare.ChangeKind kind) => Records.Where(r => r.Kind == kind && r.UndoOf is null && r.Status == "done").ToList();

    public Sweeply.Core.PcCare.ChangeOutcome Undo(Sweeply.Core.PcCare.ChangeKind kind, string changeId)
    {
        UndoCalls.Add(changeId);
        var r = Records.Single(x => x.Id == changeId);
        bool on = Sweeply.App.ViewModels.PcCareTexts.IsOnValue(r.Before);
        if (kind == Sweeply.Core.PcCare.ChangeKind.startup)
        {
            int i = StartupItems.FindIndex(x => x.Id == r.Target);
            StartupItems[i] = StartupItems[i] with { State = on ? Sweeply.Core.PcCare.StartupState.enabled : Sweeply.Core.PcCare.StartupState.disabled };
        }
        else
        {
            int i = TaskItems.FindIndex(x => x.Id == r.Target);
            TaskItems[i] = TaskItems[i] with { Enabled = on };
        }
        Records.Remove(r);
        return new(true, null, "undo_" + changeId);
    }

    public Sweeply.Core.PcCare.DiskHealthReport ReadDiskHealth() => Disks;

    public Sweeply.Core.PcCare.UsageHistory ReadUsage(int days) => new()
    {
        ScannedAt = DateTimeOffset.Now, Days = days, SinceBoot = TimeSpan.FromHours(27.5), Events = [], Sessions = [],
        Daily = Enumerable.Range(0, days).Select(i => new Sweeply.Core.PcCare.DailyUsage(DateOnly.FromDateTime(DateTime.Today).AddDays(-i), TimeSpan.FromHours(i % 7 + 1))).ToList(),
    };

    public Sweeply.Core.PcCare.CrashHistory ReadCrashes() => new()
    {
        ScannedAt = DateTimeOffset.Now,
        Crashes = [new() { Time = DateTimeOffset.Now.AddDays(-3), Code = "0x00000116", CodeName = "VIDEO_TDR_FAILURE", Source = "BugCheck(1001)", DumpPath = @"C:\Windows\MEMORY.DMP" }],
        UnexpectedRestarts = [DateTimeOffset.Now.AddDays(-10)],
        MinidumpNote = "Minidump 폴더는 관리자 권한이 있어야 볼 수 있습니다(이벤트 기록의 덤프 경로만 표시).",
    };

    public Sweeply.Core.PcCare.DnsReport ReadDns() => new()
    {
        ScannedAt = DateTimeOffset.Now,
        Adapters = [new() { Name = "Wi-Fi", Description = "Intel Wi-Fi 6E AX211", Gateways = ["192.168.0.1"], Servers = [new("192.168.0.1", "공유기(기본 게이트웨이)", null), new("1.1.1.1", "공용 DNS", "Cloudflare")] }],
        HostsPath = @"C:\Windows\System32\drivers\etc\hosts",
        HostsEntries = [new(22, "0.0.0.0", ["ads.example.com"], "차단(접속 막음)")],
    };

    public Sweeply.Core.PcCare.SystemInfo ReadSystemInfo() => new()
    {
        OsName = "Windows 11 Home", OsVersion = "24H2", OsBuild = "26100.2605", Architecture = "X64", Cpu = "Intel(R) Core(TM) i7-1360P", LogicalProcessors = 16,
        CpuMhz = 2200, RamBytes = 16L * 1024 * 1024 * 1024, RamAvailableBytes = 7L * 1024 * 1024 * 1024,
        Gpus = [new("Intel(R) Iris(R) Xe Graphics", "31.0.101.5186", "1-9-2024", 128L * 1024 * 1024)],
        BoardManufacturer = "", BiosVendor = "LENOVO",
    };
}
