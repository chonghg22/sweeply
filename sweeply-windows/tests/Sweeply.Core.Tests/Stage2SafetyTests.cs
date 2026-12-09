using Microsoft.Win32;
using Sweeply.Core.Native;

namespace Sweeply.Core.Tests;

/// <summary>
/// 2단계 준비 안전 보강 시험. 실제로 지우거나 옮기는 것은 모두 <see cref="FakeProfile"/>(임시 폴더) 안에서만 한다.
/// 셸 휴지통을 실제로 부르는 시험은 없다(<see cref="ShellTrasher.DryRun"/> 또는 사전 확인에서 멈춘다).
/// </summary>
public class RecycleSwapTests
{
    private static (Cleaner Cleaner, FakeTrasher Trasher, string Bin) Make(FakeProfile fp)
    {
        var bin = fp.Area.Dir("bin");
        var t = new FakeTrasher(bin);
        return (new Cleaner(fp.Locations, t), t, bin);
    }

    [Fact]
    public void FileReplacedBetweenCheckAndMoveIsNotRecycled()
    {
        using var fp = new FakeProfile();
        var file = fp.Write(fp.P(@"Downloads\movie.mkv"), "original");
        var (cleaner, trasher, bin) = Make(fp);
        // 검사(핸들 열기)와 이동 사이에 다른 프로세스가 파일을 지우고 같은 이름으로 다른 파일을 만든다
        cleaner.BeforeRecycleVerify = item =>
        {
            File.Delete(item.FinalPath);
            File.WriteAllText(item.FinalPath, "swapped-in");
        };
        var r = cleaner.Remove([file], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        Assert.Equal(0, r.ProcessedCount);
        Assert.Matches("바꿔치기|바뀜", Assert.Single(r.SkippedItems).Reason);
        Assert.Empty(trasher.Moved);
        Assert.Empty(Directory.GetFiles(bin));
        Assert.Equal("swapped-in", File.ReadAllText(file));
    }

    [Fact]
    public void ParentCannotBeSwappedForAJunctionWhileMoving()
    {
        using var fp = new FakeProfile();
        var parent = fp.P(@"Downloads\videos");
        var file = fp.Write(Path.Combine(parent, "movie.mkv"), "original");
        // 바깥에 같은 이름의 파일 — 정션 바꿔치기가 통하면 이것이 옮겨진다
        var decoy = fp.Write(Path.Combine(fp.Outside, "movie.mkv"), "decoy");
        var (cleaner, trasher, bin) = Make(fp);
        Exception? swapError = null;
        cleaner.BeforeRecycleVerify = _ =>
        {
            try
            {
                Directory.Move(parent, parent + "-old");
                Links.Junction(parent, fp.Outside);
            }
            catch (IOException e) { swapError = e; }
        };
        var r = cleaner.Remove([file], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        // 부모를 공유 삭제 없이 고정했으므로 이름 바꾸기 자체가 막힌다
        Assert.NotNull(swapError);
        Assert.Equal(1, r.ProcessedCount);
        Assert.Equal("original", File.ReadAllText(Assert.Single(Directory.GetFiles(bin))));
        Assert.Equal("decoy", File.ReadAllText(decoy));
    }

    [Fact]
    public void GrandparentCannotBeRenamedWhileMoving()
    {
        using var fp = new FakeProfile();
        var grand = fp.P(@"Downloads\a");
        var file = fp.Write(Path.Combine(grand, @"b\movie.mkv"), "original");
        var decoy = fp.Write(Path.Combine(fp.Outside, @"b\movie.mkv"), "decoy");
        var (cleaner, _, bin) = Make(fp);
        Exception? swapError = null;
        cleaner.BeforeRecycleVerify = _ =>
        {
            try
            {
                Directory.Move(grand, grand + "-old");
                Links.Junction(grand, fp.Outside);
            }
            catch (IOException e) { swapError = e; }
        };
        var r = cleaner.Remove([file], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        Assert.NotNull(swapError);
        Assert.Equal(1, r.ProcessedCount);
        Assert.Equal("original", File.ReadAllText(Assert.Single(Directory.GetFiles(bin))));
        Assert.Equal("decoy", File.ReadAllText(decoy));
    }

    [Fact]
    public void FileRenamedAwayBeforeMoveIsSkipped()
    {
        using var fp = new FakeProfile();
        var file = fp.Write(fp.P(@"Downloads\movie.mkv"), "original");
        var (cleaner, trasher, _) = Make(fp);
        cleaner.BeforeRecycleVerify = item => File.Move(item.FinalPath, item.FinalPath + ".renamed");
        var r = cleaner.Remove([file], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        Assert.Equal(0, r.ProcessedCount);
        Assert.Empty(trasher.Moved);
        Assert.True(File.Exists(file + ".renamed"));
    }

    /// <summary>
    /// 실제 셸 경로(IFileOperation, 소스 생성 COM): 셸 항목까지 만들고, 셸에 넘기기 직전 확인이 바꿔치기를 잡는지.
    /// DryRun이라 셸 작업(PerformOperations)은 절대 부르지 않는다 — 사용자 휴지통을 건드리지 않는다.
    /// </summary>
    [Fact]
    public void ShellTrasherVerifiesIdentityRightBeforeTheShellOperation()
    {
        using var fp = new FakeProfile();
        var file = fp.Write(fp.P(@"Downloads\movie.mkv"), "original");
        var cleaner = new Cleaner(fp.Locations);
        var guard = cleaner.TrashGuard();

        using (var item = guard.Open(file, GuardAccess.ReadAttributes, out var rej))
        {
            Assert.NotNull(item);
            // 바꿔치기 없음: COM 생성 · 셸 항목 · DeleteItem(진행 싱크)까지 성공하고 확인을 통과한다
            var ok = new ShellTrasher { DryRun = true, IsInteractiveSession = () => true }.MoveToRecycleBin(item!);
            Assert.Equal("시험: 셸 작업을 부르지 않음", ok.Reason);
        }
        using (var item = guard.Open(file, GuardAccess.ReadAttributes, out _))
        {
            var swapped = new ShellTrasher
            {
                DryRun = true,
                IsInteractiveSession = () => true,
                BeforeFinalVerify = i => { File.Delete(i.FinalPath); File.WriteAllText(i.FinalPath, "swapped-in"); },
            }.MoveToRecycleBin(item!);
            Assert.Equal(TrashOutcome.Failed, swapped.Outcome);
            Assert.Matches("바꿔치기|바뀜", swapped.Reason);
        }
        Assert.Equal("swapped-in", File.ReadAllText(file));
    }
}

/// <summary>실제 셸 휴지통(CI 전용). 셸이 지우기 직전(PreDeleteItem)에 바꿔치기를 잡아 그 항목을 취소하는지.</summary>
public class ShellPreDeleteTests
{
    [Fact]
    public void SwapAfterFinalVerifyIsVetoedInsideTheShell_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_REAL_RECYCLE") != "1")
            Assert.Skip("실제 셸 시험은 CI에서만(SWEEPLY_TEST_REAL_RECYCLE=1)");
        using var fp = new FakeProfile();
        var file = fp.Write(fp.P(@"Downloads\movie.mkv"), "original");
        var guard = new Cleaner(fp.Locations).TrashGuard();
        using var item = guard.Open(file, GuardAccess.ReadAttributes, out var rej);
        Assert.NotNull(item);
        var result = new ShellTrasher
        {
            // 마지막 확인을 통과한 뒤 셸이 돌기 직전: 검사한 파일을 옆으로 치우고 같은 이름에 다른 파일을 둔다
            BeforePerform = i => { File.Move(i.FinalPath, i.FinalPath + ".moved"); File.WriteAllText(i.FinalPath, "swapped-in"); },
        }.MoveToRecycleBin(item!);
        Assert.True(result.Outcome == TrashOutcome.Failed, $"{result.Outcome}: {result.Reason}");
        Assert.Matches("바꿔치기|바뀜|다름", result.Reason);
        Assert.Equal("swapped-in", File.ReadAllText(file)); // 바꿔친 파일은 휴지통으로 가지 않았다(셸 안에서 취소됨)
        Assert.Equal("original", File.ReadAllText(file + ".moved"));
    }
}

public class RecyclePolicyTests
{
    private const string Guid1 = "{11111111-2222-3333-4444-555555555555}";
    private const long Total = 100L * 1024 * 1024 * 1024; // 100GB

    private static RecycleBinPolicy.RegistryRead Reg(params (RegistryHive Hive, string Key, string Name, object Value)[] values) =>
        (hive, key, name) => values.FirstOrDefault(v => v.Hive == hive && v.Key == key && v.Name == name).Value;

    private static string VolKey => $@"{RecycleBinPolicy.BitBucketKey}\Volume\{Guid1}";

    [Fact]
    public void GroupPolicyNoRecycleFilesDisablesTheBin()
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            var p = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((hive, RecycleBinPolicy.PolicyKey, "NoRecycleFiles", 1),
                (RegistryHive.CurrentUser, VolKey, "MaxCapacity", 10_000)));
            Assert.True(p.Disabled);
            Assert.Contains("NoRecycleFiles", p.SkipReason(1));
        }
    }

