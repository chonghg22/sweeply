using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>
/// 이 앱에서 파일을 지우거나 휴지통으로 옮기는 유일한 곳(규칙 1). 다른 파일에서 지우기 · 옮기기 API를 부르면
/// BannedApiAnalyzers가 빌드를 깨뜨린다(<c>BannedSymbols.txt</c>).
/// <list type="bullet">
/// <item>바로 삭제(<see cref="Clean"/>)는 정크에만. 정크 스캔 결과의 항목 ID만 받고, 그 항목들의 루트 안만 지운다.
/// 휴지통 항목은 파일을 직접 지우지 않고 셸의 휴지통 비우기만 부른다(<c>Cleaner.RecycleBin.cs</c>).</item>
/// <item>휴지통 이동(<see cref="MoveToRecycleBin"/>)은 사용자 파일(큰 파일)에. 프로필 안(AppData · OneDrive 제외)만 옮긴다.</item>
/// <item>경로마다 <see cref="PathGuard"/>로 열어 확인하고, <b>확인한 그 핸들로</b> 지운다. 실패한 항목은 건너뛰고 결과에 적는다.</item>
/// <item>정션 · 심볼릭 링크는 따라가지 않는다: 정크 모드는 링크 자체만 지우고, 휴지통 모드는 건너뛴다.</item>
/// <item>임의 경로를 받는 공개 입구는 없다.</item>
/// </list>
/// </summary>
public sealed partial class Cleaner
{
    public enum Mode { Delete, MoveToRecycleBin }

    private readonly UserLocations _locations;
    private readonly ITrasher _trasher;
    private readonly IRecycleBinEmptier _emptier;

    public Cleaner(UserLocations locations) : this(locations, null) { }

    /// <summary>휴지통 이동 · 비우기 방법을 바꿔 끼우는 입구는 시험에만 연다(호출자가 영구 삭제 동작을 넣지 못하게).</summary>
    internal Cleaner(UserLocations locations, ITrasher? trasher, IRecycleBinEmptier? emptier = null)
    {
        _locations = locations;
        _trasher = trasher ?? new ShellTrasher();
        _emptier = emptier ?? new ShellRecycleBinEmptier();
    }

    /// <summary>앱 남은 흔적 정리용(<see cref="CleanLeftovers"/>). 파일 루트 · 레지스트리 뿌리 · 백업 폴더는 이 환경에서만 온다.</summary>
    public Cleaner(LeftoverEnvironment environment) : this(environment, null) { }

    internal Cleaner(LeftoverEnvironment environment, ITrasher? trasher) : this(environment.User, trasher)
    {
        _leftovers = environment;
    }

    private readonly LeftoverEnvironment? _leftovers;

    /// <summary>정크 정리 때 쓰는 검사기: 고른 항목들의 루트만 허용.</summary>
    internal PathGuard DeleteGuard(IEnumerable<string> roots) =>
        new(roots, _locations.ProtectedFolders(), _locations.CloudRoots);

    /// <summary>휴지통 이동 때 쓰는 검사기: 프로필 안만, AppData · OneDrive는 제외.</summary>
    internal PathGuard TrashGuard() =>
        new([_locations.Profile], _locations.ProtectedFolders(), _locations.CloudRoots,
            [Path.Combine(_locations.Profile, "AppData")]);

    /// <summary>시험 훅: 재귀 삭제 중 자식을 열기 직전(부모 최종 경로, 자식 이름). 부모 · 조상 바꿔치기를 흉내 낸다.</summary>
    internal Action<string, string>? BeforeOpenChild { get; set; }

    /// <summary>시험 훅: 휴지통 이동에서 부모를 고정한 뒤, 이동 직전 확인 바로 전에 부른다.</summary>
    internal Action<GuardedItem>? BeforeRecycleVerify { get; set; }

    // ---- 항목 ID 입구 ----

