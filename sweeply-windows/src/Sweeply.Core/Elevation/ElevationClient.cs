using System.IO.Pipes;

namespace Sweeply.Core.Elevation;

internal sealed class LaunchDeclinedException() : Exception("사용자가 권한 요청을 거절함");

public enum AdminCleanStatus
{
    /// <summary>도우미가 처리했다(항목별 결과는 보고서에)</summary>
    Done,
    /// <summary>사용자가 UAC 창에서 거절했다 — 아무것도 바뀌지 않았다</summary>
    Declined,
    /// <summary>도우미가 요청을 거부했거나 연결 · 실행에 실패했다 — 아무것도 바뀌지 않았거나 일부만(보고서 참고)</summary>
    Failed,
}

public sealed record AdminCleanResult(AdminCleanStatus Status, LeftoverCleanReport? Report, string? Message);

public enum AdminUninstallStatus
{
    /// <summary>제거 프로그램이 끝났다(앱이 사라졌는지는 부르는 쪽이 다시 확인한다)</summary>
    Finished,
    /// <summary>UAC에서 '아니요' — 아무것도 바뀌지 않았다</summary>
    Declined,
    /// <summary>도우미가 거부했거나(명령을 만들 수 없음 등) 실행 · 연결에 실패했다</summary>
    Failed,
    /// <summary>사용자가 기다리기를 그만뒀다(제거 프로그램은 그대로 둔다)</summary>
    StoppedWaiting,
}

public sealed record AdminUninstallResult(AdminUninstallStatus Status, string? Message, int? ExitCode = null, string? Display = null);

/// <summary>도우미가 제거 프로그램을 띄운 직후 알려 주는 것(화면의 '창 앞으로' · 실행한 명령)</summary>
public sealed record AdminUninstallStarted(int Pid, string Display, bool Quiet);

/// <summary>
/// 관리자 도우미 클라이언트(앱 쪽). UAC는 도우미 실행 1번.
/// <list type="number">
/// <item>파이프를 먼저 만든다(<see cref="ElevationPipe"/>: 난수 이름, 첫 인스턴스, 관리자 · SYSTEM만).</item>
/// <item>고정 경로의 도우미를 띄운다(<see cref="HelperLauncher"/>: <c>runas</c>, 인자는 파이프 이름과 이 프로세스 PID뿐).</item>
/// <item>연결한 상대가 방금 띄운 그 PID인지 확인한다. 아니면 끊는다.</item>
/// <item>도우미 인사(세션 값)를 받고, 그 세션 값 + 할 일 + 앱 정보 + (정리면) 고른 관리자 항목 ID만 보낸다. 경로 · 명령은 보내지 않는다.</item>
/// </list>
/// </summary>
public sealed partial class ElevationClient
{
    private readonly Func<string, LaunchedProcess> _launch;
    private readonly string _sddl;

    internal ElevationClient(Func<string, LaunchedProcess> launch, string sddl)
    {
        _launch = launch;
        _sddl = sddl;
    }

    /// <summary>앱 옆에 설치된 도우미(<c>sweeply-elevate.exe</c>)를 UAC로 띄우는 실제 클라이언트</summary>
    public static ElevationClient Installed { get; } = new(HelperLauncher.Launch, ElevationPipe.AdminOnlySddl);

    /// <summary>앱 옆에 도우미가 있는지(개발 빌드 · 일부 설치에는 없을 수 있다)</summary>
    public static bool HelperAvailable => HelperLauncher.IsAvailable;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromMinutes(30);

    private sealed class Connection(NamedPipeServerStream server, LaunchedProcess helper, ElevationHello hello) : IDisposable
    {
        public NamedPipeServerStream Server { get; } = server;
        public LaunchedProcess Helper { get; } = helper;
        public ElevationHello Hello { get; } = hello;
        public void Dispose() { Server.Dispose(); Helper.Dispose(); }
    }

    private sealed class Refused(string message, bool declined = false) : Exception(message)
    {
        public bool Declined { get; } = declined;
    }

