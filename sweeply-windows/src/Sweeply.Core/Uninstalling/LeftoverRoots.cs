using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>남은 흔적을 찾는 폴더 하나(허용 루트). 그 루트 자체는 절대 지우지 않고, 바로 아래 · 두 단계 아래만 본다.</summary>
public sealed record LeftoverRoot(string Path, string Display, LeftoverRootKind Kind, bool RequiresAdmin);

public enum LeftoverRootKind
{
    /// <summary><c>&lt;루트&gt;\&lt;앱&gt;</c>, <c>&lt;루트&gt;\&lt;게시자&gt;\&lt;앱&gt;</c>를 찾는 데이터 폴더(AppData · Program Files · ProgramData)</summary>
    Data,
    /// <summary>바로 아래 이름에 앱 이름 · 제품 코드가 든 것만(Temp)</summary>
    Temp,
    /// <summary>바로가기(.lnk · .url)와 그 폴더(시작 메뉴 · 바탕 화면)</summary>
    Shortcuts,
    /// <summary>MSIX 앱 데이터 <c>Packages\&lt;패밀리 이름&gt;</c></summary>
    Packages,
}

/// <summary>
/// 남은 흔적을 찾고 정리할 곳 전체: 파일 루트(사용자 · 관리자)와 레지스트리 뿌리. 실제는 <see cref="Current"/>,
/// 시험 · 미리보기는 임시 폴더의 가짜 프로필과 <c>HKCU\Software\SweeplyTests\…</c> 아래 가짜 뿌리로 만든다.
/// </summary>
public sealed record LeftoverEnvironment
{
    public required UserLocations User { get; init; }
    public required SoftwareRoots Registry { get; init; }
    public required IReadOnlyList<LeftoverRoot> Roots { get; init; }
    /// <summary>레지스트리 백업(.reg)을 둘 폴더(<c>%LOCALAPPDATA%\Sweeply\백업\레지스트리</c>)</summary>
    public required string BackupFolder { get; init; }
    /// <summary>등록된 서비스 · 드라이버(읽기만). 시험은 가짜 목록을 넣는다.</summary>
    public Func<IReadOnlyList<ServiceImage>> Services { get; init; } = ServiceRegistry.ReadImages;

    public IEnumerable<LeftoverRoot> UserRoots => Roots.Where(r => !r.RequiresAdmin);
    public IEnumerable<LeftoverRoot> AdminRoots => Roots.Where(r => r.RequiresAdmin);