    [Fact]
    public void GroupPolicyRecycleBinSizeOverridesTheVolumeSetting()
    {
        var p = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.LocalMachine, RecycleBinPolicy.PolicyKey, "RecycleBinSize", 1),
            (RegistryHive.CurrentUser, VolKey, "MaxCapacity", 50_000)));
        Assert.Equal(Total / 100, p.MaxCapacityBytes);
        Assert.Null(p.SkipReason(Total / 200));
        Assert.Contains("영구 삭제", p.SkipReason(Total / 50));
        var zero = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.CurrentUser, RecycleBinPolicy.PolicyKey, "RecycleBinSize", 0)));
        Assert.True(zero.Disabled);
    }

    [Fact]
    public void RecycleBinSizeUsesTheSmallerOfMachineAndUserPolicy()
    {
        var p = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.CurrentUser, RecycleBinPolicy.PolicyKey, "RecycleBinSize", 10),
            (RegistryHive.LocalMachine, RecycleBinPolicy.PolicyKey, "RecycleBinSize", 1)));
        Assert.Equal(Total / 100, p.MaxCapacityBytes);
        Assert.Contains("HKLM", p.CapacitySource);
        var q = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.CurrentUser, RecycleBinPolicy.PolicyKey, "RecycleBinSize", 2),
            (RegistryHive.LocalMachine, RecycleBinPolicy.PolicyKey, "RecycleBinSize", 30)));
        Assert.Equal(Total / 100 * 2, q.MaxCapacityBytes);
        Assert.Contains("HKCU", q.CapacitySource);
    }

    [Fact]
    public void VolumeSettingsNukeOnDeleteAndMaxCapacity()
    {
        Assert.True(RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.CurrentUser, VolKey, "NukeOnDelete", 1))).Disabled);
        var cap = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.CurrentUser, VolKey, "MaxCapacity", 10)));
        Assert.Equal(10L * 1024 * 1024, cap.MaxCapacityBytes);
        Assert.NotNull(cap.SkipReason(11L * 1024 * 1024));
        Assert.Null(cap.SkipReason(1024));
    }

    [Fact]
    public void LegacyGlobalSettingsAreHonored()
    {
        var p = RecycleBinPolicy.Evaluate(Guid1, Total, Reg((RegistryHive.LocalMachine, RecycleBinPolicy.BitBucketKey, "UseGlobalSettings", 1),
            (RegistryHive.LocalMachine, RecycleBinPolicy.BitBucketKey, "NukeOnDelete", 1)));
        Assert.True(p.Disabled);
    }

    [Fact]
    public void MissingSettingsUseALowDefaultAndUnknownVolumeRefuses()
    {
        var p = RecycleBinPolicy.Evaluate(Guid1, Total, Reg());
        Assert.Equal(Total / 20, p.MaxCapacityBytes);
        Assert.True(RecycleBinPolicy.Evaluate(null, Total, Reg()).Disabled);
        Assert.True(RecycleBinPolicy.Evaluate(Guid1, null, Reg()).Disabled);
    }

    /// <summary>실제 ShellTrasher의 사전 확인이 정책을 보고 건너뛰는지(셸은 부르지 않는다 — 사전 확인에서 멈춘다).</summary>
    [Fact]
    public void CleanerSkipsAndReportsWhenThePolicyWouldTurnTheMoveIntoAPermanentDelete()
    {
        using var fp = new FakeProfile();
        var small = fp.Write(fp.P(@"Downloads\small.bin"), new string('s', 5000));
        var big = fp.Write(fp.P(@"Downloads\big.bin"), new string('b', 3 * 1024 * 1024));
        var scan = new LargeFileScanner(fp.Locations, minimumSize: 1000).Scan();
        var ids = scan.Files.Select(f => f.Id).ToHashSet();

        var noRecycle = new ShellTrasher((hive, key, name) =>
            hive == RegistryHive.CurrentUser && key == RecycleBinPolicy.PolicyKey && name == "NoRecycleFiles" ? 1 : null) { DryRun = true, IsInteractiveSession = () => true };
        var r1 = new Cleaner(fp.Locations, noRecycle).MoveToRecycleBin(ids, scan);
        Assert.Equal(0, r1.ProcessedCount);
        Assert.Equal(2, r1.SkippedItems.Count);
        Assert.All(r1.SkippedItems, s => Assert.Contains("NoRecycleFiles", s.Reason));

        // 볼륨 최대 크기 1MB: 큰 파일만 건너뛴다(작은 파일은 사전 확인을 통과 — 그러면 셸을 부르게 되므로 큰 파일만 고른다)
        var tiny = new ShellTrasher((hive, key, name) =>
            hive == RegistryHive.CurrentUser && key.StartsWith(RecycleBinPolicy.BitBucketKey + @"\Volume\", StringComparison.Ordinal)
            && name == "MaxCapacity" ? 1 : null) { DryRun = true, IsInteractiveSession = () => true }; // 판정이 회귀해도 셸은 부르지 않는다
        var bigId = scan.Files.Single(f => f.Path == big).Id;
        var r2 = new Cleaner(fp.Locations, tiny).MoveToRecycleBin(new HashSet<string> { bigId }, scan);
        Assert.Equal(0, r2.ProcessedCount);
        Assert.Contains("최대 크기", Assert.Single(r2.SkippedItems).Reason);
        Assert.Null(tiny.CanRecycle(small, 5000));
        Assert.True(File.Exists(small));
        Assert.True(File.Exists(big));
    }
}

