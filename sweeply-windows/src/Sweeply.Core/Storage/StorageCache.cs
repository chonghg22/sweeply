using System.Text.Json;

namespace Sweeply.Core.Storage;

/// <summary>
/// 저장 공간 분석 결과 캐시(<c>%LOCALAPPDATA%\Sweeply\storage\C.json</c>). 폴더 트리(이름과 크기)만 넣고 파일 이름은 넣지 않는다.
/// 화면은 캐시를 먼저 보여 주고, 하루가 지났거나 여유 공간이 2 GB 넘게 바뀌면 '다시 분석할까요?'만 묻는다(자동으로 다시 걷지 않는다).
/// </summary>
public sealed class StorageCache
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);
    public const long StaleFreeChange = 2L << 30;

    private readonly string _dir;

    public StorageCache(string? directory = null) =>
        _dir = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweeply", "storage");

    public string PathFor(string root) => Path.Combine(_dir, $"{char.ToUpperInvariant(root[0])}.json");

    public StorageScan? Load(string root)
    {
        try
        {
            string p = PathFor(root);
            if (!File.Exists(p)) return null;
            using var s = File.OpenRead(p);
            var scan = JsonSerializer.Deserialize(s, StorageJson.Default.StorageScan);
            return scan is { Format: StorageScan.CurrentFormat } && string.Equals(scan.Root, root, StringComparison.OrdinalIgnoreCase) ? scan : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>저장(앱 자신의 폴더에 쓴다). 실패해도 분석 결과는 그대로 쓴다.</summary>
    public bool Save(StorageScan scan)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(PathFor(scan.Root), JsonSerializer.Serialize(scan, StorageJson.Default.StorageScan));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>다시 분석을 권할 때인가(하루가 지났거나 여유 공간이 2 GB 넘게 바뀜)</summary>
    public static bool IsStale(StorageScan scan, long currentFree, DateTimeOffset now) =>
        now - scan.ScannedAt > StaleAfter || Math.Abs(currentFree - scan.FreeBytes) > StaleFreeChange;
}

/// <summary>저장 공간 분석 입구: 걷기 → 시스템 파일 크기 → 분류. 읽기만 한다(지우기 · 옮기기 없음).</summary>
public static class StorageAnalyzer
{
    /// <summary>Windows가 설치된 드라이브 루트(보통 <c>C:\</c>)</summary>
    public static string SystemRoot => Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) is { Length: 3 } r
        ? char.ToUpperInvariant(r[0]) + @":\" : @"C:\";

    public static StorageScan Walk(string root, StorageWalker.Options? options = null) => new StorageWalker(options).Scan(root);

    /// <summary>
    /// 이 PC의 스토어 앱 패키지 폴더(프레임워크 포함). <c>Program Files\WindowsApps</c>는 목록을 못 읽지만 패키지 폴더는 읽혀
    /// 따로 걸어 '알 수 없음'을 줄인다. 못 읽으면 빈 목록.
    /// </summary>
    public static IReadOnlyList<string> PackageFolders()
    {
        try
        {
            return AppInventory.ReadPackages([]).Select(p => p.InstallLocation).OfType<string>().Where(p => p.Length > 3)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return [];
        }
    }

    /// <summary>이 PC의 위치 · 앱 목록 · 스마트 스캔 결과로 분류한다.</summary>
    public static StorageReport Classify(StorageScan scan, IEnumerable<AppEntry>? apps, JunkScanResult? junk, SystemFiles.Sources? sources = null) =>
        StorageClassifier.Classify(scan, StorageContext.Current(scan.Root, apps, junk, SystemFiles.Read(scan.Root, scan.RootFiles, sources)));
}
