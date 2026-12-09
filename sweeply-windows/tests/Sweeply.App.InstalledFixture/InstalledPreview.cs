using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sweeply.App.Services;
using Sweeply.App.Shell;
using Sweeply.Connect;
using Sweeply.Connect.Wpf;
using Sweeply.Core;
using Sweeply.TestKit;
using Sweeply.Ui.Uninstall;

namespace Sweeply.App;

internal static class InstalledPreview
{
    public static async void Start(App app, string? fixtureId, string startPage)
    {
        if (!Guid.TryParseExact(fixtureId, "N", out var id))
        {
            app.Shutdown(2);
            return;
        }
        string root = Path.Combine(Path.GetTempPath(), "sweeply-preview-install-" + id.ToString("N"));
        string log = Path.Combine(root, "ui-result.txt");
        try
        {
            Require(File.Exists(Path.Combine(root, "preview-id.txt")), "Fixture installation marker missing.");
            string uninstaller = Path.Combine(root, "Fixtures", "Sweeply.FakeUninstaller.exe");
            Require(File.Exists(uninstaller), "Fake uninstaller missing.");
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            using var fake = new FakeApp(uninstaller, "--wait 1");
            var connectPaths = new ConnectPaths(fake.Profile, fake.Locations.RoamingAppData, fake.Locations.LocalAppData, []);
            string config = Path.Combine(connectPaths.RoamingAppData, "Claude", "claude_desktop_config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, """{"mcpServers":{"fixture-only":{"command":"fixture-preserve"}}}""");
            string serverExe = Path.Combine(AppContext.BaseDirectory, "sweeply-mcp.exe");
            Require(File.Exists(serverExe), "Installed MCP executable missing.");
            var window = new MainWindow(confirm => new AppServices
            {
                Engine = new CoreEngine(fake.Locations),
                Confirm = confirm,
                Links = new SystemLinks(),
                SettingsStore = new JsonSettingsStore(Path.Combine(root, "testing-settings.json")),
                Updates = new GitHubReleases(),
                Connector = new McpConnector(connectPaths, serverExe),
                Uninstall = UninstallEngine.CreateForUser(fake.Env),
            }, startPage);
            app.MainWindow = window;
            window.Show();
            Require(window.CurrentPage == "apps", "Installed app did not start on the app removal page.");
            await WaitUntil(() => window.Services.AppRemoval.Apps.Any(a => a.ProductCode == FakeApp.ProductCode));
            var removal = Find<AppsUninstallPage>(window).Single(v => v.IsVisible).Model;
            Require(ReferenceEquals(removal, window.Services.AppRemoval), "The shell used the wrong uninstall view model.");
            removal.Select(removal.Apps.Single(a => a.ProductCode == FakeApp.ProductCode));
            await Capture(window, root, "01-uninstall-entry");
            removal.AskUninstall();
            removal.CloseDialog();
            await removal.StartUninstallAsync();
            Require(File.Exists(fake.MainExe), "Cancelling the app removal ran its uninstaller.");
            removal.AskUninstall();
            await removal.StartUninstallAsync();
            Require(removal.Stage == UninstallStage.Leftovers && !File.Exists(fake.MainExe), "Fake uninstall did not finish.");
            Require(removal.Scan!.Items.All(i => !i.RequiresAdmin), "Administrator items appeared in the preview.");
            Require(Find<TextBlock>(window).Any(t => t.IsVisible && t.Text == "관리자 권한이 필요한 흔적 · 다음 버전 지원"),
                "Deferred administrator cleanup notice missing.");
            await Capture(window, root, "05-admin-next-version");
            removal.AskClean();
            await Capture(window, root, "02-uninstall-confirm");
            removal.CloseDialog();
            await removal.ConfirmCleanAsync();
            Require(removal.UserReport is null && Directory.Exists(fake.Roaming(@"Lumen Labs\Lumen Notes")),
                "Cancelling cleanup modified the fixture.");
            removal.AskClean();
            await removal.ConfirmCleanAsync();
            var cleaned = removal.UserReport ?? throw new InvalidOperationException("Cleanup report missing.");
            Require(cleaned.TrashedCount == 7 && cleaned.RegistryDeleted == 2 && cleaned.PermanentlyDeleted.Count == 0
                && cleaned.SkippedCount == 0 && cleaned.BackupPath is { } backup && File.Exists(backup),
                "Expected seven recycled entries and two backed up test keys.");
            File.Copy(cleaned.BackupPath!, Path.Combine(root, "registry-fixture.reg"));
            await Capture(window, root, "03-uninstall-done");

            window.Navigate("ai");
            await WaitUntil(() => Find<AiConnectView>(window).Any(v => v.IsVisible));
            var view = Find<AiConnectView>(window).Single(v => v.IsVisible);
            await WaitUntil(() => Find<Button>(view).Any(b => b.IsVisible && b.IsEnabled && HasLabel(b, "연결")));
            Click(Find<Button>(view).Single(b => b.IsVisible && b.IsEnabled && HasLabel(b, "연결")));
            string installedCommand;
            using (var json = JsonDocument.Parse(File.ReadAllText(config)))
            {
                var servers = json.RootElement.GetProperty("mcpServers");
                installedCommand = servers.GetProperty("sweeply").GetProperty("command").GetString()!;
                Require(string.Equals(installedCommand, serverExe, StringComparison.OrdinalIgnoreCase)
                    && servers.GetProperty("fixture-only").GetProperty("command").GetString() == "fixture-preserve",
                    "AI registration did not use the installed path or preserve the fixture server.");
            }
            await Capture(window, root, "04-ai-connected");
            Click(Find<Button>(view).Single(b => b.IsVisible && b.IsEnabled && HasLabel(b, "연결 해제")));
            using (var json = JsonDocument.Parse(File.ReadAllText(config)))
            {
                var servers = json.RootElement.GetProperty("mcpServers");
                Require(!servers.TryGetProperty("sweeply", out _) && servers.TryGetProperty("fixture-only", out _),
                    "Disconnect changed unrelated configuration.");
            }
            File.WriteAllText(log, $"Installed exe: {Environment.ProcessPath}\nMCP command: {installedCommand}\n"
                + "App removal cancel, uninstall, cleanup cancel, recycle 7, backup 2, permanent 0, AI connect/disconnect: PASS\n");
            app.Shutdown(0);
        }
        catch (Exception error)
        {
            if (Directory.Exists(root)) File.WriteAllText(log, error.ToString());
            app.Shutdown(1);
        }
    }

    private static bool HasLabel(Button b, string label) =>
        Equals(b.Content, label) || Find<TextBlock>(b).Any(t => t.Text == label);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(80, timeout.Token);
    }

    private static async Task Capture(Window window, string root, string name)
    {
        await Task.Delay(300);
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        // The Windows backdrop is outside the WPF visual tree. Use its theme brush in the capture.
        var bounds = new Rect(0, 0, window.ActualWidth, window.ActualHeight);
        var composite = new DrawingVisual();
        using (var drawing = composite.RenderOpen())
        {
            drawing.DrawRectangle(window.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? SystemColors.WindowBrush, null, bounds);
            drawing.DrawRectangle(new VisualBrush(window) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, bounds);
        }
        bitmap.Render(composite);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(root, name + ".png"));
        png.Save(file);
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var node in Find<T>(VisualTreeHelper.GetChild(root, i)))
                yield return node;
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
