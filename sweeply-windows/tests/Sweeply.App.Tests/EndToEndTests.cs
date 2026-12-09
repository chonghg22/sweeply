using Sweeply.App.Services;
using Sweeply.App.ViewModels;
using Sweeply.Core;
using Sweeply.Core.Tests;

namespace Sweeply.App.Tests;

/// <summary>
/// 앱 종단 시험: 임시 폴더의 가짜 프로필에서 실제 Sweeply.Core 스캐너 · Cleaner로 스캔 → 확인 → 정리까지 간다.
/// 지우는 것은 모두 <c>%TEMP%\sweeply-tests-*</c> 안이고, 휴지통 이동은 가짜 휴지통(시험 폴더로 옮김)을 쓴다.
/// 바깥 표식 · 문서 · OneDrive · 정션 너머가 그대로인지 확인한다.
/// </summary>
public class EndToEndTests
{
    private static readonly DateTime Old = DateTime.Now.AddDays(-30);

    private static Dictionary<string, string> Seed(FakeProfile fp)
    {
        var m = new Dictionary<string, string>();
        var chromeUd = fp.Local(@"Google\Chrome\User Data");
        fp.Write(Path.Combine(chromeUd, "Local State"), """{"profile":{"info_cache":{"Profile 1":{"name":"me"}}}}""");
        m["chromeCache"] = fp.Write(Path.Combine(chromeUd, @"Profile 1\Cache\Cache_Data\data_0"), new string('c', 5000));
        m["chromeLocked"] = fp.Write(Path.Combine(chromeUd, @"Profile 1\Code Cache\js\locked"), new string('l', 3000));
        m["chromeCookies"] = fp.Write(Path.Combine(chromeUd, @"Profile 1\Network\Cookies"), "cookie");
        m["tempOld"] = fp.Write(fp.Local(@"Temp\old.tmp"), new string('o', 1000), Old);
        m["tempNew"] = fp.Write(fp.Local(@"Temp\new.tmp"), "n");
        m["dump"] = fp.Write(fp.Local(@"CrashDumps\app.exe.123.dmp"), new string('d', 6000));
        m["npm"] = fp.Write(fp.Local(@"npm-cache\_cacache\content-v2\sha512\ab\cd"), new string('n', 7000));
        m["pnpm"] = fp.Write(fp.Local(@"pnpm\store\v3\files\00\abc"), new string('p', 900));
        m["outsideKeep"] = fp.Write(Path.Combine(fp.Outside, "keep.txt"), "keep");
        m["docs"] = fp.Write(fp.P(@"Documents\보고서.docx"), "report");
        m["onedrive"] = fp.Write(fp.P(@"OneDrive\사진\photo.jpg"), "photo");
        Links.Junction(Path.Combine(chromeUd, @"Profile 1\Cache\evil-junction"), fp.Outside);
        return m;
    }

    private static CoreEngine Engine(FakeProfile fp) =>
        new(fp.Locations, new Cleaner(fp.Locations, new FakeTrasher(fp.Area.Dir("bin"))));

