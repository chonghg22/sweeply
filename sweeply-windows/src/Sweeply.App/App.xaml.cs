using System.Windows;
using Sweeply.App.Shell;

namespace Sweeply.App;

/// <summary>
/// Sweeply 앱. 인자(선택): <c>--theme light|dark</c>(기본은 Windows 설정을 따름), <c>--page scan|large|apps|ai|settings</c>.
/// 경로를 받는 인자는 없다.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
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
        var page = Arg(e.Args, "--page") is { } p && Pages.All.Any(x => x.Key == p) ? p : "scan";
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

    /// <summary>Fluent 테마와 공용 스타일을 건다(스크린샷 도구도 같은 것을 쓴다).</summary>
    public static void Configure(Application app, string? theme)
    {
        app.ThemeMode = theme switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Sweeply;component/Styles.xaml") });
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
