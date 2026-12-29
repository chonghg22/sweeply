using System.Text.Json;
using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>
/// 정크 분류를 모두 스캔한다. 읽기만 한다(파일 내용을 읽는 것은 브라우저의 <c>Local State</c> JSON 하나뿐).
/// 각 항목은 "허용 루트(폴더) + 그 안의 지울 항목들"이다. 루트나 그 조상이 정션 · 링크이면 그 루트를 쓰지 않는다.
/// </summary>
public sealed class JunkScanner
{
    public UserLocations Locations { get; }
    /// <summary>%TEMP%에서 이보다 오래된(마지막 수정) 항목만 고른다.</summary>
    public TimeSpan TempMinimumAge { get; init; } = TimeSpan.FromDays(7);
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    public JunkScanner(UserLocations locations) => Locations = locations;

    /// <summary>정의 하나: 루트 폴더와 그 안에서 고를 항목.</summary>
    internal sealed record Definition(JunkCategory Category, string Key, string Name, string Root, Safety Safety, string? Note,
        Func<WalkEntry, bool>? Filter = null, bool MeasureOnly = false);

    internal static readonly string[] ChromiumCacheFolders = ["Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "ShaderCache", "GrShaderCache"];

    /// <summary>(표시 이름, 사용자 데이터 폴더 — LocalAppData 기준)</summary>
    internal static readonly (string Name, string UserData)[] ChromiumBrowsers =
    [
        ("Chrome", @"Google\Chrome\User Data"),
        ("Edge", @"Microsoft\Edge\User Data"),
        ("Whale", @"Naver\Naver Whale\User Data"),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", @"Vivaldi\User Data"),
    ];

    /// <summary>Electron 등 앱 캐시 허용 목록(RoamingAppData 기준 폴더, 표시 이름)</summary>
    internal static readonly (string Folder, string Name)[] ElectronApps =
    [
        ("Code", "VS Code"), ("Cursor", "Cursor"), ("discord", "Discord"), ("Slack", "Slack"),
        (@"Microsoft\Teams", "Teams(클래식)"), ("Notion", "Notion"), ("Postman", "Postman"), ("obsidian", "Obsidian"),
        ("Claude", "Claude"), ("GitHub Desktop", "GitHub Desktop"), ("Figma", "Figma"), ("Zoom", "Zoom"),
    ];

    /// <summary><c>%USERPROFILE%\.cache</c> 안에서 보는 도구 폴더(허용 목록)</summary>
    internal static readonly string[] DotCacheTools = ["huggingface", "torch", "puppeteer", "selenium", "pre-commit", "node-gyp", "deno", "pip", "uv"];

    private const string BrowserNote = "브라우저를 닫은 뒤 정리하면 좋습니다. 방문 기록 · 쿠키 · 로그인은 지우지 않습니다.";

    /// <summary>정크 정리에서 허용 루트가 될 수 있는 것(스캐너가 정한 고정 목록). Cleaner는 호출자가 넘긴 루트를 믿지 않고 이것과 맞춰 본다.</summary>
    internal sealed record RootRule(string Root, Func<WalkEntry, bool>? Filter, bool IsTemp);

    internal List<RootRule> DeleteRootRules()
    {
        var rules = Definitions([]).Where(d => !d.MeasureOnly && d.Safety != Safety.infoOnly)
            .Select(d => new RootRule(d.Root, d.Filter, false)).ToList();
        if (TempIsSafeRoot()) rules.Add(new RootRule(Locations.Temp, null, true));
        return rules;
    }

    /// <summary><paramref name="root"/>가 보호할 폴더와 같거나 그 위인지(실제 위치로도 본다). 확인하지 못하면 그렇다고 본다.</summary>
    internal static bool HoldsAny(string root, IEnumerable<string> folders)
    {
        var roots = RegisteredPath.Of(root).Forms;
        return folders.Select(RegisteredPath.Of).Any(p => p.Unresolved || RegisteredPath.AnySameOrUnder(p.Forms, roots));
    }

    /// <summary>
    /// %TEMP%를 정크 루트로 써도 되는지: 드라이브 루트가 아니고, 다른 보호 폴더(프로필 · AppData · 알려진 폴더 · OneDrive)와
    /// 같거나 그 위가 아니어야 한다(TEMP가 프로필 등으로 잘못 설정된 경우 막는다).
    /// </summary>
    internal bool TempIsSafeRoot()
    {
        if (!PathSyntax.TryNormalize(Locations.Temp, out var temp, out _) || temp.Length <= 3) return false;
        return !HoldsAny(temp, Locations.ProtectedFoldersExceptTemp());
    }

    internal List<Definition> Definitions(List<SkippedRoot> skipped)
    {
        var l = Locations;
        string local = l.LocalAppData, roaming = l.RoamingAppData, profile = l.Profile;
        var defs = new List<Definition>();

        // 브라우저(Chromium): 프로필 목록은 Local State에서, 없으면 폴더 이름(Default, Profile N)으로
        foreach (var (name, userData) in ChromiumBrowsers)
        {
            string ud = Path.Combine(local, userData);
            foreach (var prof in ChromiumProfiles(ud))
                foreach (var folder in ChromiumCacheFolders)
                    defs.Add(new(JunkCategory.browserCaches, $"{name}/{prof}/{folder}", $"{name} · {prof} · {folder}",
                        Path.Combine(ud, prof, folder), Safety.safe, BrowserNote));
        }
        // Firefox: Local 쪽 프로필의 cache2만(Roaming 쪽 프로필은 건드리지 않는다)
        string ffProfiles = Path.Combine(local, @"Mozilla\Firefox\Profiles");
        foreach (var p in FileWalker.Children(ffProfiles) ?? [])
            if (p.IsDirectory && !p.IsReparsePoint)
                defs.Add(new(JunkCategory.browserCaches, $"Firefox/{p.Name}", $"Firefox · {p.Name}",
                    Path.Combine(p.FullPath, "cache2"), Safety.safe, BrowserNote));

        foreach (var (folder, name) in ElectronApps)
            foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "CachedData" })
                defs.Add(new(JunkCategory.appCaches, $"{folder}/{cache}", $"{name} · {cache}", Path.Combine(roaming, folder, cache),
                    Safety.safe, "앱을 끈 뒤 정리하면 좋습니다. 앱이 다시 만듭니다."));

