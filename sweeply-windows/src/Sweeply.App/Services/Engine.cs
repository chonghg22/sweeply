using Sweeply.Core;

namespace Sweeply.App.Services;

/// <summary>
/// 화면이 쓰는 엔진 입구. 스캔 결과와 그 안의 항목 ID만 주고받는다(임의 경로는 받지 않는다).
/// 실제 구현은 <see cref="CoreEngine"/> 하나이고, 지우기 · 휴지통은 그 안의 <see cref="Cleaner"/>만 한다.
/// </summary>
public interface ISweeplyEngine
{
    JunkScanResult ScanJunk(Func<bool> isCancelled);

    /// <summary>정크 정리. 반드시 확인 창을 거친 뒤에만 부른다(<see cref="ViewModels.SmartScanViewModel"/>가 지킨다).</summary>
    CleanReport Clean(IReadOnlySet<string> itemIds, JunkScanResult result, Func<bool> isCancelled);

    LargeFileScanResult ScanLargeFiles(long minimumSize, Func<bool> isCancelled);

    /// <summary>큰 파일을 휴지통으로. 반드시 확인 창을 거친 뒤에만 부른다.</summary>
    CleanReport MoveToRecycleBin(IReadOnlySet<string> fileIds, LargeFileScanResult result, Func<bool> isCancelled);

    /// <summary>표시용 프로필 경로(예: <c>C:\Users\홍길동</c>)</summary>
    string ProfilePath { get; }
}

/// <summary>Sweeply.Core를 그대로 부르는 엔진.</summary>
public sealed class CoreEngine : ISweeplyEngine
{
    private readonly UserLocations _locations;
    private readonly Cleaner _cleaner;

    public CoreEngine(UserLocations locations) : this(locations, new Cleaner(locations)) { }

    /// <summary>시험이 가짜 휴지통을 끼운 Cleaner를 넣는다.</summary>
    internal CoreEngine(UserLocations locations, Cleaner cleaner)
    {
        _locations = locations;
        _cleaner = cleaner;
    }

    public string ProfilePath => _locations.Profile;

    public JunkScanResult ScanJunk(Func<bool> isCancelled) => new JunkScanner(_locations).Scan(isCancelled);

    public CleanReport Clean(IReadOnlySet<string> itemIds, JunkScanResult result, Func<bool> isCancelled) =>
        _cleaner.Clean(itemIds, result, isCancelled);

    public LargeFileScanResult ScanLargeFiles(long minimumSize, Func<bool> isCancelled) =>
        new LargeFileScanner(_locations, null, minimumSize).Scan(isCancelled);

    public CleanReport MoveToRecycleBin(IReadOnlySet<string> fileIds, LargeFileScanResult result, Func<bool> isCancelled) =>
        _cleaner.MoveToRecycleBin(fileIds, result, isCancelled);
}
