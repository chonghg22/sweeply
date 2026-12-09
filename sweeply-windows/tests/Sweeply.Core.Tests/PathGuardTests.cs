namespace Sweeply.Core.Tests;

public class PathSyntaxTests
{
    [Theory]
    [InlineData("", PathRejection.NotAbsolute)]
    [InlineData(@"relative\path", PathRejection.NotAbsolute)]
    [InlineData(@"\rooted\no\drive", PathRejection.NotAbsolute)]
    [InlineData(@"C:foo\bar", PathRejection.NotAbsolute)]
    [InlineData(@"C:/foo/bar", PathRejection.InvalidCharacter)]
    [InlineData(@"C:\foo/bar", PathRejection.InvalidCharacter)]
    [InlineData(@"\\server\share\x", PathRejection.NetworkPath)]
    [InlineData(@"\\.\C:\x", PathRejection.DevicePath)]
    [InlineData(@"\\.\PhysicalDrive0", PathRejection.DevicePath)]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume1\x", PathRejection.DevicePath)]
    [InlineData(@"\\?\UNC\server\share\x", PathRejection.DevicePath)]
    [InlineData(@"\\?\Volume{12345678-1234-1234-1234-123456789012}\x", PathRejection.DevicePath)]
    [InlineData(@"\??\C:\x", PathRejection.DevicePath)]
    [InlineData(@"C:\foo\file.txt:stream", PathRejection.AlternateDataStream)]
    [InlineData(@"C:\foo\file.txt::$DATA", PathRejection.AlternateDataStream)]
    [InlineData(@"C:\foo\..\bar", PathRejection.InvalidComponent)]
    [InlineData(@"C:\foo\.\bar", PathRejection.InvalidComponent)]
    [InlineData(@"C:\foo\\bar", PathRejection.InvalidComponent)]
    [InlineData(@"C:\foo\bar.", PathRejection.InvalidComponent)]
    [InlineData(@"C:\foo\bar ", PathRejection.InvalidComponent)]
    [InlineData(@"C:\foo\CON", PathRejection.ReservedName)]
    [InlineData(@"C:\foo\nul.txt", PathRejection.ReservedName)]
    [InlineData(@"C:\foo\COM1", PathRejection.ReservedName)]
    [InlineData(@"C:\foo\lpt9.log", PathRejection.ReservedName)]
    [InlineData(@"C:\foo\a*b", PathRejection.InvalidCharacter)]
    [InlineData(@"C:\foo\a?b", PathRejection.InvalidCharacter)]
    [InlineData(@"\\?\C:\foo\..\bar", PathRejection.InvalidComponent)]
    public void RejectsBadPaths(string input, PathRejection expected)
    {
        Assert.False(PathSyntax.TryNormalize(input, out _, out var r));
        Assert.Equal(expected, r);
    }

