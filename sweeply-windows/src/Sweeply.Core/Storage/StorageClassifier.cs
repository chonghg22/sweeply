namespace Sweeply.Core.Storage;

/// <summary>앱 목록의 설치 폴더(앱 · 게임을 이름으로 묶는다)</summary>
public sealed record StorageApp(string Id, string Name, string Path);

/// <summary>스마트 스캔이 기본으로 고른 항목(위치와 크기)</summary>
public sealed record StorageCleanable(string Name, string Group, string Path, long Bytes);

/// <summary>분류에 쓰는 위치들. 모두 정규화된 절대 경로이고 분석하는 드라이브 안의 것만 쓴다.</summary>
public sealed record StorageContext
{
    public required string Root { get; init; }
    public string? WindowsDir { get; init; }
    public IReadOnlyList<string> ProgramFiles { get; init; } = [];
    public string? ProgramData { get; init; }
    public string? UsersDir { get; init; }
    /// <summary>지금 사용자 프로필(다른 사용자 폴더는 보통 읽지 못한다)</summary>
    public string? Profile { get; init; }
    public IReadOnlyList<StorageApp> Apps { get; init; } = [];
    /// <summary>null이면 스마트 스캔 결과가 아직 없다</summary>
    public IReadOnlyList<StorageCleanable>? Cleanable { get; init; }
    public IReadOnlyList<SystemFileSize> SystemFiles { get; init; } = [];

    /// <summary>이 PC: Windows · Program Files · ProgramData · Users(분석하는 드라이브에 있는 것만)</summary>
    public static StorageContext Current(string root, IEnumerable<AppEntry>? apps, JunkScanResult? junk, IReadOnlyList<SystemFileSize> systemFiles)
    {
        string? Here(string? p) => p is { Length: > 0 } && PathSyntax.TryNormalize(p, out var n, out _) && PathSyntax.IsStrictlyUnder(n, root) ? n : null;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new StorageContext
        {
            Root = root,
            WindowsDir = Here(Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
            ProgramFiles = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetEnvironmentVariable("ProgramW6432"),
                }
                .Select(Here).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ProgramData = Here(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
            UsersDir = Here(Path.GetDirectoryName(profile)),
            Profile = Here(profile),
            Apps = AppsFrom(apps),
            Cleanable = junk is null ? null : CleanableFrom(junk),
            SystemFiles = systemFiles,
        };
    }

    /// <summary>시험용 가짜 드라이브: <c>root\Windows</c> · <c>root\Program Files</c> · <c>root\Program Files (x86)</c> · <c>root\ProgramData</c> · <c>root\Users</c></summary>
    public static StorageContext Fake(string root, string? profile = null) => new()
    {
        Root = root,
        WindowsDir = Path.Combine(root, "Windows"),
        ProgramFiles = [Path.Combine(root, "Program Files"), Path.Combine(root, "Program Files (x86)")],
        ProgramData = Path.Combine(root, "ProgramData"),
        UsersDir = Path.Combine(root, "Users"),
        Profile = profile,
    };

    public static IReadOnlyList<StorageApp> AppsFrom(IEnumerable<AppEntry>? apps) =>
        apps?.Where(a => !string.IsNullOrWhiteSpace(a.InstallLocation) && a.Source != AppSource.msix)
            .Select(a => PathSyntax.TryNormalize(a.InstallLocation!.Trim().Trim('"'), out var n, out _) ? new StorageApp(a.Id, a.Name, n) : null)
            .OfType<StorageApp>().ToList() ?? [];

    /// <summary>스마트 스캔이 기본으로 고른 항목(안전 · 지울 수 있음)의 위치와 크기</summary>
    public static IReadOnlyList<StorageCleanable> CleanableFrom(JunkScanResult junk) =>
        junk.Items.Where(i => i.IsSelectedByDefault && i.Size > 0)
            .Select(i =>
            {
                string? where = i.Root ?? (i.Targets.Count > 0 ? Path.GetDirectoryName(i.Targets[0]) : null);
                return where is not null && PathSyntax.TryNormalize(where, out var n, out _)
                    ? new StorageCleanable(i.Name, i.Category.Title(), n, i.Size) : null;
            })
            .OfType<StorageCleanable>().ToList();
}

/// <summary>
/// 폴더 트리를 겹치지 않는 분류로 나눈다(위치 기준, 합계 = 사용량). 위에서부터 처음 맞는 규칙:
/// 정리 가능(스마트 스캔이 고른 항목) → Windows → 앱 설치 폴더 · Program Files → 개발 도구 → AppData · ProgramData → 그 밖의 사용자 폴더 · 루트 폴더 →
/// 나머지(사용량 − 잰 합계)는 '알 수 없음·시스템 예약'.
/// </summary>
public static class StorageClassifier
{
    private const int GroupsPerCategory = 6;