    /// <summary>파이프를 만들고 도우미를 띄워 붙고, PID · 인사를 확인한다. 실패하면 <see cref="Refused"/>.</summary>
    private async Task<Connection> ConnectAsync(CancellationToken cancel)
    {
        string name = ElevationWire.NewPipeName();
        var server = ElevationPipe.CreateServer(name, _sddl);
        LaunchedProcess helper;
        try
        {
            string args = $"--pipe {name} --parent {Environment.ProcessId}";
            helper = await Task.Run(() => _launch(args), cancel).ConfigureAwait(false);
        }
        catch (LaunchDeclinedException)
        {
            server.Dispose();
            throw new Refused("권한 요청을 거절했어요", declined: true);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or ArgumentException or HelperMismatchException)
        {
            server.Dispose();
            throw new Refused($"관리자 도우미를 실행하지 못함: {e.Message}");
        }
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            connectCts.CancelAfter(ConnectTimeout);
            try
            {
                var wait = server.WaitForConnectionAsync(connectCts.Token);
                while (!wait.IsCompleted)
                {
                    if (helper.HasExited) throw new Refused($"관리자 도우미가 연결하기 전에 끝났어요(종료 코드 {helper.ExitCode?.ToString() ?? "?"})");
                    await Task.WhenAny(wait, Task.Delay(200, connectCts.Token)).ConfigureAwait(false);
                }
                await wait.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new Refused("관리자 도우미가 연결하지 않았어요");
            }
            int client = ElevationPipe.ClientProcessId(server);
            if (client != helper.ProcessId)
                throw new Refused($"파이프에 붙은 프로세스(PID {client})가 띄운 도우미(PID {helper.ProcessId})가 아니라 끊었어요");
            using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            helloCts.CancelAfter(ConnectTimeout);
            ElevationHello? hello;
            try { hello = await ElevationWire.ReadHelloAsync(server, helloCts.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or IOException) { throw new Refused("도우미 인사를 받지 못해 끊었어요"); }
            if (hello is null || hello.Version != ElevationWire.Version || hello.HelperPid != helper.ProcessId)
                throw new Refused("도우미 인사가 맞지 않아 끊었어요");
            return new Connection(server, helper, hello);
        }
        catch
        {
            server.Dispose();
            helper.Dispose();
            throw;
        }
    }