    [Theory]
    [InlineData(@"c:\Users\x", @"C:\Users\x")]
    [InlineData(@"C:\Users\x\", @"C:\Users\x")]
    [InlineData(@"\\?\C:\Users\x", @"C:\Users\x")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\Users\홍 길동 test\AppData", @"C:\Users\홍 길동 test\AppData")]
    [InlineData(@"C:\conf\console.log", @"C:\conf\console.log")]
    public void NormalizesGoodPaths(string input, string expected)
    {
        Assert.True(PathSyntax.TryNormalize(input, out var n, out _));
        Assert.Equal(expected, n);
    }

    [Fact]
    public void UnderComparisonIgnoresCaseButNeedsSeparator()
    {
        Assert.True(PathSyntax.IsStrictlyUnder(@"C:\A\b\c", @"c:\a\B"));
        Assert.False(PathSyntax.IsStrictlyUnder(@"C:\A\bc", @"C:\A\b"));
        Assert.False(PathSyntax.IsStrictlyUnder(@"C:\A\b", @"C:\A\b"));
    }
}

public class PathGuardTests
{
    private static PathGuard GuardFor(FakeProfile fp, params string[] roots) =>
        new(roots, fp.Locations.ProtectedFolders(), fp.Locations.CloudRoots);

    [Fact]
    public void AcceptsItemInsideRootAndReturnsFinalPath()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        var file = fp.Write(Path.Combine(root, "a.bin"));
        var r = GuardFor(fp, root).Check(file);
        Assert.True(r.Ok, r.Rejection.ToString());
        Assert.Equal(GuardedKind.File, r.Kind);
        Assert.Equal(file, r.FinalPath, ignoreCase: true);
    }

    [Fact]
    public void RejectsRootItselfProtectedAndOutside()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        fp.Write(Path.Combine(root, "a.bin"));
        var outsideFile = fp.Write(Path.Combine(fp.Outside, "keep.txt"));
        var g = GuardFor(fp, root);
        Assert.Equal(PathRejection.IsAllowedRoot, g.Check(root).Rejection);
        Assert.Equal(PathRejection.OutsideAllowedRoots, g.Check(outsideFile).Rejection);
        Assert.Equal(PathRejection.ProtectedPath, g.Check(fp.P("Documents")).Rejection);
        Assert.Equal(PathRejection.NotFound, g.Check(Path.Combine(root, "nope")).Rejection);
        // 프로필을 허용 루트로 줘도 알려진 폴더 · AppData 자체는 보호
        var pg = GuardFor(fp, fp.Profile);
        Assert.Equal(PathRejection.ProtectedPath, pg.Check(fp.P("Documents")).Rejection);
        Assert.Equal(PathRejection.ProtectedPath, pg.Check(fp.P("AppData")).Rejection);
        Assert.Equal(PathRejection.ProtectedPath, pg.Check(fp.Locations.Temp).Rejection);
    }

    [Fact]
    public void RejectsSystemAreaAndDriveRoot()
    {
        using var fp = new FakeProfile();
        var g = GuardFor(fp, fp.Local("cache"));
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(PathRejection.SystemArea, g.Check(Path.Combine(win, "notepad.exe")).Rejection);
        Assert.Equal(PathRejection.SystemArea, g.Check(@"C:\$Recycle.Bin\x").Rejection);
        Assert.Equal(PathRejection.SystemArea, g.Check(@"C:\System Volume Information").Rejection);
        Assert.Equal(PathRejection.ProtectedPath, g.Check(@"C:\").Rejection);
        // 드라이브 루트 · Windows 폴더는 허용 루트가 될 수 없다
        Assert.Empty(new PathGuard([@"C:\", win]).UsableRoots);
    }

    [Fact]
    public void JunctionInParentChainIsRejected()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        Directory.CreateDirectory(root);
        var marker = fp.Write(Path.Combine(fp.Outside, "keep.txt"));
        var link = Path.Combine(root, "link");
        Links.Junction(link, fp.Outside);
        var r = GuardFor(fp, root).Check(Path.Combine(link, "keep.txt"));
        Assert.False(r.Ok);
        Assert.Equal(PathRejection.AncestorReparsePoint, r.Rejection);
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public void JunctionItemIsALinkNotItsTarget()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        Directory.CreateDirectory(root);
        var link = Path.Combine(root, "link");
        Links.Junction(link, fp.Outside);
        var r = GuardFor(fp, root).Check(link);
        Assert.True(r.Ok, r.Rejection.ToString());
        Assert.Equal(GuardedKind.ReparsePoint, r.Kind);
        Assert.Equal(link, r.FinalPath, ignoreCase: true); // 대상(outside)이 아니라 링크 자신
    }

    [Fact]
    public void RootThatIsAJunctionIsNotUsed()
    {
        using var fp = new FakeProfile();
        var docs = fp.P("Documents");
        var marker = fp.Write(Path.Combine(docs, "report.docx"));
        var root = fp.Local("npm-cache");
        Links.Junction(root, docs);
        var g = GuardFor(fp, root);
        Assert.Empty(g.UsableRoots);
        Assert.False(g.Check(Path.Combine(root, "report.docx")).Ok);
        Assert.False(g.Check(marker).Ok);
    }

    [Fact]
    public void RootUnderAJunctionIsNotUsed()
    {
        using var fp = new FakeProfile();
        var real = fp.Area.Dir("elsewhere", "Cache");
        fp.Write(Path.Combine(real, "x.bin"));
        Links.Junction(fp.Local("Vendor"), Path.GetDirectoryName(real)!);
        var g = GuardFor(fp, fp.Local(@"Vendor\Cache"));
        Assert.Empty(g.UsableRoots);
        Assert.Equal(PathRejection.AncestorReparsePoint, g.Check(fp.Local(@"Vendor\Cache\x.bin")).Rejection);
    }

    [Fact]
    public void SymlinkItemIsALink()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        Directory.CreateDirectory(root);
        var target = fp.Write(Path.Combine(fp.Outside, "keep.txt"));
        var link = Path.Combine(root, "file-link");
        Links.RequireSymlink(link, target, directory: false);
        var r = GuardFor(fp, root).Check(link);
        Assert.True(r.Ok, r.Rejection.ToString());
        Assert.Equal(GuardedKind.ReparsePoint, r.Kind);
        Assert.Equal(link, r.FinalPath, ignoreCase: true);
    }

    [Fact]
    public void CaseDifferencesResolveToTheSameItem()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("Cache");
        var file = fp.Write(Path.Combine(root, "Data.bin"));
        var r = GuardFor(fp, root.ToUpperInvariant()).Check(file.ToLowerInvariant());
        Assert.True(r.Ok, r.Rejection.ToString());
        Assert.Equal(file, r.FinalPath); // 디스크에 적힌 대소문자로
    }

    [Fact]
    public void ShortNamesAreResolvedToLongNames()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("Long Cache Folder Name");
        var file = fp.Write(Path.Combine(root, "Some Long File Name.bin"));
        var shortPath = Native.Win32.ShortPath(file);
        if (shortPath is null || !shortPath.Contains('~')) Assert.Skip("이 볼륨은 8.3 짧은 이름을 만들지 않음");
        var r = GuardFor(fp, root).Check(shortPath);
        Assert.True(r.Ok, r.Rejection.ToString());
        Assert.Equal(file, r.FinalPath, ignoreCase: true);
        // 짧은 이름으로 준 루트도 같은 루트
        var shortRoot = Native.Win32.ShortPath(root)!;
        Assert.True(GuardFor(fp, shortRoot).Check(file).Ok);
    }

    [Fact]
    public void ExtendedPrefixIsAccepted()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        var file = fp.Write(Path.Combine(root, "a.bin"));
        var r = GuardFor(fp, root).Check(@"\\?\" + file);
        Assert.True(r.Ok, r.Rejection.ToString());
    }

    [Fact]
    public void LongPathTargetsAreSkipped()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        var deep = Path.Combine(root, new string('d', 120), new string('e', 120), new string('f', 80));
        Directory.CreateDirectory(deep);
        Assert.True(deep.Length > 300);
        var r = GuardFor(fp, root).Check(deep);
        Assert.Equal(PathRejection.PathTooLong, r.Rejection);
    }

    [Fact]
    public void OneDriveIsNeverOpened()
    {
        using var fp = new FakeProfile();
        var odFile = fp.Write(fp.P(@"OneDrive\사진\photo.jpg"));
        var g = new PathGuard([fp.Profile], fp.Locations.ProtectedFolders(), fp.Locations.CloudRoots);
        Assert.Equal(PathRejection.CloudSyncFolder, g.Check(odFile).Rejection);
        Assert.Equal(PathRejection.CloudSyncFolder, g.Check(fp.P("OneDrive")).Rejection);
        // OneDrive 안을 루트로 줘도 쓰지 않는다
        Assert.Empty(new PathGuard([fp.P(@"OneDrive\사진")], null, fp.Locations.CloudRoots).UsableRoots);
    }

    [Fact]
    public void CloudPlaceholderAttributesAreRejectedWithoutOpening()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        var file = fp.Write(Path.Combine(root, "cloud.bin"));
        File.SetAttributes(file, FileAttributes.Offline);
        var r = GuardFor(fp, root).Check(file);
        Assert.Equal(PathRejection.CloudFile, r.Rejection);
        Assert.True(Native.Win32.IsCloudOrOffline(0x400000, 0)); // RECALL_ON_DATA_ACCESS
        Assert.True(Native.Win32.IsCloudOrOffline(0x40000, 0)); // RECALL_ON_OPEN
        Assert.True(Native.Win32.IsCloudOrOffline(0x400, 0x9000101A)); // IO_REPARSE_TAG_CLOUD_1
        Assert.False(Native.Win32.IsCloudOrOffline(0x400, 0xA0000003)); // 정션
    }

