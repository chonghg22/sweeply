using System.ComponentModel;
using Sweeply.Core.Native;

namespace Sweeply.Core;

/// <summary>제거를 어떻게 실행할지(실행 전 확인 창에 그대로 보여 준다).</summary>
public sealed record UninstallPlan
{
    public required AppEntry App { get; init; }
    public required UninstallKind Kind { get; init; }
    /// <summary>실행할 .exe 절대 경로(<see cref="UninstallKind.executable"/> · <see cref="UninstallKind.msiexec"/>)</summary>
    public string? Executable { get; init; }
    public string Arguments { get; init; } = "";
    /// <summary>화면에 보여 줄 명령(또는 MSIX 패키지 이름)</summary>
    public required string DisplayCommand { get; init; }
    /// <summary>실행할 수 없을 때(안내만) 이유와 직접 제거하는 방법</summary>
    public string? Note { get; init; }
    /// <summary>설치 폴더 안에서 실행 중인 프로그램(먼저 종료하라고 안내)</summary>
    public IReadOnlyList<string> RunningProcesses { get; init; } = [];
    /// <summary>모든 사용자 설치 앱: 관리자 도우미(UAC 1번)가 레지스트리를 다시 읽어 같은 명령을 만들어 실행한다</summary>
    public bool RequiresAdmin { get; init; }
    /// <summary>QuietUninstallString만 있어 창 없이 진행된다</summary>
    public bool Quiet { get; init; }

    public bool CanRun => Kind is UninstallKind.executable or UninstallKind.msiexec or UninstallKind.msixPackage;
}

public enum UninstallStatus
{
    /// <summary>제거 프로그램이 끝났고 앱이 목록에서 사라졌다</summary>
    Removed,
    /// <summary>제거 프로그램이 끝났지만 앱이 그대로 있다(취소했거나, 아직 다른 창에서 진행 중)</summary>
    StillInstalled,
    /// <summary>사용자가 기다리기를 그만뒀다</summary>
    StoppedWaiting,
    /// <summary>관리자 권한이 필요한 제거는 Windows 설정으로 안내한다.</summary>
    RequiresAdministrator,
    /// <summary>UAC 창에서 '아니요'를 눌렀다 — 아무것도 바뀌지 않았다</summary>
    Declined,
    /// <summary>실행할 수 없었다</summary>
    Failed,
}

public sealed record UninstallResult(UninstallStatus Status, string? Message = null, int? ExitCode = null);

/// <summary>
/// 공식 제거 프로그램 실행. Win32는 레지스트리의 <c>UninstallString</c>을 <b>실행 직전에 다시 읽고</b> 셸 없이 띄운다(<see cref="LaunchedProcess"/>).
/// 컴퓨터 전체 설치는 관리자 도우미가 같은 규칙(<see cref="Elevation.MachineUninstallCommand"/>)으로 명령을 다시 만들어 실행한다(<see cref="RunAdminAsync"/>).
/// 사용자 범위의 Windows Installer 패키지는 Windows 설정에서 제거하도록 안내한다.
/// 해석이 필요한 명령(<c>cmd</c> · <c>rundll32</c> · 스크립트 · 따옴표 없는 공백 경로 …)은 실행하지 않고 안내만 한다.
/// MSIX는 현재 사용자에서만 제거한다(<see cref="MsixRemover"/>). 끝나면 앱이 정말 사라졌는지 다시 확인한다.
/// </summary>
public sealed class Uninstaller(LeftoverEnvironment environment, Elevation.MachineUninstallPolicy? machinePolicy = null)
{
    private readonly LeftoverEnvironment _env = environment;
    private readonly Elevation.MachineUninstallPolicy _machine = machinePolicy ?? Elevation.MachineUninstallPolicy.Machine;
    public const string WindowsRemovalGuide = "설정 › 앱 › 설치된 앱에서 직접 제거하세요.";
    private const int ErrorElevationRequired = 740;