    /// <summary>정크 스캔 결과에서 고른 항목을 바로 지운다. 안내 항목 · 모르는 ID는 건너뛴다.</summary>
    public CleanReport Clean(IReadOnlySet<string> itemIds, JunkScanResult result, Func<bool>? isCancelled = null)
    {
        var report = new CleanReport();
        var targets = new List<string>();
        var roots = new List<string>();
        // 허용 루트는 호출자가 넘긴 결과가 아니라 스캐너의 고정 목록에서만 온다(결과 객체는 public이라 위조할 수 있다)
        var scanner = new JunkScanner(_locations);
        var rules = scanner.DeleteRootRules();
        var cutoff = DateTimeOffset.Now - scanner.TempMinimumAge;
        var recycleBins = new List<JunkItem>();
        foreach (var id in itemIds.Order(StringComparer.Ordinal))
        {
            var item = result.Item(id);
            if (item is null)
            {
                report.SkippedItems.Add(new(id, "스캔 결과에 없는 항목"));
                continue;
            }
            if (item.Category == JunkCategory.recycleBin)
            {
                // 되돌릴 수 없으므로 맨 끝에 하나씩, 그때마다 '멈추기'를 본다
                recycleBins.Add(item);
                continue;
            }
            if (!item.IsRemovable || item.Root is null)
            {
                report.SkippedItems.Add(new(item.Name, "지우지 않는 항목(안내만)"));
                continue;
            }
            var rule = PathSyntax.TryNormalize(item.Root, out var itemRoot, out _)
                ? rules.FirstOrDefault(r => PathSyntax.TryNormalize(r.Root, out var rr, out _)
                                            && string.Equals(rr, itemRoot, StringComparison.OrdinalIgnoreCase))
                : null;
            if (rule is null || IsUnsafeJunkRoot(itemRoot, rule.IsTemp))
            {
                report.SkippedItems.Add(new(item.Name, "스캐너가 정한 정크 폴더가 아님"));
                continue;
            }
            roots.Add(itemRoot);
            foreach (var t in item.Targets)
            {
                string? reason = TargetReason(t, itemRoot, rule, cutoff);
                if (reason is null) targets.Add(t);
                else report.SkippedItems.Add(new(_locations.Display(t), reason));
            }
        }
        if (targets.Count > 0)
            report.Merge(Remove(targets, Mode.Delete, DeleteGuard(roots), isCancelled));
        foreach (var bin in recycleBins) EmptyRecycleBin(bin, report, isCancelled);
        return report;
    }

    /// <summary>정크 루트가 보호 폴더(프로필 · AppData · 알려진 폴더 · OneDrive)와 같거나 그 위이면 true. Temp 자체는 따로 확인한다.</summary>
    private bool IsUnsafeJunkRoot(string root, bool isTemp)
    {
        if (root.Length <= 3) return true;
        var list = isTemp ? _locations.ProtectedFoldersExceptTemp() : _locations.ProtectedFolders();
        return list.Any(p => PathSyntax.TryNormalize(p, out var n, out _) && PathSyntax.IsSameOrUnder(n, root));
    }

    /// <summary>목표가 그 루트의 바로 아래 항목이고, 분류 규칙(썸네일 이름 · Temp 7일)을 지금도 만족하는지. 아니면 이유.</summary>
    private static string? TargetReason(string target, string root, JunkScanner.RootRule rule, DateTimeOffset cutoff)
    {
        if (!PathSyntax.TryNormalize(target, out var t, out var rej)) return rej.Describe();
        int slash = t.LastIndexOf('\\');
        if (slash < 3 || !string.Equals(t[..slash], root, StringComparison.OrdinalIgnoreCase)) return "정크 폴더 바로 아래 항목이 아님";
        if (rule.Filter is not null || rule.IsTemp)
        {
            var st = FileWalker.Stat(t);
            if (st is null) return PathRejection.NotFound.Describe();
            if (rule.Filter is not null && !rule.Filter(st.Value)) return "이 분류에서 지우는 항목이 아님";
            if (rule.IsTemp)
            {
                var m = FileWalker.Measure(t);
                if (m.HadUnreadable || m.NewestWrite is not { } newest || newest >= cutoff) return "최근에 바뀐 임시 항목이라 건너뜀";
            }
        }
        return null;
    }