    /// <summary>사용자 폴더 바로 아래 개발 도구 폴더</summary>
    public static readonly IReadOnlyDictionary<string, (string Label, string Detail)> DevFolders =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            [".android"] = ("Android 에뮬레이터(.android)", ".android 안의 가상 기기 이미지"),
            [".gradle"] = ("Gradle 캐시(.gradle)", "Gradle 빌드 캐시 · 래퍼 배포본"),
            [".nuget"] = ("NuGet 패키지(.nuget)", ".NET 패키지 캐시"),
            [".npm"] = ("npm 캐시(.npm)", "npm 패키지 캐시"),
            [".m2"] = ("Maven 저장소(.m2)", "Java 라이브러리 캐시"),
            [".cargo"] = ("Rust 패키지(.cargo)", "Cargo 레지스트리 · 빌드 도구"),
            [".rustup"] = ("Rust 툴체인(.rustup)", "Rust 컴파일러 · 표준 라이브러리"),
            [".pub-cache"] = ("Dart·Flutter 패키지(.pub-cache)", "pub 패키지 캐시"),
            [".conda"] = ("Conda 환경(.conda)", "Python 가상 환경 · 패키지"),
            ["anaconda3"] = ("Anaconda", "Python 배포판 · 환경"),
            ["miniconda3"] = ("Miniconda", "Python 배포판 · 환경"),
            [".vscode"] = ("VS Code 확장(.vscode)", "편집기 확장 프로그램"),
            [".cache"] = ("도구 캐시(.cache)", "pip · Hugging Face 모델 등"),
            [".docker"] = ("Docker 설정(.docker)", "Docker CLI 설정 · 캐시"),
        };

