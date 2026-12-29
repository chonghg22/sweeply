using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>
/// 앱을 제거한 뒤 남은 흔적을 찾는다(읽기 전용 — 아무것도 지우지 않는다). 앱 이름 · 게시자 · 설치 경로 · 제품 코드로 찾는다.
/// <list type="bullet">
/// <item>파일: <c>%APPDATA%</c> · <c>%LOCALAPPDATA%</c> · <c>LocalLow</c> · <c>%LOCALAPPDATA%\Programs</c>의 <c>&lt;앱&gt;</c> · <c>&lt;게시자&gt;\&lt;앱&gt;</c>,
///   <c>%TEMP%</c>에서 이름에 제품 코드 · 앱 이름이 든 것, 시작 메뉴 · 바탕 화면 바로가기, 원래 설치 폴더에 남은 것, 스토어 앱 데이터.
///   관리자 영역(Program Files · ProgramData · 모든 사용자 시작 메뉴 · 공용 바탕 화면)도 같은 규칙.</item>
/// <item>레지스트리: <c>Software\&lt;게시자&gt;\&lt;앱&gt;</c> · <c>Software\&lt;앱&gt;</c>, 남은 Uninstall 키, 실행 파일이 원래 설치 폴더인
///   <c>Classes\&lt;프로토콜&gt;</c>(사용자). HKLM(64 · 32비트)은 관리자 필요. 모든 키는 <see cref="RegistryRules"/> 허용 목록을 통과해야 한다.</item>
/// <item>확신도: 정확히 일치(기본 선택) · 이름만 비슷(기본 해제) · 함께 쓰는 곳(기본 해제 + 경고).
///   다른 설치와 이름이나 설치 경로가 겹치는 항목은 함께 쓰는 곳으로 표시한다.</item>
/// <item>정션 · 링크 · 클라우드 동기화 폴더 · 보호 폴더는 들어가지 않고 "건너뜀"으로 적는다(<see cref="PathGuard"/>로 검사).</item>
/// </list>
/// 같은 질의로 다시 찾으면 같은 ID가 나온다 — 정리(<see cref="Cleaner.CleanLeftovers"/>)와 UAC 도우미가 이것으로 고른 항목을 다시 확인한다.
/// </summary>
public sealed partial class LeftoverScanner
{
    private readonly LeftoverEnvironment _env;
    private readonly Func<AppInventoryResult> _inventory;
    /// <summary>루트마다 비교할 꼴(등록된 꼴 · 최종 경로)</summary>
    private readonly Dictionary<string, IReadOnlyList<string>> _rootForms = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="inventory">지금 설치된 앱 목록(다른 앱과 겹치는지 볼 때). 없으면 이 환경의 레지스트리 뿌리에서 새로 읽는다.</param>
    public LeftoverScanner(LeftoverEnvironment env, Func<AppInventoryResult>? inventory = null)
    {
        _env = env;
        _inventory = inventory ?? (() => AppInventory.Scan(env.Registry, includeMsix: env.Registry.IsReal));
        foreach (var r in env.Roots) _rootForms[r.Path] = RegisteredPath.Of(r.Path).Forms;
    }

    /// <summary>
    /// 찾은 항목의 위치를 비교할 꼴로. 항목은 루트를 열거해 얻은 실제 이름이고 정션을 거치지 않으므로, 루트 부분만 최종 경로로 바꾸면 된다.
    /// </summary>
    private IReadOnlyList<string> FormsOfItem(string location) => _env.RootOf(location) is { } r
        ? _rootForms[r.Path].Select(f => f.TrimEnd('\\') + location[r.Path.TrimEnd('\\').Length..]).ToList() : [location];

    private bool IsRootFolder(string path) => path.Length <= 3 || _rootForms.Values.Any(f => f.Contains(path, StringComparer.OrdinalIgnoreCase));

    public sealed record Options
    {
        public bool IncludeUser { get; init; } = true;
        public bool IncludeAdmin { get; init; } = true;
        /// <summary>폴더 크기를 잰다(정리 직전 재확인에서는 끌 수 있다)</summary>
        public bool Measure { get; init; } = true;
        /// <summary>
        /// 제거 프로그램이 없거나 고장 난 앱(아직 목록에 있음)의 흔적 찾기. 그 앱 키의 제거 프로그램 파일이 정말 없을 때만
        /// <see cref="LeftoverScanResult.CleanableAsBroken"/>가 되고, 남은 Uninstall 키도 흔적으로 보여 준다.
        /// </summary>
        public bool BrokenApp { get; init; }
    }

    public LeftoverScanResult Scan(AppIdentity app, Options? options = null)
    {
        options ??= new Options();
        var sw = Stopwatch.StartNew();
        var inventory = _inventory();
        var verdict = Presence(app, inventory);
        bool broken = options.BrokenApp && verdict == RemovalVerdict.stillInstalled && IsBroken(app);
        var ctx = new Context(this, app, inventory, options) { Broken = broken };
        if (ctx.NameKeys.Count == 0)
        {
            ctx.Skip(app.Name, "앱 이름이 너무 짧거나 일반적이라 남은 흔적을 찾지 않음");
        }
        else
        {
            foreach (var root in _env.Roots)
            {
                if (root.RequiresAdmin ? !options.IncludeAdmin : !options.IncludeUser) continue;
                ScanRoot(ctx, root);
            }
            ScanInstallLocation(ctx);
            ScanRegistry(ctx);
        }
        var items = ctx.Finish();
        // 서비스 · 드라이버 판정은 찾은 범위(사용자만 · 관리자만)와 상관없이 같아야 한다 — 정리 직전 재확인도 같은 결론을 내게
        var folderSource = options is { IncludeUser: true, IncludeAdmin: true } || ctx.NameKeys.Count == 0 ? items
            : Scan(app, options with { IncludeUser = true, IncludeAdmin = true, Measure = false }).Items;
        var services = ServicesOf(folderSource, app);
        if (services.Count > 0)
        {
            string why = $"이 앱의 서비스 · 드라이버({string.Join(", ", services.Take(2))}{(services.Count > 2 ? " …" : "")})가 아직 등록돼 있어 폴더는 정리하지 않아요";
            items = items.Select(i => i.Kind is LeftoverKind.folder or LeftoverKind.file ? i with { Blocked = why } : i).ToList();
        }
        // 지금 살아 있는(제거 프로그램이 있는) 다른 설치의 폴더 · 키는 정리하지 않는다. 요청의 이름 · 게시자 · 키 이름을 조금 바꿔
        // 다른 앱을 '제거됨'처럼 보이게 해도, 그 앱의 설치 폴더 · 제거 프로그램 폴더 · 이름 키에는 닿지 못한다.
        var live = LiveOtherInstalls(app, inventory);
        if (live.Count > 0) items = items.Select(i => BlockIfLive(i, live)).ToList();
        // 설치 위치를 확인하지 못한 다른 앱이 있으면 어느 폴더 안에 있는지 알 수 없다 — 폴더는 기본으로 고르지 않는다
        if (live.FirstOrDefault(l => l.Unresolved) is { } lost)
            items = items.Select(i => i.Kind == LeftoverKind.folder ? Warn(i, $"설치 위치를 확인하지 못한 앱({lost.Display})이 안에 있을 수 있어요") : i).ToList();
        // 막힌 항목을 품은 상위 항목(게시자 공용 폴더 · 키)도 막는다 — 상위를 지우면 막힌 하위까지 함께 지워지므로
        items = BlockParentsOfBlocked(items);
        // 다른 설치된 앱의 폴더 · 키는 "건너뜀"에만 적히고 항목으로 남지 않으므로, 그것을 품은 상위는 따로 막는다
        items = items.Select(ctx.BlockIfHoldsOtherApp).ToList();
        // 앱이 아직 실행될 수 있으면 설정 · 등록만 지워도 앱이 망가진다 — 아무것도 기본으로 고르지 않는다
        if (broken && MayStillRun(app, folderSource)) items = items.Select(i => Warn(i, StillRuns)).ToList();
        items = items.Select(i => i.Confidence == LeftoverConfidence.shared && i.Blocked is null ? i with { Contents = ContentsOf(i) } : i).ToList();
        return new LeftoverScanResult
        {
            App = app,
            ScannedAt = DateTimeOffset.Now,
            Verdict = verdict,
            Items = items,
            Skipped = ctx.Skips,
            Elapsed = sw.Elapsed,
            CleanableAsBroken = broken,
            RegisteredServices = services,
        };
    }