public class RecursiveSwapTests
{
    /// <summary>캐시 루트 안의 폴더 A(그 안에 B\f.txt, c.txt). 바깥에는 같은 모양의 미끼.</summary>
    private static (Cleaner Cleaner, PathGuard Guard, string Root, string A, string Decoys) Setup(FakeProfile fp)
    {
        var root = fp.Local("SomeCache");
        var a = Path.Combine(root, "A");
        fp.Write(Path.Combine(a, @"B\f.txt"), "cache");
        fp.Write(Path.Combine(a, "c.txt"), "cache");
        var decoys = fp.Area.Dir("decoys");
        fp.Write(Path.Combine(decoys, @"B\f.txt"), "decoy");
        fp.Write(Path.Combine(decoys, "c.txt"), "decoy");
        var cleaner = new Cleaner(fp.Locations);
        return (cleaner, cleaner.DeleteGuard([root]), root, a, decoys);
    }

    private static void AssertDecoysIntact(string decoys)
    {
        Assert.Equal("decoy", File.ReadAllText(Path.Combine(decoys, @"B\f.txt")));
        Assert.Equal("decoy", File.ReadAllText(Path.Combine(decoys, "c.txt")));
    }

    [Fact]
    public void ChildSwappedForAJunctionMidRecursionDeletesOnlyTheLink()
    {
        using var fp = new FakeProfile();
        var (cleaner, guard, _, a, decoys) = Setup(fp);
        bool swapped = false;
        cleaner.BeforeOpenChild = (parent, child) =>
        {
            if (swapped || child != "B") return;
            swapped = true;
            Directory.Move(Path.Combine(parent, "B"), Path.Combine(fp.Area.Base, "B-moved"));
            Links.Junction(Path.Combine(parent, "B"), decoys);
        };
        cleaner.Remove([a], Cleaner.Mode.Delete, guard);
        Assert.True(swapped);
        Assert.False(Directory.Exists(Path.Combine(a, "B"))); // 링크만 지워졌다
        AssertDecoysIntact(decoys);
    }