    /// <summary>사용자 폴더 기준 상대 경로의 개발 도구 폴더(AppData 안)</summary>
    internal static readonly IReadOnlyDictionary<string, (string Label, string Detail)> DevAppData =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            [@"AppData\Local\Android"] = ("Android SDK", "AppData\\Local\\Android"),
            [@"AppData\Local\Docker"] = ("Docker Desktop 데이터", "WSL 가상 디스크 포함"),
            [@"AppData\Local\wsl"] = ("WSL 배포판", "Linux 가상 디스크"),
            [@"AppData\Local\npm-cache"] = ("npm 캐시", "AppData\\Local\\npm-cache"),
            [@"AppData\Local\pnpm"] = ("pnpm 저장소", "AppData\\Local\\pnpm"),
            [@"AppData\Local\Yarn"] = ("Yarn 캐시", "AppData\\Local\\Yarn"),
            [@"AppData\Local\pip"] = ("pip 캐시", "AppData\\Local\\pip"),
            [@"AppData\Local\JetBrains"] = ("JetBrains IDE 캐시", "AppData\\Local\\JetBrains"),
            [@"AppData\Local\Pub\Cache"] = ("Dart·Flutter 패키지", "AppData\\Local\\Pub\\Cache"),
        };

    private static readonly IReadOnlyDictionary<string, string> Friendly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Documents"] = "문서", ["Downloads"] = "다운로드", ["Desktop"] = "바탕 화면", ["Pictures"] = "사진", ["Videos"] = "동영상",
        ["Music"] = "음악", ["OneDrive"] = "OneDrive",
    };

    private static readonly string[] SystemFileNames = ["pagefile.sys", "hiberfil.sys", "swapfile.sys"];

    private readonly record struct Assign(StorageCategory Category, string Key, string Label, string? Path, StorageGroupKind Kind,
        string? Note = null, string? AppId = null);

    private sealed class Acc
    {
        public required Assign A;
        public long Bytes;
        public long Cleanable;
        public int Count;
    }

    public static StorageReport Classify(StorageScan scan, StorageContext ctx)
    {
        var accs = new Dictionary<(StorageCategory, string), Acc>();
        void Credit(Assign a, long bytes, int count = 0)
        {
            if (!accs.TryGetValue((a.Category, a.Key), out var acc)) accs[(a.Category, a.Key)] = acc = new Acc { A = a };
            acc.Bytes += bytes;
            acc.Count += count;
        }

        var resolver = new Resolver(ctx);
        string root = scan.Root;

        // 1) 루트 바로 아래 파일: 페이지 파일 등은 '시스템 예약', 나머지는 '내 파일·기타'
        long rootSystem = scan.RootFiles.Where(f => SystemFileNames.Contains(f.Name, StringComparer.OrdinalIgnoreCase)).Sum(f => f.Bytes);
        long rootOther = Math.Max(0, scan.Tree.OwnBytes - rootSystem);
        if (rootOther > 0) Credit(new(StorageCategory.userFiles, root, $"{root.TrimEnd('\\')}\\ 바로 아래 파일", null, StorageGroupKind.folder), rootOther);

        // 2) 폴더: 위치로 분류(트리를 내려가며 각 폴더의 '바로 아래 크기'를 그 위치의 분류에)
        void Visit(StorageNode node, string path)
        {
            var a = resolver.Resolve(path, node.Name);
            Credit(a, node.OwnBytes, a.Kind == StorageGroupKind.folder && a.Category == StorageCategory.devTools
                && string.Equals(node.Name, "node_modules", StringComparison.OrdinalIgnoreCase) && string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            if (node.Children is null) return;
            foreach (var c in node.Children) Visit(c, Path.Combine(path, c.Name));
        }
        if (scan.Tree.Children is { } top)
            foreach (var c in top) Visit(c, Path.Combine(root, c.Name));

        // 3) 정리 가능: 스마트 스캔이 고른 항목을 원래 분류에서 빼서 따로 센다
        var moved = new Dictionary<StorageCategory, long>();
        if (ctx.Cleanable is { } cleanables)
        {
            foreach (var item in cleanables)
            {
                if (!PathSyntax.IsSameOrUnder(item.Path, root)) continue;
                var a = resolver.Resolve(item.Path, Path.GetFileName(item.Path));
                if (!accs.TryGetValue((a.Category, a.Key), out var from)) continue;
                long take = Math.Min(item.Bytes, from.Bytes);
                if (take <= 0) continue;
                from.Bytes -= take;
                from.Cleanable += take;
                moved[a.Category] = moved.GetValueOrDefault(a.Category) + take;
                Credit(new(StorageCategory.cleanable, item.Group, item.Group, null, StorageGroupKind.cleanable), take, 1);
            }
        }

        // 4) 알 수 없음·시스템 예약 = 사용량 − 나머지 분류
        long used = scan.UsedBytes;
        long others = accs.Values.Sum(a => a.Bytes);
        long unknown = Math.Max(0, used - others);
        var notes = new List<string>();
        if (others > used) notes.Add($"잰 합계가 사용량보다 {StorageText.Size(others - used)} 많아요(하드 링크 · 압축 파일의 디렉터리 항목 크기가 실제와 다를 수 있어요).");
        if (scan.IsPartial) notes.Add("분석을 끝까지 하지 못해 '알 수 없음'이 실제보다 커요.");

        var unknownGroups = new List<StorageGroup>();
        long explained = 0;
        var systemFiles = ctx.SystemFiles.ToList();
        // NTFS 파일 목록($MFT)은 일반 권한으로 크기를 읽을 수 없다: 센 항목 수 × 1 KB(파일 레코드 크기)로 추정
        if (scan.FileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase) && !scan.IsPartial)
            systemFiles.Add(new SystemFileSize("$MFT", "NTFS 파일 목록($MFT)", (scan.FileCount + scan.DirectoryCount + scan.LinkCount) * 1024L,
                "센 파일 · 폴더 수 × 1 KB", true));
        foreach (var sf in systemFiles.Where(s => s.Bytes is > 0).OrderByDescending(s => s.Bytes))
        {
            long b = Math.Min(sf.Bytes!.Value, Math.Max(0, unknown - explained));
            if (b <= 0) continue;
            explained += b;
            unknownGroups.Add(new StorageGroup
            {
                Name = sf.Title, Bytes = b, Kind = StorageGroupKind.systemFile, IsEstimate = sf.IsEstimate,
                Note = sf.Name is "shadow" or "$MFT" ? sf.Method : $"{sf.Name} · {sf.Method}",
            });
        }
        long remainder = Math.Max(0, unknown - explained);
        var remainderParts = new List<string>();
        if (scan.UnreadableCount > 0) remainderParts.Add($"읽지 못한 폴더 {scan.UnreadableCount:N0}개({DeniedSummary(scan, ctx)})");
        if (ctx.SystemFiles.Any(s => s.Name == "shadow" && s.Bytes is null)) remainderParts.Add("복원 지점(크기 모름)");
        if (!systemFiles.Any(f => f.Name == "$MFT")) remainderParts.Add("NTFS 메타데이터");
        remainderParts.Add("예약된 저장소");
        if (scan.IsPartial) remainderParts.Insert(0, "아직 세지 못한 폴더");
        unknownGroups.Add(new StorageGroup
        {
            Name = "설명하지 못한 나머지", Bytes = remainder, Kind = StorageGroupKind.remainder, Note = string.Join(" · ", remainderParts),
        });

        // 5) 분류 요약
        var cats = new List<StorageCategorySummary>();
        foreach (var cat in new[] { StorageCategory.apps, StorageCategory.devTools, StorageCategory.system, StorageCategory.appData, StorageCategory.userFiles, StorageCategory.cleanable })
        {
            var groups = accs.Values.Where(a => a.A.Category == cat && a.Bytes > 0).OrderByDescending(a => a.Bytes).ToList();
            long bytes = groups.Sum(g => g.Bytes);
            var shown = groups.Take(GroupsPerCategory).Select(g => ToGroup(g, ctx)).ToList();
            var rest = groups.Skip(GroupsPerCategory).ToList();
            if (rest.Count > 0)
                shown.Add(new StorageGroup
                {
                    Name = $"그 밖의 {rest.Count:N0}곳", Bytes = rest.Sum(r => r.Bytes), Kind = StorageGroupKind.others, MergedCount = rest.Count,
                    Note = string.Join(" · ", rest.Take(4).Select(r => r.A.Label)) + (rest.Count > 4 ? " …" : ""),
                    CleanableBytes = rest.Sum(r => r.Cleanable),
                });
            cats.Add(new StorageCategorySummary
            {
                Id = cat, Title = cat.Title(), Bytes = bytes, Groups = shown, MovedToCleanable = moved.GetValueOrDefault(cat),
                Summary = Summary(cat, shown, moved.GetValueOrDefault(cat), ctx),
            });
        }
        cats.Add(new StorageCategorySummary
        {
            Id = StorageCategory.unknown, Title = StorageCategory.unknown.Title(), Bytes = unknown, Groups = unknownGroups,
            Summary = string.Join(" · ", systemFiles.Where(f => f.Bytes is > 0 && f.Name.EndsWith(".sys", StringComparison.Ordinal)).Select(f => f.Name[..^4])
                .Append("복원 지점").Concat(scan.UnreadableCount > 0 ? ["읽지 못한 폴더"] : [])),
        });
        cats.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        // 정리 가능은 늘 맨 뒤(초안 순서), 크기 0인 분류도 줄은 남긴다
        var clean = cats.First(c => c.Id == StorageCategory.cleanable);
        cats.Remove(clean);
        cats.Add(clean);

        if (ctx.Cleanable is null) notes.Add("스마트 스캔을 마치면 '정리 가능'이 채워져요.");

        return new StorageReport
        {
            Root = scan.Root,
            Label = scan.Label,
            TotalBytes = scan.TotalBytes,
            FreeBytes = scan.FreeBytes,
            UsedBytes = used,
            MeasuredBytes = scan.Tree.Bytes,
            ScannedAt = scan.ScannedAt,
            Elapsed = scan.Elapsed,
            IsPartial = scan.IsPartial,
            FileCount = scan.FileCount,
            DirectoryCount = scan.DirectoryCount,
            Categories = cats,
            Causes = Causes(cats),
            SystemFiles = systemFiles,
            UnreadableCount = scan.UnreadableCount,
            Unreadable = scan.Unreadable,
            LinkCount = scan.LinkCount,
            HardLinkDuplicateBytes = scan.HardLinkDuplicateBytes,
            HasCleanable = ctx.Cleanable is not null,
            Context = ctx,
            Notes = notes,
            Threads = scan.Threads,
            Hdd = scan.Hdd,
            RootFolders = (scan.Tree.Children ?? []).Select(c => new StorageRootFolder(c.Name, Path.Combine(root, c.Name), c.Bytes, c.Files, c.Denied,
                c.DeniedCount, c.LinkCount)).ToList(),
        };
    }

    /// <summary>읽지 못한 폴더를 사람이 알아볼 묶음으로(예: System Volume Information · 다른 사용자 폴더 4개 · ProgramData 일부)</summary>
    internal static string DeniedSummary(StorageScan scan, StorageContext ctx)
    {
        var parts = new List<string>();
        int otherUsers = 0;
        var partial = new List<string>();
        foreach (var top in scan.Tree.Children ?? [])
        {
            if (top.Denied) { parts.Add(top.Name); continue; }
            if (top.DeniedCount == 0) continue;
            string tp = Path.Combine(scan.Root, top.Name);
            if (ctx.UsersDir is { } u && tp.Equals(u, StringComparison.OrdinalIgnoreCase))
            {
                otherUsers += top.Children?.Count(c => c.Denied) ?? 0;
                if (top.Children?.Any(c => !c.Denied && c.DeniedCount > 0) == true) partial.Add(top.Name);
            }
            else partial.Add(top.Name);
        }
        if (otherUsers > 0) parts.Add($"다른 사용자 폴더 {otherUsers}개");
        if (partial.Count > 0) parts.Add(string.Join(" · ", partial.Take(3)) + " 일부");
        return parts.Count == 0 ? "관리자 권한 필요" : string.Join(" · ", parts);
    }

    private static StorageGroup ToGroup(Acc g, StorageContext ctx)
    {
        int? appCount = null;
        if (g.A.Kind == StorageGroupKind.appFolder && g.A.Path is { } pf)
        {
            int n = ctx.Apps.Count(a => PathSyntax.IsStrictlyUnder(a.Path, pf));
            appCount = n > 0 ? n : null;
        }
        string? note = g.A.Note;
        if (g.A.Category == StorageCategory.devTools && g.A.Key.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) note = $"프로젝트 의존성 폴더 {g.Count:N0}곳";
        if (g.A.Category == StorageCategory.cleanable) note = $"항목 {g.Count:N0}개";
        return new StorageGroup
        {
            Name = g.A.Label, Bytes = g.Bytes, Kind = g.A.Kind, Path = g.A.Path, Note = note, AppId = g.A.AppId, AppCount = appCount,
            CleanableBytes = g.Cleanable,
        };
    }

    private static string Summary(StorageCategory cat, IReadOnlyList<StorageGroup> groups, long moved, StorageContext ctx)
    {
        string names = string.Join(" · ", groups.Where(g => g.Kind != StorageGroupKind.others).Take(3).Select(g => g.Name));
        return cat switch
        {
            StorageCategory.system => $"{ctx.WindowsDir ?? "Windows"} · 업데이트 저장소(WinSxS) 포함",
            StorageCategory.appData => "AppData · ProgramData" + (moved > 0 ? $"(정리 가능 {StorageText.Size(moved)}는 따로 셌어요)" : ""),
            StorageCategory.cleanable => ctx.Cleanable is null ? "스마트 스캔을 마치면 보여요" : "스마트 스캔이 고른 안전 항목",
            StorageCategory.userFiles => names.Length > 0 ? names + " · 그 밖의 폴더" : "문서 · 다운로드 · 사진 · 동영상",
            _ => names.Length > 0 ? names : "없음",
        };
    }

    /// <summary>폴더 하나가 어느 분류 · 묶음에 드는가(드릴 화면의 색 · 설명)</summary>
    public static (StorageCategory Category, string Group, string? Note) Locate(StorageContext ctx, string path)
    {
        if (string.Equals(path.TrimEnd('\\'), ctx.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return (StorageCategory.userFiles, ctx.Root, null);
        var a = new Resolver(ctx).Resolve(path, Path.GetFileName(path));
        return (a.Category, a.Label, a.Note);
    }

    /// <summary>"여유가 왜 적을까요?" — 큰 원인 3개. 앱 · 게임 설치 폴더가 둘 이상 들면 한 줄로 묶는다.</summary>
    internal static IReadOnlyList<StorageCause> Causes(IReadOnlyList<StorageCategorySummary> cats)
    {
        var candidates = new List<(StorageCause Cause, bool IsApp, string Name)>();
        foreach (var c in cats)
        {
            foreach (var g in c.Groups)
            {
                if (g.Bytes <= 0) continue;
                switch (c.Id)
                {
                    case StorageCategory.apps when g.Kind == StorageGroupKind.app:
                        candidates.Add((new($"{g.Name} {StorageText.Size(g.Bytes)}", g.Path ?? "", g.Bytes, c.Id), true, g.Name));
                        break;
                    case StorageCategory.apps when g.Kind == StorageGroupKind.appFolder:
                        candidates.Add((new($"{g.Name}{(g.AppCount is { } n ? $" 앱 {n}개" : "")} {StorageText.Size(g.Bytes)}", g.Path ?? "", g.Bytes, c.Id), false, g.Name));
                        break;
                    case StorageCategory.devTools:
                        string detail = StorageClassifier.DevFolders.Values.Concat(DevAppData.Values).FirstOrDefault(d => d.Label == g.Name).Detail ?? g.Note ?? g.Path ?? "";
                        candidates.Add((new($"{g.Name} {StorageText.Size(g.Bytes)}", detail, g.Bytes, c.Id), false, g.Name));
                        break;
                    case StorageCategory.system or StorageCategory.appData or StorageCategory.userFiles when g.Kind != StorageGroupKind.others:
                        string title = c.Id switch
                        {
                            StorageCategory.system => $"Windows {g.Name} {StorageText.Size(g.Bytes)}",
                            StorageCategory.appData => $"{g.Name} 앱 데이터 {StorageText.Size(g.Bytes)}",
                            _ => $"{g.Name} {StorageText.Size(g.Bytes)}",
                        };
                        candidates.Add((new(title, g.Path ?? g.Note ?? "", g.Bytes, c.Id), false, g.Name));
                        break;
                }
            }
            if (c.Id == StorageCategory.unknown)
            {
                var sys = c.Groups.Where(g => g.Kind == StorageGroupKind.systemFile).ToList();
                if (sys.Count > 0)
                {
                    long b = sys.Sum(g => g.Bytes);
                    bool est = sys.Any(g => g.IsEstimate);
                    candidates.Add((new($"Windows 시스템 파일 {(est ? "약 " : "")}{StorageText.Size(b)}",
                        string.Join(" · ", sys.Select(g => g.Name)) + (est ? "(추정)" : ""), b, c.Id, est), false, ""));
                }
                if (c.Groups.FirstOrDefault(g => g.Kind == StorageGroupKind.remainder) is { Bytes: > 0 } rest)
                    candidates.Add((new($"설명하지 못한 공간 {StorageText.Size(rest.Bytes)}", rest.Note ?? "", rest.Bytes, c.Id), false, ""));
            }
            if (c.Id == StorageCategory.cleanable && c.Bytes > 0)
                candidates.Add((new($"정리할 수 있는 캐시 {StorageText.Size(c.Bytes)}", "스마트 스캔이 고른 안전 항목", c.Bytes, c.Id), false, ""));
        }
        var ordered = candidates.OrderByDescending(c => c.Cause.Bytes).ToList();
        var top = ordered.Take(3).ToList();
        var apps = top.Where(t => t.IsApp).ToList();
        if (apps.Count >= 2)
        {
            long b = apps.Sum(a => a.Cause.Bytes);
            string count = apps.Count == 2 ? "두" : "세";
            var merged = (new StorageCause($"앱·게임 {count} 개가 {StorageText.Size(b)}",
                string.Join(" · ", apps.Select(a => $"{a.Name} {StorageText.Size(a.Cause.Bytes)}")), b, StorageCategory.apps), true, "");
            var rest = ordered.Where(o => !apps.Contains(o)).ToList();
            var list = new List<(StorageCause Cause, bool IsApp, string Name)> { merged };
            list.AddRange(rest.Take(2));
            top = list.OrderByDescending(t => t.Cause.Bytes).ToList();
        }
        return top.Select(t => t.Cause).ToList();
    }

    /// <summary>경로 → 분류 · 묶음</summary>
    private sealed class Resolver
    {
        private readonly StorageContext _c;
        private readonly List<StorageApp> _apps;
        private readonly HashSet<string> _blocked;

        public Resolver(StorageContext c)
        {
            _c = c;
            // 설치 폴더로 쓰지 않을 곳: 드라이브 루트 · Windows · Program Files 자체 · ProgramData · Users · 사용자 폴더 · AppData 묶음
            _blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { c.Root.TrimEnd('\\') };
            foreach (var p in c.ProgramFiles) _blocked.Add(p);
            if (c.ProgramData is not null) _blocked.Add(c.ProgramData);
            if (c.UsersDir is not null) _blocked.Add(c.UsersDir);
            _apps = c.Apps
                .Where(a => PathSyntax.IsStrictlyUnder(a.Path, c.Root) && !_blocked.Contains(a.Path)
                    && (c.WindowsDir is null || !PathSyntax.IsSameOrUnder(a.Path, c.WindowsDir))
                    && !c.ProgramFiles.Any(pf => PathSyntax.IsStrictlyUnder(a.Path, pf))
                    && !IsProfileContainer(a.Path))
                .DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(a => a.Path.Length)
                .ToList();
        }

        /// <summary>사용자 폴더 · AppData · AppData\Local\Programs 같은 '여러 앱이 드는 곳'</summary>
        private bool IsProfileContainer(string p)
        {
            if (_c.UsersDir is not { } users || !PathSyntax.IsStrictlyUnder(p, users)) return false;
            var parts = p[(users.Length + 1)..].Split('\\');
            if (parts.Length <= 1) return true; // Users\홍길동
            if (!parts[1].Equals("AppData", StringComparison.OrdinalIgnoreCase)) return false;
            if (parts.Length <= 3) return true; // AppData, AppData\Local
            return parts.Length == 4 && parts[3].Equals("Programs", StringComparison.OrdinalIgnoreCase); // AppData\Local\Programs
        }

        public Assign Resolve(string p, string name)
        {
            string root = _c.Root;
            if (_c.WindowsDir is { } win && PathSyntax.IsSameOrUnder(p, win))
            {
                if (p.Length == win.Length) return new(StorageCategory.system, win, "Windows 바로 아래 파일", win, StorageGroupKind.folder);
                string child = p[(win.Length + 1)..].Split('\\')[0];
                string cp = Path.Combine(win, child);
                return new(StorageCategory.system, cp, child, cp, StorageGroupKind.folder, Note: WindowsNote(child));
            }
            foreach (var app in _apps)
                if (PathSyntax.IsSameOrUnder(p, app.Path))
                    return new(StorageCategory.apps, app.Path, app.Name, app.Path, StorageGroupKind.app, Note: app.Path, AppId: app.Id);
            foreach (var pf in _c.ProgramFiles)
            {
                string store = Path.Combine(pf, "WindowsApps");
                if (PathSyntax.IsSameOrUnder(p, store))
                    return new(StorageCategory.apps, store, "스토어 앱(WindowsApps)", null, StorageGroupKind.appFolder, Note: "Microsoft Store 앱 · 읽히는 패키지 폴더만 셌어요");
            }
            foreach (var pf in _c.ProgramFiles)
                if (PathSyntax.IsSameOrUnder(p, pf))
                    return new(StorageCategory.apps, pf, Path.GetFileName(pf), pf, StorageGroupKind.appFolder, Note: pf);

            if (_c.UsersDir is { } users && PathSyntax.IsStrictlyUnder(p, users))
            {
                var parts = p[(users.Length + 1)..].Split('\\');
                string profile = Path.Combine(users, parts[0]);
                if (parts.Length == 1)
                    return new(StorageCategory.userFiles, profile, $"{parts[0]} 폴더 바로 아래 파일", profile, StorageGroupKind.folder);
                string rel = string.Join('\\', parts.Skip(1));
                string first = parts[1];
                // 개발 도구
                if (DevFolders.TryGetValue(first, out var dev))
                    return new(StorageCategory.devTools, first, dev.Label, Path.Combine(profile, first), StorageGroupKind.folder, Note: dev.Detail);
                foreach (var (relDir, d) in DevAppData)
                    if (rel.Equals(relDir, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(relDir + "\\", StringComparison.OrdinalIgnoreCase))
                        return new(StorageCategory.devTools, relDir, d.Label, Path.Combine(profile, relDir), StorageGroupKind.folder, Note: d.Detail);
                int nm = Array.FindIndex(parts, x => x.Equals("node_modules", StringComparison.OrdinalIgnoreCase));
                if (nm >= 1)
                    return new(StorageCategory.devTools, "node_modules", "node_modules", string.Join('\\', [users, .. parts.Take(nm + 1)]), StorageGroupKind.folder);
                // 앱 데이터
                if (first.Equals("AppData", StringComparison.OrdinalIgnoreCase))
                {
                    if (parts.Length <= 3)
                    {
                        string k = Path.Combine(profile, string.Join('\\', parts.Skip(1)));
                        return new(StorageCategory.appData, k, $"{string.Join('\\', parts.Skip(1))} 바로 아래", k, StorageGroupKind.folder);
                    }
                    string key = Path.Combine(profile, parts[1], parts[2], parts[3]);
                    return new(StorageCategory.appData, key, parts[3], key, StorageGroupKind.folder, Note: $"AppData\\{parts[2]}");
                }
                // 내 파일 · 기타
                string fp = Path.Combine(profile, first);
                string label = Friendly.TryGetValue(first, out var f) ? f : first;
                if (_c.Profile is null || !profile.Equals(_c.Profile, StringComparison.OrdinalIgnoreCase)) label = $"{parts[0]}\\{label}";
                return new(StorageCategory.userFiles, fp, label, fp, StorageGroupKind.folder, Note: fp);
            }
            if (_c.UsersDir is { } u && p.Equals(u, StringComparison.OrdinalIgnoreCase))
                return new(StorageCategory.userFiles, u, "Users 바로 아래 파일", u, StorageGroupKind.folder);
            if (_c.ProgramData is { } pd && PathSyntax.IsSameOrUnder(p, pd))
            {
                if (p.Length == pd.Length) return new(StorageCategory.appData, pd, "ProgramData 바로 아래", pd, StorageGroupKind.folder);
                string child = p[(pd.Length + 1)..].Split('\\')[0];
                string cp = Path.Combine(pd, child);
                return new(StorageCategory.appData, cp, child, cp, StorageGroupKind.folder, Note: "ProgramData(모든 사용자 공용)");
            }
            // 그 밖의 루트 폴더
            string rest = p.Length > root.Length ? p[root.Length..].Split('\\')[0] : name;
            string rp = Path.Combine(root, rest);
            if (rest.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase))
                return new(StorageCategory.userFiles, rp, "휴지통", null, StorageGroupKind.folder, Note: "$Recycle.Bin · 이 사용자 몫만 읽혀요");
            return new(StorageCategory.userFiles, rp, rp, rp, StorageGroupKind.folder, Note: "드라이브 바로 아래 폴더");
        }

        private static string? WindowsNote(string child) => child.ToUpperInvariant() switch
        {
            "WINSXS" => "구성 요소 저장소(업데이트 · 되돌리기용)",
            "SYSTEM32" => "Windows 시스템 파일",
            "INSTALLER" => "설치 프로그램 캐시(MSI)",
            "SOFTWAREDISTRIBUTION" => "Windows 업데이트 내려받기",
            "SYSWOW64" => "32비트 시스템 파일",
            "TEMP" => "Windows 임시 파일",
            "LOGS" => "Windows 로그",
            _ => null,
        };
    }
}

/// <summary>저장 공간 화면 · CLI 크기 글자(탐색기와 같은 1024 단위, 예: 48.1 GB)</summary>
public static class StorageText
{
    public static string Size(long bytes)
    {
        const double KB = 1024, MB = KB * 1024, GB = MB * 1024, TB = GB * 1024;
        return bytes switch
        {
            >= (long)TB => $"{bytes / TB:0.0} TB",
            >= (long)GB => $"{bytes / GB:0.0} GB",
            >= (long)MB => $"{bytes / MB:0} MB",
            >= (long)KB => $"{bytes / KB:0} KB",
            _ => $"{bytes} B",
        };
    }
}