    public async Task<AdminCleanResult> CleanAsync(LeftoverScanResult result, IReadOnlySet<string> adminIds, CancellationToken cancel = default)
    {
        var ids = adminIds.Where(id => result.Item(id) is { RequiresAdmin: true, Blocked: null }).Order(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return new AdminCleanResult(AdminCleanStatus.Done, new LeftoverCleanReport { Outcomes = [] }, null);
        Connection c;
        try { c = await ConnectAsync(cancel).ConfigureAwait(false); }
        catch (Refused r) when (r.Declined) { return new AdminCleanResult(AdminCleanStatus.Declined, null, "권한 요청을 거절해서 관리자 항목은 건너뛰었어요"); }
        catch (Refused r) { return Fail(r.Message); }
        using (c)
        {
            using var replyCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            replyCts.CancelAfter(ReplyTimeout);
            try
            {
                var request = new ElevationRequest
                {
                    Session = c.Hello.Session, Op = ElevationOps.Clean, App = result.App, ItemIds = ids, Seen = SeenItem.From(result, ids), BrokenApp = result.CleanableAsBroken,
                };
                await ElevationWire.WriteAsync(c.Server, request, replyCts.Token).ConfigureAwait(false);
                var reply = await ElevationWire.ReadReplyAsync(c.Server, replyCts.Token).ConfigureAwait(false);
                if (reply is null) return Fail("도우미가 결과를 보내지 않았어요");
                if (!reply.Accepted) return Fail($"도우미가 요청을 거부했어요: {reply.Error}");
                return new AdminCleanResult(AdminCleanStatus.Done, new LeftoverCleanReport
                {
                    Outcomes = reply.Outcomes,
                    BackupPath = reply.BackupPath,
                    PermanentlyDeleted = reply.PermanentlyDeleted,
                }, null);
            }
            catch (OperationCanceledException)
            {
                return Fail("관리자 도우미가 제때 답하지 않았어요");
            }
            catch (IOException e)
            {
                return Fail($"관리자 도우미와 연결이 끊겼어요: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 모든 사용자 설치 앱을 관리자 권한으로 제거한다: 앱 정보만 보내고, 도우미가 HKLM을 다시 읽어 만든 명령을 실행한 뒤
    /// 자식까지 끝날 때까지 기다린다. <paramref name="stopWaiting"/>을 취소하면 기다리기만 그만둔다(제거 프로그램은 끄지 않는다).
    /// </summary>
    public async Task<AdminUninstallResult> UninstallAsync(AppIdentity app, Action<AdminUninstallStarted>? started = null,
        CancellationToken stopWaiting = default)
    {
        Connection c;
        try { c = await ConnectAsync(stopWaiting).ConfigureAwait(false); }
        catch (Refused r) when (r.Declined) { return new AdminUninstallResult(AdminUninstallStatus.Declined, "권한 요청에서 '아니요'를 눌러 아무것도 바뀌지 않았어요"); }
        catch (Refused r) { return new AdminUninstallResult(AdminUninstallStatus.Failed, r.Message); }
        catch (OperationCanceledException) { return new AdminUninstallResult(AdminUninstallStatus.StoppedWaiting, "기다리기를 그만뒀어요"); }
        using (c)
        {
            string? display = null;
            try
            {
                using (var sendCts = CancellationTokenSource.CreateLinkedTokenSource(stopWaiting))
                {
                    sendCts.CancelAfter(ConnectTimeout);
                    var request = new ElevationRequest { Session = c.Hello.Session, Op = ElevationOps.Uninstall, App = app };
                    await ElevationWire.WriteAsync(c.Server, request, sendCts.Token).ConfigureAwait(false);
                }
                var first = await ElevationWire.ReadReplyAsync(c.Server, stopWaiting).ConfigureAwait(false);
                if (first is null) return new AdminUninstallResult(AdminUninstallStatus.Failed, "도우미가 결과를 보내지 않았어요");
                if (!first.Accepted) return new AdminUninstallResult(AdminUninstallStatus.Failed, $"관리자 도우미가 실행하지 않았어요: {first.Error}");
                display = first.Display;
                if (first.Stage == "started")
                {
                    if (first.Pid is int pid) started?.Invoke(new AdminUninstallStarted(pid, first.Display ?? "", first.Quiet));
                    var last = await ElevationWire.ReadReplyAsync(c.Server, stopWaiting).ConfigureAwait(false);
                    if (last is null) return new AdminUninstallResult(AdminUninstallStatus.Failed, "도우미가 끝을 알리지 않았어요", Display: display);
                    return new AdminUninstallResult(AdminUninstallStatus.Finished, null, last.ExitCode, last.Display ?? display);
                }
                return new AdminUninstallResult(AdminUninstallStatus.Finished, null, first.ExitCode, display);
            }
            catch (OperationCanceledException)
            {
                return new AdminUninstallResult(AdminUninstallStatus.StoppedWaiting, "기다리기를 그만뒀어요. 제거 프로그램은 계속 열려 있을 수 있어요.", Display: display);
            }
            catch (IOException e)
            {
                return new AdminUninstallResult(AdminUninstallStatus.Failed, $"관리자 도우미와 연결이 끊겼어요: {e.Message}", Display: display);
            }
        }
    }

    private static AdminCleanResult Fail(string why) => new(AdminCleanStatus.Failed, null, why);
}

/// <summary>
/// 도우미 쪽(<c>sweeply-elevate.exe</c>가 부른다): 파이프에 붙고, 서버가 명령 줄의 부모 PID인지 확인하고, 인사 → 요청 하나 → 답 하나 → 끝.
/// </summary>
public static class ElevatedHost
{
    /// <summary>
    /// 프로세스 종료 코드: 0 처리함, 2 인자 오류, 3 연결 · 확인 실패, 4 요청 거부.
    /// <paramref name="trustedParent"/>: 명령 줄의 부모 PID가 믿을 만한 앱인지(실제 도우미는 같은 폴더의 실행 파일인지 본다).
    /// </summary>
    public static async Task<int> RunAsync(string[] args, ElevatedService service, CancellationToken cancel = default,
        Func<int, bool>? trustedParent = null)
    {
        if (args.Length != 4 || args[0] != "--pipe" || args[2] != "--parent"
            || !ElevationWire.IsValidPipeName(args[1]) || !int.TryParse(args[3], out int parent) || parent <= 4)
            return 2;
        using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return 3;
        }
        if (ElevationPipe.ServerProcessId(pipe) != parent) return 3;
        if (trustedParent is not null && !trustedParent(parent)) return 3;
        string session = ElevationWire.NewSession();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            await ElevationWire.WriteAsync(pipe, new ElevationHello(ElevationWire.Version, Environment.ProcessId, session), cts.Token).ConfigureAwait(false);
            var request = await ElevationWire.ReadRequestAsync(pipe, cts.Token).ConfigureAwait(false);
            // 제거는 실행 직후 답(started)을 먼저 보내고, 자식까지 끝나면 마지막 답(finished)을 보낸다
            var reply = service.Dispatch(request, session,
                started => ElevationWire.WriteAsync(pipe, started, cancel).GetAwaiter().GetResult(), cancel);
            try { await ElevationWire.WriteAsync(pipe, reply, cancel).ConfigureAwait(false); }
            catch (IOException) when (reply.Accepted) { /* 앱이 기다리기를 그만둠 — 처리는 이미 끝났다 */ }
            return reply.Accepted ? 0 : 4;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            return 3;
        }
    }

    /// <summary>부모(앱)의 실행 파일이 이 도우미와 같은 폴더에 있는지(설치 폴더의 Sweeply.exe만 도우미를 부릴 수 있게).</summary>
    public static bool SameFolderParent(int parentPid)
    {
        string? mine = Environment.ProcessPath;
        string? theirs = LaunchedProcess.ImagePathOf(parentPid);
        if (mine is null || theirs is null) return false;
        if (!PathSyntax.TryNormalize(mine, out var m, out _) || !PathSyntax.TryNormalize(theirs, out var t, out _)) return false;
        return string.Equals(Path.GetDirectoryName(m), Path.GetDirectoryName(t), StringComparison.OrdinalIgnoreCase);
    }
}