    [Fact]
    public void ParentSwappedForAJunctionMidRecursionStops()
    {
        using var fp = new FakeProfile();
        var (cleaner, guard, _, a, decoys) = Setup(fp);
        bool swapped = false;
        Exception? swapError = null;
        cleaner.BeforeOpenChild = (parent, child) =>
        {
            if (swapped) return;
            swapped = true;
            try
            {
                Directory.Move(a, a + "-old");
                Links.Junction(a, decoys);
            }
            catch (IOException e) { swapError = e; }
        };
        var r = cleaner.Remove([a], Cleaner.Mode.Delete, guard);
        Assert.True(swapped);
        AssertDecoysIntact(decoys);
        if (swapError is null)
        {
            // 바꿔치기가 됐다면: 부모 핸들의 지금 경로가 달라 자식을 하나도 열지 않는다
            Assert.Equal(0, r.ProcessedCount);
            Assert.Contains(r.SkippedItems, s => s.Reason.Contains(PathRejection.IdentityMismatch.Describe()));
            Assert.True(File.Exists(Path.Combine(a + "-old", "c.txt")));
        }
    }

    [Fact]
    public void GrandparentSwappedMidRecursionStops()
    {
        using var fp = new FakeProfile();
        var (cleaner, guard, _, a, decoys) = Setup(fp);
        bool swapped = false;
        Exception? swapError = null;
        cleaner.BeforeOpenChild = (parent, child) =>
        {
            if (swapped || child != "f.txt") return; // B 안에 들어간 뒤(A는 조부모)
            swapped = true;
            try
            {
                Directory.Move(a, a + "-old");
                Links.Junction(a, decoys);
            }
            catch (IOException e) { swapError = e; }
        };
        cleaner.Remove([a], Cleaner.Mode.Delete, guard);
        Assert.True(swapped);
        AssertDecoysIntact(decoys);
        // A 아래 B를 연 채라 A의 이름은 바꿀 수 없다(NTFS) — 바꿨다면 신원 확인이 막는다
        Assert.NotNull(swapError);
    }
}

