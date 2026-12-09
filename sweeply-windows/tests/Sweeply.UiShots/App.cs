using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sweeply.Connect;
using Sweeply.Connect.Wpf;
using Sweeply.Mcp;

namespace Sweeply.UiShots;

/// <summary>
/// 화면 찍기. <c>--screen ai|confirm --theme light|dark --out 파일.png</c>.
/// ai: 가짜 사용자 폴더(%TEMP%\sweeply-tests-shot-*)로 AI 연결 페이지를 띄워 찍는다.
/// confirm: 실제 확인 창(TaskDialogConfirmer)을 띄워 찍고 '취소'를 눌러 닫는다. 정리기와는 연결돼 있지 않다.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string screen = Arg(args, "--screen") ?? "ai";
        string theme = Arg(args, "--theme") ?? "light";
        string output = Arg(args, "--out") ?? $"{screen}-{theme}.png";
        return screen switch
        {
            "confirm" => ShotConfirm(output),
            "external" => ShotExternal(output, int.Parse(Arg(args, "--wait") ?? "300")),
            _ => ShotAi(theme, output),
        };
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // ---- AI 연결 페이지 ----

    private static int ShotAi(string theme, string output)
    {
        string root = Path.Combine(Path.GetTempPath(), "sweeply-tests-shot-" + Guid.NewGuid().ToString("N")[..8]);
        var paths = new ConnectPaths(Path.Combine(root, "Users", "chong"), Path.Combine(root, "Users", "chong", "AppData", "Roaming"),
            Path.Combine(root, "Users", "chong", "AppData", "Local"), []);
        Directory.CreateDirectory(Path.Combine(paths.RoamingAppData, "Claude"));
        File.WriteAllText(Path.Combine(paths.RoamingAppData, "Claude", "claude_desktop_config.json"),
            "{\n  \"mcpServers\": {\n    \"other\": { \"command\": \"node\", \"args\": [\"x.js\"] }\n  }\n}\n");
        File.WriteAllText(Path.Combine(paths.Profile, ".claude.json"), "{\n  \"mcpServers\": {}\n}\n");
        var connector = new McpConnector(paths, McpConnector.DefaultServerExe(paths));

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; // PrintWindow가 WPF 내용을 그리려면
        app.ThemeMode = theme == "dark" ? ThemeMode.Dark : ThemeMode.Light;
        var view = new AiConnectView(connector) { CopyToClipboard = _ => { } };
        view.Press(AiClient.ClaudeDesktop, connect: true); // 화면 초안처럼: Claude Desktop 연결 직후
        var window = new Window
        {
            Title = "Sweeply", Width = 940, Height = 1000, Content = view, WindowStartupLocation = WindowStartupLocation.Manual, Left = 80, Top = 40,
        };
        window.SetResourceReference(Window.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        window.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { Capture(new WindowInteropHelper(window).Handle, output); }
            finally
            {
                window.Close();
                app.Shutdown();
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
        };
        timer.Start();
        app.Run();
        Console.WriteLine($"찍음: {output}");
        return 0;
    }

    // ---- 확인 창 ----

    private static int ShotConfirm(string output)
    {
        var request = new ConfirmationRequest
        {
            ClientName = "Claude Desktop",
            ActionTitle = "정크 정리",
            ConfirmLabel = "지우기",
            Permanent = true,
            Lines = [("사용자 임시 파일", "4.5 GB"), ("브라우저 캐시 · Chrome · Profile 1", "401 MB"), ("셰이더 캐시 · NVIDIA DXCache", "542 MB"),
                     ("썸네일 캐시", "417 MB"), ("개발 도구 캐시 · npm", "3.6 GB")],
            ItemCount = 5,
            TotalBytes = 9_400_000_000,
            Warnings = ["npm: 주의 항목이에요. 다음 설치 때 다시 내려받아요."],
            Timeout = TimeSpan.FromSeconds(40),
        };
        ConfirmationResult result = default;
        var t = new Thread(() => result = new TaskDialogConfirmer().Confirm(request));
        t.Start();
        nint hwnd = 0;
        for (int i = 0; i < 100 && hwnd == 0; i++)
        {
            Thread.Sleep(100);
            hwnd = FindWindow(null, ConfirmationRequest.WindowTitle);
        }
        if (hwnd == 0)
        {
            t.Join();
            Console.WriteLine($"확인 창을 찾지 못함: {result}");
            return 1;
        }
        Thread.Sleep(9000); // 남은 시간 표시가 줄어드는 것까지 보이게(40 → 31초)
        Capture(hwnd, output);
        PostMessage(hwnd, TaskDialogConfirmer.TDM_CLICK_BUTTON, TaskDialogConfirmer.IDCANCEL, 0); // '취소'
        t.Join();
        Console.WriteLine($"찍음: {output} · 결과: {result.Outcome}");
        return result.Outcome == ConfirmationOutcome.Cancelled ? 0 : 2;
    }

    // ---- 다른 프로세스(sweeply-mcp.exe)가 띄운 확인 창: 기다렸다 찍고 '취소'를 누른다 ----

    private static int ShotExternal(string output, int waitSeconds)
    {
        nint hwnd = 0;
        var until = DateTime.Now.AddSeconds(waitSeconds);
        while (hwnd == 0 && DateTime.Now < until)
        {
            Thread.Sleep(200);
            hwnd = FindWindow(null, ConfirmationRequest.WindowTitle);
        }
        if (hwnd == 0) { Console.WriteLine("확인 창이 뜨지 않음"); return 1; }
        GetWindowThreadProcessId(hwnd, out uint pid);
        string owner = "";
        try { owner = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch (ArgumentException) { }
        long exStyle = GetWindowLongPtr(hwnd, -20 /* GWL_EXSTYLE */);
        Thread.Sleep(3000);
        Capture(hwnd, output);
        PostMessage(hwnd, TaskDialogConfirmer.TDM_CLICK_BUTTON, TaskDialogConfirmer.IDCANCEL, 0); // '취소'
        Console.WriteLine($"찍음: {output} · 창 주인: {owner}.exe(pid {pid}) · 맨 위: {(exStyle & 0x8 /* WS_EX_TOPMOST */) != 0} · '취소'를 누름");
        return 0;
    }

    // ---- PrintWindow(이 창만 그린다, 화면 복사 안 함) ----

    private static void Capture(nint hwnd, string path)
    {
        GetWindowRect(hwnd, out RECT r);
        DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT f, Marshal.SizeOf<RECT>());
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        nint screen = GetDC(0), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
        nint old = SelectObject(mem, bmp);
        PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);
        SelectObject(mem, old);
        var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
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
        ReleaseDC(0, screen);
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? cls, string title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern long GetWindowLongPtr(nint h, int index);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint h, uint msg, nint w, nint l);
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