    /// <summary>살아 있는 다른 설치 하나: 이름 키 · 설치 폴더 · 제거 프로그램 폴더(레지스트리에서 다시 읽은 사실)</summary>
    /// <param name="Folders">설치 폴더 · 제거 프로그램 폴더의 모든 꼴(<see cref="RegisteredPath"/>)</param>
    /// <param name="Unresolved">등록된 위치가 있지만 어디인지 확인하지 못함</param>
    internal sealed record LiveInstall(string Display, IReadOnlyList<string> NameKeys, IReadOnlyList<string> Folders, bool Unresolved);

    /// <summary>
    /// 요청한 키(출처 + 키 이름)를 뺀 Uninstall 기록 가운데 지금 살아 있는 것(<see cref="IsAlive"/>). 요청 값은 믿지 않고 레지스트리 기록만 쓴다.
    /// </summary>
    internal List<LiveInstall> LiveOtherInstalls(AppIdentity app, AppInventoryResult inventory)
    {
        var list = new List<LiveInstall>();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        bool IsRoot(string p) => IsRootFolder(p) || PathSyntax.IsSameOrUnder(p, windows);
        foreach (var r in inventory.UninstallRecords)
        {
            if (app.Source != AppSource.msix && r.Source == app.Source && string.Equals(r.KeyName, app.KeyName, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrWhiteSpace(r.DisplayName) || !IsAlive(r)) continue;
            var folders = new List<string>();
            var install = RegisteredPath.Of(r.InstallLocation);
            bool unresolved = install.Unresolved;
            folders.AddRange(install.Forms.Where(f => !IsRoot(f)));
            if (r.UninstallString is { } cmd)
            {
                // 따옴표 없는 공백 경로 · rundll32 대상까지 실제 파일 위치로(그냥 나누면 C:\Program 처럼 잘려 빠진다)
                if (AppInventory.ResolveUninstallTarget(cmd) is (UninstallTargetState.Exists, { } target))
                {
                    var exe = RegisteredPath.Of(target);
                    unresolved |= exe.Unresolved;
                    folders.AddRange(exe.Forms.Select(f => Path.GetDirectoryName(f)).OfType<string>().Where(d => !IsRoot(d)));
                }
            }
            list.Add(new LiveInstall(r.DisplayName.Trim(), AppNames.NameKeys(r.DisplayName, r.Publisher),
                folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), unresolved));
        }
        return list;
    }

    private static List<LeftoverItem> BlockParentsOfBlocked(List<LeftoverItem> items)
    {
        var blocked = items.Where(i => i.Blocked is not null).ToList();
        if (blocked.Count == 0) return items;
        return items.Select(i =>
        {
            if (i.Blocked is not null) return i;
            var inner = blocked.FirstOrDefault(i.Holds);
            return inner is null ? i : i with { Blocked = $"안에 정리하지 않는 항목({inner.Display})이 있어 함께 정리하지 않아요" };
        }).ToList();
    }

    /// <summary>경고를 단다(기본으로 고르지 않게 된다). 이미 경고가 있거나 막힌 항목은 그대로 둔다.</summary>
    private static LeftoverItem Warn(LeftoverItem i, string warning) => i.Warning is null && i.Blocked is null ? i with { Warning = warning } : i;

    private const string StillRuns = "실행 파일이 남아 있어 앱이 아직 실행될 수 있어요";

    /// <summary>
    /// 고장 난 앱 정리: 제거 프로그램만 없고 실행 파일은 남아 있는지(설치 폴더와 이 앱의 폴더로 확실한 곳). 읽지 못하면 남아 있다고 본다.
    /// <paramref name="everywhere"/>는 사용자 · 관리자 영역을 모두 찾은 결과 — 어느 한쪽만 찾아도(관리자 도우미) 같은 결론을 내게 한다.
    /// </summary>
    private static bool MayStillRun(AppIdentity app, IReadOnlyList<LeftoverItem> everywhere)
    {
        if (everywhere.Any(i => i.Warning == StillRuns)) return true;
        var install = RegisteredPath.Of(app.InstallLocation);
        if (install.Unresolved) return true;
        return everywhere.Where(i => i.Kind == LeftoverKind.folder && i.Confidence == LeftoverConfidence.exact).Select(i => i.Location)
            .Concat(install.Forms.Where(f => f.Length > 3 && Directory.Exists(f))).Distinct(StringComparer.OrdinalIgnoreCase).Any(folder =>
            {
                bool unreadable = false;
                return FileWalker.Walk(folder, null, b => unreadable |= b)
                    .Any(e => !e.IsDirectory && e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) || unreadable;
            });
    }

    /// <summary>
    /// 함께 쓰는 폴더 · 키의 내용 표시: 두 단계 아래까지의 이름(키는 값 이름도)을 묶은 해시. 확인한 뒤 새 것이 들어왔는지 정리 직전에 견준다.
    /// 다 읽지 못하면 <see cref="LeftoverItem.UnreadableContents"/>.
    /// </summary>
    private string ContentsOf(LeftoverItem item)
    {
        var names = new List<string>();
        bool ok = item.IsRegistry ? KeyNames(item.Location, names) : FolderNames(item.Location, names);
        if (!ok) return LeftoverItem.UnreadableContents;
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', names).ToUpperInvariant())))[..32];
    }

    private static bool FolderNames(string folder, List<string> names)
    {
        if (FileWalker.Children(folder) is not { } children) return false;
        foreach (var c in children)
        {
            names.Add(c.Name);
            if (!c.IsDirectory || c.IsReparsePoint) continue;
            if (FileWalker.Children(c.FullPath) is not { } inner) return false;
            names.AddRange(inner.Select(g => c.Name + "\\" + g.Name));
        }
        return true;
    }