    private static bool IsUserRemoval(UninstallPlan plan) => (plan.App.Source, plan.Kind) is
        (AppSource.win32User, UninstallKind.executable) or (AppSource.msix, UninstallKind.msixPackage);

    /// <summary>제거 방법을 정한다(실행하지 않는다). Win32 앱은 레지스트리에서 다시 읽은 값으로 정한다.</summary>
    public UninstallPlan Plan(AppEntry app)
    {
        if (app.IsMachineWide) return PlanMachine(app);
        var plan = Describe(app);
        return plan.CanRun && !IsUserRemoval(plan)
            ? plan with { Kind = UninstallKind.manual, Executable = null, Arguments = "", Note = WindowsRemovalGuide }
            : plan;
    }

    /// <summary>
    /// 모든 사용자 설치 앱: 관리자 도우미가 쓸 명령과 <b>같은 규칙</b>(<see cref="Elevation.MachineUninstallCommand.Build"/>)으로 만든다.
    /// 화면은 이 명령을 보여 주고, 실행은 도우미가 레지스트리를 다시 읽어 직접 만든 명령으로 한다(앱이 넘기는 명령은 없다).
    /// 만들 수 없으면(해석기 · 허용 위치 밖 · 관리자 아닌 사용자가 바꿀 수 있는 exe …) 안내만.
    /// </summary>
    private UninstallPlan PlanMachine(AppEntry app)
    {
        var running = app.InstallLocation is { } il ? LaunchedProcess.RunningUnder(il) : [];
        var rec = app.KeyName is null ? null : AppInventory.ReadOne(_env.Registry, app.Source, app.KeyName);
        if (rec is null || string.IsNullOrWhiteSpace(rec.UninstallString) && string.IsNullOrWhiteSpace(rec.QuietUninstallString))
            return Manual(app, app.UninstallCommand ?? "", "제거 명령을 레지스트리에서 다시 읽을 수 없음(이미 제거되었을 수 있음)", running);
        var (command, error) = Elevation.MachineUninstallCommand.Build(rec, _machine);
        if (command is null)
            return Manual(app, rec.UninstallString ?? rec.QuietUninstallString ?? "", error ?? "해석할 수 없는 제거 명령", running);
        return new UninstallPlan
        {
            App = app,
            Kind = command.Msi ? UninstallKind.msiexec : UninstallKind.executable,
            Executable = command.Executable,
            Arguments = command.Arguments,
            DisplayCommand = command.Display,
            RunningProcesses = running,
            RequiresAdmin = true,
            Quiet = command.Quiet,
        };
    }

    private UninstallPlan Describe(AppEntry app)
    {
        var running = app.InstallLocation is { } il ? LaunchedProcess.RunningUnder(il) : [];
        if (app.Source == AppSource.msix)
        {
            return new UninstallPlan
            {
                App = app,
                Kind = app.UninstallKind == UninstallKind.msixPackage && app.PackageFullName is not null ? UninstallKind.msixPackage : UninstallKind.none,
                DisplayCommand = app.PackageFullName ?? app.Name,
                Note = app.UninstallKind == UninstallKind.msixPackage ? null : app.UninstallNote ?? "제거할 수 없는 앱",
                RunningProcesses = running,
            };
        }
        var rec = app.KeyName is null ? null : AppInventory.ReadOne(_env.Registry, app.Source, app.KeyName);
        if (rec?.UninstallString is not { Length: > 0 } cmd)
            return Manual(app, app.UninstallCommand ?? "", "제거 명령을 레지스트리에서 다시 읽을 수 없음(이미 제거되었을 수 있음)", running);
        var (kind, note) = AppInventory.ClassifyUninstall(cmd, rec.WindowsInstaller == 1);
        string expanded = Environment.ExpandEnvironmentVariables(cmd.Trim());
        switch (kind)
        {
            case UninstallKind.msiexec:
            {
                var code = AppInventory.ProductCodeOf(rec.KeyName, cmd);
                if (code is null) return Manual(app, cmd, "msiexec 명령에서 제품 코드를 찾을 수 없음", running);
                string msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
                return new UninstallPlan
                {
                    App = app, Kind = UninstallKind.msiexec, Executable = msiexec, Arguments = "/x " + code,
                    DisplayCommand = $"\"{msiexec}\" /x {code}", RunningProcesses = running,
                };
            }
            case UninstallKind.executable:
            {
                var args = Win32.SplitCommandLine(expanded);
                string exe = args[0];
                string rest = RestAfterFirstToken(expanded);
                return new UninstallPlan
                {
                    App = app, Kind = UninstallKind.executable, Executable = exe, Arguments = rest,
                    DisplayCommand = cmd.Trim(), RunningProcesses = running,
                };
            }
            default:
                return Manual(app, cmd, note ?? "해석할 수 없는 제거 명령", running);
        }
    }