    /// <summary>큰 파일 스캔 결과에서 고른 파일을 휴지통으로 옮긴다.</summary>
    public CleanReport MoveToRecycleBin(IReadOnlySet<string> fileIds, LargeFileScanResult result, Func<bool>? isCancelled = null)
    {
        var report = new CleanReport();
        var targets = new List<string>();
        var seen = new Dictionary<string, LargeFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in fileIds.Order(StringComparer.Ordinal))
        {
            var f = result.File(id);
            if (f is null) report.SkippedItems.Add(new(id, "스캔 결과에 없는 항목"));
            else { targets.Add(f.Path); seen[f.Path] = f; }
        }
        // 확인 창이 보여 준 그 파일인지: 스캔 뒤 같은 이름으로 바뀐 파일은 옮기지 않는다
        string? Changed(string path, GuardedItem item) =>
            seen[path] is var f && FileWalker.Stat(item.FinalPath) is { } now && now.Length == f.Size && (f.Modified is null || now.LastWriteTime == f.Modified)
                ? null : "스캔한 뒤 바뀐 파일이라 옮기지 않음";
        if (targets.Count > 0)
            report.Merge(Remove(targets, Mode.MoveToRecycleBin, TrashGuard(), isCancelled, changed: Changed));
        return report;
    }

    // ---- 경로 단위(내부 전용) ----

    internal CleanReport Remove(IReadOnlyList<string> paths, Mode mode, PathGuard guard, Func<bool>? isCancelled = null,
        bool allowDirectories = false, Func<string, string>? display = null, Func<string, GuardedItem, string?>? changed = null)
    {
        var report = new CleanReport();
        var done = new List<string>();
        foreach (var path in paths)
        {
            string shown = display?.Invoke(path) ?? _locations.Display(path);
            if (isCancelled?.Invoke() == true)
            {
                report.SkippedItems.Add(new(shown, "취소됨"));
                continue;
            }
            using var item = guard.Open(path, mode == Mode.Delete ? GuardAccess.Delete : GuardAccess.ReadAttributes, out var rejection);
            if (item is null)
            {
                report.SkippedItems.Add(new(shown, rejection.Describe()));
                continue;
            }
            if (changed?.Invoke(path, item) is { } why)
            {
                report.SkippedItems.Add(new(shown, why));
                continue;
            }
            // 같은 항목이 두 번 오거나 이미 지운 폴더 안이면 건너뛴다
            if (done.Any(d => PathSyntax.IsSameOrUnder(item.FinalPath, d))) continue;
            done.Add(item.FinalPath);

            if (mode == Mode.Delete) DeleteTopLevel(item, guard, shown, report, isCancelled);
            else TrashTopLevel(item, shown, report, allowDirectories);
        }
        return report;
    }

    private void DeleteTopLevel(GuardedItem item, PathGuard guard, string display, CleanReport report, Func<bool>? isCancelled)
    {
        long before = item.Kind == GuardedKind.ReparsePoint ? 0 : FileWalker.Measure(item.FinalPath).Bytes;
        var failures = new List<string>();
        bool ok = DeleteRecursive(item, guard, failures, isCancelled);
        // 핸들을 닫아야 실제로 사라진다(POSIX 방식이면 이름은 바로 사라진다)
        item.Dispose();
        if (ok && FileWalker.Stat(item.FinalPath) is null)
        {
            report.ProcessedCount++;
            report.FreedBytes += before;
            return;
        }
        long remaining = FileWalker.Stat(item.FinalPath) is null ? 0 : FileWalker.Measure(item.FinalPath).Bytes;
        report.FreedBytes += Math.Max(0, before - remaining);
        string reason = failures.Count == 0 ? "지우지 못함"
            : failures.Count == 1 ? failures[0] : $"{failures[0]} 외 {failures.Count - 1}개";
        report.SkippedItems.Add(new(display, reason));
    }

    /// <summary>확인한 핸들로 지운다. 폴더는 안을 먼저(자식도 하나하나 PathGuard로 열어 확인) 지운다.</summary>
    private bool DeleteRecursive(GuardedItem item, PathGuard guard, List<string> failures, Func<bool>? isCancelled)
    {
        if (item.Kind == GuardedKind.Directory)
        {
            bool allChildren = true;
            var children = FileWalker.Children(item.FinalPath);
            if (children is null)
            {
                failures.Add("폴더를 읽을 수 없음(권한 없음)");
                return false;
            }
            foreach (var c in children)
            {
                if (isCancelled?.Invoke() == true)
                {
                    failures.Add("취소됨");
                    return false;
                }
                BeforeOpenChild?.Invoke(item.FinalPath, c.Name);
                using var child = guard.OpenChild(item, c.Name, GuardAccess.Delete, out var rej);
                if (child is null)
                {
                    if (rej == PathRejection.NotFound) continue; // 그 사이에 사라짐
                    failures.Add(rej.Describe());
                    allChildren = false;
                    continue;
                }
                if (!DeleteRecursive(child, guard, failures, isCancelled)) allChildren = false;
            }
            if (!allChildren) return false;
        }
        if (Win32.IsCloudOrOffline(item.Attributes, item.ReparseTag))
        {
            failures.Add(PathRejection.CloudFile.Describe());
            return false;
        }
        // 파일 · 빈 폴더 · 링크(정션 · 심볼릭 링크 — 링크만 지워지고 대상은 그대로)
        int err = DeleteNative.MarkForDeletion(item.Handle);
        if (err == 0) return true;
        failures.Add(ReasonFor(err));
        return false;
    }

    private void TrashTopLevel(GuardedItem item, string display, CleanReport report, bool allowDirectories = false)
    {
        if (item.Kind == GuardedKind.ReparsePoint)
        {
            report.SkippedItems.Add(new(display, "정션 · 링크라 옮기지 않음"));
            return;
        }
        long size;
        if (item.Kind == GuardedKind.Directory)
        {
            if (!allowDirectories)
            {
                report.SkippedItems.Add(new(display, "폴더는 옮기지 않음(큰 파일 찾기는 파일만)"));
                return;
            }
            // 폴더째 옮긴다(같은 볼륨 안 이름 바꾸기라 안의 정션 · 링크는 링크째 옮겨지고 따라가지 않는다).
            // 클라우드 파일이 들었거나 못 읽는 곳이 있으면 옮기지 않는다.
            var m = FileWalker.Measure(item.FinalPath);
            if (m.SkippedCloudFiles > 0) { report.SkippedItems.Add(new(display, PathRejection.CloudFile.Describe())); return; }
            if (m.HadUnreadable) { report.SkippedItems.Add(new(display, "폴더 안에 읽을 수 없는 곳이 있어 옮기지 않음")); return; }
            size = m.Bytes;
        }
        else if (FileWalker.Stat(item.FinalPath)?.Length is { } fileSize)
        {
            size = fileSize;
        }
        else
        {
            report.SkippedItems.Add(new(display, "파일 크기를 확인할 수 없어 옮기지 않음"));
            return;
        }
        // ① 휴지통이 정말 있는지 미리 확인한다(꺼진 드라이브 · 용량 초과면 셸이 조용히 영구 삭제할 수 있다)
        var check = _trasher.CanRecycle(item.FinalPath, size);
        if (check is not null)
        {
            report.SkippedItems.Add(new(display, check));
            return;
        }
        // 검사한 그 객체를 옮기는지 보장한다(TOCTOU): 부모 폴더를 공유 삭제 없이 고정하고, 고정한 뒤 다시 확인한다
        using var pin = RecycleIdentity.PinParent(item, out var pinReason);
        if (pin is null)
        {
            report.SkippedItems.Add(new(display, pinReason ?? "상위 폴더를 고정할 수 없음"));
            return;
        }
        BeforeRecycleVerify?.Invoke(item);
        if (RecycleIdentity.Verify(item) is { } mismatch)
        {
            report.SkippedItems.Add(new(display, mismatch));
            return;
        }
        var outcome = _trasher.MoveToRecycleBin(item);
        switch (outcome.Outcome)
        {
            case TrashOutcome.Recycled:
                report.ProcessedCount++;
                report.TrashedBytes += size;
                break;
            case TrashOutcome.DeletedPermanently:
                // ③ 휴지통에 들어가지 않았다 — 결과에 분명히 적는다
                report.ProcessedCount++;
                report.FreedBytes += size;
                report.PermanentlyDeleted.Add(display);
                report.Notes.Add($"{display}: 휴지통에 들어가지 않고 영구 삭제되었습니다.");
                break;
            default:
                report.SkippedItems.Add(new(display, outcome.Reason ?? "휴지통으로 옮기지 못함"));
                break;
        }
    }

    internal static string ReasonFor(int win32Error) => win32Error switch
    {
        Win32.ERROR_SHARING_VIOLATION or Win32.ERROR_LOCK_VIOLATION => "사용 중",
        Win32.ERROR_ACCESS_DENIED => "권한 없음",
        Win32.ERROR_DIR_NOT_EMPTY => "폴더가 비지 않음",
        Win32.ERROR_FILENAME_EXCED_RANGE => "경로가 너무 김",
        Win32.ERROR_FILE_NOT_FOUND or Win32.ERROR_PATH_NOT_FOUND => "항목이 없음",
        _ => $"오류 {win32Error}",
    };
}
