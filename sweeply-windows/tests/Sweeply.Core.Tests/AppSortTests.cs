using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.Core.Tests;

/// <summary>앱 목록 정렬(이름 · 크기 · 설치 날짜 · 게시자 × 오름 · 내림, 값 없는 앱은 맨 뒤)과 설치 폴더 직접 재기.</summary>
public class AppSortTests
{
    private sealed class ListEngine(IReadOnlyList<AppEntry> apps, Func<AppEntry, long?>? measure = null) : IUninstallEngine
    {
        public Task<AppInventoryResult> ListAppsAsync() => Task.FromResult(new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = apps.ToList() });
        public UninstallPlan Plan(AppEntry app) => new() { App = app, Kind = UninstallKind.manual, DisplayCommand = "" };
        public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stop) => throw new NotSupportedException();
        public RemovalVerdict Check(AppEntry app) => RemovalVerdict.stillInstalled;
        public Task<LeftoverScanResult> ScanAsync(AppEntry app) => throw new NotSupportedException();
        public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => throw new NotSupportedException();
        public void OpenRecycleBin() { }
        public void OpenFolder(string path) { }
        public long? MeasureInstallFolder(AppEntry app, Func<bool> isCancelled) => measure?.Invoke(app);
    }

    private static AppEntry A(string name, long? size = null, string? date = null, string? publisher = null, string? install = null) => new()
    {
        Id = "id:" + name, Name = name, EstimatedSize = size, Publisher = publisher, Source = AppSource.win32User, UninstallKind = UninstallKind.manual,
        InstallDate = AppInventory.ParseInstallDate(date), InstallLocation = install,
    };

    private static readonly AppEntry[] Sample =
    [
        A("메이플스토리", 63_000, "20250302", "NEXON Korea"),
        A("Discord", 120, "20240101", "Discord Inc."),
        A("배틀그라운드", 48_000, null, "KRAFTON, Inc."),
        A("Game Bar", null, "20230505", "Microsoft Corporation"),
        A("FileZilla", 45, "20250302", null),
        A("가계부", null, null, null),
        A("android studio", 3_900, "20220110", "Google LLC"),
    ];

    private static async Task<UninstallViewModel> Load(IUninstallEngine? engine = null)
    {
        var vm = new UninstallViewModel(engine ?? new ListEngine(Sample));
        await vm.RefreshAsync();
        return vm;
    }

    private static string[] Names(UninstallViewModel vm) => vm.VisibleApps.Select(a => a.Name).ToArray();

    [Fact]
    public async Task NameSortUsesKoreanCollationAndIsTheDefault()
    {
        var vm = await Load();
        Assert.Equal(AppSortKey.Name, vm.SortKey);
        Assert.False(vm.SortDescending);
        Assert.Equal(["가계부", "메이플스토리", "배틀그라운드", "android studio", "Discord", "FileZilla", "Game Bar"], Names(vm));
        vm.SetSort(AppSortKey.Name, true);
        Assert.Equal(["Game Bar", "FileZilla", "Discord", "android studio", "배틀그라운드", "메이플스토리", "가계부"], Names(vm));
        Assert.Equal(0, vm.UnknownCount);
    }

    [Fact]
    public async Task UnknownSizesStayLastInBothOrders()
    {
        var vm = await Load();
        vm.SetSort(AppSortKey.Size, true);
        Assert.Equal(["메이플스토리", "배틀그라운드", "android studio", "Discord", "FileZilla", "가계부", "Game Bar"], Names(vm));
        vm.SetSort(AppSortKey.Size, false);
        Assert.Equal(["FileZilla", "Discord", "android studio", "배틀그라운드", "메이플스토리", "가계부", "Game Bar"], Names(vm));
        Assert.Equal(2, vm.UnknownCount);
        Assert.Contains("크기를 모르는 앱 2개", vm.UnknownLabel);
        Assert.Equal(63_000, vm.MaxVisibleSize);
    }

    [Fact]
    public async Task InstallDateAndPublisherSortWithNameAsTieBreak()
    {
        var vm = await Load();
        vm.SetSort(AppSortKey.InstallDate, true);
        // 같은 날짜(2025-03-02)는 이름순, 날짜 없는 앱은 맨 뒤(이름순)
        Assert.Equal(["메이플스토리", "FileZilla", "Discord", "Game Bar", "android studio", "가계부", "배틀그라운드"], Names(vm));
        vm.SetSort(AppSortKey.InstallDate, false);
        Assert.Equal(["android studio", "Game Bar", "Discord", "메이플스토리", "FileZilla", "가계부", "배틀그라운드"], Names(vm));
        vm.SetSort(AppSortKey.Publisher, false);
        Assert.Equal(["Discord", "android studio", "배틀그라운드", "Game Bar", "메이플스토리", "가계부", "FileZilla"], Names(vm));
        vm.SetSort(AppSortKey.Publisher, true);
        Assert.Equal(["메이플스토리", "Game Bar", "배틀그라운드", "android studio", "Discord", "가계부", "FileZilla"], Names(vm));
    }

    [Fact]
    public async Task SortChangesAreReportedForSavingButRestoreIsSilent()
    {
        var vm = await Load();
        var saved = new List<(AppSortKey, bool)>();
        vm.SortChanged += (k, d) => saved.Add((k, d));
        vm.RestoreSort(AppSortKey.InstallDate, true);
        Assert.Empty(saved);
        Assert.Equal(AppSortKey.InstallDate, vm.SortKey);
        vm.SetSort(AppSortKey.Size, true);
        vm.SetSort(AppSortKey.Size, true); // 같은 값은 다시 저장하지 않음
        Assert.Equal([(AppSortKey.Size, true)], saved);
        vm.RestoreSort((AppSortKey)99, false);
        Assert.Equal(AppSortKey.Name, vm.SortKey);
    }

    [Fact]
    public async Task MissingSizesAreMeasuredInTheBackgroundAndJoinTheSort()
    {
        var apps = new[] { A("Small", 10), A("Game", null, install: @"C:\Games\Game"), A("NoFolder") };
        var vm = await Load(new ListEngine(apps, a => a.Name == "Game" ? 5_000 : null));
        await vm.MeasureMissingAsync();
        for (int i = 0; i < 50 && vm.Measuring; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        vm.SetSort(AppSortKey.Size, true);
        Assert.Equal(["Game", "Small", "NoFolder"], Names(vm));
        Assert.True(vm.IsMeasured(apps[1]));
        Assert.False(vm.IsMeasured(apps[0]));
        Assert.Equal(5_000, vm.SizeOf(apps[1]));
    }

    [Fact]
    public void InstallFolderIsMeasuredOnlyWhenSafeAndJunctionsAreNotFollowed()
    {
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        // 앱 데이터 폴더 안의 정션(Library → outside)은 따라가지 않는다
        string folder = app.Local(@"Lumen Labs\Lumen Notes");
        Assert.Equal(20000 + 3000, InstallFolderSize.Measure(folder, broad: []));
        Assert.Null(InstallFolderSize.Measure(app.Local(@"Lumen Labs\Lumen Notes\Library"), broad: [])); // 폴더 자체가 정션
        Assert.Null(InstallFolderSize.Measure(@"C:\", broad: []));
        Assert.Null(InstallFolderSize.Measure(app.Profile, broad: [app.Profile]));
        Assert.Null(InstallFolderSize.Measure(Path.GetDirectoryName(app.Profile), broad: [app.Profile])); // 넓은 폴더의 위
        Assert.Null(InstallFolderSize.Measure(Path.Combine(app.Base, "nowhere"), broad: []));
        Assert.Null(InstallFolderSize.Measure(@"\\server\share\app", broad: []));
        Assert.Null(InstallFolderSize.SafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.Null(InstallFolderSize.SafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
    }

    [Fact]
    public void InstallDateIsParsedStrictly()
    {
        Assert.Equal(new DateOnly(2025, 3, 2), AppInventory.ParseInstallDate("20250302"));
        Assert.Null(AppInventory.ParseInstallDate("2025-03-02"));
        Assert.Null(AppInventory.ParseInstallDate("20251399"));
        Assert.Null(AppInventory.ParseInstallDate("19000101"));
        Assert.Null(AppInventory.ParseInstallDate(null));
        using var app = new FakeApp(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"));
        Assert.Equal(new DateOnly(2025, 3, 2), app.Entry().InstallDate);
    }
}