    private static UninstallPlan Manual(AppEntry app, string cmd, string why, IReadOnlyList<string> running) => new()
    {
        App = app, Kind = UninstallKind.manual, DisplayCommand = cmd.Trim(), RunningProcesses = running,
        Note = why + " — 설정 › 앱 › 설치된 앱에서 직접 제거하세요.",
    };

    /// <summary><c>CommandLineToArgvW</c>의 첫 인자 규칙(따옴표로 시작하면 다음 따옴표까지, 아니면 첫 공백까지) 뒤의 나머지 그대로.</summary>
    public static string RestAfterFirstToken(string commandLine)
    {
        string s = commandLine.TrimStart();
        int end;
        if (s.StartsWith('"'))
        {
            end = s.IndexOf('"', 1);
            if (end < 0) return "";
            end++;
        }
        else
        {
            end = s.IndexOfAny([' ', '\t']);
            if (end < 0) return "";
        }
        return s[end..].Trim();
    }

    /// <summary>
    /// 제거 프로그램을 띄우고 끝날 때까지(자식까지) 기다린 뒤, 앱이 사라졌는지 확인한다. <paramref name="started"/>로 띄운 프로세스를 알린다
    /// (화면의 "창 앞으로"). <paramref name="stopWaiting"/>을 취소하면 기다리기만 그만둔다 — 제거 프로그램은 그대로 둔다.
    /// </summary>
    public async Task<UninstallResult> RunAsync(UninstallPlan plan, Action<LaunchedProcess>? started = null, CancellationToken stopWaiting = default,
        TimeSpan? grace = null)
    {
        if (!plan.CanRun) return new UninstallResult(UninstallStatus.Failed, plan.Note ?? "실행할 수 없는 제거 방법");
        if (plan.RequiresAdmin || !IsUserRemoval(plan)) return new UninstallResult(UninstallStatus.RequiresAdministrator, WindowsRemovalGuide);
        // 확인한 실행 방법이 그대로이고 여전히 제거 가능한 경우에만 실행한다.
        var again = Plan(plan.App);
        if (again.Executable != plan.Executable || again.Arguments != plan.Arguments || again.Kind != plan.Kind
            || !string.Equals(again.DisplayCommand, plan.DisplayCommand, StringComparison.Ordinal))
            return new UninstallResult(UninstallStatus.Failed, "제거 방법이 확인한 뒤에 바뀌어 실행하지 않음");
        if (plan.Kind == UninstallKind.msixPackage)
        {
            var r = await MsixRemover.RemoveForCurrentUserAsync(plan.App.PackageFullName!, stopWaiting).ConfigureAwait(false);
            if (r is not null) return new UninstallResult(UninstallStatus.Failed, $"{r}. {WindowsRemovalGuide}");
            return Check(plan.App) == RemovalVerdict.removed ? new UninstallResult(UninstallStatus.Removed)
                : new UninstallResult(UninstallStatus.StillInstalled, "Windows가 제거를 끝냈다고 했지만 앱이 아직 목록에 있어요");
        }
        LaunchedProcess process;
        try
        {
            process = LaunchedProcess.Start(plan.Executable!, plan.Arguments);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorElevationRequired)
        {
            return new UninstallResult(UninstallStatus.RequiresAdministrator, WindowsRemovalGuide);
        }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException or ArgumentException)
        {
            return new UninstallResult(UninstallStatus.Failed, $"제거 프로그램을 실행하지 못함: {e.Message}");
        }
        using (process)
        {
            started?.Invoke(process);
            try
            {
                await process.WaitAsync(stopWaiting).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new UninstallResult(UninstallStatus.StoppedWaiting, "기다리기를 그만뒀어요. 제거 프로그램은 계속 열려 있을 수 있어요.");
            }
            var until = DateTime.UtcNow + (grace ?? TimeSpan.FromSeconds(10));
            while (true)
            {
                if (Check(plan.App) == RemovalVerdict.removed) return new UninstallResult(UninstallStatus.Removed, ExitCode: process.ExitCode);
                if (DateTime.UtcNow >= until) break;
                try { await Task.Delay(500, stopWaiting).ConfigureAwait(false); }
                catch (OperationCanceledException) { return new UninstallResult(UninstallStatus.StoppedWaiting); }
            }
            return new UninstallResult(UninstallStatus.StillInstalled,
                "제거 프로그램이 끝났지만 앱이 아직 목록에 있어요(취소했거나 다른 창에서 진행 중일 수 있어요)", process.ExitCode);
        }
    }

    /// <summary>
    /// 관리자 도우미로 제거한다: 확인한 방법이 그대로인지 다시 본 뒤 앱 정보만 도우미에 넘기고(도우미가 HKLM을 다시 읽어 명령을 만든다),
    /// 끝나면 앱이 정말 사라졌는지 확인한다.
    /// </summary>
    public async Task<UninstallResult> RunAdminAsync(UninstallPlan plan, Elevation.IAdminHelper helper,
        Action<Elevation.AdminUninstallStarted>? started = null, CancellationToken stopWaiting = default, TimeSpan? grace = null)
    {
        if (!plan.CanRun || !plan.RequiresAdmin) return new UninstallResult(UninstallStatus.Failed, plan.Note ?? "관리자 제거 대상이 아님");
        var again = Plan(plan.App);
        if (again.Executable != plan.Executable || again.Arguments != plan.Arguments || again.Kind != plan.Kind || !again.RequiresAdmin
            || !string.Equals(again.DisplayCommand, plan.DisplayCommand, StringComparison.Ordinal))
            return new UninstallResult(UninstallStatus.Failed, "제거 방법이 확인한 뒤에 바뀌어 실행하지 않음");
        var r = await helper.UninstallAsync(AppIdentity.From(plan.App), started, stopWaiting).ConfigureAwait(false);
        switch (r.Status)
        {
            case Elevation.AdminUninstallStatus.Declined: return new UninstallResult(UninstallStatus.Declined, r.Message);
            case Elevation.AdminUninstallStatus.Failed: return new UninstallResult(UninstallStatus.Failed, r.Message);
            case Elevation.AdminUninstallStatus.StoppedWaiting: return new UninstallResult(UninstallStatus.StoppedWaiting, r.Message);
        }
        var until = DateTime.UtcNow + (grace ?? TimeSpan.FromSeconds(10));
        while (true)
        {
            if (Check(plan.App) == RemovalVerdict.removed) return new UninstallResult(UninstallStatus.Removed, ExitCode: r.ExitCode);
            if (DateTime.UtcNow >= until) break;
            try { await Task.Delay(500, stopWaiting).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new UninstallResult(UninstallStatus.StoppedWaiting); }
        }
        return new UninstallResult(UninstallStatus.StillInstalled,
            "제거 프로그램이 끝났지만 앱이 아직 목록에 있어요(취소했거나 다른 창에서 진행 중일 수 있어요)", r.ExitCode);
    }

    /// <summary>앱이 사라졌는지 지금 확인한다.</summary>
    public RemovalVerdict Check(AppEntry app)
    {
        var scanner = new LeftoverScanner(_env);
        var inventory = AppInventory.Scan(_env.Registry, includeMsix: app.Source == AppSource.msix);
        return scanner.Presence(AppIdentity.From(app), inventory);
    }
}