public class CloudSyncRootTests
{
    /// <summary>
    /// 회귀(리뷰 B1): 실제 앱이 위치 목록을 만드는 길(<c>UserLocations.Build</c> — <see cref="UserLocations.Current"/>가 쓰는 바로 그 함수)에
    /// 동기화 루트가 들어가는지. 동기화 루트 찾기 함수를 시험이 직접 부르지 않는다.
    /// </summary>
    [Fact]
    public void RealAppLocationPathIncludesNonPlaceholderSyncRoots()
    {
        using var fp = new FakeProfile();
        var myDrive = fp.P("My Drive"); // Google Drive 미러(보통 파일 — placeholder 아님)
        var bigInDrive = fp.Write(Path.Combine(myDrive, "영상.mp4"), new string('g', 5000));
        var dropbox = fp.P(@"Documents\DB");
        var bigInDropbox = fp.Write(Path.Combine(dropbox, "big.bin"), new string('d', 5000));
        fp.Write(fp.Roaming(@"Dropbox\info.json"), "{\"personal\":{\"path\":" + System.Text.Json.JsonSerializer.Serialize(dropbox) + "}}");
        var registered = fp.P("Contoso Sync");
        var bigInRegistered = fp.Write(Path.Combine(registered, "big.bin"), new string('r', 5000));
        var normal = fp.Write(fp.P(@"Downloads\movie.mkv"), new string('n', 5000));

        var loc = UserLocations.Build(fp.Profile, fp.Local(""), fp.Roaming(""), fp.Local("Temp"), fp.Locations.KnownFolders,
            new Dictionary<string, string>(), registeredSyncRoots: [registered], isRealUser: false);
        foreach (var expect in new[] { myDrive, dropbox, registered })
            Assert.Contains(loc.CloudRoots, r => string.Equals(r, expect, StringComparison.OrdinalIgnoreCase));

        // 큰 파일 스캔에서 빠지고, 휴지통 대상이 되지 않는다
        var scan = new LargeFileScanner(loc, minimumSize: 1000).Scan();
        Assert.Equal(normal, Assert.Single(scan.Files).Path);
        var cleaner = new Cleaner(loc, new FakeTrasher(fp.Area.Dir("bin")));
        var r = cleaner.Remove([bigInDrive, bigInDropbox, bigInRegistered], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        Assert.Equal(0, r.ProcessedCount);
        Assert.All(r.SkippedItems, s => Assert.Equal(PathRejection.CloudSyncFolder.Describe(), s.Reason));
        Assert.True(File.Exists(bigInDrive) && File.Exists(bigInDropbox) && File.Exists(bigInRegistered));
    }

    /// <summary>
    /// 회귀(리뷰 B1, 실제 PC · 읽기 전용): <see cref="UserLocations.Current"/>가 이 PC에 등록된 모든 동기화 루트(SyncRootManager — 시험이 직접 읽음)와
    /// 프로필 바로 아래의 잘 알려진 동기화 폴더를 품는지.
    /// </summary>
    [Fact]
    public void CurrentUserLocationsIncludeEveryRegisteredSyncRoot_ReadOnly()
    {
        var expected = new List<string>();
        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var mgr = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager"))
        {
            foreach (var id in mgr?.GetSubKeyNames() ?? [])
            {
                using var users = mgr!.OpenSubKey(id + @"\UserSyncRoots");
                foreach (var sid in users?.GetValueNames() ?? [])
                    if (users!.GetValue(sid) is string p && p.Length > 3) expected.Add(p.TrimEnd('\\'));
            }
        }
        var profile = UserLocations.Current.Profile;
        foreach (var name in new[] { "My Drive", "Google Drive", "Dropbox", "Box", "iCloudDrive" })
            if (Directory.Exists(Path.Combine(profile, name))) expected.Add(Path.Combine(profile, name));
        var missing = expected.Where(e => !UserLocations.Current.CloudRoots.Contains(e, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(missing.Count == 0, "실제 앱 위치 목록에 빠진 동기화 루트: " + string.Join(", ", missing));
        Assert.Contains(UserLocations.Current.CloudRoots, r => r.EndsWith("OneDrive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FindsDropboxGoogleDriveICloudBoxAndRegisteredRoots()
    {
        using var fp = new FakeProfile();
        var dropboxTeam = fp.Area.Dir("Users", "홍 길동 test", "Dropbox (회사)");
        var dropbox = fp.Area.Dir("Users", "홍 길동 test", "MyDropboxElsewhere");
        fp.Write(fp.Roaming(@"Dropbox\info.json"),
            "{\"personal\":{\"path\":" + System.Text.Json.JsonSerializer.Serialize(dropbox) + ",\"host\":1},\"business\":{\"path\":" + System.Text.Json.JsonSerializer.Serialize(dropboxTeam) + "}}");
        foreach (var n in new[] { "Google Drive", "My Drive", "iCloudDrive", "Box", "Nextcloud" }) Directory.CreateDirectory(fp.P(n));
        Directory.CreateDirectory(fp.P("Boxing")); // 이름이 비슷할 뿐인 보통 폴더
        var registered = fp.P("Contoso Cloud");
        Directory.CreateDirectory(registered);

        var roots = CloudSyncRoots.Find(fp.Profile, fp.Roaming(""), fp.Local(""), [registered]);
        foreach (var expect in new[] { dropbox, dropboxTeam, fp.P("Google Drive"), fp.P("My Drive"), fp.P("iCloudDrive"), fp.P("Box"), fp.P("Nextcloud"), registered })
            Assert.Contains(roots, r => string.Equals(r, expect, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(roots, r => r.EndsWith("Boxing", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(CloudSyncRoots.ParseDropboxInfo("not json"));
    }

    [Fact]
    public void SyncRootsAreSkippedByLargeFileScanAndRefusedByTheTrashGuard()
    {
        using var fp = new FakeProfile();
        var gd = fp.P("Google Drive");
        var inDrive = fp.Write(Path.Combine(gd, "video.mp4"), new string('g', 5000));
        var normal = fp.Write(fp.P(@"Documents\video.mp4"), new string('n', 5000));
        var loc = fp.Locations with { CloudRoots = [.. fp.Locations.CloudRoots, .. CloudSyncRoots.Find(fp.Profile, fp.Roaming(""), fp.Local(""), [])] };
        var scan = new LargeFileScanner(loc, minimumSize: 1000).Scan();
        Assert.Equal(normal, Assert.Single(scan.Files).Path);
        Assert.Contains(scan.Skipped, s => s.Path.EndsWith("Google Drive") && s.Reason.Contains("클라우드"));
        var cleaner = new Cleaner(loc, new FakeTrasher(fp.Area.Dir("bin")));
        var r = cleaner.Remove([inDrive], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        Assert.Equal(PathRejection.CloudSyncFolder.Describe(), Assert.Single(r.SkippedItems).Reason);
        Assert.True(File.Exists(inDrive));
    }

    [Fact]
    public void CloudAttributesAreRecognizedWithoutOpening()
    {
        Assert.True(Win32.IsCloudOrOffline(Win32.FILE_ATTRIBUTE_PINNED, 0));
        Assert.True(Win32.IsCloudOrOffline(Win32.FILE_ATTRIBUTE_UNPINNED, 0));
        Assert.True(Win32.IsCloudOrOffline(Win32.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS, 0));
        Assert.True(Win32.IsCloudOrOffline(Win32.FILE_ATTRIBUTE_REPARSE_POINT, 0x9000301A)); // IO_REPARSE_TAG_CLOUD_3
        Assert.False(Win32.IsCloudOrOffline(Win32.FILE_ATTRIBUTE_REPARSE_POINT, Win32.IO_REPARSE_TAG_MOUNT_POINT));
    }

    /// <summary>
    /// Cloud Files API로 임시 폴더에 진짜 동기화 루트를 등록하고 placeholder를 만든다. 스캔 · 검사 · 정리가
    /// placeholder를 내려받게 하지 않고(FETCH_DATA 콜백 0회) 거르는지, 내려받기를 마친 placeholder(속성은 보통)도 거르는지.
    /// </summary>
    [Fact]
    public void RealCloudFilesPlaceholdersAreNeverHydratedOrTouched()
    {
        using var fp = new FakeProfile();
        var rootDir = fp.P("FakeCloud"); // 일부러 CloudRoots에 넣지 않는다 — 속성만으로 걸러야 한다
        using var cloud = CloudFilesFake.TryCreate(rootDir, out int hr);
        if (cloud is null)
        {
            if (Environment.GetEnvironmentVariable("SWEEPLY_REQUIRE_CLOUDFILES") == "1")
                Assert.Fail($"가짜 동기화 루트를 등록하지 못함(0x{hr:X8})");
            Assert.Skip($"이 환경에서 Cloud Files 동기화 루트를 등록할 수 없음(0x{hr:X8})");
        }
        var cloudOnly = cloud!.CreateCloudOnlyFile("cloud-only.bin", 50_000_000);
        var hydrated = cloud.CreateHydratedFile("hydrated.bin", 5000);
        int fetchBefore = CloudFilesFake.FetchCount;

        Assert.True(Win32.TryGetEntryInfo(PathSyntax.ToExtended(cloudOnly), out var a1, out var t1, out _));
        Assert.True(Win32.IsCloudOrOffline(a1, t1), $"cloud-only 속성 0x{a1:X} tag 0x{t1:X}");
        Assert.True(Win32.TryGetEntryInfo(PathSyntax.ToExtended(hydrated), out var a2, out var t2, out _));
        Assert.True(Win32.IsCloudOrOffline(a2, t2), $"hydrated 속성 0x{a2:X} tag 0x{t2:X}");

        // 큰 파일 스캔: 둘 다 목록에 없다
        var scan = new LargeFileScanner(fp.Locations, minimumSize: 1000).Scan();
        Assert.DoesNotContain(scan.Files, f => f.Path.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase));

        // 검사 · 휴지통 · 바로 삭제 모두 거부
        var cleaner = new Cleaner(fp.Locations, new FakeTrasher(fp.Area.Dir("bin")));
        // 동기화 루트 폴더 자체가 클라우드 reparse point가 되므로 안의 항목은 "상위 폴더가 reparse point"로도 걸린다(어느 쪽이든 열지 않는다)
        Assert.True(Win32.TryGetEntryInfo(PathSyntax.ToExtended(rootDir), out var ra, out var rt, out _));
        Assert.True(Win32.IsCloudOrOffline(ra, rt) || (ra & Win32.FILE_ATTRIBUTE_REPARSE_POINT) != 0, $"루트 속성 0x{ra:X} tag 0x{rt:X}");
        PathRejection[] refused = [PathRejection.CloudFile, PathRejection.AncestorReparsePoint];
        Assert.Contains(cleaner.TrashGuard().Check(cloudOnly).Rejection, refused);
        Assert.Contains(cleaner.TrashGuard().Check(hydrated).Rejection, refused);
        // 조상 검사를 건너뛰는 재귀 경로(부모 핸들 기준 OpenChild)에서도 속성으로 걸린다
        using (var parent = new PathGuard([fp.Profile]).Open(rootDir, GuardAccess.ReadAttributes, out var prej))
        {
            if (parent is not null)
            {
                Assert.Null(new PathGuard([fp.Profile]).OpenChild(parent, "cloud-only.bin", GuardAccess.Delete, out var c1));
                Assert.Equal(PathRejection.CloudFile, c1);
                Assert.Null(new PathGuard([fp.Profile]).OpenChild(parent, "hydrated.bin", GuardAccess.Delete, out var c2));
                Assert.Equal(PathRejection.CloudFile, c2);
            }
            else Assert.Contains(prej, new[] { PathRejection.CloudFile, PathRejection.AncestorReparsePoint });
        }
        var trash = cleaner.Remove([cloudOnly, hydrated], Cleaner.Mode.MoveToRecycleBin, cleaner.TrashGuard());
        Assert.Equal(0, trash.ProcessedCount);
        var del = cleaner.Remove([cloudOnly, hydrated, rootDir], Cleaner.Mode.Delete, cleaner.DeleteGuard([fp.Profile]));
        Assert.Equal(0, del.ProcessedCount);

        Assert.Equal(fetchBefore, CloudFilesFake.FetchCount); // 내려받기 요청이 한 번도 없었다
        Assert.True(Win32.TryGetEntryInfo(PathSyntax.ToExtended(cloudOnly), out var after, out _, out _));
        Assert.NotEqual(0u, after & Win32.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | after & Win32.FILE_ATTRIBUTE_OFFLINE);
        Assert.True(File.Exists(hydrated));
    }
}

/// <summary>
/// VHD를 만들어 캐시 폴더 안에 마운트한다(diskpart, 관리자 — CI에서만: <c>SWEEPLY_TEST_VHD=1</c>).
/// 마운트 지점은 reparse point라 따라가지 않아야 하고, 그 너머(다른 볼륨)의 파일은 그대로여야 한다.
/// </summary>
public class VhdMountTests
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetVolumeMountPointW(string mountPoint, string volumeName);

    [Fact]
    public void MountPointInsideACacheIsNeverFollowed_CIOnly()
    {
        if (Environment.GetEnvironmentVariable("SWEEPLY_TEST_VHD") != "1")
            Assert.Skip("VHD 시험은 CI(관리자)에서만(SWEEPLY_TEST_VHD=1)");
        using var fp = new FakeProfile();
        var root = fp.Local("SomeCache");
        var mnt = Path.Combine(root, "mnt");
        Directory.CreateDirectory(mnt);
        fp.Write(Path.Combine(root, "junk.bin"), "junk");
        var vhd = Path.Combine(fp.Area.Dir("vhd"), "t.vhdx");
        var script = Path.Combine(fp.Area.Base, "attach.txt");
        File.WriteAllLines(script,
        [
            $"create vdisk file=\"{vhd}\" maximum=64 type=expandable",
            $"select vdisk file=\"{vhd}\"",
            "attach vdisk",
            "create partition primary",
            "format fs=ntfs quick label=SWTEST",
        ]);
        // diskpart 스크립트는 ANSI로 읽혀 한글 경로를 못 쓴다 — 볼륨만 만들고, 마운트는 SetVolumeMountPointW로 한다
        var (code, output) = Links.Run("diskpart.exe", "/s", script);
        try
        {
            Assert.True(code == 0, output);
            var (pc, pout) = Links.Run("powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                $"(Get-DiskImage -ImagePath '{vhd}' | Get-Disk | Get-Partition | Get-Volume | Select-Object -First 1).Path");
            var volume = pout.Trim();
            Assert.True(pc == 0 && volume.StartsWith(@"\\?\Volume{", StringComparison.Ordinal), pout);
            Assert.True(SetVolumeMountPointW(mnt + "\\", volume), $"마운트 실패 {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            var onVhd = Path.Combine(mnt, "on-vhd.txt");
            File.WriteAllText(onVhd, "keep");

            var cleaner = new Cleaner(fp.Locations);
            var guard = cleaner.DeleteGuard([root]);
            // 마운트 지점 너머 경로는 조상이 reparse point라 거부
            Assert.Equal(PathRejection.AncestorReparsePoint, guard.Check(onVhd).Rejection);
            // 마운트 지점 자체를 허용 루트로 쓸 수 없다
            Assert.Empty(new PathGuard([mnt]).UsableRoots);
            // 마운트 지점은 링크로 다뤄진다(따라가지 않음)
            Assert.Equal(GuardedKind.ReparsePoint, guard.Check(mnt).Kind);
            // 캐시 루트를 비우는 정리: 마운트 지점은 링크만 지워지거나 건너뛰고, VHD 안의 파일은 그대로
            cleaner.Remove([Path.Combine(root, "junk.bin"), mnt], Cleaner.Mode.Delete, guard);
            Assert.False(File.Exists(Path.Combine(root, "junk.bin")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(volume!, "on-vhd.txt")));
        }
        finally
        {
            var detach = Path.Combine(fp.Area.Base, "detach.txt");
            File.WriteAllLines(detach, [$"select vdisk file=\"{vhd}\"", "detach vdisk"]);
            Links.Run("diskpart.exe", "/s", detach);
        }
    }
}
