using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sweeply.Core;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.Ui.Preview;

/// <summary>
/// 앱 제거 화면 미리보기 · 캡처.
/// <code>Sweeply.Ui.Preview.exe --screen list|store|progress|leftovers|confirm|done|declined|sort|admin|admin-running|admin-leftovers|broken --theme light|dark [--out x.png] [--height 1000] [--width 1180]</code>
/// admin*: 가짜 "모든 사용자 설치" 앱 Lumen Studio(가짜 Program Files · HKCU 아래 가짜 HKLM 뿌리)를 관리자 도우미와 같은 서비스(이 프로세스, UAC 없음)로 제거한다.
/// 가짜 앱 Lumen Notes를 임시 폴더 · HKCU 시험 키에 "설치"하고 실제 엔진으로 흐름을 돌린다. 이 PC의 실제 앱은 목록 · 상세에만 보이고 제거하지 않는다.
/// 정리(done): 임시 폴더 안 가짜 앱 파일만 실제 휴지통으로 옮기고, 시험 키만 .reg 백업 뒤 지운다.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string screen = Arg(args, "--screen") ?? "list";
        string theme = Arg(args, "--theme") ?? "light";
        string? output = Arg(args, "--out");
        double height = Arg(args, "--height") is { } h ? double.Parse(h) : 1000;
        double width = Arg(args, "--width") is { } wd ? double.Parse(wd) : 1180;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (output is not null) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Sweeply.App.App.Configure(app, theme == "dark" ? "dark" : "light");
        int code = 0;
        FakeApp? fake = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                string uninstaller = FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe");
                fake = new FakeApp(uninstaller, screen == "progress" ? "--wait 30" : "--wait 1");
                fake.AddMachineApp(uninstaller, screen == "admin-running" ? "--wait 30" : "--wait 1");
                if (screen == "broken")
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(fake.UninstallKey, writable: true)!)
                        k.SetValue("UninstallString", $"\"{Path.Combine(fake.Base, "gone", "unins000.exe")}\" /S");
                var engine = new PreviewEngine(fake, uninstaller);
                var vm = new UninstallViewModel(engine);
                var page = new AppsUninstallPage(vm);
                var window = Shell.Create(page, height, width);
                window.Show();
                await Drive(vm, screen);
                if (output is not null)
                {
                    await Task.Delay(1500);
                    Shot.Capture(window, output);
                    vm.StopWaiting();
                    StopRunning();
                    app.Shutdown(0);
                }
                else window.Closed += (_, _) => { vm.StopWaiting(); app.Shutdown(0); };
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "sweeply-preview-error.txt"), e.ToString());
                code = 1;
                app.Shutdown(1);
            }
        };
        app.Run();
        fake?.Dispose();
        return code;
    }

    private static async Task Drive(UninstallViewModel vm, string screen)
    {
        await vm.RefreshAsync();
        var lumen = vm.Apps.First(a => a.ProductCode == FakeApp.ProductCode);
        var studio = vm.Apps.First(a => a.Name == FakeApp.StudioName);
        if (screen == "sort")
        {
            vm.SetSort(AppSortKey.Size, true);
            for (int i = 0; i < 200 && vm.Measuring; i++) await Task.Delay(100);
            vm.Select(vm.VisibleApps.First(a => vm.SizeOf(a) is not null && a.Source != AppSource.msix));
            await Task.Delay(300);
            AppsUninstallPage.OpenSortMenuForPreview?.Invoke();
            return;
        }
        if (screen.StartsWith("admin", StringComparison.Ordinal))
        {
            vm.SetSort(AppSortKey.Size, true);
            if (screen == "admin") StartRunning(Path.GetDirectoryName(studio.InstallLocation + "\\x")!);
            vm.Select(studio);
            vm.Recheck();
            if (screen == "admin") return;
            vm.AskUninstall();
            var adminRun = vm.StartUninstallAsync();
            if (screen == "admin-running") { await Task.Delay(3000); return; }
            await adminRun;
            if (vm.Stage != UninstallStage.Leftovers) throw new InvalidOperationException($"남은 흔적 단계로 가지 못함: {vm.Stage} {vm.RunResult}");
            foreach (var i in vm.Scan!.Items.Where(i => i.RequiresAdmin && !i.IsRegistry && i.Confidence == LeftoverConfidence.exact)) vm.Toggle(i.Id, true);
            return;
        }
        if (screen == "broken")
        {
            vm.Select(lumen);
            vm.AskCleanBroken();
            await vm.StartBrokenCleanupAsync();
            return;
        }
        if (screen == "store")
        {
            vm.SetFilter(AppFilter.Store);
            vm.Select(vm.VisibleApps.FirstOrDefault(a => a.IsRemovable && a.Name.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                      ?? vm.VisibleApps.First(a => a.IsRemovable));
            return;
        }
        vm.Select(lumen);
        if (screen == "list") return;
        vm.AskUninstall();
        if (screen == "confirm-uninstall") return;
        var run = vm.StartUninstallAsync();
        if (screen == "progress") { await Task.Delay(2500); return; }
        await run;
        if (vm.Stage != UninstallStage.Leftovers) throw new InvalidOperationException($"남은 흔적 단계로 가지 못함: {vm.Stage} {vm.RunResult}");
        if (screen == "leftovers") return;
        vm.AskClean();
        if (screen is "confirm" or "confirm-user") return;
        await vm.ConfirmCleanAsync();
    }

    private static System.Diagnostics.Process? _running;

    /// <summary>"실행 중" 경고를 보여 주려고 가짜 설치 폴더에서 아무것도 지우지 않는 프로세스를 잠깐 띄운다(끝날 때 닫는다).</summary>
    private static void StartRunning(string installDir)
    {
        string src = Path.GetDirectoryName(FakeApp.BuiltExe(@"tests\Sweeply.FakeUninstaller", "Sweeply.FakeUninstaller.exe"))!;
        string bin = Path.Combine(installDir, "bin");
        Directory.CreateDirectory(bin);
        foreach (var f in Directory.EnumerateFiles(src, "Sweeply.FakeUninstaller.*")) File.Copy(f, Path.Combine(bin, Path.GetFileName(f)), true);
        _running = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(bin, "Sweeply.FakeUninstaller.exe"),
            [@"--key", @"Software\SweeplyTests\none", "--main", Path.Combine(installDir, "sweeply-none"), "--wait", "60"]) { UseShellExecute = false, CreateNoWindow = true });
        Thread.Sleep(500);
    }

    private static void StopRunning()
    {
        try { _running?.Kill(); _running?.WaitForExit(5000); } catch (Exception) { }
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>가짜 앱 환경의 실제 엔진(관리자 도우미 = 같은 서비스를 이 프로세스에서) + 이 PC의 실제 앱 목록(보기만).</summary>
internal sealed class PreviewEngine : IUninstallEngine
{
    private readonly FakeApp _fake;
    private readonly UninstallEngine _inner;

    public PreviewEngine(FakeApp fake, string uninstaller)
    {
        _fake = fake;
        var policy = FakeApp.TestPolicy(uninstaller);
        _inner = UninstallEngine.CreateWithHelper(fake.Env, new Sweeply.Core.Elevation.InProcessAdminHelper(
            new Sweeply.Core.Elevation.ElevatedService(fake.Env, null, null, policy)), policy);
    }

    private static bool IsFake(AppEntry a) =>
        (a.ProductCode == FakeApp.ProductCode || a.ProductCode == FakeApp.SyncProductCode || a.KeyName == FakeApp.StudioCode)
        && (a.InstallLocation?.Contains("sweeply-tests-", StringComparison.OrdinalIgnoreCase) ?? false);

    public bool AdminAvailable => true;

    public async Task<AppInventoryResult> ListAppsAsync()
    {
        var real = await Task.Run(() => AppInventory.Scan(includeMsix: true));
        var fake = await _inner.ListAppsAsync();
        var all = real.Apps.Concat(fake.Apps).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return real with { Apps = all };
    }

    public UninstallPlan Plan(AppEntry app) => IsFake(app) ? _inner.Plan(app) : new Uninstaller(LeftoverEnvironment.Current).Plan(app);

    public Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started, CancellationToken stopWaiting) =>
        IsFake(plan.App) ? _inner.RunAsync(plan, started, stopWaiting)
            : Task.FromResult(new UninstallResult(UninstallStatus.Failed, "미리보기에서는 실제 앱을 제거하지 않아요"));

    public Task<UninstallResult> RunAdminAsync(UninstallPlan plan, Action<Sweeply.Core.Elevation.AdminUninstallStarted>? started, CancellationToken stopWaiting) =>
        IsFake(plan.App) ? _inner.RunAdminAsync(plan, started, stopWaiting)
            : Task.FromResult(new UninstallResult(UninstallStatus.Failed, "미리보기에서는 실제 앱을 제거하지 않아요"));

    public RemovalVerdict Check(AppEntry app) => IsFake(app) ? _inner.Check(app) : RemovalVerdict.stillInstalled;
    public Task<LeftoverScanResult> ScanAsync(AppEntry app) => _inner.ScanAsync(app);
    public Task<LeftoverScanResult> ScanAllAsync(AppEntry app, bool broken) => _inner.ScanAllAsync(app, broken);
    public Task<LeftoverCleanReport> CleanUserAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => _inner.CleanUserAsync(scan, ids);
    public Task<Sweeply.Core.Elevation.AdminCleanResult> CleanAdminAsync(LeftoverScanResult scan, IReadOnlySet<string> ids) => _inner.CleanAdminAsync(scan, ids);
    public long? MeasureInstallFolder(AppEntry app, Func<bool> isCancelled) => _inner.MeasureInstallFolder(app, isCancelled);
    public void OpenRecycleBin() { }
    public void OpenFolder(string path) { }
}

