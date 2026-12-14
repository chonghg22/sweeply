using Sweeply.Core;
using Sweeply.Core.Storage;

namespace Sweeply.App.Services;

/// <summary>
/// 저장 공간 분석 화면 → <see cref="Sweeply.Core.Storage"/> 입구. <b>읽기만 한다</b>: 폴더를 걷고, 분류하고, 캐시를 읽고 쓰고, 탐색기로 폴더를 연다.
/// 지우기 · 옮기기 API는 부르지 않는다(지우기는 늘 스마트 스캔 · 앱 제거 · 큰 파일 찾기의 확인 창을 거친다).
/// </summary>
public interface IStorageEngine
{
    /// <summary>분석할 드라이브(Windows 드라이브, 예: <c>C:\</c>)</summary>
    string Root { get; }
    StorageScan? LoadCached();
    StorageScan Analyze(Action<StorageProgress> progress, Func<bool> isCancelled);
    StorageReport Classify(StorageScan scan, JunkScanResult? junk);
    /// <summary>지금 여유 공간(캐시가 오래됐는지 볼 때)</summary>
    long? CurrentFree();
    /// <summary>탐색기로 연다(셸 없이 explorer.exe). 없는 폴더면 false.</summary>
    bool OpenFolder(string path);
}

public sealed class CoreStorageEngine : IStorageEngine
{
    private readonly StorageCache _cache;
    private IReadOnlyList<AppEntry>? _apps;

    public CoreStorageEngine(StorageCache? cache = null, string? root = null)
    {
        _cache = cache ?? new StorageCache();
        Root = root ?? StorageAnalyzer.SystemRoot;
    }

    public string Root { get; }

    public StorageScan? LoadCached() => _cache.Load(Root);

    public StorageScan Analyze(Action<StorageProgress> progress, Func<bool> isCancelled)
    {
        var scan = StorageAnalyzer.Walk(Root, new StorageWalker.Options
        {
            Progress = progress,
            IsCancelled = isCancelled,
            LowPriority = true,
            RescuePaths = StorageAnalyzer.PackageFolders(),
        });
        _apps = null; // 앱 목록도 새로 읽는다
        if (!scan.IsPartial) _cache.Save(scan);
        return scan;
    }

    public StorageReport Classify(StorageScan scan, JunkScanResult? junk)
    {
        _apps ??= ReadApps();
        return StorageAnalyzer.Classify(scan, _apps, junk);
    }

    private static IReadOnlyList<AppEntry> ReadApps()
    {
        try { return AppInventory.Scan(includeMsix: false).Apps; }
        catch (Exception e) when (e is not OutOfMemoryException) { return []; }
    }

    public long? CurrentFree()
    {
        try { return new System.IO.DriveInfo(Root).TotalFreeSpace; }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public bool OpenFolder(string path)
    {
        try
        {
            LaunchedProcess.OpenFolderInExplorer(path);
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }
}
