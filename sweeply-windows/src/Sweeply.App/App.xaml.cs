using System.Windows;
using Sweeply.App.Shell;
using Sweeply.Core.Elevation;

namespace Sweeply.App;

/// <summary>
/// Sweeply 앱. 인자(선택): <c>--theme light|dark</c>(기본은 Windows 설정을 따름), <c>--page home|scan|large|apps|ai|settings|…</c>(Pages.All의 Key).
/// <c>--check-helper</c>는 창 · UAC 없이 옆의 관리자 도우미가 이 앱과 함께 빌드한 것인지만 보고 종료 코드로 알린다(배포 점검). 경로를 받는 인자는 없다.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--check-helper"])
        {
            Shutdown(HelperLauncher.CheckInstalled());
            return;
        }
        // 처리하지 못한 예외로 앱이 꺼지지 않게: 기록하고 알린다. 정리는 뷰모델 안에서만 시작되므로 새로 시작하는 것은 없다.
        DispatcherUnhandledException += (_, args) =>
        {
            Report(args.Exception);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Report(args.Exception);
            args.SetObserved();
        };
        Configure(this, Arg(e.Args, "--theme"));
        var page = Arg(e.Args, "--page") is { } p && Pages.Exists(p) ? p : "home";
#if SWEEPLY_PREVIEW_FIXTURE
        InstalledPreview.Start(this, Arg(e.Args, "--fixture-id"), page);
#else
        var window = new MainWindow(AppServices.CreateReal, page);
        MainWindow = window;
        window.Show();
        _ = window.Services.Settings.CheckIfDueAsync();
#endif
    }

    private static void Report(Exception error)
    {
        try
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweeply");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "error.log"), $"[{DateTimeOffset.Now:O}] {error}{Environment.NewLine}");
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
        }
        MessageBox.Show("예상하지 못한 오류가 났어요. 진행 중이던 작업은 멈췄을 수 있어요." + Environment.NewLine + @"자세한 내용: %LOCALAPPDATA%\Sweeply\error.log",
            "Sweeply", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>
    /// 테마(Fluent + 초안 A · B 팔레트)와 공용 스타일을 건다(스크린샷 도구 · 시험도 같은 것을 쓴다).
    /// <paramref name="theme"/>가 light · dark면 그것으로 고정하고, 없으면 저장된 설정(기본: Windows 앱 모드)을 따른다.
    /// </summary>
    public static void Configure(Application app, string? theme) => Theme.Initialize(app, theme);

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
