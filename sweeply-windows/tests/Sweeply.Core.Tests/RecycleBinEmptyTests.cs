namespace Sweeply.Core.Tests;

/// <summary>
/// 휴지통 비우기(스마트 스캔의 '주의' 항목). 실제 휴지통은 절대 비우지 않는다 — 모두 가짜 비우기(<see cref="FakeEmptier"/>)로 시험한다.
/// </summary>
public class RecycleBinEmptyTests
{
    private sealed class FakeEmptier : IRecycleBinEmptier
    {
        public Dictionary<string, (long Bytes, long Items)> Bins { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Emptied { get; } = [];
        public int Result { get; set; }
        public Action? BeforeEmpty { get; set; }

        public (long Bytes, long Items)? Query(string driveRoot) => Bins.TryGetValue(driveRoot, out var b) ? b : null;

        public int Empty(string driveRoot)
        {
            BeforeEmpty?.Invoke();
            Emptied.Add(driveRoot);
            if (Result >= 0) Bins[driveRoot] = (0, 0);
            return Result;
        }
    }

    private static JunkItem Bin(string drive, long size = 5000, int count = 3) => new()
    {
        Id = $"recycleBin:{drive}",
        Category = JunkCategory.recycleBin,
        Name = JunkScanner.RecycleBinName(drive),
        DisplayPath = drive + "$Recycle.Bin",
        Safety = Safety.caution,
        Size = size,
        FileCount = count,
    };

    private static JunkScanResult Result(params JunkItem[] items) => new() { ScannedAt = DateTimeOffset.Now, Items = items };