    [Theory]
    [InlineData(0u, PathRejection.None)]
    [InlineData(1u, PathRejection.CaseSensitiveDirectory)]
    [InlineData(null, PathRejection.Unverifiable)]
    public void DirectoryCasePolicyRequiresConfirmedCaseInsensitiveDirectory(uint? flags, PathRejection expected) =>
        Assert.Equal(expected, PathGuard.DirectoryCaseRejection(flags));

    [Fact]
    public void OrdinaryDirectoryCaseFlagsAreReadableByHandle()
    {
        using var fp = new FakeProfile();
        var path = fp.Area.Dir("ordinary-folder");
        using var handle = Native.Win32.OpenNoFollow(PathSyntax.ToExtended(path), Native.Win32.FILE_READ_ATTRIBUTES,
            Native.Win32.FILE_SHARE_READ | Native.Win32.FILE_SHARE_WRITE | Native.Win32.FILE_SHARE_DELETE, out int error);
        Assert.False(handle.IsInvalid, $"Open returned {error}");
        Assert.Equal(0u, Native.Win32.DirectoryCaseFlags(handle));
    }

    [Fact]
    public void SubstDriveResolvesToTheRealVolume()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        var file = fp.Write(Path.Combine(root, "a.bin"));
        var letter = Enumerable.Range('M', 'Z' - 'M' + 1).Select(c => (char)c)
            .FirstOrDefault(c => !Directory.Exists($"{c}:\\") && !DriveInfo.GetDrives().Any(d => d.Name[0] == c));
        if (letter == default) Assert.Skip("비어 있는 드라이브 문자가 없음");
        var (code, output) = Links.Run("subst.exe", $"{letter}:", fp.Local(""));
        if (code != 0) Assert.Skip($"subst 실패: {output}");
        try
        {
            string viaSubst = $@"{letter}:\cache\a.bin";
            var r = GuardFor(fp, root).Check(viaSubst);
            Assert.True(r.Ok, r.Rejection.ToString());
            Assert.Equal(file, r.FinalPath, ignoreCase: true);
            // subst 문자로 준 루트도 원래 볼륨의 같은 폴더로 푼다
            var g2 = GuardFor(fp, $@"{letter}:\cache");
            Assert.Equal(root, Assert.Single(g2.UsableRoots), ignoreCase: true);
            Assert.True(g2.Check(file).Ok);
        }
        finally
        {
            Links.Run("subst.exe", $"{letter}:", "/D");
        }
    }

    [Fact]
    public void OtherVolumeIsRejected()
    {
        using var fp = new FakeProfile();
        var root = fp.Local("cache");
        Directory.CreateDirectory(root);
        // 다른 고정 드라이브의 폴더(읽기만): 허용 루트(C:) 밖이라 거부된다. 사용자 PC의 다른 드라이브는 건드리지 않으려고 CI에서만.
        if (Environment.GetEnvironmentVariable("CI") != "true") Assert.Skip("CI에서만(로컬 PC의 다른 드라이브는 열지 않음)");
        var other = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Fixed && d.IsReady
            && !string.Equals(d.Name, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase));
        if (other is null) Assert.Skip("다른 고정 드라이브가 없음");
        var anyDir = new DirectoryInfo(other.Name).EnumerateDirectories().FirstOrDefault(d => (d.Attributes & (FileAttributes.System | FileAttributes.Hidden)) == 0);
        if (anyDir is null) Assert.Skip("다른 드라이브에 볼 폴더가 없음");
        var r = GuardFor(fp, root).Check(anyDir.FullName);
        Assert.False(r.Ok);
        Assert.Contains(r.Rejection, new[] { PathRejection.OtherVolume, PathRejection.OutsideAllowedRoots });
    }
}
