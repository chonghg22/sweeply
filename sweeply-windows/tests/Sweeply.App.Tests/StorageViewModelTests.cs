using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using Sweeply.Core.Storage;

namespace Sweeply.App.Tests;

/// <summary>파일 시스템을 걷지 않는 저장 공간 엔진: 메모리의 가짜 트리(C:\)를 돌려주고 호출을 적어 둔다.</summary>
internal sealed class FakeStorageEngine : IStorageEngine
{
    public const long G = 1L << 30;
    public StorageScan? Cached { get; set; }
    public long? Free { get; set; }
    public int Analyzed { get; private set; }
    public List<string> Opened { get; } = [];
    public bool SawCancel { get; private set; }
    public TaskCompletionSource? Gate { get; set; }
    public string Root => @"C:\";

    public static StorageNode N(string name, long bytes, params StorageNode[] children) => new()
    {
        Name = name, Bytes = bytes + children.Sum(c => c.Bytes), Files = 10, Children = children.Length == 0 ? null : [.. children.OrderByDescending(c => c.Bytes)],
        LastWrite = DateTimeOffset.Now.AddDays(-21).ToFileTime(),
    };

    public static StorageScan Sample(DateTimeOffset? at = null, long free = 48 * G) => new()
    {
        Root = @"C:\", Label = "", FileSystem = "", TotalBytes = 220 * G, FreeBytes = free, ScannedAt = at ?? DateTimeOffset.Now,
        Elapsed = TimeSpan.FromSeconds(161),
        Tree = N(@"C:\", 1 * G,
            N("Windows", 0, N("WinSxS", 14 * G), N("System32", 10 * G)),
            N("Nexon", 0, N("Maple", 63 * G)),
            N("Program Files", 11 * G),
            N("x", 5 * G),
            N("Users", 0, N("me", 1 * G, N(".android", 0, N("avd", 37 * G)), N(".gradle", 12 * G), N("AppData", 0, N("Local", 0, N("Chrome", 8 * G))), N("Downloads", 9 * G))),
            new StorageNode { Name = "System Volume Information", Denied = true, DeniedCount = 1 }),
        RootFiles = [new StorageRootFile("pagefile.sys", 1 * G, 1 * G)],
        UnreadableCount = 1,
    };

    public StorageScan? LoadCached() => Cached;

    public StorageScan Analyze(Action<StorageProgress> progress, Func<bool> isCancelled)
    {
        Analyzed++;
        progress(new StorageProgress(@"C:\Users\me", 1000, 100, 50 * G, TimeSpan.FromSeconds(3)));
        Gate?.Task.Wait(TimeSpan.FromSeconds(10));
        SawCancel = isCancelled();
        return Sample() with { IsPartial = SawCancel };
    }