    private static (Cleaner Cleaner, FakeEmptier Emptier, FakeProfile Fp) Make(bool realUser = true)
    {
        var fp = new FakeProfile();
        var emptier = new FakeEmptier();
        var locations = fp.Locations with { IsRealUser = realUser };
        var cleaner = new Cleaner(locations, new FakeTrasher(fp.Area.Dir("bin")), emptier) { FixedDriveRoots = () => [@"C:\", @"D:\"] };
        return (cleaner, emptier, fp);
    }

    [Fact]
    public void RecycleBinItemIsRemovableButNotSelectedByDefaultAndSaysPermanent()
    {
        var item = Bin(@"C:\");
        Assert.True(item.IsRemovable);
        Assert.False(item.IsSelectedByDefault);
        Assert.Contains("영구 삭제 — 되돌릴 수 없음", item.Name);
        Assert.StartsWith("영구 삭제 — 되돌릴 수 없음", JunkScanner.RecycleBinNote);
    }

    [Fact]
    public void EmptiesOnlyTheChosenFixedDriveAndReportsFreedBytes()
    {
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"C:\"] = (5000, 3);
        emptier.Bins[@"D:\"] = (7000, 2);
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\" }, Result(Bin(@"C:\"), Bin(@"D:\", 7000, 2)));
        Assert.Equal([@"C:\"], emptier.Emptied);
        Assert.Equal(5000, report.FreedBytes);
        Assert.Equal(1, report.ProcessedCount);
        Assert.Empty(report.SkippedItems);
        Assert.Equal((7000L, 2L), emptier.Bins[@"D:\"]);
    }

    /// <summary>B1 회귀: 스캔 뒤 휴지통에 새 파일이 들어오면(예: 큰 파일에서 방금 옮김) 확인 창에 보인 것보다 많이 지우지 않는다.</summary>
    [Theory]
    [InlineData(5000 + 20_000, 4)] // 크기 · 개수가 늘었다(방금 옮긴 파일)
    [InlineData(5000, 4)]          // 개수만 바뀌었다
    [InlineData(4000, 3)]          // 크기만 바뀌었다(줄어든 것도 확인 창과 다르다)
    [InlineData(3000, 1)]          // 일부를 사용자가 되살렸다
    public void BinThatChangedSinceTheScanIsNotEmptied(long bytesNow, long itemsNow)
    {
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"C:\"] = (bytesNow, itemsNow);
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\" }, Result(Bin(@"C:\", 5000, 3)));
        Assert.Empty(emptier.Emptied);
        Assert.Equal(0, report.FreedBytes);
        Assert.Equal(Cleaner.RecycleBinChangedReason, Assert.Single(report.SkippedItems).Reason);
        Assert.Contains(report.Notes, n => n.Contains("비우지 않았습니다", StringComparison.Ordinal));
    }

    [Fact]
    public void StopBeforeEmptyingLeavesTheBinAlone()
    {
        using var fp = new FakeProfile();
        var emptier = new FakeEmptier();
        emptier.Bins[@"C:\"] = (5000, 3);
        emptier.Bins[@"D:\"] = (7000, 2);
        var cleaner = new Cleaner(fp.Locations with { IsRealUser = true }, new FakeTrasher(fp.Area.Dir("bin")), emptier) { FixedDriveRoots = () => [@"C:\", @"D:\"] };
        bool stop = false;
        emptier.BeforeEmpty = () => stop = true; // 첫 드라이브를 비우는 동안 '멈추기'
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\", @"recycleBin:D:\" }, Result(Bin(@"C:\"), Bin(@"D:\", 7000, 2)), () => stop);
        Assert.Equal([@"C:\"], emptier.Emptied);
        Assert.Contains(report.SkippedItems, s => s.Reason == "취소됨");
        Assert.Equal((7000L, 2L), emptier.Bins[@"D:\"]);
    }

    [Fact]
    public void AlreadyCancelledNeverEmpties()
    {
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"C:\"] = (5000, 3);
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\" }, Result(Bin(@"C:\")), () => true);
        Assert.Empty(emptier.Emptied);
        Assert.Equal("취소됨", Assert.Single(report.SkippedItems).Reason);
    }

    [Fact]
    public void JunkIsDeletedBeforeTheBinIsEmptied()
    {
        // 휴지통은 되돌릴 수 없으므로 맨 끝: 정크를 지우는 중 멈추면 휴지통은 그대로다
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"C:\"] = (5000, 3);
        string dump = fp.Write(fp.Local(@"CrashDumps\a.dmp"), new string('d', 100));
        var scan = new JunkScanner(fp.Locations).Scan();
        var dumpItem = scan.ItemsIn(JunkCategory.crashDumps).Single();
        var result = Result([.. scan.Items, Bin(@"C:\")]);
        bool deletedFirst = false;
        emptier.BeforeEmpty = () => deletedFirst = !File.Exists(dump);
        cleaner.Clean(new HashSet<string> { dumpItem.Id, @"recycleBin:C:\" }, result);
        Assert.True(deletedFirst);
        Assert.Equal([@"C:\"], emptier.Emptied);
    }

    [Fact]
    public void ForgedDriveOrPathIsRefused()
    {
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"Z:\"] = (5000, 3);
        var forged = Result(Bin(@"Z:\"), Bin(@"C:\Users\x\Documents\") with { Id = @"recycleBin:C:\Users\x\Documents\" });
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:Z:\", @"recycleBin:C:\Users\x\Documents\" }, forged);
        Assert.Empty(emptier.Emptied);
        Assert.Equal(2, report.SkippedItems.Count);
        Assert.All(report.SkippedItems, s => Assert.Equal("고정 드라이브의 휴지통이 아님", s.Reason));
    }

    [Fact]
    public void FakeProfileNeverEmptiesTheRecycleBin()
    {
        var (cleaner, emptier, fp) = Make(realUser: false);
        using var _ = fp;
        emptier.Bins[@"C:\"] = (5000, 3);
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\" }, Result(Bin(@"C:\")));
        Assert.Empty(emptier.Emptied);
        Assert.Single(report.SkippedItems);
    }

    [Fact]
    public void ShellFailureIsReportedNotHidden()
    {
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"C:\"] = (5000, 3);
        emptier.Result = unchecked((int)0x80004005);
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\" }, Result(Bin(@"C:\")));
        Assert.Equal(0, report.FreedBytes);
        Assert.Contains(report.SkippedItems, s => s.Reason.StartsWith("휴지통을 비우지 못함", StringComparison.Ordinal));
    }

    [Fact]
    public void AlreadyEmptyOrUnknownBinIsSkipped()
    {
        var (cleaner, emptier, fp) = Make();
        using var _ = fp;
        emptier.Bins[@"C:\"] = (0, 0);
        var report = cleaner.Clean(new HashSet<string> { @"recycleBin:C:\", @"recycleBin:D:\" }, Result(Bin(@"C:\"), Bin(@"D:\")));
        Assert.Empty(emptier.Emptied);
        Assert.Contains(report.SkippedItems, s => s.Reason == "휴지통이 이미 비어 있음");
        Assert.Contains(report.SkippedItems, s => s.Reason == "휴지통 크기를 확인할 수 없어 비우지 않음");
    }

    [Fact]
    public void ShellEmptierRefusesAnythingButADriveRoot()
    {
        // null · 빈 문자열이면 셸이 모든 드라이브를 비운다 — 진짜 셸을 부르기 전에 거부되는지만 본다
        var e = new ShellRecycleBinEmptier();
        Assert.True(e.Empty("") < 0);
        Assert.True(e.Empty(@"C:\Users") < 0);
        Assert.True(e.Empty("C:") < 0);
    }
}
