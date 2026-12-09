using Sweeply.App.Services;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using static Sweeply.App.Tests.FakeEngine;

namespace Sweeply.App.Tests;

public class SmartScanViewModelTests
{
    private const long MB = 1024 * 1024;

    private static FakeEngine Engine() => new()
    {
        Junk = new JunkScanResult
        {
            ScannedAt = DateTimeOffset.Now,
            Items =
            [
                Item(JunkCategory.tempFiles, "temp", 400 * MB),
                Item(JunkCategory.browserCaches, "chrome", 100 * MB),
                Item(JunkCategory.developerCaches, "gradle", 900 * MB, Safety.caution),
                Item(JunkCategory.developerCaches, "nuget-http", 50 * MB),
                Item(JunkCategory.developerCaches, "pnpm", 70 * MB, Safety.infoOnly),
                Item(JunkCategory.recycleBin, @"C:\", 300 * MB, Safety.caution),
                Item(JunkCategory.systemItems, "wu", 10 * MB, Safety.infoOnly),
            ],
            Unreadable = [@"C:\Windows\Temp"],
        },
    };

    private static async Task<SmartScanViewModel> Scanned(FakeEngine engine, FakeConfirm confirm)
    {
        var vm = new SmartScanViewModel(engine, confirm);
        await vm.ScanAsync();
        Assert.Equal(PageState.Results, vm.State);
        return vm;
    }

    [Fact]
    public async Task DefaultSelectionIsOnlySafeItems()
    {
        var vm = await Scanned(Engine(), new FakeConfirm(false));
        Assert.Equal(550 * MB, vm.SelectedBytes);
        Assert.Equal(3, vm.SelectedCount);
        Assert.False(vm.HasCautionSelected);
        Assert.Equal("550 MB", vm.Badge);
        var dev = vm.Categories.Single(c => c.Category == JunkCategory.developerCaches);
        Assert.True(dev.IsMixed);
        Assert.Equal("2개 중 1개 골랐어요", dev.SelectionText);
        Assert.True(dev.IsExpanded);
        Assert.Single(vm.Unreadable);
    }

    [Fact]
    public async Task CategorySwitchSelectsCautionItemsTooButNeverInfoOnly()
    {
        var vm = await Scanned(Engine(), new FakeConfirm(false));
        var dev = vm.Categories.Single(c => c.Category == JunkCategory.developerCaches);
        dev.IsOn = false;
        Assert.Equal(0, dev.SelectedCount);
        dev.IsOn = true;
        Assert.Equal(2, dev.SelectedCount);
        Assert.True(vm.HasCautionSelected);
        Assert.False(dev.Items.Single(i => i.Name == "pnpm").IsSelected);
        dev.Items.Single(i => i.Name == "pnpm").IsSelected = true;
        Assert.False(dev.Items.Single(i => i.Name == "pnpm").IsSelected);

        var system = vm.Categories.Single(c => c.Category == JunkCategory.systemItems);
        Assert.True(system.IsInfoOnly);
        Assert.False(system.CanToggle);
        system.IsOn = true;
        Assert.Equal(0, system.SelectedCount);
    }

    [Fact]
    public async Task PlanWarnsAboutCautionAndRecycleBin()
    {
        var vm = await Scanned(Engine(), new FakeConfirm(false));
        vm.Categories.Single(c => c.Category == JunkCategory.developerCaches).IsOn = true;
        vm.Categories.Single(c => c.Category == JunkCategory.recycleBin).IsOn = true;
        var plan = vm.BuildPlan();
        Assert.True(plan.IncludesRecycleBin);
        Assert.Equal(300 * MB, plan.RecycleBinBytes);
        Assert.True(plan.IncludesCaution);
        Assert.Equal(["gradle"], plan.CautionNames);
        Assert.Equal(plan.TotalBytes, plan.DeleteBytes + plan.RecycleBinBytes);
        Assert.Contains(@"recycleBin:C:\", plan.ItemIds);
        Assert.DoesNotContain("developerCaches:pnpm", plan.ItemIds);
        Assert.DoesNotContain("systemItems:wu", plan.ItemIds);
    }

    [Fact]
    public async Task CancelInConfirmDialogCleansNothing()
    {
        var engine = Engine();
        var confirm = new FakeConfirm(false);
        var vm = await Scanned(engine, confirm);
        Assert.False(await vm.RequestCleanAsync());
        Assert.Single(confirm.CleanPlans);
        Assert.Empty(engine.Cleaned);
        Assert.Equal(PageState.Results, vm.State);
    }

    [Fact]
    public async Task ConfirmedCleanSendsExactlyThePlannedIdsAndShowsResult()
    {
        var engine = Engine();
        var confirm = new FakeConfirm(true);
        var vm = await Scanned(engine, confirm);
        Assert.True(await vm.RequestCleanAsync());
        var ids = Assert.Single(engine.Cleaned);
        Assert.Equal(confirm.CleanPlans.Single().ItemIds.Order(), ids.Order());
        Assert.Equal(PageState.Done, vm.State);
        Assert.Equal(550 * MB, vm.Outcome!.FreedBytes);
        Assert.Equal(("사용 중", 2), vm.Outcome.SkippedByReason[0]);
        Assert.Equal(3, vm.Outcome.Skipped.Count);
        Assert.Null(vm.Badge);
    }

    [Fact]
    public async Task NothingSelectedNeverOpensTheDialog()
    {
        var engine = Engine();
        var confirm = new FakeConfirm(true);
        var vm = await Scanned(engine, confirm);
        foreach (var c in vm.Categories) c.IsOn = false;
        Assert.False(vm.CanClean);
        Assert.False(await vm.RequestCleanAsync());
        Assert.Empty(confirm.CleanPlans);
        Assert.Empty(engine.Cleaned);
    }

    [Fact]
    public async Task MovingLargeFilesToTheBinMakesTheScannedBinUnselectable()
    {
        var engine = Engine();
        engine.Large = new LargeFileScanResult
        {
            ScannedAt = DateTimeOffset.Now, Root = "%USERPROFILE%", MinimumSize = 0,
            Files = [new LargeFile { Id = @"%USERPROFILE%\a.iso", Path = @"C:\Users\시험\a.iso", Name = "a.iso", Size = 900 * MB }],
        };
        var services = new Sweeply.App.Shell.AppServices
        {
            Engine = engine, Confirm = new FakeConfirm(true), Links = new NoLinks(), SettingsStore = new MemorySettings(), Updates = new FakeUpdates(null),
        };
        var scan = services.SmartScan;
        await scan.ScanAsync();
        var bin = scan.Categories.Single(c => c.Category == JunkCategory.recycleBin);
        bin.IsOn = true;
        Assert.Contains(@"recycleBin:C:\", scan.BuildPlan().ItemIds);

        var large = services.LargeFiles;
        await large.ScanAsync();
        large.ThresholdIndex = 0;
        large.Files.Single().IsSelected = true;
        Assert.True(await large.RequestTrashAsync());

        Assert.True(scan.RecycleBinChanged);
        Assert.False(bin.IsOn);
        Assert.False(bin.CanToggle);
        bin.IsOn = true;
        Assert.DoesNotContain(@"recycleBin:C:\", scan.BuildPlan().ItemIds);
        // 다시 스캔하면 다시 고를 수 있다
        await scan.ScanAsync();
        Assert.False(scan.RecycleBinChanged);
        Assert.True(scan.Categories.Single(c => c.Category == JunkCategory.recycleBin).CanToggle);
    }

    [Fact]
    public async Task EmptyScanShowsEmptyState()
    {
        var vm = new SmartScanViewModel(new FakeEngine(), new FakeConfirm(true));
        await vm.ScanAsync();
        Assert.Equal(PageState.Empty, vm.State);
        Assert.False(vm.CanClean);
    }

    [Fact]
    public async Task ScanErrorShowsFailedState()
    {
        var vm = new SmartScanViewModel(new FakeEngine { ScanError = new IOException("디스크 오류") }, new FakeConfirm(true));
        await vm.ScanAsync();
        Assert.Equal(PageState.Failed, vm.State);
        Assert.Contains("디스크 오류", vm.Error);
    }

    [Fact]
    public async Task CancelledScanGoesBackToIdle()
    {
        var vm = new SmartScanViewModel(new FakeEngine { ScanError = new OperationCanceledException() }, new FakeConfirm(true));
        await vm.ScanAsync();
        Assert.Equal(PageState.Idle, vm.State);
    }
}

public class LargeFilesViewModelTests
{
    private const long MB = 1024 * 1024, GB = MB * 1024;

    private static LargeFile F(string rel, long size, int year) => new()
    {
        Id = @"%USERPROFILE%\" + rel,
        Path = @"C:\Users\시험\" + rel,
        Name = Path.GetFileName(rel),
        Size = size,
        Modified = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero),
    };

    private static FakeEngine Engine() => new()
    {
        Large = new LargeFileScanResult
        {
            ScannedAt = DateTimeOffset.Now,
            Root = "%USERPROFILE%",
            MinimumSize = 100 * MB,
            Files = [F(@"Downloads\b.iso", 6 * GB, 2025), F(@"Videos\녹화\a.mp4", 700 * MB, 2023), F(@"c.zip", 200 * MB, 2024)],
            Skipped = [new(@"%USERPROFILE%\OneDrive", "클라우드 동기화 폴더(OneDrive · Dropbox …)는 건너뜀"), new(@"%USERPROFILE%\link", "정션 · 링크라 들어가지 않음")],
        },
    };

    private static async Task<LargeFilesViewModel> Scanned(FakeEngine engine, FakeConfirm confirm)
    {
        var vm = new LargeFilesViewModel(engine, confirm) { OtherDrives = () => ["D:", "E:"] };
        await vm.ScanAsync();
        return vm;
    }

    [Fact]
    public async Task ScansOnceAtTheLowestThresholdAndFiltersInView()
    {
        var engine = Engine();
        var vm = await Scanned(engine, new FakeConfirm(false));
        Assert.Equal(100 * MB, engine.LastMinimumSize);
        Assert.Equal(1, vm.ThresholdIndex); // 500 MB 이상(초안과 같음)
        Assert.Equal(["b.iso", "a.mp4"], vm.Files.Select(f => f.Name));
        vm.ThresholdIndex = 0;
        Assert.Equal(3, vm.Files.Count);
        vm.ThresholdIndex = 3;
        Assert.Equal(["b.iso"], vm.Files.Select(f => f.Name));
        vm.ThresholdIndex = 2;
        Assert.Equal(["b.iso"], vm.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task SortsAndShowsFriendlyLocations()
    {
        var vm = await Scanned(Engine(), new FakeConfirm(false));
        vm.ThresholdIndex = 0;
        vm.SortIndex = 1;
        Assert.Equal(["a.mp4", "b.iso", "c.zip"], vm.Files.Select(f => f.Name));
        vm.SortIndex = 2;
        Assert.Equal(["a.mp4", "c.zip", "b.iso"], vm.Files.Select(f => f.Name));
        Assert.Equal(@"동영상\녹화", vm.Files[0].Location);
        Assert.Equal("사용자 폴더", vm.Files[1].Location);
        Assert.Equal("다운로드", vm.Files[2].Location);
    }

    [Fact]
    public async Task SkippedSummaryNamesCloudLinksAndOtherDrives()
    {
        var vm = await Scanned(Engine(), new FakeConfirm(false));
        Assert.Contains("OneDrive · 동기화 폴더", vm.SkippedSummary);
        Assert.Contains("링크 · 정션은 따라가지 않아요", vm.SkippedSummary);
        Assert.DoesNotContain("1곳", vm.SkippedSummary); // 정션 개수를 하나하나 세어 보이지 않는다
        Assert.Contains("다른 드라이브(D: · E:)", vm.SkippedSummary);
    }

    [Fact]
    public async Task FilesHiddenByThresholdAreNotMoved()
    {
        var engine = Engine();
        var confirm = new FakeConfirm(true);
        var vm = await Scanned(engine, confirm);
        vm.ThresholdIndex = 0;
        foreach (var f in vm.Files) f.IsSelected = true;
        vm.ThresholdIndex = 2; // 1 GB 이상만 보임
        Assert.Equal(1, vm.SelectedCount);
        Assert.True(await vm.RequestTrashAsync());
        Assert.Equal([@"%USERPROFILE%\Downloads\b.iso"], Assert.Single(engine.Trashed));
        Assert.Equal(PageState.Done, vm.State);
        Assert.Equal(6 * GB, vm.Outcome!.TrashedBytes);
    }

    [Fact]
    public async Task CancelledConfirmMovesNothing()
    {
        var engine = Engine();
        var confirm = new FakeConfirm(false);
        var vm = await Scanned(engine, confirm);
        vm.Files[0].IsSelected = true;
        Assert.False(await vm.RequestTrashAsync());
        Assert.Single(confirm.TrashPlans);
        Assert.Empty(engine.Trashed);
        vm.ClearSelection();
        Assert.Equal(0, vm.SelectedCount);
        Assert.False(vm.CanMove);
    }
}

public class SettingsViewModelTests
{
    [Fact]
    public async Task UpdateCheckIsOffByDefaultAndMakesNoRequest()
    {
        var updates = new FakeUpdates("v9.9.9");
        var vm = new SettingsViewModel(new MemorySettings(), updates, currentVersion: "0.4.0");
        Assert.False(vm.UpdateCheckEnabled);
        await vm.CheckIfDueAsync();
        await vm.CheckNowAsync();
        Assert.Equal(0, updates.Calls);
        Assert.Null(vm.Badge);
    }

    [Fact]
    public async Task TurningOnSavesAndChecksAtMostOncePerDay()
    {
        var store = new MemorySettings();
        var updates = new FakeUpdates("v0.5.0");
        var now = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        var vm = new SettingsViewModel(store, updates, () => now, "0.4.0") { UpdateCheckEnabled = true };
        Assert.True(store.Value.UpdateCheckEnabled);
        await vm.CheckIfDueAsync();
        Assert.Equal(1, updates.Calls);
        Assert.True(vm.UpdateAvailable);
        Assert.Equal("새 버전", vm.Badge);
        Assert.Equal(now, store.Value.LastUpdateCheck);

        now = now.AddHours(5);
        var again = new SettingsViewModel(store, updates, () => now, "0.4.0");
        await again.CheckIfDueAsync();
        Assert.Equal(1, updates.Calls);
        now = now.AddDays(1);
        await again.CheckIfDueAsync();
        Assert.Equal(2, updates.Calls);
    }

    [Fact]
    public async Task SameOrOlderReleaseIsNotAnUpdate()
    {
        var vm = new SettingsViewModel(new MemorySettings(), new FakeUpdates("v0.4.0"), currentVersion: "0.4.0") { UpdateCheckEnabled = true };
        await vm.CheckNowAsync();
        Assert.False(vm.UpdateAvailable);
        Assert.Equal("최신 버전을 쓰고 있어요.", vm.Status);
    }

    [Fact]
    public async Task OddUpdateResponseNeverThrows()
    {
        var vm = new SettingsViewModel(new MemorySettings(), new ThrowingUpdates(), currentVersion: "0.4.0") { UpdateCheckEnabled = true };
        await vm.CheckNowAsync();
        Assert.Equal("확인하지 못했어요. 인터넷 연결을 확인하세요.", vm.Status);
        Assert.False(vm.IsChecking);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"v1.0.0\"")]
    [InlineData("{\"tag_name\": 5}")]
    [InlineData("{\"tag_name\": null}")]
    [InlineData("{\"name\": \"v1\"}")]
    public void MalformedReleaseJsonIsIgnored(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Null(GitHubReleases.Parse(doc.RootElement));
    }

    [Theory]
    [InlineData("https://github.com/chonghg22/sweeply/releases/tag/v0.5.0", true)]
    [InlineData("https://evil.example/chonghg22/sweeply/releases/tag/v0.5.0", false)]
    [InlineData("http://github.com/chonghg22/sweeply/releases/tag/v0.5.0", false)]
    [InlineData("https://github.com/someone/else/releases/tag/v0.5.0", false)]
    [InlineData("https://github.com.evil.example/chonghg22/sweeply/releases/", false)]
    [InlineData("https://user@github.com/chonghg22/sweeply/releases/tag/v1", false)]
    public void ReleasePageMustBeOurGitHubReleases(string url, bool kept)
    {
        using var doc = System.Text.Json.JsonDocument.Parse($"{{\"tag_name\":\"v0.5.0\",\"html_url\":\"{url}\"}}");
        var info = GitHubReleases.Parse(doc.RootElement)!;
        Assert.Equal(kept ? new Uri(url) : GitHubReleases.ReleasesPage, info.Page);
    }

    [Theory]
    [InlineData("v0.5.0", "0.4.0", true)]
    [InlineData("0.4.1", "0.4.0", true)]
    [InlineData("v0.4.0", "0.4.0", false)]
    [InlineData("v0.3.9", "0.4.0", false)]
    [InlineData("v1.0.0-beta", "0.4.0", true)]
    [InlineData("nightly", "0.4.0", false)]
    public void VersionComparison(string candidate, string current, bool newer) =>
        Assert.Equal(newer, AppInfo.IsNewer(candidate, current));

    [Fact]
    public void JsonSettingsRoundTripAndBrokenFileFallsBackToDefaults()
    {
        using var area = new Sweeply.Core.Tests.TempArea();
        string path = Path.Combine(area.Base, "settings.json");
        var store = new JsonSettingsStore(path);
        Assert.False(store.Load().UpdateCheckEnabled);
        store.Save(new AppSettings { UpdateCheckEnabled = true });
        Assert.True(new JsonSettingsStore(path).Load().UpdateCheckEnabled);
        File.WriteAllText(path, "{ 깨진");
        Assert.False(new JsonSettingsStore(path).Load().UpdateCheckEnabled);
    }
}

public class PageRegistryTests
{
    [Fact]
    public void NavigationMatchesTheDraft()
    {
        Assert.Equal(["scan", "large", "apps", "ai", "settings"], Pages.All.Select(p => p.Key));
        Assert.Equal(["스마트 스캔", "큰 파일 찾기", "앱 제거", "AI 연결", "설정"], Pages.All.Select(p => p.Title));
        Assert.Equal(NavPlacement.Footer, Pages.Get("settings").Placement);
        Assert.All(Pages.All.Where(p => p.Key != "settings"), p => Assert.Equal(NavPlacement.Top, p.Placement));
        Assert.Equal(Pages.All.Count, Pages.All.Select(p => p.Key).Distinct().Count());
    }
}

public class SizesTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1536, "2 KB")]
    [InlineData(612L * 1024 * 1024, "612 MB")]
    [InlineData((long)(6.6 * 1024 * 1024 * 1024), "6.6 GB")]
    public void FormatsLikeExplorer(long bytes, string text) => Assert.Equal(text, Sizes.Format(bytes));
}