    public static LeftoverEnvironment Current { get; } = Create(UserLocations.Current, SoftwareRoots.Real,
        programFiles: Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        programFilesX86: Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        programData: Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        userStartMenu: Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        commonStartMenu: Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        userDesktop: Win32.KnownFolder(Win32.FOLDERID_Desktop),
        publicDesktop: Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));

    /// <summary>
    /// 루트 목록을 만든다. 실제 · 가짜 모두 이 한 길을 탄다. <paramref name="realDisplay"/>가 true면 관리자 루트를 실제 경로로 보여 주고,
    /// 가짜 환경(미리보기)은 실제 이름(<c>C:\Program Files</c> …)으로 보여 준다.
    /// </summary>
    public static LeftoverEnvironment Create(UserLocations user, SoftwareRoots registry, string? programFiles, string? programFilesX86,
        string? programData, string? userStartMenu, string? commonStartMenu, string? userDesktop, string? publicDesktop)
    {
        var roots = new List<LeftoverRoot>();
        void Add(string? path, string display, LeftoverRootKind kind, bool admin)
        {
            if (string.IsNullOrWhiteSpace(path) || !PathSyntax.TryNormalize(path, out var n, out _) || n.Length <= 3) return;
            if (roots.Any(r => string.Equals(r.Path, n, StringComparison.OrdinalIgnoreCase))) return;
            roots.Add(new LeftoverRoot(n, display, kind, admin));
        }
        string local = user.LocalAppData, roaming = user.RoamingAppData;
        Add(roaming, "%APPDATA%", LeftoverRootKind.Data, false);
        Add(Path.Combine(local, "Programs"), @"%LOCALAPPDATA%\Programs", LeftoverRootKind.Data, false);
        Add(local, "%LOCALAPPDATA%", LeftoverRootKind.Data, false);
        Add(Path.Combine(user.Profile, "AppData", "LocalLow"), @"%USERPROFILE%\AppData\LocalLow", LeftoverRootKind.Data, false);
        Add(user.Temp, "%TEMP%", LeftoverRootKind.Temp, false);
        Add(Path.Combine(local, "Packages"), @"%LOCALAPPDATA%\Packages", LeftoverRootKind.Packages, false);
        Add(userStartMenu, @"시작 메뉴\프로그램", LeftoverRootKind.Shortcuts, false);
        Add(userDesktop, "바탕 화면", LeftoverRootKind.Shortcuts, false);
        bool real = registry.IsReal;
        Add(programFiles, real ? programFiles! : @"C:\Program Files", LeftoverRootKind.Data, true);
        Add(programFilesX86, real ? programFilesX86! : @"C:\Program Files (x86)", LeftoverRootKind.Data, true);
        Add(programData, real ? programData! : @"C:\ProgramData", LeftoverRootKind.Data, true);
        Add(commonStartMenu, @"시작 메뉴(모든 사용자)\프로그램", LeftoverRootKind.Shortcuts, true);
        Add(publicDesktop, "공용 바탕 화면", LeftoverRootKind.Shortcuts, true);
        return new LeftoverEnvironment
        {
            User = user,
            Registry = registry,
            Roots = roots,
            BackupFolder = Path.Combine(local, "Sweeply", "백업", "레지스트리"),
        };
    }

    /// <summary>경로가 들어 있는 루트(가장 깊은 것). 루트 자체이거나 루트 밖이면 null.</summary>
    public LeftoverRoot? RootOf(string normalizedPath) =>
        Roots.Where(r => PathSyntax.IsStrictlyUnder(normalizedPath, r.Path)).MaxBy(r => r.Path.Length);

    /// <summary>표시용 경로: 루트 부분을 <c>%APPDATA%</c> 같은 이름으로 바꾼다.</summary>
    public string Display(string normalizedPath)
    {
        if (RootOf(normalizedPath) is { } r) return r.Display + normalizedPath[r.Path.Length..];
        return User.Display(normalizedPath);
    }

    /// <summary>
    /// 지우면 안 되는 폴더: 사용자 보호 목록(프로필 · AppData · 알려진 폴더 · 동기화 루트 · Temp), 모든 루트 자체,
    /// 루트 바로 아래의 시스템 · 공용 폴더(<c>Microsoft</c> · <c>Packages</c> · <c>Programs</c> · <c>Common Files</c> …).
    /// </summary>
    public IEnumerable<string> ProtectedFolders()
    {
        foreach (var p in User.ProtectedFolders()) yield return p;
        foreach (var r in Roots)
        {
            yield return r.Path;
            foreach (var name in new[] { "Microsoft", "Packages", "Programs", "Temp", "Common Files", "WindowsApps", "Windows", "Windows NT",
                         "Windows Defender", "Windows Mail", "Windows Media Player", "Internet Explorer", "Sweeply", "dotnet",
                         "Start Menu", "Startup", "Desktop", "Documents", "ModifiableWindowsApps", "Package Cache", "Packages\\Microsoft" })
                yield return Path.Combine(r.Path, name);
        }
    }

    /// <summary>보호 · 클라우드 · 시스템 규칙을 지키는 파일 검사기(관리자 루트 또는 사용자 루트만 허용).</summary>
    internal PathGuard FileGuard(bool admin) =>
        new((admin ? AdminRoots : UserRoots).Select(r => r.Path), ProtectedFolders(), User.CloudRoots);
}
