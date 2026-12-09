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
