using System.Runtime.CompilerServices;
using Sweeply.Core;

// NativeAOT 연기 시험. 인자:
//   (없음)   셸 휴지통은 DryRun — IFileOperation 생성 · 셸 항목 · 진행 싱크 · 이동 직전 확인까지만(사용자 휴지통을 건드리지 않음)
//   --real   임시 폴더의 시험 파일 하나를 실제 휴지통으로 옮긴다(CI 전용)
bool real = args.Contains("--real");
bool requireAot = args.Contains("--require-aot");
Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"NativeAOT(동적 코드 없음): {!RuntimeFeature.IsDynamicCodeSupported}");
if (requireAot && RuntimeFeature.IsDynamicCodeSupported) return Fail("NativeAOT로 게시된 실행 파일이 아님");

string baseDir = Path.Combine(Path.GetTempPath(), "sweeply-tests-aot-" + Guid.NewGuid().ToString("N")[..8]);
try
{
    string profile = Path.Combine(baseDir, "Users", "홍 길동 aot");
    foreach (var d in new[] { @"AppData\Local\Temp", @"AppData\Roaming", "Documents", "Downloads", "OneDrive" })
        Directory.CreateDirectory(Path.Combine(profile, d));
    var target = Path.Combine(profile, "Downloads", "sweeply-aot-recycle.bin");
    File.WriteAllText(target, new string('a', 5000));
    Directory.CreateDirectory(Path.Combine(profile, @"AppData\Local\CrashDumps"));
    File.WriteAllText(Path.Combine(profile, @"AppData\Local\CrashDumps\x.dmp"), "dump");
    var loc = UserLocations.Fake(profile);

    var junk = new JunkScanner(loc).Scan();
    Console.WriteLine($"정크 스캔: 항목 {junk.Items.Count}개");

    var apps = AppInventory.Scan(includeMsix: true);
    Console.WriteLine($"앱 목록(WinRT 포함): {apps.Apps.Count}개, 오류 {apps.Errors.Count}개");
    if (apps.Errors.Any(e => e.StartsWith("msix 목록을 읽을 수 없음", StringComparison.Ordinal)))
        return Fail("MSIX 목록(WinRT)을 AOT에서 읽지 못함: " + string.Join("; ", apps.Errors));

    var scan = new LargeFileScanner(loc, minimumSize: 1000).Scan();
    if (scan.Files.Count != 1) return Fail($"큰 파일이 1개여야 함: {scan.Files.Count}");

    var cleaner = new Cleaner(loc);
    if (!real)
    {
        using var item = cleaner.TrashGuard().Open(target, GuardAccess.ReadAttributes, out var rej);
        if (item is null) return Fail("검사 실패: " + rej.Describe());
        var dry = new ShellTrasher { DryRun = true, IsInteractiveSession = () => true }.MoveToRecycleBin(item);
        if (dry.Reason != "시험: 셸 작업을 부르지 않음") return Fail("IFileOperation(DryRun) 실패: " + dry.Reason);
        Console.WriteLine("IFileOperation 생성 · 셸 항목 · 진행 싱크 · 이동 직전 확인: 성공(DryRun)");
    }
    else
    {
        var report = cleaner.MoveToRecycleBin(scan.Files.Select(f => f.Id).ToHashSet(), scan);
        if (report.ProcessedCount != 1)
            return Fail("휴지통 이동 실패: " + string.Join("; ", report.SkippedItems.Select(s => $"{s.Path} → {s.Reason}")));
        if (report.PermanentlyDeleted.Count != 0) return Fail("휴지통이 아니라 영구 삭제됨");
        if (File.Exists(target)) return Fail("파일이 원래 자리에 남아 있음");
        Console.WriteLine("실제 휴지통 이동(IFileOperation, 검사한 핸들이 $Recycle.Bin을 가리킴): 성공");
    }
    Console.WriteLine("AOT 연기 시험 통과");
    return 0;
}
finally
{
    try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
}

static int Fail(string message)
{
    Console.Error.WriteLine("실패: " + message);
    return 1;
}