    private bool KeyNames(string location, List<string> names)
    {
        if (ParseRegistry(_env.Registry, location) is not { } loc || _env.Registry.AccessPath(loc) is not { } access) return false;
        using var h = RegistryNative.OpenNoFollow(access.Hive, access.SubKey, out _);
        if (h is null || RegistryNative.SubKeyNames(h) is not { } subs || RegistryNative.Values(h) is not { } values) return false;
        names.AddRange(values.Select(v => "=" + v.Name));
        foreach (var s in subs)
        {
            names.Add(s);
            using var inner = RegistryNative.OpenChildNoFollow(h, s, out _);
            if (inner is null || RegistryNative.SubKeyNames(inner) is not { } deeper) return false;
            names.AddRange(deeper.Select(d => s + "\\" + d));
        }
        return true;
    }

    private LeftoverItem BlockIfLive(LeftoverItem i, List<LiveInstall> live)
    {
        if (i.Blocked is not null) return i;
        var here = i.Kind is LeftoverKind.folder or LeftoverKind.file ? FormsOfItem(i.Location) : [];
        foreach (var l in live)
        {
            if (RegisteredPath.AnySameOrUnder(l.Folders, here) || RegisteredPath.AnySameOrUnder(here, l.Folders))
                return i with { Blocked = $"지금 설치된 {l.Display}의 폴더와 겹쳐 정리하지 않아요" };
            if (i.IsRegistry && l.NameKeys.Contains(AppNames.Compact(i.Location.Split('\\')[^1])))
                return i with { Blocked = $"지금 설치된 {l.Display}의 레지스트리 키라 정리하지 않아요" };
            if (i.Kind is LeftoverKind.folder && l.NameKeys.Contains(AppNames.Compact(Path.GetFileName(i.Location))))
                return i with { Blocked = $"지금 설치된 {l.Display}의 데이터 폴더라 정리하지 않아요" };
        }
        return i;
    }

    /// <summary>폴더 항목 · 설치 폴더 안을 실행 파일로 쓰는 서비스 · 드라이버 이름</summary>
    private List<string> ServicesOf(IReadOnlyList<LeftoverItem> items, AppIdentity app)
    {
        var folders = items.Where(i => i.Kind is LeftoverKind.folder or LeftoverKind.file).SelectMany(i => FormsOfItem(i.Location)).ToList();
        folders.AddRange(RegisteredPath.Of(app.InstallLocation).Forms.Where(f => f.Length > 3));
        if (folders.Count == 0) return [];
        IReadOnlyList<ServiceImage> all;
        try { all = _env.Services(); }
        catch (Exception) { return []; }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        // 서비스 등록도 8.3 · 정션 꼴일 수 있다. Windows 폴더 안의 것(대부분)은 풀어 볼 필요가 없다
        return all.Where(s => folders.Any(s.IsUnder)
            || !s.IsUnder(windows) && RegisteredPath.Of(s.ImagePath).Forms.Any(f => folders.Any((s with { ImagePath = f }).IsUnder))).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 고장 난 설치: 그 앱의 Uninstall 키가 아직 있고, 제거 명령의 실행 파일(.exe 절대 경로)이 없다.
    /// (MSI · 해석이 필요한 명령은 고장으로 보지 않는다 — Windows 설정이나 msiexec가 처리할 수 있다.)
    /// </summary>
    public bool IsBroken(AppIdentity app)
    {
        if (app.Source == AppSource.msix || app.KeyName is not { Length: > 0 } key) return false;
        if (AppInventory.ReadOne(_env.Registry, app.Source, key) is not { } rec) return false;
        if (!string.Equals(rec.DisplayName?.Trim(), app.Name, StringComparison.Ordinal)) return false;
        return AppInventory.MissingUninstaller(rec);
    }

    // ---- 앱이 정말 사라졌는지 ----

    /// <summary>
    /// 앱이 아직 설치돼 있는지. Win32: 그 Uninstall 키가 있고 제거 프로그램 파일이 아직 있으면(또는 MSI 제품이 아직 등록돼 있으면) 설치됨.
    /// 키가 없거나 키만 남고 제거 프로그램이 없으면 제거됨. 다른 키로 등록된 같은 이름의 앱은 별개의 설치다.
    /// MSIX: 같은 패밀리 이름의 패키지가 있으면 설치됨.
    /// </summary>
    public RemovalVerdict Presence(AppIdentity app, AppInventoryResult inventory)
    {
        if (app.Source == AppSource.msix)
            return inventory.Apps.Any(a => a.Source == AppSource.msix && a.PackageFamilyName is not null
                                           && string.Equals(a.PackageFamilyName, app.PackageFamilyName, StringComparison.OrdinalIgnoreCase))
                ? RemovalVerdict.stillInstalled : RemovalVerdict.removed;
        if (app.KeyName is { Length: > 0 } key && AppInventory.ReadOne(_env.Registry, app.Source, key) is { } rec && IsAlive(rec))
            return RemovalVerdict.stillInstalled;
        if (app.ProductCode is { } code && MsiInstalled(code)) return RemovalVerdict.stillInstalled;
        return RemovalVerdict.removed;
    }

    private static bool IsAlive(UninstallRecord r)
    {
        if (string.IsNullOrWhiteSpace(r.UninstallString)) return false;
        var (kind, _) = AppInventory.ClassifyUninstall(r.UninstallString, r.WindowsInstaller == 1);
        if (kind == UninstallKind.executable) return true;
        if (kind == UninstallKind.msiexec) return MsiInstalled(AppInventory.ProductCodeOf(r.KeyName, r.UninstallString));
        // 셸 없이 실행할 수 없는 명령(따옴표 없는 공백 경로 · rundll32 · 스크립트 …)도 실제 대상 파일을 찾아 본다.
        // 있으면 살아 있음, 해석이 불확실하면 살아 있음(정리 거부 쪽). 대상이 없다고 확실할 때만 설치 폴더로 판단한다.
        return AppInventory.ResolveUninstallTarget(r.UninstallString).State switch
        {
            UninstallTargetState.Missing => !string.IsNullOrWhiteSpace(r.InstallLocation) && Directory.Exists(r.InstallLocation.Trim().Trim('"')),
            _ => true,
        };
    }

    private static bool MsiInstalled(string? productCode)
    {
        if (productCode is null) return false;
        try { return MsiQueryProductState(productCode) == 5; } // INSTALLSTATE_DEFAULT
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return true; }
    }