/// <summary>앱 본체 대신 쓰는 껍데기(초안 v2의 왼쪽 탐색 · 디스크 카드). 탐색 항목은 모양만.</summary>
internal static class Shell
{
    public static Window Create(UIElement page, double height, double width = 1180)
    {
        var w = new Window
        {
            Title = "Sweeply", Width = width, Height = height, Left = 60, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic"),
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var nav = new DockPanel { Margin = new Thickness(8, 6, 8, 12) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6, 0, 18) };
        var logo = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Child = Glyph("", 15, "TextOnAccentFillColorPrimaryBrush") };
        logo.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        brand.Children.Add(logo);
        brand.Children.Add(Text("Sweeply", 15, FontWeights.SemiBold).Also(t => t.Margin = new Thickness(10, 0, 8, 0)));
        brand.Children.Add(new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = Text("미리보기", 11, FontWeights.SemiBold) }.Also(b => b.SetResourceReference(Border.BackgroundProperty, "SystemFillColorNeutralBackgroundBrush")));
        DockPanel.SetDock(brand, Dock.Top);
        nav.Children.Add(brand);

        var bottom = new StackPanel();
        var drive = new DriveInfo("C");
        double free = drive.AvailableFreeSpace / 1e9, total = drive.TotalSize / 1e9;
        var disk = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 8),
            Child = new StackPanel { Children = {
                Text("로컬 디스크 (C:)", 12, FontWeights.Normal, "TextFillColorSecondaryBrush"),
                Text($"{free:0} GB 여유", 20, FontWeights.SemiBold).Also(t => t.Margin = new Thickness(0, 2, 0, 8)),
                new ProgressBar { Value = 100 - free / total * 100, Height = 4 },
                Text($"전체 {total:0} GB · {100 - free / total * 100:0}% 사용", 12, FontWeights.Normal, "TextFillColorSecondaryBrush").Also(t => t.Margin = new Thickness(0, 8, 0, 0)),
            } } };
        disk.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        disk.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        bottom.Children.Add(disk);
        bottom.Children.Add(NavItem("", "설정", false));
        DockPanel.SetDock(bottom, Dock.Bottom);
        nav.Children.Add(bottom);
        var items = new StackPanel();
        items.Children.Add(NavItem("", "스마트 스캔", false));
        items.Children.Add(NavItem("", "큰 파일 찾기", false));
        items.Children.Add(NavItem("", "앱 제거", true));
        items.Children.Add(NavItem("", "AI 연결", false));
        nav.Children.Add(items);
        grid.Children.Add(nav);

        var body = new Border { CornerRadius = new CornerRadius(8, 0, 0, 0), BorderThickness = new Thickness(1, 1, 0, 0), Child = page };
        body.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        body.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        w.Content = grid;
        return w;
    }

    private static UIElement NavItem(string glyph, string title, bool on)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Glyph(glyph, 16, "TextFillColorPrimaryBrush").Also(g => g.Width = 20));
        row.Children.Add(Text(title, 14, FontWeights.Normal).Also(t => t.Margin = new Thickness(14, 0, 0, 0)));
        var pill = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Visibility = on ? Visibility.Visible : Visibility.Collapsed };
        pill.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        var bg = new Border { CornerRadius = new CornerRadius(4), Height = 36, Margin = new Thickness(0, 0, 0, 4), Child = new Grid { Children = { pill, row } } };
        if (on) bg.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        return bg;
    }

    private static TextBlock Glyph(string code, double size, string brush)
    {
        var t = new TextBlock { Text = code, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static TextBlock Text(string s, double size, FontWeight weight, string brush = "TextFillColorPrimaryBrush")
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static T Also<T>(this T x, Action<T> a) { a(x); return x; }
}

/// <summary>이 창만 PrintWindow로 그려 PNG로 저장한다(화면 복사 안 함).</summary>
internal static class Shot
{
    public static void Capture(Window window, string path)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        GetWindowRect(hwnd, out RECT r);
        DwmGetWindowAttribute(hwnd, 9, out RECT f, Marshal.SizeOf<RECT>());
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr bmp = CreateCompatibleBitmap(screen, w, h);
        IntPtr old = SelectObject(mem, bmp);
        PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);
        // 열린 팝업(정렬 메뉴 등)은 따로 된 창이라 그 자리에 겹쳐 그린다
        foreach (var src in PresentationSource.CurrentSources.OfType<HwndSource>())
        {
            if (src.Handle == hwnd || !IsWindowVisible(src.Handle)) continue;
            GetWindowRect(src.Handle, out RECT pr);
            int pw = pr.Right - pr.Left, ph = pr.Bottom - pr.Top;
            if (pw <= 0 || ph <= 0) continue;
            IntPtr pdc = CreateCompatibleDC(screen);
            IntPtr pbmp = CreateCompatibleBitmap(screen, pw, ph);
            IntPtr pold = SelectObject(pdc, pbmp);
            PrintWindow(src.Handle, pdc, 2);
            BitBlt(mem, pr.Left - r.Left, pr.Top - r.Top, pw, ph, pdc, 0, 0, 0x00CC0020 /* SRCCOPY */);
            SelectObject(pdc, pold);
            DeleteObject(pbmp);
            DeleteDC(pdc);
        }
        SelectObject(mem, old);
        var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var crop = new Int32Rect(f.Left - r.Left, f.Top - r.Top, f.Right - f.Left, f.Bottom - f.Top);
        BitmapSource final = crop.Width > 0 && crop.Height > 0 && crop.X >= 0 && crop.Y >= 0 && crop.X + crop.Width <= w && crop.Y + crop.Height <= h
            ? new CroppedBitmap(source, crop) : source;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var stream = File.Create(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(final));
            encoder.Save(stream);
        }
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(IntPtr.Zero, screen);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
}
