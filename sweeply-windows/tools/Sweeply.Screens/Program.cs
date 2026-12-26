using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Sweeply.App.Services;
using Sweeply.App.Shell;
using Sweeply.App.ViewModels;
using Sweeply.Core;

namespace Sweeply.Screens;

/// <summary>
/// 사용법: Sweeply.Screens.exe --mode real|demo --theme light|dark --out &lt;폴더&gt;
/// real: 이 PC를 읽기만 하고 스캔. 정리 · 휴지통 이동은 <see cref="NoCleanEngine"/>가 막는다. 확인 창은 띄워 찍은 뒤 '취소'로 닫는다.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string mode = Arg(args, "--mode") ?? "demo";
        string theme = Arg(args, "--theme") ?? "light";
        string outDir = Arg(args, "--out") ?? "shots";
        Directory.CreateDirectory(outDir);
        // PrintWindow가 WPF 내용을 그리려면 소프트웨어 렌더링이어야 한다
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Sweeply.App.App.Configure(app, theme);
        int code = 0;
        app.Startup += async (_, _) =>
        {
            try
            {
                if (mode == "storage") await StorageShots(outDir);
                else if (mode == "v3") await V3(outDir);
                else if (mode == "v2") await V2(outDir, Arg(args, "--sizes") ?? "1280x860", Arg(args, "--scale"));
                else if (mode == "real") await Real(theme, outDir);
                else await Demo(theme, outDir);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                File.WriteAllText(Path.Combine(outDir, $"error-{mode}-{theme}.txt"), e.ToString());
                code = 1;
            }
            app.Shutdown(code);
        };
        app.Run();
        return code;
    }

    /// <summary>
    /// 디자인 개편 캡처: 이 PC를 읽기만 하고 스캔한 뒤 라이트(초안 A)로 모든 화면을 찍고, 창을 연 채로 다크(초안 B)로 바꿔 다시 찍는다.
    /// 정리 · 휴지통 이동은 <see cref="NoCleanEngine"/>가 거부하고, 확인 창은 찍은 뒤 취소한다.
    /// --sizes 1280x860,900x600 처럼 여러 창 크기(논리 픽셀)를 줄 수 있다.
    /// </summary>
    private static async Task V2(string dir, string sizes, string? scale)
    {
        var engine = new NoCleanEngine(new CoreEngine(UserLocations.Current));
        var w = Open(engine, "home", 860);
        w.Width = 1280;
        var scan = w.Services.SmartScan;
        await Until(() => scan.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        w.Navigate("large");
        await Until(() => w.Services.LargeFiles.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        w.Navigate("apps");
        await Until(() => !w.Services.AppRemoval.Loading && w.Services.AppRemoval.Apps.Count > 0, TimeSpan.FromMinutes(2));
        var pages = new[] { "home", "scan", "large", "apps", "ai", "settings", "startup" };
        foreach (var themeName in new[] { "light", "dark" })
        {
            Sweeply.App.Shell.Theme.SetChoice(themeName == "dark" ? ThemeChoice.Dark : ThemeChoice.Light);
            await Task.Delay(500);
            if (w.IsDarkLayout != (themeName == "dark")) throw new InvalidOperationException("테마를 바꿨는데 레이아웃이 그대로다");
            foreach (var size in sizes.Split(','))
            {
                var wh = size.Split('x');
                w.Width = double.Parse(wh[0]);
                w.Height = double.Parse(wh[1]);
                string suffix = size == "1280x860" ? "" : $"-{size}";
                foreach (var key in pages)
                {
                    w.Navigate(key);
                    if (scale is null || size == "1280x860") await Shot(w, dir, $"{key}{suffix}", themeName);
                    // --scale 1.25 · 1.5: 그 배율의 화면에서 보일 픽셀로 창 내용을 그린다(논리 크기는 같고 픽셀만 늘어난다)
                    if (scale is not null && size != "1280x860")
                    {
                        await Task.Delay(600);
                        w.UpdateLayout();
                        foreach (var f in scale.Split('+')) RenderScaled(w, Path.Combine(dir, $"{key}-{size}@{f}x-{themeName}.png"), double.Parse(f, System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
                if (size == "1280x860" && scan.CanClean)
                {
                    w.Navigate("scan");
                    var request = scan.RequestCleanAsync();
                    await Until(() => w.IsDialogOpen, TimeSpan.FromSeconds(10));
                    await Shot(w, dir, "confirm", themeName);
                    w.CancelDialog();
                    if (await request) throw new InvalidOperationException("확인 창이 취소되지 않았다");
                }
            }
        }
        if (engine.Refused > 0) throw new InvalidOperationException("정리 요청이 엔진까지 갔다");
        w.Close();
    }

    /// <summary>
    /// PC 관리 화면 캡처: 이 PC를 읽기만 하고(시작 프로그램 · 예약 작업 · 디스크 · 이벤트 로그 · DNS · 시스템 정보 · 큰 파일),
    /// 라이트 · 다크로 홈 + 6화면 + 큰 파일(동영상 필터)을 찍는다. 켬/끔 · 되돌리기는 <see cref="NoChangePcCare"/>가 거부하고, 스위치는 누르지 않는다.
    /// </summary>
    private static async Task V3(string dir)
    {
        var engine = new NoCleanEngine(new CoreEngine(UserLocations.Current));
        var pcCare = new NoChangePcCare(new CorePcCare());
        var w = Open(engine, "home", 860, pcCare);
        w.Width = 1280;
        var s = w.Services;
        await Until(() => s.SmartScan.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        await s.WarmUpPcCareOnce().WaitAsync(TimeSpan.FromMinutes(5));
        w.Navigate("large");
        await Until(() => s.LargeFiles.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        s.LargeFiles.ThresholdIndex = 0;
        s.LargeFiles.VideoOnly = true;
        File.WriteAllText(Path.Combine(dir, "summary.txt"), string.Join(Environment.NewLine,
            $"시작 프로그램 {s.Startup.Total}개 · 켜짐 {s.Startup.OnCount} · 관리자 필요 {s.Startup.LockedCount}",
            $"예약 작업 앱 {s.Tasks.AppCount}개 · 바꿀 수 있음 {s.Tasks.ToggleableCount} · 시스템 {s.Tasks.SystemCount}",
            $"디스크 {s.Health.Disks.Count}개 · 가장 나쁜 상태 {s.Health.Worst?.Disk.Health} · 전원 켜진 시간 {(s.Health.MaxPowerOnHours?.ToString() ?? "알 수 없음")}",
            $"블루스크린 {s.Crashes.CrashCount}번 · 갑자기 꺼짐 {s.Crashes.UnexpectedCount}번",
            $"DNS {s.Dns.VerdictText}",
            $"시스템 {s.SysInfo.Short}",
            $"큰 파일(100 MB 이상) 동영상 {s.LargeFiles.VideoCount}개"));
        var pages = new[] { "home", "startup", "tasks", "health", "bsod", "dns", "sysinfo", "large" };
        foreach (var themeName in new[] { "light", "dark" })
        {
            Sweeply.App.Shell.Theme.SetChoice(themeName == "dark" ? ThemeChoice.Dark : ThemeChoice.Light);
            await Task.Delay(500);
            if (w.IsDarkLayout != (themeName == "dark")) throw new InvalidOperationException("테마를 바꿨는데 레이아웃이 그대로다");
            foreach (var key in pages)
            {
                w.Navigate(key);
                await Shot(w, dir, key == "large" ? "large-video" : key, themeName);
            }
            // 바꿀 수 없는 항목(스위치 막힘 + 이유)만 모아 한 번 더
            s.Startup.Filter = StartupFilter.Locked;
            w.Navigate("startup");
            await Shot(w, dir, "startup-locked", themeName);
            s.Startup.Filter = StartupFilter.All;
        }
        if (engine.Refused > 0 || pcCare.Refused > 0) throw new InvalidOperationException("바꾸기 요청이 엔진까지 갔다");
        w.Close();

        // 이 PC에 큰 동영상이 없을 수 있어 동영상 필터는 가짜 엔진(파일 시스템을 건드리지 않음)으로도 한 번 찍는다
        var demo = Open(new DemoEngine(), "large", 860, pcCare);
        demo.Width = 1280;
        await Until(() => demo.Services.LargeFiles.State == PageState.Results, TimeSpan.FromSeconds(10));
        demo.Services.LargeFiles.ThresholdIndex = 0;
        demo.Services.LargeFiles.VideoOnly = true;
        foreach (var themeName in new[] { "light", "dark" })
        {
            Sweeply.App.Shell.Theme.SetChoice(themeName == "dark" ? ThemeChoice.Dark : ThemeChoice.Light);
            await Task.Delay(500);
            demo.Navigate("large");
            await Shot(demo, dir, "large-video-demo", themeName);
        }
        demo.Close();
    }

    /// <summary>
    /// 저장 공간 분석 캡처: 이 PC의 C:를 읽기만 하고 분석(스마트 스캔 결과로 '정리 가능'까지)한 뒤 라이트 · 다크로 개요 · 분석 중 · 폴더로 들어가기를 찍는다.
    /// 정리는 <see cref="NoCleanEngine"/>가 거부한다. 분석 결과 요약(소요 시간 포함)은 storage-summary.txt에.
    /// </summary>
    private static async Task StorageShots(string dir)
    {
        var engine = new NoCleanEngine(new CoreEngine(UserLocations.Current));
        var w = Open(engine, "home", 860);
        w.Width = 1280;
        var s = w.Services;
        await Until(() => s.SmartScan.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        var vm = s.Storage;
        Sweeply.App.Shell.Theme.SetChoice(ThemeChoice.Light);
        await Task.Delay(300);
        w.Navigate("storage");
        await Until(() => vm.State == PageState.Scanning || vm.State == PageState.Results, TimeSpan.FromMinutes(1));
        if (vm.State == PageState.Results) _ = vm.AnalyzeAsync(); // 캐시가 있으면 새로 잰다(소요 시간을 남기려고)
        await Until(() => vm.State == PageState.Scanning, TimeSpan.FromSeconds(30));
        await Task.Delay(5000);
        await Shot(w, dir, "storage-scanning", "light");
        await Until(() => vm.State != PageState.Scanning, TimeSpan.FromMinutes(30));
        await Until(() => vm.Report?.HasCleanable == true, TimeSpan.FromMinutes(2));
        var r = vm.Report ?? throw new InvalidOperationException(vm.Error ?? "결과 없음");
        File.WriteAllText(Path.Combine(dir, "storage-summary.txt"), StorageSummary(r));

        string profile = UserLocations.Current.Profile;
        foreach (var themeName in new[] { "light", "dark" })
        {
            Sweeply.App.Shell.Theme.SetChoice(themeName == "dark" ? ThemeChoice.Dark : ThemeChoice.Light);
            await Task.Delay(500);
            vm.BackToCategories();
            vm.Expanded = r.Categories[0].Id;
            w.Navigate("home");
            w.Navigate("storage");
            await Shot(w, dir, "storage", themeName);
            vm.Expanded = Sweeply.Core.Storage.StorageCategory.unknown;
            await Shot(w, dir, "storage-unknown", themeName);
            // 폴더로 들어가기: 사용자 폴더, 가장 큰 하위 폴더를 고름(.android가 있으면 그것)
            vm.Drill(profile);
            var pick = vm.Rows.FirstOrDefault(x => x.Name == ".android") ?? vm.Rows.FirstOrDefault(x => !x.IsRest);
            if (pick is not null) vm.Select(pick);
            await Shot(w, dir, "storage-drill", themeName);
            vm.Drill();
            await Shot(w, dir, "storage-drill-root", themeName);
        }
        vm.BackToCategories();
        if (engine.Refused > 0) throw new InvalidOperationException("정리 요청이 엔진까지 갔다");
        w.Close();
    }

    private static string StorageSummary(Sweeply.Core.Storage.StorageReport r)
    {
        var o = new StringWriter();
        string S(long b) => Sizes.Format(b);
        o.WriteLine($"저장 공간 분석 {r.Root} · {r.ScannedAt:yyyy-MM-dd HH:mm} · 소요 {r.Elapsed.TotalSeconds:0.0}초 · 스레드 {r.Threads} · {(r.Hdd == true ? "HDD" : r.Hdd == false ? "SSD" : "디스크 종류 모름")}{(r.IsPartial ? " · 부분 결과" : "")}");
        o.WriteLine($"사용 {S(r.UsedBytes)} / 전체 {S(r.TotalBytes)} · 남은 공간 {S(r.FreeBytes)} · 잰 폴더 합계 {S(r.MeasuredBytes)} · 파일 {r.FileCount:N0} · 폴더 {r.DirectoryCount:N0}");
        o.WriteLine($"분류 합계 {S(r.Categories.Sum(c => c.Bytes))} (= 사용량)");
        foreach (var c in r.Categories)
        {
            o.WriteLine($"{c.Title}: {S(c.Bytes)} — {c.Summary}");
            foreach (var g in c.Groups) o.WriteLine($"    {S(g.Bytes),10}  {g.Name}{(g.IsEstimate ? " (추정)" : "")}{(g.Note is null ? "" : " — " + g.Note)}");
        }
        o.WriteLine("여유가 적은 이유:");
        foreach (var c in r.Causes) o.WriteLine($"  · {c.Title} — {c.Detail}");
        o.WriteLine("드라이브 바로 아래 폴더:");
        foreach (var f in r.RootFolders) o.WriteLine($"  {S(f.Bytes),10}  {f.Name}{(f.Denied ? " (읽지 못함)" : f.DeniedInside > 0 ? $" (안에서 읽지 못한 폴더 {f.DeniedInside})" : "")}");
        o.WriteLine($"읽지 못한 폴더 {r.UnreadableCount:N0}개 · 따라가지 않은 링크 {r.LinkCount:N0}개 · 하드 링크 한 번만 센 크기 {S(r.HardLinkDuplicateBytes)}");
        foreach (var n in r.Notes) o.WriteLine("참고: " + n);
        return o.ToString();
    }

    private static MainWindow Open(ISweeplyEngine engine, string page, double height = 1000, IPcCareEngine? pcCare = null)
    {
        var w = new MainWindow(confirm => new AppServices
        {
            PcCare = pcCare ?? new NoChangePcCare(new CorePcCare()),
            Engine = engine,
            Confirm = confirm,
            Links = new NoLinks(),
            SettingsStore = new MemorySettings(),
            Updates = new NoUpdates(),
        }, page)
        { Height = height, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 0 };
        w.Show();
        return w;
    }

    private static async Task Real(string theme, string dir)
    {
        var engine = new NoCleanEngine(new CoreEngine(UserLocations.Current));
        var w = Open(engine, "scan", 1300);
        var scan = w.Services.SmartScan;
        await Until(() => scan.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        File.WriteAllText(Path.Combine(dir, "real-scan-summary.txt"), Summary(scan));
        await Shot(w, dir, "1-smart-scan", theme);

        // 확인 창: 띄우고 찍은 뒤 취소. (엔진도 정리를 거부한다)
        var request = scan.RequestCleanAsync();
        await Until(() => w.IsDialogOpen, TimeSpan.FromSeconds(10));
        await Shot(w, dir, "2-clean-confirm", theme);
        w.CancelDialog();
        if (await request) throw new InvalidOperationException("확인 창이 취소되지 않았다");

        w.Height = 1000;
        w.Navigate("large");
        var large = w.Services.LargeFiles;
        await Until(() => large.State is not (PageState.Idle or PageState.Scanning), TimeSpan.FromMinutes(10));
        large.ThresholdIndex = 0;
        foreach (var f in large.Files.Take(2)) f.IsSelected = true;
        await Shot(w, dir, "3-large-files", theme);
        if (large.CanMove)
        {
            var move = large.RequestTrashAsync();
            await Until(() => w.IsDialogOpen, TimeSpan.FromSeconds(10));
            await Shot(w, dir, "3b-trash-confirm", theme);
            w.CancelDialog();
            if (await move) throw new InvalidOperationException("확인 창이 취소되지 않았다");
        }
        large.ClearSelection();

        foreach (var (key, name) in new[] { ("apps", "4-apps-placeholder"), ("ai", "5-ai-placeholder") })
        {
            w.Navigate(key);
            await Shot(w, dir, name, theme);
        }
        w.Services.Settings.UpdateCheckEnabled = true;
        w.Navigate("settings");
        await Shot(w, dir, "6-settings", theme);
        if (engine.Refused > 0) throw new InvalidOperationException("정리 요청이 엔진까지 갔다");
        w.Close();
    }

    private static async Task Demo(string theme, string dir)
    {
        // 스캔 중
        var gate = new DemoEngine { HoldScan = true };
        var w = Open(gate, "scan");
        await Until(() => w.Services.SmartScan.State == PageState.Scanning, TimeSpan.FromSeconds(5));
        await Shot(w, dir, "1a-scanning", theme);
        gate.Release();
        await Until(() => w.Services.SmartScan.State != PageState.Scanning, TimeSpan.FromSeconds(5));
        if (w.Services.SmartScan.State != PageState.Results)
            throw new InvalidOperationException($"스캔 결과가 아님: {w.Services.SmartScan.State} {w.Services.SmartScan.Error}");
        // 휴지통 비우기 · 주의 항목을 켠 확인 창(찍고 취소)
        foreach (var c in w.Services.SmartScan.Categories.Where(c => c.Category is JunkCategory.recycleBin or JunkCategory.developerCaches)) c.IsOn = true;
        var withBin = w.Services.SmartScan.RequestCleanAsync();
        await Until(() => w.IsDialogOpen, TimeSpan.FromSeconds(5));
        await Shot(w, dir, "2b-clean-confirm-recyclebin", theme);
        w.CancelDialog();
        if (await withBin) throw new InvalidOperationException("확인 창이 취소되지 않았다");
        // 정리 중(가짜 엔진: 파일을 건드리지 않는다)
        gate.HoldClean = true;
        var clean = w.Services.SmartScan.RequestCleanAsync();
        await Until(() => w.IsDialogOpen, TimeSpan.FromSeconds(5));
        await ClickConfirm(w);
        await Until(() => w.Services.SmartScan.State == PageState.Working, TimeSpan.FromSeconds(5));
        await Shot(w, dir, "1c-cleaning", theme);
        gate.Release();
        await clean;
        await Shot(w, dir, "1d-clean-done", theme);
        // 큰 파일 완료
        w.Navigate("large");
        await Until(() => w.Services.LargeFiles.State == PageState.Results, TimeSpan.FromSeconds(5));
        foreach (var f in w.Services.LargeFiles.Files.Take(3)) f.IsSelected = true;
        var move = w.Services.LargeFiles.RequestTrashAsync();
        await Until(() => w.IsDialogOpen, TimeSpan.FromSeconds(5));
        await ClickConfirm(w);
        await move;
        await Shot(w, dir, "3c-large-files-done", theme);
        w.Close();

        // 빈 상태
        var w2 = Open(new DemoEngine { Empty = true }, "scan");
        await Until(() => w2.Services.SmartScan.State == PageState.Empty, TimeSpan.FromSeconds(5));
        await Shot(w2, dir, "1e-empty", theme);
        w2.Close();
    }

    /// <summary>열린 확인 창에서 승인 단추를 누른 것과 같다(데모 엔진에서만 쓴다)</summary>
    private static async Task ClickConfirm(MainWindow w)
    {
        await Task.Delay(300);
        w.UpdateLayout();
        var b = Find(w) ?? throw new InvalidOperationException("승인 단추가 없음");
        b?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        static System.Windows.Controls.Button? Find(DependencyObject d)
        {
            if (d is System.Windows.Controls.Button { IsEnabled: true } b && System.Windows.Automation.AutomationProperties.GetName(b) is "정리하기" or "휴지통으로 이동") return b;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                if (Find(System.Windows.Media.VisualTreeHelper.GetChild(d, i)) is { } f) return f;
            return null;
        }
    }

    private static string Summary(SmartScanViewModel vm)
    {
        var lines = new List<string> { $"상태 {vm.State} · 스캔 {vm.ScanDuration.TotalSeconds:0.0}초 · 기본 선택 {Sizes.Format(vm.SelectedBytes)} · 지울 수 있는 것 {Sizes.Format(vm.RemovableBytes)} · 못 읽은 곳 {vm.Unreadable.Count}" };
        foreach (var c in vm.Categories)
            lines.Add($"{c.Title}: {c.TotalText} · 항목 {c.Items.Count} · 고름 {c.SelectedCount}{(c.IsInfoOnly ? " · 안내만" : "")}");
        return string.Join(Environment.NewLine, lines);
    }

    private static async Task Until(Func<bool> condition, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("기다리는 상태가 오지 않음");
            await Task.Delay(100);
        }
    }

    private static async Task Shot(Window window, string dir, string name, string theme)
    {
        await Task.Delay(900);
        window.UpdateLayout();
        await Task.Delay(300);
        Capture(window, Path.Combine(dir, $"{name}-{theme}.png"));
    }

    private static void RenderScaled(Window window, string path, double factor)
    {
        var content = (FrameworkElement)window.Content;
        int pw = (int)Math.Ceiling(content.ActualWidth * factor), ph = (int)Math.Ceiling(content.ActualHeight * factor);
        var bmp = new RenderTargetBitmap(pw, ph, 96 * factor, 96 * factor, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(content);
        using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        encoder.Save(stream);
    }

    private static void Capture(Window window, string path)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        GetWindowRect(hwnd, out RECT r);
        DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT f, Marshal.SizeOf<RECT>());
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        nint screen = GetDC(0);
        nint mem = CreateCompatibleDC(screen);
        nint bmp = CreateCompatibleBitmap(screen, w, h);
        nint old = SelectObject(mem, bmp);
        // 화면을 복사하지 않는다(다른 창이 찍힐 수 있음). PrintWindow로 이 창만 그린다.
        PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);
        SelectObject(mem, old);
        var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var crop = new Int32Rect(f.Left - r.Left, f.Top - r.Top, f.Right - f.Left, f.Bottom - f.Top);
        BitmapSource final = crop.Width > 0 && crop.Height > 0 && crop.X >= 0 && crop.Y >= 0 && crop.X + crop.Width <= w && crop.Y + crop.Height <= h
            ? new CroppedBitmap(source, crop) : source;
        using (var stream = File.Create(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(final));
            encoder.Save(stream);
        }
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(0, screen);
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint h, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h, int attr, out RECT r, int size);
}

/// <summary>실제 스캔은 하되 정리 · 휴지통 이동은 거부하는 엔진(이 PC에서 캡처할 때)</summary>
internal sealed class NoCleanEngine(ISweeplyEngine inner) : ISweeplyEngine
{
    public int Refused { get; private set; }
    public string ProfilePath => inner.ProfilePath;
    public JunkScanResult ScanJunk(Func<bool> isCancelled) => inner.ScanJunk(isCancelled);
    public LargeFileScanResult ScanLargeFiles(long minimumSize, Func<bool> isCancelled) => inner.ScanLargeFiles(minimumSize, isCancelled);

    public CleanReport Clean(IReadOnlySet<string> itemIds, JunkScanResult result, Func<bool> isCancelled)
    {
        Refused++;
        throw new InvalidOperationException("캡처 도구는 정리하지 않는다");
    }

    public CleanReport MoveToRecycleBin(IReadOnlySet<string> fileIds, LargeFileScanResult result, Func<bool> isCancelled)
    {
        Refused++;
        throw new InvalidOperationException("캡처 도구는 휴지통으로 옮기지 않는다");
    }
}

/// <summary>읽기는 그대로, 켬/끔 · 되돌리기는 거부하는 PC 관리 엔진(이 PC에서 캡처할 때 실제 시작 프로그램 · 예약 작업을 바꾸지 않는다)</summary>
internal sealed class NoChangePcCare(IPcCareEngine inner) : IPcCareEngine
{
    public int Refused { get; private set; }
    public Sweeply.Core.PcCare.StartupScanResult ScanStartup() => inner.ScanStartup();
    public Sweeply.Core.PcCare.ScheduledTaskScanResult ScanTasks() => inner.ScanTasks();
    public IReadOnlyList<Sweeply.Core.PcCare.ChangeRecord> Undoable(Sweeply.Core.PcCare.ChangeKind kind) => inner.Undoable(kind);
    public Sweeply.Core.PcCare.DiskHealthReport ReadDiskHealth() => inner.ReadDiskHealth();
    public Sweeply.Core.PcCare.UsageHistory ReadUsage(int days) => inner.ReadUsage(days);
    public Sweeply.Core.PcCare.CrashHistory ReadCrashes() => inner.ReadCrashes();
    public Sweeply.Core.PcCare.DnsReport ReadDns() => inner.ReadDns();
    public Sweeply.Core.PcCare.SystemInfo ReadSystemInfo() => inner.ReadSystemInfo();

    public Sweeply.Core.PcCare.ChangeOutcome SetStartupEnabled(Sweeply.Core.PcCare.StartupScanResult scan, string itemId, bool enable) => Refuse();
    public Sweeply.Core.PcCare.ChangeOutcome SetTaskEnabled(Sweeply.Core.PcCare.ScheduledTaskScanResult scan, string taskId, bool enable) => Refuse();
    public Sweeply.Core.PcCare.ChangeOutcome Undo(Sweeply.Core.PcCare.ChangeKind kind, string changeId) => Refuse();

    private Sweeply.Core.PcCare.ChangeOutcome Refuse()
    {
        Refused++;
        return Sweeply.Core.PcCare.ChangeOutcome.Refused("캡처 도구는 바꾸지 않는다");
    }
}

internal sealed class NoLinks : ISystemLinks
{
    public void OpenStorageSettings() { }
    public void Open(Uri uri) { }
}

internal sealed class MemorySettings : ISettingsStore
{
    private AppSettings _s = new();
    public AppSettings Load() => _s;
    public void Save(AppSettings settings) => _s = settings;
}

internal sealed class NoUpdates : IUpdateSource
{
    public Task<ReleaseInfo?> LatestAsync(CancellationToken cancel) => Task.FromResult<ReleaseInfo?>(null);
}