    [Fact]
    public async Task SmartScan_ScanConfirmClean_InFakeProfile()
    {
        using var fp = new FakeProfile();
        var m = Seed(fp);
        var confirm = new FakeConfirm(true);
        var vm = new SmartScanViewModel(Engine(fp), confirm);

        await vm.ScanAsync();
        Assert.Equal(PageState.Results, vm.State);
        // 기본 선택: 안전만(npm '주의'는 꺼짐, pnpm '안내만'은 고를 수 없음)
        var dev = vm.Categories.Single(c => c.Category == JunkCategory.developerCaches);
        Assert.False(dev.Items.Single(i => i.Name == "npm 캐시").IsSelected);
        Assert.False(dev.Items.Single(i => i.Name == "pnpm 저장소").CanSelect);
        // 분류 스위치로 '주의'까지 켠다 → 확인 창이 경고한다
        dev.IsOn = true;
        Assert.True(vm.HasCautionSelected);

        long freedExpected;
        using (new FileStream(m["chromeLocked"], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            freedExpected = 5000 + 1000 + 6000 + 7000;
            Assert.True(await vm.RequestCleanAsync());
        }
        var plan = Assert.Single(confirm.CleanPlans);
        Assert.True(plan.IncludesCaution);
        Assert.Contains("npm 캐시", plan.CautionNames);
        Assert.False(plan.IncludesRecycleBin);

        Assert.Equal(PageState.Done, vm.State);
        foreach (var k in new[] { "chromeCache", "tempOld", "dump", "npm" })
            Assert.False(File.Exists(m[k]), $"{k}가 지워져야 함");
        foreach (var k in new[] { "chromeLocked", "chromeCookies", "tempNew", "pnpm", "outsideKeep", "docs", "onedrive" })
            Assert.True(File.Exists(m[k]), $"{k}는 남아야 함");
        var o = vm.Outcome!;
        Assert.True(o.FreedBytes >= freedExpected, $"비운 양 {o.FreedBytes}");
        Assert.Contains(o.Skipped, s => s.Reason == "사용 중");
        Assert.Contains(o.SkippedByReason, r => r.Reason == "사용 중");
        Assert.Empty(o.PermanentlyDeleted);
    }

    [Fact]
    public async Task SmartScan_CancelledConfirm_LeavesEverything()
    {
        using var fp = new FakeProfile();
        var m = Seed(fp);
        var vm = new SmartScanViewModel(Engine(fp), new FakeConfirm(false));
        await vm.ScanAsync();
        foreach (var c in vm.Categories) c.IsOn = true;
        Assert.False(await vm.RequestCleanAsync());
        Assert.All(m.Values, p => Assert.True(File.Exists(p), $"{p}는 남아야 함"));
        Assert.Equal(PageState.Results, vm.State);
    }

    [Fact]
    public async Task SmartScan_EmptyProfileShowsEmptyState()
    {
        using var fp = new FakeProfile();
        var vm = new SmartScanViewModel(Engine(fp), new FakeConfirm(true));
        await vm.ScanAsync();
        Assert.Equal(PageState.Empty, vm.State);
    }

    [Fact]
    public async Task LargeFiles_ScanConfirmMoveToTrash_SkipsOneDriveAndJunctions()
    {
        using var fp = new FakeProfile();
        const long Big = 101L * 1024 * 1024;
        string big = Sparse(fp.P(@"Downloads\큰 파일.iso"), Big);
        string inOneDrive = Sparse(fp.P(@"OneDrive\영상.mp4"), Big);
        string outside = Sparse(Path.Combine(fp.Outside, "outside.bin"), Big);
        Links.Junction(fp.P("link-to-outside"), fp.Outside);
        var bin = fp.Area.Dir("bin");
        var confirm = new FakeConfirm(true);
        var vm = new LargeFilesViewModel(new CoreEngine(fp.Locations, new Cleaner(fp.Locations, new FakeTrasher(bin))), confirm) { OtherDrives = () => [] };

        await vm.ScanAsync();
        vm.ThresholdIndex = 0;
        var only = Assert.Single(vm.Files);
        Assert.Equal("큰 파일.iso", only.Name);
        Assert.Equal("다운로드", only.Location);
        Assert.Contains("링크 · 정션은 따라가지 않아요", vm.SkippedSummary);

        only.IsSelected = true;
        Assert.True(await vm.RequestTrashAsync());
        Assert.Single(Assert.Single(confirm.TrashPlans).Files);
        Assert.Equal(PageState.Done, vm.State);
        Assert.Equal(1, vm.Outcome!.ProcessedCount);
        Assert.Equal(Big, vm.Outcome.TrashedBytes);
        Assert.False(File.Exists(big));
        Assert.Single(Directory.GetFiles(bin));
        Assert.True(File.Exists(inOneDrive));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task LargeFiles_CancelledConfirm_MovesNothing()
    {
        using var fp = new FakeProfile();
        string big = Sparse(fp.P(@"Documents\백업.zip"), 101L * 1024 * 1024);
        var vm = new LargeFilesViewModel(Engine(fp), new FakeConfirm(false)) { OtherDrives = () => [] };
        await vm.ScanAsync();
        vm.ThresholdIndex = 0;
        vm.Files.Single().IsSelected = true;
        Assert.False(await vm.RequestTrashAsync());
        Assert.True(File.Exists(big));
    }

    /// <summary>큰 파일을 디스크를 거의 쓰지 않고 만든다(길이만 늘림)</summary>
    private static string Sparse(string path, long length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        f.SetLength(length);
        return path;
    }
}
