using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Sweeply.Core.Storage;

namespace Sweeply.Core.Tests;

/// <summary>
/// 저장 공간 분석: 가짜 드라이브(임시 폴더 안의 Windows · Program Files · Users …)를 걸어 분류 · 합계 · 링크를 따라가지 않음 · 접근 거부를 본다.
/// 파일 크기는 4 KB 배수라 디렉터리 항목의 할당 크기와 같다.
/// </summary>
public sealed class StorageTests : IDisposable
{
    private const long K = 4096, M = 1L << 20;
    private readonly TempArea _area = new();
    private readonly string _root;
    private readonly string _outside;
    private readonly List<string> _denied = [];

    public StorageTests()
    {
        _root = _area.Dir("drive");
        _outside = _area.Dir("outside");
    }

    public void Dispose()
    {
        foreach (var d in _denied) Allow(d);
        _area.Dispose();
    }

    private string Put(string rel, long bytes)
    {
        string p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        using (var f = File.Create(p)) f.Write(new byte[bytes]); // 0이 아닌 내용이 필요 없다: 스파스가 아닌 일반 파일
        return p;
    }

    private void Deny(string dir)
    {
        var di = new DirectoryInfo(dir);
        var sec = di.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, InheritanceFlags.None,
            PropagationFlags.None, AccessControlType.Deny));
        di.SetAccessControl(sec);
        _denied.Add(dir);
    }

    private static void Allow(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            var sec = di.GetAccessControl();
            sec.RemoveAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, InheritanceFlags.None,
                PropagationFlags.None, AccessControlType.Deny));
            di.SetAccessControl(sec);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string newFile, string existing, nint security);

    private StorageScan Walk(long total = 1000 * M, long free = 400 * M, long keep = 1, IReadOnlyList<string>? rescue = null) =>
        new StorageWalker(new StorageWalker.Options
        {
            VolumeOverride = (total, free), KeepThreshold = keep, LowPriority = false, RescuePaths = rescue ?? [],
        }).Scan(_root);

    /// <summary>기본 가짜 드라이브. 기대 크기를 돌려준다.</summary>
    private void BuildDrive()
    {
        Put(@"Windows\System32\kernel.dll", 16 * K);
        Put(@"Windows\WinSxS\big.cab", 8 * K);
        Put(@"Program Files\Editor\editor.exe", 20 * K);
        Put(@"Program Files (x86)\Old\old.exe", 4 * K);
        Put(@"Games\Space\data.pak", 64 * K);
        Put(@"ProgramData\Vendor\db.bin", 12 * K);
        Put(@"Users\me\.android\avd\pixel.img", 40 * K);
        Put(@"Users\me\.gradle\caches\a.jar", 8 * K);
        Put(@"Users\me\AppData\Local\Chat\Cache\c1.bin", 24 * K);
        Put(@"Users\me\AppData\Roaming\Notes\n.db", 4 * K);
        Put(@"Users\me\Documents\report.docx", 12 * K);
        Put(@"Users\me\code\web\node_modules\lib\index.js", 8 * K);
        Put(@"Users\me\Downloads\setup.zip", 32 * K);
        Put(@"Data\archive.bin", 16 * K);
        Put("pagefile.sys", 28 * K);
        Put("readme.txt", 4 * K);
        // 링크 너머(드라이브 밖) — 세면 안 된다
        File.WriteAllBytes(Path.Combine(_outside, "secret.bin"), new byte[400 * K]);
    }

    private const long ExpectedMeasured = (16 + 8 + 20 + 4 + 64 + 12 + 40 + 8 + 24 + 4 + 12 + 8 + 32 + 16 + 28 + 4) * K;

    private StorageContext Ctx(IReadOnlyList<StorageCleanable>? cleanable = null) => StorageContext.Fake(_root, Path.Combine(_root, @"Users\me")) with
    {
        Apps = [new StorageApp("space", "Space Game", Path.Combine(_root, @"Games\Space")), new StorageApp("ed", "Editor", Path.Combine(_root, @"Program Files\Editor"))],
        Cleanable = cleanable,
        SystemFiles = SystemFiles.Read(_root, [], SystemFiles.Sources.None),
    };

    [Fact]
    public void WalksEverythingOnceAndReportsTotals()
    {
        BuildDrive();
        var scan = Walk();
        Assert.Equal(ExpectedMeasured, scan.Tree.Bytes);
        Assert.Equal(16, scan.FileCount);
        Assert.False(scan.IsPartial);
        Assert.Equal(0, scan.UnreadableCount);
        // 루트 바로 아래 폴더는 크기와 상관없이 모두 남는다
        var names = scan.Tree.Children!.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Superset(new HashSet<string>(["Windows", "Program Files", "Program Files (x86)", "Games", "ProgramData", "Users", "Data"], StringComparer.OrdinalIgnoreCase), names);
        Assert.Contains(scan.RootFiles, f => f.Name == "pagefile.sys" && f.Bytes == 28 * K);
    }

    [Fact]
    public void ClassifiesByLocationAndSumsToUsed()
    {
        BuildDrive();
        var scan = Walk(total: 1000 * M, free: 400 * M);
        var r = StorageClassifier.Classify(scan, Ctx());
        long Cat(StorageCategory c) => r.Category(c)!.Bytes;

        Assert.Equal((16 + 8) * K, Cat(StorageCategory.system));
        Assert.Equal((20 + 4 + 64) * K, Cat(StorageCategory.apps));
        Assert.Equal((40 + 8 + 8) * K, Cat(StorageCategory.devTools));
        Assert.Equal((24 + 4 + 12) * K, Cat(StorageCategory.appData));
        Assert.Equal((12 + 32 + 16 + 4) * K, Cat(StorageCategory.userFiles));
        Assert.Equal(0, Cat(StorageCategory.cleanable));
        // 합계 = 사용량(나머지는 알 수 없음·시스템 예약, 페이지 파일 포함)
        Assert.Equal(r.UsedBytes, r.Categories.Sum(c => c.Bytes));
        Assert.Equal(600 * M, r.UsedBytes);
        var unknown = r.Category(StorageCategory.unknown)!;
        Assert.Equal(600 * M - (ExpectedMeasured - 28 * K), unknown.Bytes);

        // 앱 이름으로 묶음: 드라이브 바로 아래 설치된 게임은 따로, Program Files는 묶어서
        var apps = r.Category(StorageCategory.apps)!.Groups;
        Assert.Contains(apps, g => g is { Name: "Space Game", Kind: StorageGroupKind.app, AppId: "space" } && g.Bytes == 64 * K);
        Assert.Contains(apps, g => g is { Name: "Program Files", Kind: StorageGroupKind.appFolder, AppCount: 1 } && g.Bytes == 20 * K);
        Assert.Contains(r.Category(StorageCategory.devTools)!.Groups, g => g.Name == "node_modules" && g.Note!.Contains("1곳"));
        Assert.Contains(r.Category(StorageCategory.userFiles)!.Groups, g => g.Name == "다운로드" && g.Bytes == 32 * K);
        // 원인 1위는 가장 큰 것(여기서는 설명하지 못한 나머지)
        Assert.Equal(3, r.Causes.Count);
        Assert.True(r.Causes[0].Bytes >= r.Causes[1].Bytes && r.Causes[1].Bytes >= r.Causes[2].Bytes);
    }

    [Fact]
    public void PageFileFromDirectoryEntryIsShownSeparately()
    {
        BuildDrive();
        var scan = Walk();
        var r = StorageClassifier.Classify(scan, Ctx() with { SystemFiles = SystemFiles.Read(_root, scan.RootFiles, SystemFiles.Sources.None) });
        var pf = Assert.Single(r.Category(StorageCategory.unknown)!.Groups, g => g.Kind == StorageGroupKind.systemFile && g.Name == "페이지 파일");
        Assert.Equal(28 * K, pf.Bytes);
        Assert.False(pf.IsEstimate);
        Assert.Contains(r.SystemFiles, s => s.Name == "shadow" && s.Bytes is null); // 관리자 없이 못 읽음 → 크기 모름
    }

    [Fact]
    public void SystemFileEstimatesWithoutDirectoryEntry()
    {
        var sources = SystemFiles.Sources.None with
        {
            PageFileUsageMb = () => 2048,
            Hibernate = () => (true, 40),
            Memory = () => 16L << 30,
        };
        // 시스템 드라이브만 추정한다
        string sysRoot = StorageAnalyzer.SystemRoot;
        var list = SystemFiles.Read(sysRoot, [], sources);
        Assert.Contains(list, s => s.Name == "pagefile.sys" && s.Bytes == 2048L << 20 && s.IsEstimate);
        Assert.Contains(list, s => s.Name == "hiberfil.sys" && s.Bytes == (16L << 30) * 40 / 100 && s.IsEstimate);
        Assert.Equal(4096L << 20, SystemFiles.PagingFileSize(["C:\\pagefile.sys 4096 8192"], @"C:\"));
        Assert.Null(SystemFiles.PagingFileSize(["?:\\pagefile.sys"], @"C:\"));
        Assert.Null(SystemFiles.PagingFileSize(["D:\\pagefile.sys 1024 2048"], @"C:\"));
    }

    [Fact]
    public void CleanableIsMovedOutOfItsCategory()
    {
        BuildDrive();
        var scan = Walk();
        var cache = Path.Combine(_root, @"Users\me\AppData\Local\Chat\Cache");
        var r = StorageClassifier.Classify(scan, Ctx([new StorageCleanable("Chat 캐시", "앱 캐시", cache, 20 * K)]));
        Assert.Equal(20 * K, r.Category(StorageCategory.cleanable)!.Bytes);
        Assert.Equal((24 + 4 + 12 - 20) * K, r.Category(StorageCategory.appData)!.Bytes);
        Assert.Equal(20 * K, r.Category(StorageCategory.appData)!.MovedToCleanable);
        Assert.Contains("정리 가능", r.Category(StorageCategory.appData)!.Summary);
        Assert.Equal(r.UsedBytes, r.Categories.Sum(c => c.Bytes));
        // 정리 가능은 맨 뒤
        Assert.Equal(StorageCategory.cleanable, r.Categories[^1].Id);
        // 스마트 스캔 크기가 폴더보다 커도 그 폴더 크기까지만 뺀다
        var r2 = StorageClassifier.Classify(scan, Ctx([new StorageCleanable("Chat 캐시", "앱 캐시", cache, 999 * M)]));
        Assert.Equal(24 * K, r2.Category(StorageCategory.cleanable)!.Bytes);
    }

    [Fact]
    public void DoesNotFollowJunctions()
    {
        BuildDrive();
        Links.Junction(Path.Combine(_root, @"Users\me\Linked"), _outside);
        Links.Junction(Path.Combine(_root, "LinkedRoot"), _outside);
        // 프로필 안에서 같은 드라이브를 다시 가리키는 정션(두 번 세면 안 된다)
        Links.Junction(Path.Combine(_root, @"Users\me\Application Data"), Path.Combine(_root, @"Users\me\AppData\Roaming"));
        var scan = Walk();
        Assert.Equal(ExpectedMeasured, scan.Tree.Bytes);
        Assert.Equal(3, scan.LinkCount);
        Assert.Contains(scan.Links, l => l.Path.EndsWith(@"Users\me\Linked", StringComparison.OrdinalIgnoreCase) && l.Kind.Contains("정션"));
        Assert.DoesNotContain(scan.Tree.Children!, c => c.Name == "LinkedRoot");
    }

    [Fact]
    public void DoesNotFollowSymbolicLinks()
    {
        BuildDrive();
        Links.RequireSymlink(Path.Combine(_root, @"Users\me\SymDir"), _outside, directory: true);
        Links.RequireSymlink(Path.Combine(_root, @"Users\me\sym.bin"), Path.Combine(_outside, "secret.bin"), directory: false);
        var scan = Walk();
        // 파일 심볼릭 링크는 링크 자체(0 바이트)만, 폴더 심볼릭 링크는 들어가지 않는다
        Assert.Equal(ExpectedMeasured, scan.Tree.Bytes);
        Assert.Contains(scan.Links, l => l.Path.EndsWith("SymDir", StringComparison.OrdinalIgnoreCase) && l.Kind.Contains("심볼릭"));
    }

    [Fact]
    public void AccessDeniedFolderGoesToUnknown()
    {
        BuildDrive();
        string other = Path.GetDirectoryName(Put(@"Users\other\Documents\private.bin", 48 * K))!;
        string otherProfile = Path.Combine(_root, @"Users\other");
        Deny(otherProfile);
        var scan = Walk();
        Assert.Equal(ExpectedMeasured, scan.Tree.Bytes); // 읽지 못한 48 KB는 세지 않는다
        Assert.Equal(1, scan.UnreadableCount);
        Assert.Contains(otherProfile, scan.Unreadable, StringComparer.OrdinalIgnoreCase);
        var node = scan.Tree.Child("Users")!.Child("other")!;
        Assert.True(node.Denied);
        Assert.Equal(1, scan.Tree.DeniedCount);

        var r = StorageClassifier.Classify(scan, Ctx());
        var rest = Assert.Single(r.Category(StorageCategory.unknown)!.Groups, g => g.Kind == StorageGroupKind.remainder);
        Assert.Contains("읽지 못한 폴더 1개", rest.Note);
        Assert.Contains("다른 사용자 폴더 1개", rest.Note);
        Assert.Equal(r.UsedBytes, r.Categories.Sum(c => c.Bytes));
        _ = other;
    }

    [Fact]
    public void ReadablePackageFoldersUnderADeniedFolderAreRescued()
    {
        BuildDrive();
        Put(@"Program Files\WindowsApps\Contoso.Game_1.0_x64__abc\game.bin", 36 * K);
        string store = Path.Combine(_root, @"Program Files\WindowsApps");
        Deny(store);
        var plain = Walk();
        Assert.Equal(ExpectedMeasured, plain.Tree.Bytes);
        Assert.True(plain.Tree.Child("Program Files")!.Child("WindowsApps")!.Denied);

        var rescued = Walk(rescue: [Path.Combine(store, "Contoso.Game_1.0_x64__abc"), Path.Combine(_root, @"Users\me\Documents")]);
        Assert.Equal(ExpectedMeasured + 36 * K, rescued.Tree.Bytes);
        Assert.Equal(1, rescued.RescuedCount); // 이미 읽은 Documents는 다시 세지 않는다
        var r = StorageClassifier.Classify(rescued, Ctx());
        Assert.Contains(r.Category(StorageCategory.apps)!.Groups, g => g.Name.StartsWith("스토어 앱") && g.Bytes == 36 * K);
    }

    [Fact]
    public void HardLinksAreCountedOnce()
    {
        BuildDrive();
        string original = Path.Combine(_root, @"Windows\System32\kernel.dll");
        Assert.True(CreateHardLinkW(Path.Combine(_root, @"Windows\WinSxS\kernel-link.dll"), original, 0), $"하드 링크 실패 {Marshal.GetLastWin32Error()}");
        var scan = Walk();
        Assert.Equal(ExpectedMeasured, scan.Tree.Bytes);
        Assert.Equal(16 * K, scan.HardLinkDuplicateBytes);
    }

    [Fact]
    public void SmallFoldersAreMergedIntoTheirParent()
    {
        BuildDrive();
        var scan = Walk(keep: 30 * K);
        var me = scan.Tree.Child("Users")!.Child("me")!;
        Assert.NotNull(me.Child(".android"));          // 40 KB: 남음
        Assert.Null(me.Child("Documents"));            // 12 KB: 부모에 합침
        Assert.Equal(ExpectedMeasured, scan.Tree.Bytes);
        Assert.NotNull(scan.Tree.Child("Data"));       // 루트 바로 아래는 작아도 남음
        // 합친 크기는 부모 분류로(Documents → 사용자 폴더 바로 아래로 분류되어 '내 파일·기타')
        var r = StorageClassifier.Classify(scan, Ctx());
        Assert.Equal(r.UsedBytes, r.Categories.Sum(c => c.Bytes));
    }

    [Fact]
    public void CancelGivesPartialResult()
    {
        BuildDrive();
        int calls = 0;
        var scan = new StorageWalker(new StorageWalker.Options
        {
            VolumeOverride = (1000 * M, 400 * M), LowPriority = false, KeepThreshold = 1, Threads = 1,
            IsCancelled = () => ++calls > 5,
        }).Scan(_root);
        Assert.True(scan.IsPartial);
        Assert.True(scan.Tree.Bytes < ExpectedMeasured);
        var r = StorageClassifier.Classify(scan, Ctx());
        Assert.True(r.IsPartial);
        Assert.Contains(r.Notes, n => n.Contains("끝까지"));
    }

    [Fact]
    public void ProgressIsReported()
    {
        BuildDrive();
        var seen = new List<StorageProgress>();
        new StorageWalker(new StorageWalker.Options
        {
            VolumeOverride = (1000 * M, 400 * M), LowPriority = true, Threads = 1, Progress = p => { lock (seen) seen.Add(p); },
        }).Scan(_root);
        Assert.NotEmpty(seen); // 처음 폴더에서 한 번은 알린다
        Assert.StartsWith(_root, seen[0].CurrentPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CacheRoundTripsTheTree()
    {
        BuildDrive();
        var scan = Walk();
        var cache = new StorageCache(_area.Dir("cache"));
        Assert.True(cache.Save(scan));
        var back = cache.Load(scan.Root);
        Assert.NotNull(back);
        Assert.Equal(scan.Tree.Bytes, back!.Tree.Bytes);
        Assert.Equal(scan.Tree.Child("Users")!.Child("me")!.Child(".android")!.Bytes, back.Tree.Child("Users")!.Child("me")!.Child(".android")!.Bytes);
        Assert.Equal(scan.RootFiles.Count, back.RootFiles.Count);
        // 파일 이름 목록은 넣지 않는다(폴더 이름과 크기만)
        string json = File.ReadAllText(cache.PathFor(scan.Root));
        Assert.DoesNotContain("report.docx", json);
        Assert.DoesNotContain("pixel.img", json);
        // 하루가 지났거나 여유 공간이 2 GB 넘게 바뀌면 다시 분석을 권한다
        Assert.False(StorageCache.IsStale(scan, scan.FreeBytes, scan.ScannedAt.AddHours(1)));
        Assert.True(StorageCache.IsStale(scan, scan.FreeBytes, scan.ScannedAt.AddHours(25)));
        Assert.True(StorageCache.IsStale(scan, scan.FreeBytes + (3L << 30), scan.ScannedAt));
        // 깨진 캐시는 무시
        File.WriteAllText(cache.PathFor(scan.Root), "{not json");
        Assert.Null(cache.Load(scan.Root));
    }

    [Fact]
    public void CausesMergeTwoBigAppsIntoOneLine()
    {
        var cats = new List<StorageCategorySummary>
        {
            new() { Id = StorageCategory.apps, Title = "", Summary = "", Bytes = 0, Groups =
            [
                new StorageGroup { Name = "메이플스토리", Bytes = 63 * M, Kind = StorageGroupKind.app },
                new StorageGroup { Name = "배틀그라운드", Bytes = 48 * M, Kind = StorageGroupKind.app },
            ] },
            new() { Id = StorageCategory.devTools, Title = "", Summary = "", Bytes = 0, Groups =
                [new StorageGroup { Name = "Android 에뮬레이터(.android)", Bytes = 37 * M, Kind = StorageGroupKind.folder }] },
            new() { Id = StorageCategory.userFiles, Title = "", Summary = "", Bytes = 0, Groups =
                [new StorageGroup { Name = "다운로드", Bytes = 2 * M, Kind = StorageGroupKind.folder }] },
        };
        var causes = StorageClassifier.Causes(cats);
        Assert.Equal(3, causes.Count);
        Assert.StartsWith("앱·게임 두 개가", causes[0].Title);
        Assert.Contains("메이플스토리", causes[0].Detail);
        Assert.Contains(".android 안의 가상 기기", causes[1].Detail);
    }

    [Fact]
    public void StorageCodeNeverDeletesOrMoves()
    {
        // 저장 공간 분석은 읽기 전용: Storage 폴더 · 화면 · 뷰모델에 지우기 · 옮기기 · 정리 호출이 없다(BannedSymbols와 별도로 문자열로도 확인)
        string repo = FindRepo();
        var files = Directory.GetFiles(Path.Combine(repo, @"src\Sweeply.Core\Storage"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(repo, @"src\Sweeply.App"), "Storage*.cs", SearchOption.AllDirectories));
        foreach (var f in files)
        {
            string text = File.ReadAllText(f);
            Assert.DoesNotMatch(new Regex(@"\b(File|Directory)\.(Delete|Move|Replace)\b|\.Delete\(|MoveToRecycleBin|Cleaner|DeleteSubKey|SetValue\(|RemovePackage"), text);
        }
    }

    private static string FindRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Sweeply.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("Sweeply.slnx");
    }
}
