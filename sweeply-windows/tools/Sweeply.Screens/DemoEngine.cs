using Sweeply.App.Services;
using Sweeply.Core;

namespace Sweeply.Screens;

/// <summary>
/// 파일 시스템을 전혀 건드리지 않는 가짜 엔진(상태 화면 캡처용). 크기는 진단 보고서 2.2의 측정값을 반올림했고,
/// 경로 · 이름은 지어낸 것이다.
/// </summary>
internal sealed class DemoEngine : ISweeplyEngine
{
    private const long MB = 1024 * 1024, GB = MB * 1024;
    private readonly ManualResetEventSlim _gate = new(false);

    public bool HoldScan { get; set; }
    public bool HoldClean { get; set; }
    public bool Empty { get; set; }
    public string ProfilePath => @"C:\Users\사용자";

    public void Release()
    {
        _gate.Set();
        HoldScan = HoldClean = false;
    }

    private void Wait(Func<bool> isCancelled)
    {
        while (!_gate.Wait(50))
            if (isCancelled()) throw new OperationCanceledException();
        _gate.Reset();
    }

    private static JunkItem Item(JunkCategory c, string name, string path, long size, Safety s = Safety.safe, string? note = null) => new()
    {
        Id = $"{c}:{path}",
        Category = c,
        Name = name,
        DisplayPath = path,
        Safety = s,
        Note = note,
        Size = size,
        FileCount = 10,
        Targets = s == Safety.infoOnly || c == JunkCategory.recycleBin ? [] : [@"C:\demo\x"],
        Root = s == Safety.infoOnly ? null : @"C:\demo",
    };

    public JunkScanResult ScanJunk(Func<bool> isCancelled)
    {
        if (HoldScan) Wait(isCancelled);
        if (Empty)
            return new JunkScanResult { ScannedAt = DateTimeOffset.Now, Items = [] };
        return new JunkScanResult
        {
            ScannedAt = DateTimeOffset.Now,
            Items =
            [
                Item(JunkCategory.tempFiles, "임시 파일(7일 넘은 것)", @"%USERPROFILE%\AppData\Local\Temp", (long)(4.5 * GB)),
                Item(JunkCategory.browserCaches, "Chrome · Profile 1 · Cache", @"%USERPROFILE%\AppData\Local\Google\Chrome\User Data\Profile 1\Cache", 401 * MB),
                Item(JunkCategory.browserCaches, "Edge · Default · Cache", @"%USERPROFILE%\AppData\Local\Microsoft\Edge\User Data\Default\Cache", 5 * MB),
                Item(JunkCategory.appCaches, "Discord · Cache", @"%USERPROFILE%\AppData\Roaming\discord\Cache", 241 * MB),
                Item(JunkCategory.thumbnailCache, "탐색기 썸네일 캐시", @"%USERPROFILE%\AppData\Local\Microsoft\Windows\Explorer", 417 * MB),
                Item(JunkCategory.shaderCache, "NVIDIA DX 캐시", @"%USERPROFILE%\AppData\Local\NVIDIA\DXCache", 542 * MB),
                Item(JunkCategory.crashDumps, "앱 크래시 덤프", @"%USERPROFILE%\AppData\Local\CrashDumps", 172 * MB),
                Item(JunkCategory.developerCaches, "Gradle 캐시", @"%USERPROFILE%\.gradle\caches", (long)(9.95 * GB), Safety.caution, "다음 빌드 때 다시 받아요"),
                Item(JunkCategory.developerCaches, "npm 캐시", @"%USERPROFILE%\AppData\Local\npm-cache\_cacache", (long)(3.6 * GB), Safety.caution, "다음 설치 때 다시 받아요"),
                Item(JunkCategory.recycleBin, JunkScanner.RecycleBinName(@"C:\"), @"C:\$Recycle.Bin", (long)(2.3 * GB), Safety.caution),
                Item(JunkCategory.systemItems, "Windows Update 내려받기", @"C:\Windows\SoftwareDistribution\Download", 14 * MB, Safety.infoOnly),
            ],
            Unreadable = [@"C:\Windows\Temp", @"C:\ProgramData\Microsoft\Windows\WER"],
        };
    }

    public CleanReport Clean(IReadOnlySet<string> itemIds, JunkScanResult result, Func<bool> isCancelled)
    {
        if (HoldClean) Wait(isCancelled);
        var r = new CleanReport { ProcessedCount = 1214, FreedBytes = (long)(5.9 * GB) };
        r.SkippedItems.Add(new(@"%USERPROFILE%\AppData\Local\Microsoft\Windows\Explorer\thumbcache_1280.db", "사용 중"));
        r.SkippedItems.Add(new(@"%USERPROFILE%\AppData\Local\Microsoft\Windows\Explorer\thumbcache_256.db", "사용 중"));
        r.SkippedItems.Add(new(@"%USERPROFILE%\AppData\Local\Google\Chrome\User Data\Profile 1\Cache\Cache_Data", "사용 중"));
        r.SkippedItems.Add(new(@"%USERPROFILE%\AppData\Local\Temp\setup-log", "최근에 바뀐 임시 항목이라 건너뜀"));
        r.SkippedItems.Add(new(@"%USERPROFILE%\AppData\Local\Temp\locked", "권한 없음"));
        return r;
    }

    public LargeFileScanResult ScanLargeFiles(long minimumSize, Func<bool> isCancelled) => new()
    {
        ScannedAt = DateTimeOffset.Now,
        Root = "%USERPROFILE%",
        MinimumSize = minimumSize,
        Files =
        [
            File(@"Downloads\ubuntu-24.04.1-desktop-amd64.iso", (long)(5.9 * GB)),
            File(@"Downloads\Win11_24H2_Korean_x64.iso", (long)(5.4 * GB)),
            File(@"Videos\녹화\회의 녹화 2025-11-04.mp4", (long)(4.8 * GB)),
            File(@"Downloads\android-studio-installer.exe", (long)(1.2 * GB)),
        ],
        Skipped = [new(@"%USERPROFILE%\OneDrive", "클라우드 동기화 폴더(OneDrive · Dropbox …)는 건너뜀")],
    };

    private LargeFile File(string rel, long size) => new()
    {
        Id = $@"%USERPROFILE%\{rel}",
        Path = $@"{ProfilePath}\{rel}",
        Name = System.IO.Path.GetFileName(rel),
        Size = size,
        Modified = new DateTimeOffset(2025, 8, 19, 0, 0, 0, TimeSpan.FromHours(9)),
    };

    public CleanReport MoveToRecycleBin(IReadOnlySet<string> fileIds, LargeFileScanResult result, Func<bool> isCancelled)
    {
        var moved = result.Files.Where(f => fileIds.Contains(f.Id)).ToList();
        var r = new CleanReport { ProcessedCount = moved.Count - 1, TrashedBytes = moved.Skip(1).Sum(f => f.Size) };
        if (moved.Count > 0) r.SkippedItems.Add(new(moved[0].Id, "사용 중"));
        return r;
    }
}