    public StorageReport Classify(StorageScan scan, JunkScanResult? junk)
    {
        var ctx = StorageContext.Fake(@"C:\", @"C:\Users\me") with
        {
            Apps = [new StorageApp("maple", "메이플스토리", @"C:\Nexon\Maple")],
            Cleanable = junk is null ? null : StorageContext.CleanableFrom(junk),
            SystemFiles = SystemFiles.Read(@"Z:\", scan.RootFiles, SystemFiles.Sources.None),
        };
        return StorageClassifier.Classify(scan, ctx);
    }

    public long? CurrentFree() => Free;

    public bool OpenFolder(string path)
    {
        Opened.Add(path);
        return true;
    }
}

public sealed class StorageViewModelTests
{
    private const long G = FakeStorageEngine.G;

    [Fact]
    public async Task NoCacheStartsAnalysisAndShowsCategories()
    {
        var engine = new FakeStorageEngine();
        var vm = new StorageViewModel(engine);
        await vm.OpenAsync();
        Assert.Equal(1, engine.Analyzed);
        Assert.Equal(PageState.Results, vm.State);
        Assert.False(vm.FromCache);
        var r = vm.Report!;
        Assert.Equal(r.UsedBytes, r.Categories.Sum(c => c.Bytes)); // 막대 합계 = 사용량
        Assert.Equal(172 * G, vm.UsedBytes);
        Assert.Equal(StorageCategory.apps, r.Categories[0].Id);     // 큰 순서
        Assert.Equal(StorageCategory.cleanable, r.Categories[^1].Id);
        Assert.Equal(r.Categories[0].Id, vm.Expanded);               // 가장 큰 분류를 펼쳐 둔다
        Assert.Equal("여유가 왜 48.0 GB뿐일까요?", vm.CausesTitle);
        Assert.Equal(3, vm.Causes.Count);
        Assert.StartsWith("메이플스토리", vm.Causes[0].Title);
        Assert.Equal("NEW", vm.Badge);
        Assert.Contains("2분 41초 걸렸어요", vm.ScannedLine);
        // 다시 열어도 다시 걷지 않는다
        await vm.OpenAsync();
        Assert.Equal(1, engine.Analyzed);
    }

    [Fact]
    public async Task FreshCacheIsShownWithoutWalking()
    {
        var engine = new FakeStorageEngine { Cached = FakeStorageEngine.Sample(DateTimeOffset.Now.AddHours(-2)), Free = 48 * G };
        var vm = new StorageViewModel(engine);
        await vm.OpenAsync();
        Assert.Equal(0, engine.Analyzed);
        Assert.True(vm.FromCache);
        Assert.False(vm.IsStale);
        Assert.Equal(PageState.Results, vm.State);
    }

    [Theory]
    [InlineData(-30, 48)]   // 하루가 지남
    [InlineData(-1, 44)]    // 여유 공간이 4 GB 바뀜
    public async Task StaleCacheOnlyAsksToRescan(int hours, long freeNowG)
    {
        var engine = new FakeStorageEngine { Cached = FakeStorageEngine.Sample(DateTimeOffset.Now.AddHours(hours)), Free = freeNowG * G };
        var vm = new StorageViewModel(engine);
        await vm.OpenAsync();
        Assert.True(vm.IsStale);
        Assert.Equal(0, engine.Analyzed); // 자동으로 다시 걷지 않는다
        await vm.AnalyzeAsync();
        Assert.Equal(1, engine.Analyzed);
        Assert.False(vm.IsStale);
        Assert.False(vm.FromCache);
    }

    [Fact]
    public async Task CancelKeepsPartialResult()
    {
        var engine = new FakeStorageEngine { Gate = new TaskCompletionSource() };
        var vm = new StorageViewModel(engine);
        var run = vm.AnalyzeAsync();
        await WaitUntil(() => vm.Progress is not null);
        Assert.Equal(PageState.Scanning, vm.State);
        Assert.Contains(@"C:\Users\me", vm.ProgressLine);
        vm.Cancel();
        engine.Gate.SetResult();
        await run;
        Assert.True(engine.SawCancel);
        Assert.True(vm.Report!.IsPartial);
        Assert.Contains("부분 결과", vm.ScannedLine);
    }

    [Fact]
    public async Task SmartScanResultFillsCleanableWithoutRewalking()
    {
        var engine = new FakeStorageEngine();
        var fake = new FakeEngine { Junk = new JunkScanResult { ScannedAt = DateTimeOffset.Now, Items = [FakeEngine.Item(JunkCategory.appCaches, "cache", 3 * G)] } };
        var scan = new SmartScanViewModel(fake, new FakeConfirm(false));
        var vm = new StorageViewModel(engine, scan);
        await vm.OpenAsync();
        Assert.False(vm.Report!.HasCleanable);
        Assert.Equal("안전하게 비울 것만 골라요", vm.SmartScanHint);
        await scan.ScanAsync();
        await WaitUntil(() => vm.Report!.HasCleanable);
        Assert.Equal(1, engine.Analyzed);
        Assert.Equal(3 * G, vm.CleanableBytes);                 // C:\x(5 GB) 중 3 GB를 정리 가능으로
        Assert.Equal(vm.Report.UsedBytes, vm.Report.Categories.Sum(c => c.Bytes));
        Assert.Equal("안전한 캐시 3.0 GB", vm.SmartScanHint);
    }

    [Fact]
    public async Task LinksGoToOtherFeaturesAndNeverDelete()
    {
        var engine = new FakeStorageEngine();
        var navigated = new List<string>();
        var shown = new List<string>();
        var copied = new List<string>();
        var vm = new StorageViewModel(engine) { Navigate = navigated.Add, ShowApp = shown.Add, CopyText = copied.Add };
        await vm.OpenAsync();
        var apps = vm.Report!.Category(StorageCategory.apps)!;
        var maple = apps.Groups.Single(g => g.Kind == StorageGroupKind.app);
        vm.ShowInUninstall(maple);
        Assert.Equal(["메이플스토리"], shown);
        vm.ShowInUninstall(apps.Groups.Single(g => g.Kind == StorageGroupKind.appFolder));
        vm.GoToSmartScan();
        vm.GoToLargeFiles();
        Assert.Equal(["apps", "scan", "large"], navigated);
        vm.OpenInExplorer(maple.Path);
        Assert.Equal([@"C:\Nexon\Maple"], engine.Opened);
    }

    [Fact]
    public async Task DrillFollowsBreadcrumbAndSelects()
    {
        var engine = new FakeStorageEngine();
        var copied = new List<string>();
        var vm = new StorageViewModel(engine) { CopyText = copied.Add };
        await vm.OpenAsync();
        vm.Drill();
        Assert.True(vm.IsDrilling);
        Assert.Equal(["C:"], vm.Breadcrumb.Select(b => b.Name));
        var rows = vm.Rows;
        Assert.Equal("Users", rows[0].Name);                             // 큰 순서
        Assert.Contains(rows, r => r.Name == "System Volume Information" && r.Denied);
        Assert.Contains(rows, r => r.IsRest && r.Name == "드라이브 바로 아래 파일");
        Assert.Equal(StorageCategory.apps, rows.Single(r => r.Name == "Program Files").Category);

        vm.Enter(rows.Single(r => r.Name == "Users"));
        vm.Enter(vm.Rows.Single(r => r.Name == "me"));
        Assert.Equal(["C:", "Users", "me"], vm.Breadcrumb.Select(b => b.Name));
        var android = vm.Rows.Single(r => r.Name == ".android");
        Assert.Equal(StorageCategory.devTools, android.Category);
        Assert.Equal(".android 안의 가상 기기 이미지", android.Hint);
        vm.Select(android);
        Assert.Equal(".android", vm.Selected!.Name);
        Assert.Contains("Device Manager", vm.SelectedGuide);
        Assert.Equal("avd · 37.0 GB", vm.BiggestChild(android));
        Assert.Equal("3주 전", StorageViewModel.Ago(android.Node!.LastWriteTime, DateTimeOffset.Now));
        Assert.StartsWith("개발 도구 · Android 에뮬레이터", vm.SelectedCategoryLine);
        vm.CopyPath(android);
        Assert.Equal([@"C:\Users\me\.android"], copied);

        vm.GoToCrumb(1);
        Assert.Equal(["C:", "Users"], vm.Breadcrumb.Select(b => b.Name));
        Assert.Equal("me", vm.Selected!.Name);                           // 나온 폴더를 골라 둔다
        vm.BackToCategories();
        Assert.False(vm.IsDrilling);

        // 분류 줄의 '폴더 보기': 그 폴더까지 바로 들어간다
        vm.Drill(@"C:\Users\me\Downloads");
        Assert.Equal(["C:", "Users", "me"], vm.Breadcrumb.Select(b => b.Name));
        Assert.Equal("Downloads", vm.Selected!.Name);
    }

    [Fact]
    public async Task RoomyDiskAsksADifferentQuestion()
    {
        var engine = new FakeStorageEngine { Cached = FakeStorageEngine.Sample(free: 150 * FakeStorageEngine.G), Free = 150 * FakeStorageEngine.G };
        var vm = new StorageViewModel(engine);
        await vm.OpenAsync();
        Assert.Equal("무엇이 가장 많이 차지할까요?", vm.CausesTitle);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}