    [LibraryImport("msi.dll", EntryPoint = "MsiQueryProductStateW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MsiQueryProductState(string szProduct);

    // ---- 파일 ----

    private sealed class Context
    {
        public readonly LeftoverScanner Owner;
        public readonly AppIdentity App;
        public readonly Options Options;
        public readonly IReadOnlyList<string> NameKeys;
        public readonly IReadOnlyList<string> PublisherKeys;
        public readonly string? ProductCodeCompact;
        public readonly string? InstallLocation;
        /// <summary>다른 설치된 앱들(이름 후보, 설치 폴더의 모든 꼴, 표시 이름, 게시자 후보)</summary>
        public readonly List<(IReadOnlyList<string> Names, IReadOnlyList<string> Installs, string Display, IReadOnlyList<string> Publishers)> Others = [];
        public readonly Dictionary<string, Candidate> Candidates = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<LeftoverSkip> Skips = [];
        /// <summary>찾는 중에 본 다른 설치된 앱의 폴더 · 바로가기 · 키(항목으로 보여 주지 않는 것)</summary>
        private readonly List<(bool IsRegistry, string Location, string Display, string App)> _otherAppData = [];
        public readonly PathGuard UserGuard, AdminGuard;
        /// <summary>고장 난 앱의 흔적 찾기(제거 프로그램이 없음을 다시 확인함)</summary>
        public bool Broken { get; init; }

        public Context(LeftoverScanner owner, AppIdentity app, AppInventoryResult inventory, Options options)
        {
            Owner = owner;
            App = app;
            Options = options;
            NameKeys = AppNames.NameKeys(app.Name, app.Publisher);
            PublisherKeys = AppNames.PublisherKeys(app.Publisher);
            ProductCodeCompact = app.ProductCode is { } pc ? AppNames.Compact(pc) : null;
            UserGuard = owner._env.FileGuard(admin: false);
            AdminGuard = owner._env.FileGuard(admin: true);
            foreach (var a in inventory.Apps)
            {
                if (a.Source == AppSource.msix && app.Source == a.Source && app.PackageFamilyName is not null
                    && string.Equals(a.PackageFamilyName, app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)) continue;
                AddOther(a.Source, a.KeyName, a.Name, a.Publisher, a.InstallLocation);
            }
            foreach (var r in inventory.UninstallRecords)
                AddOther(r.Source, r.KeyName, r.DisplayName ?? r.KeyName, r.Publisher, r.InstallLocation);
            InstallLocation = owner.ValidateInstallLocation(this);
        }

        private void AddOther(AppSource source, string? key, string name, string? publisher, string? location)
        {
            if (source != AppSource.msix && source == App.Source && App.KeyName is not null
                && string.Equals(key, App.KeyName, StringComparison.OrdinalIgnoreCase)) return;
            var installs = RegisteredPath.Of(location).Forms.Where(p => !Owner.IsRootFolder(p)).ToList();
            Others.Add((AppNames.NameKeys(name, publisher), installs, name, AppNames.PublisherKeys(publisher)));
        }

        public void Skip(string display, string reason)
        {
            if (!Skips.Any(s => s.Display == display)) Skips.Add(new LeftoverSkip(display, reason));
        }

        /// <summary>이 이름(비교 꼴)이 다른 설치된 앱의 이름이면 그 앱 표시 이름</summary>
        public string? OtherAppNamed(string compact)
        {
            foreach (var o in Others)
                if (o.Names.Contains(compact)) return o.Display;
            return null;
        }

        /// <summary>같은 게시자의 다른 설치된 앱 이름이면 그 앱 표시 이름(이 앱의 이름이기도 하면 null)</summary>
        public string? SamePublisherAppNamed(string compact) => NameKeys.Contains(compact) ? null
            : Others.FirstOrDefault(o => o.Names.Contains(compact) && o.Publishers.Any(PublisherKeys.Contains)).Display;

        public void NoteOtherApp(bool isRegistry, string location, string display, string app) =>
            _otherAppData.Add((isRegistry, location, display, app));

        /// <summary>다른 설치된 앱의 폴더 · 키를 품은 항목을 막는다(통째로 정리하면 그 앱의 데이터까지 사라진다).</summary>
        public LeftoverItem BlockIfHoldsOtherApp(LeftoverItem item)
        {
            if (item.Blocked is not null) return item;
            string prefix = item.Location.TrimEnd('\\') + "\\";
            foreach (var o in _otherAppData)
                if (o.IsRegistry == item.IsRegistry && o.Location.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return item with { Blocked = $"안에 다른 설치된 앱({o.App})의 것({o.Display})이 있어 통째로 정리하지 않아요" };
            if (item.Kind != LeftoverKind.folder) return item;
            var here = Owner.FormsOfItem(item.Location);
            foreach (var o in Others)
                if (o.Installs.Any(dir => here.Any(h => PathSyntax.IsStrictlyUnder(dir, h)) && Directory.Exists(dir)))
                    return item with { Blocked = $"안에 다른 설치된 앱({o.Display})이 설치돼 있어 통째로 정리하지 않아요" };
            return item;
        }

        public string? OtherAppAt(string path)
        {
            var forms = RegisteredPath.Of(path).Forms;
            return Others.FirstOrDefault(o => RegisteredPath.AnySameOrUnder(forms, o.Installs)).Display;
        }

        /// <summary>이 앱의 것이 아니고 다른 설치된 앱의 이름인 것들(앱 폴더 · 키 바로 아래)에 대한 경고. 없으면 null.</summary>
        public string? WarnOfOtherApps(IEnumerable<string> childNames)
        {
            var apps = childNames.Select(AppNames.Compact).Where(c => !NameKeys.Contains(c)).Select(OtherAppNamed).OfType<string>().Distinct().ToList();
            return apps.Count == 0 ? null
                : $"설치된 다른 앱({string.Join(", ", apps.Take(3))}{(apps.Count > 3 ? $" 외 {apps.Count - 3}개" : "")})의 데이터가 안에 있을 수 있어요";
        }

        public bool IsFullAppName(string compact) =>
            compact == AppNames.Compact(App.Name) || compact == AppNames.Compact(AppNames.CleanName(App.Name));

        public IEnumerable<string> SamePublisherApps() =>
            PublisherKeys.Count == 0 ? [] : Others.Where(o => o.Publishers.Any(PublisherKeys.Contains)).Select(o => o.Display).Distinct();

        public void Add(Candidate c)
        {
            if (Candidates.TryGetValue(c.Location, out var existing))
            {
                // 더 확실한 쪽을 남긴다
                if (Rank(c.Confidence) < Rank(existing.Confidence)) Candidates[c.Location] = c with { Warning = c.Warning ?? existing.Warning };
                return;
            }
            Candidates[c.Location] = c;
        }

        private static int Rank(LeftoverConfidence c) => c switch { LeftoverConfidence.exact => 0, LeftoverConfidence.shared => 1, _ => 2 };

        public List<LeftoverItem> Finish()
        {
            var items = new List<LeftoverItem>();
            foreach (var c in Candidates.Values)
            {
                if (c.Kind == LeftoverKind.registryKey) { items.Add(c.ToItem()); continue; }
                if (FinishFile(c) is { } item) items.Add(item);
            }
            return items.OrderBy(i => i.RequiresAdmin).ThenBy(i => i.Confidence).ThenBy(i => i.Kind == LeftoverKind.registryKey)
                .ThenBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private LeftoverItem? FinishFile(Candidate c)
        {
            var env = Owner._env;
            // 다른 앱의 설치 폴더를 품고 있으면 함께 쓰는 곳으로 낮춘다
            var here = Owner.FormsOfItem(c.Location);
            foreach (var o in Others)
            {
                if (RegisteredPath.AnySameOrUnder(o.Installs, here) || RegisteredPath.AnySameOrUnder(here, o.Installs))
                {
                    c = c with { Confidence = LeftoverConfidence.shared, Warning = $"{o.Display}이(가) 이 안에 설치돼 있어요" };
                    break;
                }
            }
            var guard = c.RequiresAdmin ? AdminGuard : UserGuard;
            var check = guard.Check(c.Location);
            if (!check.Ok)
            {
                Skip(env.Display(c.Location), check.Rejection.Describe());
                return null;
            }
            long size = 0;
            int files = 0;
            if (Options.Measure)
            {
                var m = FileWalker.Measure(c.Location);
                if (m.SkippedCloudFiles > 0)
                {
                    Skip(env.Display(c.Location), "클라우드 파일이 들어 있어 건너뜀");
                    return null;
                }
                size = m.Bytes;
                files = m.FileCount;
            }
            return c.ToItem() with { Size = size, FileCount = files };
        }
    }

    internal sealed record Candidate(LeftoverKind Kind, string Location, string Display, LeftoverConfidence Confidence, bool RequiresAdmin,
        string Reason, string? Warning = null, int ValueCount = 0)
    {
        public LeftoverItem ToItem() => new()
        {
            Id = MakeId(Kind, Location),
            Kind = Kind,
            Location = Location,
            Display = Display,
            Confidence = Confidence,
            RequiresAdmin = RequiresAdmin,
            Reason = Reason,
            Warning = Warning,
            ValueCount = ValueCount,
        };
    }

    /// <summary>위치로 정해지는 ID(<c>f:</c> 파일 · 폴더, <c>s:</c> 바로가기, <c>r:</c> 레지스트리 + SHA-256 앞 16자리).</summary>
    public static string MakeId(LeftoverKind kind, string location)
    {
        char prefix = kind switch { LeftoverKind.registryKey => 'r', LeftoverKind.shortcut => 's', _ => 'f' };
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(location.ToUpperInvariant()));
        return prefix + ":" + Convert.ToHexStringLower(hash)[..16];
    }

    /// <summary>항목 ID 꼴(도우미가 받는 유일한 선택 정보)</summary>
    [System.Text.RegularExpressions.GeneratedRegex("^[frs]:[0-9a-f]{16}$")]
    public static partial System.Text.RegularExpressions.Regex IdPattern();

    private void ScanRoot(Context ctx, LeftoverRoot root)
    {
        var guard = root.RequiresAdmin ? ctx.AdminGuard : ctx.UserGuard;
        if (FileWalker.Stat(root.Path) is not { IsDirectory: true } st) return;
        if (st.IsReparsePoint || !guard.IsUsableRoot(root.Path))
        {
            ctx.Skip(root.Display, "정션 · 링크 · 동기화 폴더라 들어가지 않음");
            return;
        }
        var children = FileWalker.Children(root.Path);
        if (children is null) return;
        foreach (var c in children)
        {
            if (c.IsCloudOrOffline) continue;
            string cc = AppNames.Compact(c.Name);
            string display = root.Display + "\\" + c.Name;
            switch (root.Kind)
            {
                case LeftoverRootKind.Data:
                    if (!c.IsDirectory) continue;
                    ScanDataChild(ctx, root, c, cc, display);
                    break;
                case LeftoverRootKind.Temp:
                    if (ctx.ProductCodeCompact is { } pc && cc.Contains(pc, StringComparison.Ordinal))
                        AddFile(ctx, root, c, display, LeftoverConfidence.exact, "설치 · 제거 프로그램이 남긴 임시 항목(제품 코드 일치)");
                    else if (ctx.NameKeys.Any(k => k.Length >= 5 && cc.Contains(k, StringComparison.Ordinal)))
                        AddFile(ctx, root, c, display, LeftoverConfidence.nameOnly, "임시 항목 · 이름에 앱 이름이 들어 있음");
                    break;
                case LeftoverRootKind.Shortcuts:
                    ScanShortcutChild(ctx, root, c, cc, display);
                    break;
                case LeftoverRootKind.Packages:
                    if (c.IsDirectory && ctx.App.PackageFamilyName is { } pfn && string.Equals(c.Name, pfn, StringComparison.OrdinalIgnoreCase))
                        AddFile(ctx, root, c, display, LeftoverConfidence.exact, "스토어 앱 데이터(패밀리 이름 일치)");
                    break;
            }
        }
    }

    private void ScanDataChild(Context ctx, LeftoverRoot root, WalkEntry c, string cc, string display)
    {
        if (c.IsReparsePoint)
        {
            if (ctx.NameKeys.Contains(cc) || ctx.PublisherKeys.Contains(cc)) ctx.Skip(display, "정션 · 링크라 따라가지 않음");
            return;
        }
        if (ctx.NameKeys.Contains(cc))
        {
            AddFile(ctx, root, c, display, LeftoverConfidence.exact, "앱 이름 일치" + Flavor(root));
            // 앱 이름이 게시자 이름과 같으면 그 폴더가 곧 게시자 공용 폴더다 — 같은 게시자의 다른 앱 폴더가 들어 있을 수 있다
            if (ctx.PublisherKeys.Contains(cc))
                foreach (var g in FileWalker.Children(c.FullPath) ?? [])
                {
                    if (ctx.SamePublisherAppNamed(AppNames.Compact(g.Name)) is { } sibling)
                        ctx.NoteOtherApp(false, g.FullPath, display + "\\" + g.Name, sibling);
                    else if (!ctx.NameKeys.Contains(AppNames.Compact(g.Name))) NoteAppsInside(ctx, g, display + "\\" + g.Name, ctx.SamePublisherAppNamed);
                }
            return;
        }
        if (ctx.PublisherKeys.Contains(cc))
        {
            var inner = FileWalker.Children(c.FullPath) ?? [];
            var mine = new List<WalkEntry>();
            foreach (var g in inner)
            {
                if (g.IsCloudOrOffline) continue;
                string gc = AppNames.Compact(g.Name);
                string gd = display + "\\" + g.Name;
                if (!ctx.NameKeys.Contains(gc) && ctx.OtherAppNamed(gc) is { } owner) ctx.NoteOtherApp(false, g.FullPath, gd, owner);
                if (g.IsReparsePoint)
                {
                    if (ctx.NameKeys.Contains(gc)) ctx.Skip(gd, "정션 · 링크라 따라가지 않음");
                    continue;
                }
                if (ctx.NameKeys.Contains(gc))
                {
                    AddFile(ctx, root, g, gd, LeftoverConfidence.exact, "게시자 \\ 앱 이름 일치" + Flavor(root));
                    if (ctx.OtherAppNamed(gc) is null && ctx.IsFullAppName(gc)) mine.Add(g);
                }
                else if (ctx.OtherAppNamed(gc) is { } other)
                {
                    ctx.Skip(gd, $"다른 설치된 앱({other})의 것");
                    continue;
                }
                else if (AppNames.IsSimilar(gc, ctx.App.Name, ctx.NameKeys))
                {
                    AddFile(ctx, root, g, gd, LeftoverConfidence.nameOnly, "게시자 폴더 안 · 이름만 비슷");
                }
                // 이 앱의 폴더 안은 연동 데이터일 수 있어 막지 않고 그 폴더에 경고만 단다(AddFile)
                if (!ctx.NameKeys.Contains(gc)) NoteAppsInside(ctx, g, gd, ctx.OtherAppNamed);
            }
            var others = inner.Where(g => !mine.Contains(g)).Select(g => g.Name).ToList();
            var samePub = ctx.SamePublisherApps().ToList();
            if (others.Count == 0 && samePub.Count == 0 && mine.Count > 0)
            {
                AddFile(ctx, root, c, display, LeftoverConfidence.exact, "게시자 폴더(이 앱 것만 들어 있음)");
            }
            else if (inner.Count > 0)
            {
                string warn = samePub.Count > 0 ? $"같은 게시자의 {string.Join(", ", samePub.Take(2))}이(가) 아직 설치돼 있어요"
                    : $"다른 것도 들어 있어요: {string.Join(", ", others.Take(3))}{(others.Count > 3 ? $" 외 {others.Count - 3}개" : "")}";
                AddFile(ctx, root, c, display, LeftoverConfidence.shared, "같은 게시자 공용 폴더", warn);
            }
            return;
        }
        if (AppNames.IsSimilar(cc, ctx.App.Name, ctx.NameKeys) && ctx.OtherAppNamed(cc) is null)
            AddFile(ctx, root, c, display, LeftoverConfidence.nameOnly, "이름만 비슷 · 다른 앱의 것일 수 있어요");
    }

    /// <summary>게시자 폴더의 하위 폴더(<c>Apps</c> 같은 묶음) 바로 아래에 있는 다른 설치된 앱의 폴더</summary>
    private static void NoteAppsInside(Context ctx, WalkEntry folder, string display, Func<string, string?> ownerOf)
    {
        if (!folder.IsDirectory || folder.IsReparsePoint || folder.IsCloudOrOffline) return;
        foreach (var g in FileWalker.Children(folder.FullPath) ?? [])
            if (AppNames.Compact(g.Name) is var name && !ctx.NameKeys.Contains(name) && ownerOf(name) is { } owner)
                ctx.NoteOtherApp(false, g.FullPath, display + "\\" + g.Name, owner);
    }

    private void ScanShortcutChild(Context ctx, LeftoverRoot root, WalkEntry c, string cc, string display)
    {
        if (c.IsReparsePoint) return;
        if (c.IsDirectory)
        {
            if (ctx.NameKeys.Contains(cc) || ctx.PublisherKeys.Contains(cc))
            {
                var inner = FileWalker.Children(c.FullPath) ?? [];
                var links = inner.Select(g => (Entry: g, Match: MatchShortcut(ctx, g))).ToList();
                bool allMine = links.Count > 0 && links.All(g => g.Match?.Confidence == LeftoverConfidence.exact);
                if (allMine) AddFile(ctx, root, c, display, LeftoverConfidence.exact, "바로가기 폴더 · 이 앱의 바로가기만 들어 있음", kind: LeftoverKind.folder);
                else
                {
                    foreach (var (link, linkMatch) in links)
                        if (linkMatch is null && OtherAppShortcut(ctx, link) is { } owner)
                            ctx.NoteOtherApp(false, link.FullPath, display + "\\" + link.Name, owner);
                    // 하위 폴더에 든 다른 앱의 바로가기까지 본다
                    foreach (var sub in inner.Where(g => g.IsDirectory && !g.IsReparsePoint && !g.IsCloudOrOffline))
                        foreach (var deep in FileWalker.Walk(sub.FullPath, null, _ => { }))
                            if (MatchShortcut(ctx, deep) is null && OtherAppShortcut(ctx, deep) is { } deepOwner)
                                ctx.NoteOtherApp(false, deep.FullPath, display + deep.FullPath[c.FullPath.Length..], deepOwner);
                    foreach (var (link, linkMatch) in links)
                        if (linkMatch is { } m) AddFile(ctx, root, link, display + "\\" + link.Name, m.Confidence, m.Reason, kind: LeftoverKind.shortcut);
                    if (links.Any(g => g.Match is not null) || ctx.NameKeys.Contains(cc))
                        AddFile(ctx, root, c, display, LeftoverConfidence.shared, "바로가기 폴더", "다른 앱의 바로가기도 들어 있을 수 있어요", LeftoverKind.folder);
                }
            }
            return;
        }
        if (MatchShortcut(ctx, c) is { } match)
            AddFile(ctx, root, c, display, match.Confidence, match.Reason, kind: LeftoverKind.shortcut);
    }

    private static bool IsShortcutFile(string name) =>
        name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

    /// <summary>다른 설치된 앱의 바로가기(대상이 그 설치 폴더 안이거나 이름이 그 앱 이름)이면 그 앱 표시 이름</summary>
    private static string? OtherAppShortcut(Context ctx, WalkEntry f)
    {
        if (f.IsDirectory || f.IsReparsePoint || f.IsCloudOrOffline || !IsShortcutFile(f.Name)) return null;
        string? target = f.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget.Read(f.FullPath) : null;
        return (target is null ? null : ctx.OtherAppAt(target)) ?? ctx.OtherAppNamed(AppNames.Compact(Path.GetFileNameWithoutExtension(f.Name)));
    }

    /// <summary>이 앱의 바로가기이면 이유: 이름이 앱 이름이거나, 대상이 원래 설치 폴더 안이고 이제 없음.</summary>
    private static (LeftoverConfidence Confidence, string Reason)? MatchShortcut(Context ctx, WalkEntry f)
    {
        if (f.IsDirectory || f.IsReparsePoint || f.IsCloudOrOffline || !IsShortcutFile(f.Name)) return null;
        string bare = AppNames.Compact(Path.GetFileNameWithoutExtension(f.Name));
        string? target = f.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget.Read(f.FullPath) : null;
        if (target is not null)
        {
            if (ctx.OtherAppAt(target) is not null) return null;
            if (ctx.InstallLocation is { } il && PathSyntax.IsStrictlyUnder(target, il))
                return (LeftoverConfidence.exact, "대상이 원래 설치 폴더 안에 있음");
            if (ctx.InstallLocation is not null) return null;
        }
        if (ctx.NameKeys.Contains(bare))
            return (LeftoverConfidence.nameOnly, "바로가기 이름 일치 · 설치 경로를 확인할 수 없음");
        if (AppNames.IsSimilar(bare, ctx.App.Name, ctx.NameKeys))
            return (LeftoverConfidence.nameOnly, "바로가기 · 이름만 비슷");
        return null;
    }

    private static string Flavor(LeftoverRoot root) => root.Display switch
    {
        "%APPDATA%" => " · 설정",
        "%LOCALAPPDATA%" => " · 캐시 · 데이터",
        _ => "",
    };

    private void AddFile(Context ctx, LeftoverRoot root, WalkEntry e, string display, LeftoverConfidence confidence, string reason,
        string? warning = null, LeftoverKind? kind = null)
    {
        if (!PathSyntax.TryNormalize(e.FullPath, out var path, out _)) return;
        if (e.IsReparsePoint) { ctx.Skip(display, "정션 · 링크라 따라가지 않음"); return; }
        string leaf = AppNames.Compact(kind == LeftoverKind.shortcut ? Path.GetFileNameWithoutExtension(e.Name) : e.Name);
        if (!ApplyNameEvidence(ctx, leaf, display, ref confidence, ref warning)) return;
        if (e.IsDirectory && root.Kind == LeftoverRootKind.Data) warning ??= ctx.WarnOfOtherApps((FileWalker.Children(e.FullPath) ?? []).Select(g => g.Name));
        ctx.Add(new Candidate(kind ?? (e.IsDirectory ? LeftoverKind.folder : LeftoverKind.file), path, display, confidence,
            root.RequiresAdmin, root.RequiresAdmin && root.Display.Contains("ProgramData", StringComparison.OrdinalIgnoreCase) && confidence == LeftoverConfidence.exact
                ? reason + " · 모든 사용자 공용 데이터(다른 사용자 계정도 쓸 수 있어요)" : reason, warning));
    }

    private static bool ApplyNameEvidence(Context ctx, string leaf, string display, ref LeftoverConfidence confidence, ref string? warning)
    {
        if (ctx.OtherAppNamed(leaf) is { } other)
        {
            if (!ctx.NameKeys.Contains(leaf))
            {
                ctx.Skip(display, $"다른 설치된 앱({other})의 것");
                return false;
            }
            confidence = LeftoverConfidence.shared;
            warning = $"같은 이름의 {other}이(가) 아직 설치돼 있어요";
        }
        else if (confidence == LeftoverConfidence.exact && ctx.NameKeys.Contains(leaf) && !ctx.IsFullAppName(leaf))
            confidence = LeftoverConfidence.nameOnly;
        return true;
    }

    private void ScanInstallLocation(Context ctx)
    {
        if (ctx.InstallLocation is not { } il || _env.RootOf(il) is not { } root) return;
        if (root.RequiresAdmin ? !ctx.Options.IncludeAdmin : !ctx.Options.IncludeUser) return;
        if (FileWalker.Stat(il) is not { IsDirectory: true } st) return;
        AddFile(ctx, root, st, _env.Display(il), LeftoverConfidence.exact, "원래 설치 폴더에 남은 것(InstallLocation)");
    }

    private string? ValidateInstallLocation(Context ctx)
    {
        if (ctx.App.InstallLocation is not { } hint || !PathSyntax.TryNormalize(hint.Trim().Trim('"'), out var il, out _)) return null;
        var root = _env.RootOf(il);
        string display = _env.Display(il);
        if (root is null || root.Kind != LeftoverRootKind.Data)
        {
            ctx.Skip(display, "원래 설치 폴더가 정해진 곳(AppData · Program Files) 밖이라 건너뜀");
            return null;
        }
        var rel = il[(root.Path.Length + 1)..].Split('\\');
        string leaf = AppNames.Compact(rel[^1]);
        bool nameOk = ctx.IsFullAppName(AppNames.Compact(AppNames.CleanName(rel[^1])))
            && (ctx.IsFullAppName(leaf) || ctx.OtherAppNamed(leaf) is null);
        if (rel.Length > 2 || !nameOk || rel.Any(p => AppNames.NeverMatch.Contains(AppNames.Compact(p))))
        {
            ctx.Skip(display, "원래 설치 폴더 이름이 앱 이름과 맞지 않아 건너뜀");
            return null;
        }
        if (rel.Length == 2 && !ctx.PublisherKeys.Contains(AppNames.Compact(rel[0])) && !ctx.NameKeys.Contains(AppNames.Compact(rel[0])))
        {
            ctx.Skip(display, "원래 설치 폴더의 상위 폴더가 게시자 이름과 맞지 않아 건너뜀");
            return null;
        }
        var check = (root.RequiresAdmin ? ctx.AdminGuard : ctx.UserGuard).Check(il);
        if ((check.Ok && check.Kind == GuardedKind.Directory) || check.Rejection == PathRejection.NotFound) return il;
        ctx.Skip(display, check.Ok ? "원래 설치 경로가 폴더가 아님" : check.Rejection.Describe());
        return null;
    }

    // ---- 레지스트리 ----

    private void ScanRegistry(Context ctx)
    {
        var roots = _env.Registry;
        var scopes = new List<(RegistryScope Scope, string Prefix)>();
        if (ctx.Options.IncludeUser) scopes.Add((RegistryScope.User, ""));
        if (ctx.Options.IncludeAdmin) { scopes.Add((RegistryScope.Machine, "")); scopes.Add((RegistryScope.Machine, "WOW6432Node\\")); }
        foreach (var (scope, prefix) in scopes)
        {
            var baseLoc = roots.Of(scope, prefix.TrimEnd('\\'));
            using var h = RegistryNative.OpenNoFollow(baseLoc.Hive, baseLoc.SubKey, out _);
            if (h is null) continue;
            foreach (var name in RegistryNative.SubKeyNames(h) ?? [])
            {
                if (RegistryRules.DeniedTopLevel.Contains(name)) continue;
                string cn = AppNames.Compact(name);
                if (ctx.NameKeys.Contains(cn))
                {
                    AddKey(ctx, roots.Of(scope, prefix + name), LeftoverConfidence.exact, "앱 이름 일치");
                    if (ctx.PublisherKeys.Contains(cn)) NoteSiblingKeys(ctx, roots.Of(scope, prefix + name));
                }
                else if (ctx.PublisherKeys.Contains(cn))
                    ScanPublisherKey(ctx, roots.Of(scope, prefix + name));
                else if (AppNames.IsSimilar(cn, ctx.App.Name, ctx.NameKeys) && ctx.OtherAppNamed(cn) is null)
                    AddKey(ctx, roots.Of(scope, prefix + name), LeftoverConfidence.nameOnly, "이름만 비슷 · 다른 앱의 것일 수 있어요");
            }
        }
        // 남은 Uninstall 키(제거 뒤에도 남은 것)
        if (ctx.App.KeyName is { Length: > 0 } key && ctx.App.Source != AppSource.msix && roots.UninstallKeyOf(ctx.App.Source, key) is { } u)
        {
            bool wanted = u.Scope == RegistryScope.User ? ctx.Options.IncludeUser : ctx.Options.IncludeAdmin;
            var rec = AppInventory.ReadOne(roots, ctx.App.Source, key);
            if (wanted && rec is { SystemComponent: not 1 } && string.IsNullOrEmpty(rec.ParentKeyName)
                && !string.IsNullOrWhiteSpace(rec.UninstallString)
                && string.Equals(rec.DisplayName?.Trim(), ctx.App.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(rec.Publisher?.Trim() ?? "", ctx.App.Publisher ?? "", StringComparison.OrdinalIgnoreCase)
                && (ctx.App.Version is null || string.Equals(rec.DisplayVersion?.Trim(), ctx.App.Version, StringComparison.OrdinalIgnoreCase))
                && (ctx.App.ProductCode is null || string.Equals(AppInventory.ProductCodeOf(rec.KeyName, rec.UninstallString),
                    ctx.App.ProductCode, StringComparison.OrdinalIgnoreCase))
                && (!IsAlive(rec) || ctx.Broken))
                AddKey(ctx, u, LeftoverConfidence.exact, ctx.App.ProductCode is not null ? "제품 코드 일치 · 제거 뒤에도 남은 Uninstall 키" : "제거 뒤에도 남은 Uninstall 키");
        }
        if (ctx.Options.IncludeUser) ScanClasses(ctx);
    }

    /// <summary>앱 이름 = 게시자 이름인 키 안에 있는 같은 게시자의 다른 앱 키</summary>
    private void NoteSiblingKeys(Context ctx, RegistryLocation key)
    {
        using var h = RegistryNative.OpenNoFollow(key.Hive, key.SubKey, out _);
        if (h is null || RegistryNative.IsLink(h)) return;
        foreach (var s in RegistryNative.SubKeyNames(h) ?? [])
            if (ctx.SamePublisherAppNamed(AppNames.Compact(s)) is { } sibling)
            {
                var loc = _env.Registry.Of(key.Scope, key.Relative + "\\" + s);
                ctx.NoteOtherApp(true, loc.FullPath, loc.Display, sibling);
            }
            else if (!ctx.NameKeys.Contains(AppNames.Compact(s))) NoteAppKeysInside(ctx, h, s, key, ctx.SamePublisherAppNamed);
    }

    /// <summary>게시자 키의 하위 키 바로 아래에 있는 다른 설치된 앱의 키</summary>
    private void NoteAppKeysInside(Context ctx, Microsoft.Win32.SafeHandles.SafeRegistryHandle parent, string sub, RegistryLocation key, Func<string, string?> ownerOf)
    {
        using var h = RegistryNative.OpenChildNoFollow(parent, sub, out _);
        if (h is null || RegistryNative.IsLink(h)) return;
        foreach (var s in RegistryNative.SubKeyNames(h) ?? [])
            if (AppNames.Compact(s) is var name && !ctx.NameKeys.Contains(name) && ownerOf(name) is { } owner)
            {
                var loc = _env.Registry.Of(key.Scope, key.Relative + "\\" + sub + "\\" + s);
                ctx.NoteOtherApp(true, loc.FullPath, loc.Display, owner);
            }
    }

    private void ScanPublisherKey(Context ctx, RegistryLocation pub)
    {
        using var h = RegistryNative.OpenNoFollow(pub.Hive, pub.SubKey, out _);
        if (h is null || RegistryNative.IsLink(h)) return;
        if (RegistryNative.SubKeyNames(h) is not { } subs) return;
        var (_, values) = RegistryNative.Counts(h);
        var mine = new List<string>();
        foreach (var s in subs)
        {
            string sc = AppNames.Compact(s);
            var loc = _env.Registry.Of(pub.Scope, pub.Relative + "\\" + s);
            if (!ctx.NameKeys.Contains(sc) && ctx.OtherAppNamed(sc) is { } owner) ctx.NoteOtherApp(true, loc.FullPath, loc.Display, owner);
            else if (!ctx.NameKeys.Contains(sc)) NoteAppKeysInside(ctx, h, s, pub, ctx.OtherAppNamed);
            if (ctx.NameKeys.Contains(sc))
            {
                AddKey(ctx, loc, LeftoverConfidence.exact, "게시자 \\ 앱 이름 일치");
                if (ctx.OtherAppNamed(sc) is null && ctx.IsFullAppName(sc)) mine.Add(s);
            }
            else if (AppNames.IsSimilar(sc, ctx.App.Name, ctx.NameKeys) && ctx.OtherAppNamed(sc) is null)
                AddKey(ctx, loc, LeftoverConfidence.nameOnly, "게시자 키 안 · 이름만 비슷");
        }
        var others = subs.Except(mine, StringComparer.OrdinalIgnoreCase).ToList();
        var samePub = ctx.SamePublisherApps().ToList();
        if (mine.Count > 0 && others.Count == 0 && values == 0 && samePub.Count == 0)
            AddKey(ctx, pub, LeftoverConfidence.exact, "게시자 키(이 앱 것만 들어 있음)");
        else if (subs.Count > 0 || values > 0)
            AddKey(ctx, pub, LeftoverConfidence.shared, "게시자 키 전체",
                samePub.Count > 0 ? $"같은 게시자의 {string.Join(", ", samePub.Take(2))} 설정이 들어 있을 수 있어요"
                : others.Count > 0 ? $"다른 키도 들어 있어요: {string.Join(", ", others.Take(3))}{(others.Count > 3 ? $" 외 {others.Count - 3}개" : "")}" : "게시자 공용 값이 들어 있어요");
    }

    /// <summary>사용자 Classes: 실행 명령이 원래 설치 폴더를 가리키는 프로토콜 · ProgID만(정확히 일치). 이름만으로는 고르지 않는다.</summary>
    private void ScanClasses(Context ctx)
    {
        if (ctx.InstallLocation is not { } il) return;
        if (_env.Registry.AccessPath(_env.Registry.User("Classes")) is not { } classes
            || RegistryNative.CheckPath(classes.Hive, classes.SubKey) is not null) return;
        using var h = RegistryNative.OpenNoFollow(classes.Hive, classes.SubKey, out _);
        if (h is null) return;
        foreach (var name in RegistryNative.SubKeyNames(h) ?? [])
        {
            var location = _env.Registry.User("Classes\\" + name);
            if (!RegistryRules.IsAllowed(location)) continue;
            var commandPath = classes.SubKey + "\\" + name + @"\shell\open\command";
            if (RegistryNative.CheckPath(classes.Hive, commandPath) is not null) continue;
            using var cmd = RegistryNative.OpenNoFollow(classes.Hive, commandPath, out _);
            if (cmd is null || RegistryNative.IsLink(cmd)) continue;
            var command = RegistryNative.StringValue(cmd, null);
            if (command is null) continue;
            var args = Win32.SplitCommandLine(Environment.ExpandEnvironmentVariables(command));
            if (args.Length == 0 || !PathSyntax.TryNormalize(args[0], out var exe, out _)) continue;
            if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !PathSyntax.IsStrictlyUnder(exe, il)
                || ctx.OtherAppAt(exe) is not null) continue;
            AddKey(ctx, location, LeftoverConfidence.exact, "링크 프로토콜 · 실행 파일이 원래 설치 폴더");
        }
    }

    private void AddKey(Context ctx, RegistryLocation loc, LeftoverConfidence confidence, string reason, string? warning = null)
    {
        if (RegistryRules.Check(loc) is { } denied)
        {
            ctx.Skip(loc.Display, denied);
            return;
        }
        if (_env.Registry.AccessPath(loc) is not { } access) return;
        if (RegistryNative.CheckPath(access.Hive, access.SubKey) is { } bad)
        {
            if (bad != "키가 없음") ctx.Skip(loc.Display, bad);
            return;
        }
        int count = 0;
        using (var h = RegistryNative.OpenNoFollow(access.Hive, access.SubKey, out _))
        {
            if (h is null) return;
            var tree = RegistryNative.ReadTree(h, loc.SubKey, out var failure);
            if (tree is null)
            {
                ctx.Skip(loc.Display, failure ?? "읽을 수 없음");
                return;
            }
            count = RegistryNative.CountEntries(tree);
            if (confidence == LeftoverConfidence.exact) warning ??= ctx.WarnOfOtherApps(RegistryNative.SubKeyNames(h) ?? []);
        }
        string leaf = AppNames.Compact(loc.Relative.Split('\\')[^1]);
        if (!ApplyNameEvidence(ctx, leaf, loc.Display, ref confidence, ref warning)) return;
        ctx.Add(new Candidate(LeftoverKind.registryKey, loc.FullPath, loc.Display, confidence, loc.Scope == RegistryScope.Machine,
            $"{reason} · 값 {count}개", warning, count));
    }

    /// <summary>레지스트리 항목의 위치(<c>HKCU\…</c> · <c>HKLM\…</c>)를 이 환경의 뿌리 기준으로 되읽는다.</summary>
    internal static RegistryLocation? ParseRegistry(SoftwareRoots roots, string fullPath)
    {
        int slash = fullPath.IndexOf('\\');
        if (slash < 0) return null;
        var hive = fullPath[..slash] switch
        {
            "HKCU" => Microsoft.Win32.RegistryHive.CurrentUser,
            "HKLM" => Microsoft.Win32.RegistryHive.LocalMachine,
            _ => (Microsoft.Win32.RegistryHive?)null,
        };
        return hive is null ? null : roots.Classify(hive.Value, fullPath[(slash + 1)..]);
    }
}