        defs.Add(new(JunkCategory.webCache, "inetcache", "INetCache", Path.Combine(local, @"Microsoft\Windows\INetCache"), Safety.safe, null));

        defs.Add(new(JunkCategory.thumbnailCache, "thumbcache", "탐색기 썸네일 캐시", Path.Combine(local, @"Microsoft\Windows\Explorer"),
            Safety.safe, "탐색기가 쓰는 중이면 대부분 건너뜁니다(사용 중).",
            e => !e.IsDirectory && e.Name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
                 && e.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)));

        foreach (var (rel, name) in new[]
                 {
                     ("D3DSCache", "DirectX 셰이더 캐시"), (@"NVIDIA\DXCache", "NVIDIA DX 캐시"), (@"NVIDIA\GLCache", "NVIDIA GL 캐시"),
                     (@"AMD\DxCache", "AMD DX 캐시"), (@"AMD\GLCache", "AMD GL 캐시"), (@"Intel\ShaderCache", "Intel 셰이더 캐시"),
                 })
            defs.Add(new(JunkCategory.shaderCache, rel, name, Path.Combine(local, rel), Safety.safe, "다음 게임 · 앱 실행이 잠깐 느려질 수 있습니다."));

        defs.Add(new(JunkCategory.crashDumps, "crashdumps", "앱 크래시 덤프", Path.Combine(local, "CrashDumps"), Safety.safe, null));
        defs.Add(new(JunkCategory.crashDumps, "wer-archive", "오류 보고(보관)", Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"), Safety.safe, null));
        defs.Add(new(JunkCategory.crashDumps, "wer-queue", "오류 보고(대기)", Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"), Safety.safe, null));

        // 개발 도구. 환경변수로 옮긴 위치는 1단계에선 안내만.
        void Dev(string key, string name, string envVar, string defaultPath, Safety safety, string note, string? sub = null)
        {
            bool moved = envVar.Length > 0 && l.Overrides.ContainsKey(envVar);
            string basePath = moved ? l.Overrides[envVar] : defaultPath;
            string root = sub is null ? basePath : Path.Combine(basePath, sub);
            defs.Add(new(JunkCategory.developerCaches, key, name, root, moved ? Safety.infoOnly : safety,
                moved ? $"{envVar}로 옮긴 위치라 용량만 보여 줍니다. {note}" : note, MeasureOnly: moved));
        }
        Dev("npm", "npm 캐시", "npm_config_cache", Path.Combine(local, "npm-cache"), Safety.caution, "npm 패키지를 다음 설치 때 다시 내려받습니다.", "_cacache");
        Dev("yarn", "Yarn 캐시", "YARN_CACHE_FOLDER", Path.Combine(local, @"Yarn\Cache"), Safety.caution, "패키지를 다시 내려받습니다.");
        Dev("pip", "pip 캐시", "PIP_CACHE_DIR", Path.Combine(local, @"pip\cache"), Safety.caution, "Python 패키지를 다시 내려받습니다.");
        Dev("uv", "uv 캐시", "UV_CACHE_DIR", Path.Combine(local, @"uv\cache"), Safety.caution, "Python 패키지를 다시 내려받습니다.");
        Dev("gradle", "Gradle 캐시", "GRADLE_USER_HOME", Path.Combine(profile, ".gradle"), Safety.caution, "Gradle 의존성을 다시 내려받아 다음 빌드가 느려집니다. Gradle 데몬이 켜져 있으면 일부는 사용 중으로 건너뜁니다.", "caches");
        Dev("nuget-http", "NuGet HTTP 캐시", "", Path.Combine(local, @"NuGet\v3-cache"), Safety.safe, "다음 restore 때 다시 받습니다.");
        Dev("nuget-plugins", "NuGet 플러그인 캐시", "", Path.Combine(local, @"NuGet\plugins-cache"), Safety.safe, "다음 restore 때 다시 만듭니다.");
        Dev("nuget-packages", "NuGet 전역 패키지", "NUGET_PACKAGES", Path.Combine(profile, @".nuget\packages"), Safety.caution, "빌드가 직접 참조합니다. 다음 restore 때 다시 받습니다.");
        Dev("cargo-cache", "Cargo 레지스트리 캐시", "CARGO_HOME", Path.Combine(profile, ".cargo"), Safety.caution, "크레이트를 다시 내려받습니다.", @"registry\cache");
        Dev("cargo-src", "Cargo 레지스트리 소스", "CARGO_HOME", Path.Combine(profile, ".cargo"), Safety.caution, "크레이트 소스를 다시 풉니다.", @"registry\src");
        Dev("go-build", "Go 빌드 캐시", "GOCACHE", Path.Combine(local, "go-build"), Safety.safe, "다음 빌드 때 다시 만들어집니다.");
        Dev("playwright", "Playwright 브라우저", "PLAYWRIGHT_BROWSERS_PATH", Path.Combine(local, "ms-playwright"), Safety.caution, "Playwright 시험용 브라우저를 다시 설치해야 합니다(npx playwright install).");
        defs.Add(new(JunkCategory.developerCaches, "pnpm", "pnpm 저장소", Path.Combine(local, @"pnpm\store"), Safety.infoOnly,
            "프로젝트 node_modules와 하드 링크라 지워도 공간이 거의 안 생깁니다. `pnpm store prune`을 쓰세요.", MeasureOnly: true));
        foreach (var tool in DotCacheTools)
            defs.Add(new(JunkCategory.developerCaches, $"dotcache/{tool}", $".cache · {tool}", Path.Combine(profile, ".cache", tool),
                Safety.caution, "도구가 필요할 때 다시 내려받습니다(모델 · 브라우저 등은 클 수 있음)."));

        return defs;
    }

    /// <summary>Chromium 사용자 데이터 폴더의 프로필 폴더 이름들.</summary>
    internal static List<string> ChromiumProfiles(string userData)
    {
        var names = new List<string>();
        try
        {
            string localState = Path.Combine(userData, "Local State");
            var st = FileWalker.Stat(localState);
            if (st is { IsDirectory: false, IsReparsePoint: false, IsCloudOrOffline: false, Length: < 16 * 1024 * 1024 })
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(localState));
                if (doc.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("info_cache", out var ic)
                    && ic.ValueKind == JsonValueKind.Object)
                    foreach (var prop in ic.EnumerateObject())
                        if (PathSyntax.IsValidComponent(prop.Name, out _)) names.Add(prop.Name);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        foreach (var c in FileWalker.Children(userData) ?? [])
            if (c.IsDirectory && !c.IsReparsePoint && (c.Name == "Default" || c.Name.StartsWith("Profile ", StringComparison.Ordinal)
                                                       || c.Name == "Guest Profile"))
                names.Add(c.Name);
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public JunkScanResult Scan(Func<bool>? isCancelled = null)
    {
        var items = new List<JunkItem>();
        var unreadable = new List<string>();
        var skipped = new List<SkippedRoot>();
        var probe = new PathGuard([], [], Locations.CloudRoots);

        // 허용 루트로 쓸 수 있는지(있고, 조상 · 자신이 정션 · 링크가 아니고, OneDrive 밖) 확인하는 도구
        bool Usable(string root, out bool exists)
        {
            var st = FileWalker.Stat(root);
            exists = st is not null;
            if (st is null) return false;
            if (!st.Value.IsDirectory || st.Value.IsReparsePoint || st.Value.IsCloudOrOffline)
            {
                skipped.Add(new(Locations.Display(root), st.Value.IsReparsePoint ? "정션 · 링크라 쓰지 않음" : "폴더가 아님"));
                return false;
            }
            if (!probe.IsUsableRoot(root))
            {
                skipped.Add(new(Locations.Display(root), "상위 폴더가 정션 · 링크이거나 OneDrive 안이라 쓰지 않음"));
                return false;
            }
            return true;
        }

        // 1) %TEMP% — 7일 넘은 것만
        ScanTemp(items, unreadable, skipped, Usable, isCancelled);

        // 2) 정의된 캐시 폴더들
        foreach (var d in Definitions(skipped))
        {
            if (isCancelled?.Invoke() == true) throw new OperationCanceledException();
            if (!Usable(d.Root, out var exists)) continue;
            var children = FileWalker.Children(d.Root);
            if (children is null)
            {
                unreadable.Add(Locations.Display(d.Root));
                continue;
            }
            var chosen = children.Where(c => !c.IsCloudOrOffline && (d.Filter is null || d.Filter(c))).ToList();
            long size = 0;
            int count = 0;
            bool hadUnreadable = false;
            foreach (var c in chosen)
            {
                var m = FileWalker.Measure(c.FullPath, isCancelled);
                size += m.Bytes;
                count += m.FileCount;
                hadUnreadable |= m.HadUnreadable;
            }
            if (hadUnreadable && size == 0) unreadable.Add(Locations.Display(d.Root));
            if (size == 0 && chosen.All(c => !c.IsReparsePoint)) continue;
            items.Add(new JunkItem
            {
                Id = $"{d.Category}:{Locations.Display(d.Root)}",
                Category = d.Category,
                Name = d.Name,
                DisplayPath = Locations.Display(d.Root),
                Safety = d.Safety,
                Note = d.Note,
                Size = size,
                FileCount = count,
                Targets = d.MeasureOnly || d.Safety == Safety.infoOnly ? [] : chosen.Select(c => c.FullPath).ToList(),
                Root = d.MeasureOnly || d.Safety == Safety.infoOnly ? null : d.Root,
            });
        }

        // 3) PC 전체 정보(실제 사용자만): 휴지통 용량, 관리자 항목, 가상 디스크
        if (Locations.IsRealUser)
        {
            ScanRecycleBins(items);
            ScanSystemItems(items, unreadable, isCancelled);
        }
        ScanVirtualDisks(items, isCancelled);

        var order = Enum.GetValues<JunkCategory>().Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i);
        items.Sort((a, b) => a.Category != b.Category ? order[a.Category].CompareTo(order[b.Category])
            : a.Size != b.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Name, b.Name));
        return new JunkScanResult
        {
            ScannedAt = Now(),
            Items = items,
            Unreadable = unreadable.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            SkippedRoots = skipped.DistinctBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    private delegate bool UsableCheck(string root, out bool exists);

    private void ScanTemp(List<JunkItem> items, List<string> unreadable, List<SkippedRoot> skipped,
        UsableCheck usable, Func<bool>? isCancelled)
    {
        string temp = Locations.Temp;
        if (!TempIsSafeRoot())
        {
            skipped.Add(new(Locations.Display(temp), "TEMP가 프로필 · 알려진 폴더와 겹쳐 쓰지 않음"));
            return;
        }
        if (!usable(temp, out _)) return;
        var children = FileWalker.Children(temp);
        if (children is null)
        {
            unreadable.Add(Locations.Display(temp));
            return;
        }
        var cutoff = Now() - TempMinimumAge;
        var old = new List<string>();
        long size = 0, recentSize = 0;
        int count = 0, recentCount = 0;
        foreach (var c in children)
        {
            if (isCancelled?.Invoke() == true) throw new OperationCanceledException();
            if (c.IsCloudOrOffline) continue;
            var m = FileWalker.Measure(c.FullPath, isCancelled);
            // 폴더는 안의 가장 최근 수정까지 7일이 넘어야 한다. 못 읽은 곳이 있는 폴더는 고르지 않는다(안에서 쓰는 중일 수 있다).
            if (m.NewestWrite is { } newest && newest < cutoff && !m.HadUnreadable)
            {
                old.Add(c.FullPath);
                size += m.Bytes;
                count += m.FileCount;
            }
            else
            {
                recentSize += m.Bytes;
                recentCount += m.FileCount;
            }
        }
        if (old.Count == 0) return;
        items.Add(new JunkItem
        {
            Id = $"{JunkCategory.tempFiles}:{Locations.Display(temp)}",
            Category = JunkCategory.tempFiles,
            Name = $"임시 파일({(int)TempMinimumAge.TotalDays}일 넘은 것)",
            DisplayPath = Locations.Display(temp),
            Safety = Safety.safe,
            Note = $"최근 {(int)TempMinimumAge.TotalDays}일 안에 바뀐 {recentCount:N0}개({Format.Bytes(recentSize)})는 실행 중인 앱이 쓸 수 있어 고르지 않았습니다.",
            Size = size,
            FileCount = count,
            Targets = old,
            Root = temp,
        });
    }

    private void ScanRecycleBins(List<JunkItem> items)
    {
        foreach (var root in Win32.RecycleBinDriveRoots())
        {
            var info = new Win32.SHQUERYRBINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.SHQUERYRBINFO>() };
            if (Win32.SHQueryRecycleBin(root, ref info) != 0 || info.i64Size <= 0) continue;
            items.Add(new JunkItem
            {
                Id = $"{JunkCategory.recycleBin}:{root}",
                Category = JunkCategory.recycleBin,
                // 이름 · 설명에 '영구 삭제'를 넣어 둔다: 앱 · AI 요청 확인 창이 항목 이름 · 설명을 그대로 보여 준다
                Name = RecycleBinName(root),
                DisplayPath = root + "$Recycle.Bin",
                Safety = Safety.caution,
                Note = RecycleBinNote,
                Size = info.i64Size,
                FileCount = (int)Math.Min(int.MaxValue, info.i64NumItems),
            });
        }
    }

    /// <summary>휴지통 항목 이름. 휴지통 비우기는 되돌릴 수 없으므로 이름에 그 사실을 적는다.</summary>
    public static string RecycleBinName(string driveRoot) => $"휴지통 비우기({driveRoot.TrimEnd('\\')}) · 영구 삭제 — 되돌릴 수 없음";

    public const string RecycleBinNote =
        "영구 삭제 — 되돌릴 수 없음. 휴지통에 있는 파일을 모두 지웁니다(파일을 직접 지우지 않고 셸의 휴지통 비우기로만). 스캔 뒤 휴지통 내용이 바뀌면 비우지 않습니다.";

    private void ScanSystemItems(List<JunkItem> items, List<string> unreadable, Func<bool>? isCancelled)
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string sysDrive = Path.GetPathRoot(win) ?? @"C:\";
        foreach (var (key, name, path) in new[]
                 {
                     ("windows-temp", "Windows 임시 파일", Path.Combine(win, "Temp")),
                     ("windows-update", "Windows Update 내려받기", Path.Combine(win, @"SoftwareDistribution\Download")),
                     ("system-wer", "시스템 오류 보고", Path.Combine(pd, @"Microsoft\Windows\WER")),
                     ("minidump", "시스템 미니덤프", Path.Combine(win, "Minidump")),
                     ("memory-dmp", "MEMORY.DMP", Path.Combine(win, "MEMORY.DMP")),
                     ("livekernel", "LiveKernelReports", Path.Combine(win, "LiveKernelReports")),
                     ("windows-old", "이전 Windows 설치(Windows.old)", Path.Combine(sysDrive, "Windows.old")),
                 })
        {
            if (FileWalker.Stat(path) is null) continue;
            var m = FileWalker.Measure(path, isCancelled);
            if (m.HadUnreadable) unreadable.Add(path);
            if (m.Bytes == 0) continue;
            items.Add(new JunkItem
            {
                Id = $"{JunkCategory.systemItems}:{key}",
                Category = JunkCategory.systemItems,
                Name = name,
                DisplayPath = path,
                Safety = Safety.infoOnly,
                Note = (m.HadUnreadable ? "관리자 권한이 필요한 곳이 있어 일부만 셌습니다. " : "") + "설정 › 시스템 › 저장소 › 임시 파일에서 정리하세요.",
                Size = m.Bytes,
                FileCount = m.FileCount,
            });
        }
    }

    private void ScanVirtualDisks(List<JunkItem> items, Func<bool>? isCancelled)
    {
        var found = new List<(string Name, string Path)>();
        string docker = Path.Combine(Locations.LocalAppData, @"Docker\wsl");
        if (FileWalker.Stat(docker) is { IsDirectory: true, IsReparsePoint: false })
            foreach (var e in FileWalker.Walk(docker, null, _ => { }, isCancelled))
                if (!e.IsDirectory && e.Name.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase))
                    found.Add(($"Docker · {e.Name}", e.FullPath));
        string packages = Path.Combine(Locations.LocalAppData, "Packages");
        foreach (var p in FileWalker.Children(packages) ?? [])
        {
            if (!p.IsDirectory || p.IsReparsePoint) continue;
            string vhd = Path.Combine(p.FullPath, "LocalState", "ext4.vhdx");
            if (FileWalker.Stat(vhd) is { IsDirectory: false } st)
                found.Add(($"WSL · {p.Name.Split('_')[0]}", st.FullPath));
        }
        foreach (var (name, path) in found)
        {
            var st = FileWalker.Stat(path);
            if (st is null || st.Value.Length == 0) continue;
            items.Add(new JunkItem
            {
                Id = $"{JunkCategory.virtualDisks}:{Locations.Display(path)}",
                Category = JunkCategory.virtualDisks,
                Name = name,
                DisplayPath = Locations.Display(path),
                Safety = Safety.infoOnly,
                Note = "가상 디스크라 지우면 안의 리눅스 · 컨테이너 데이터가 모두 사라집니다. 정리는 Docker · WSL에서 하세요.",
                Size = st.Value.Length,
                FileCount = 1,
            });
        }
    }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1000 && i < units.Length - 1) { v /= 1000; i++; }
        return i == 0 ? $"{bytes} B" : $"{v:0.#} {units[i]}";
    }
}
