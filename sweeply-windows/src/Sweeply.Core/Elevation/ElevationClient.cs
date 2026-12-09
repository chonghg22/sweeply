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

/// <summary>
/// 다음 버전 도우미의 프로토콜 시험용 클라이언트. 런처는 시험에서 주입한다.
/// <list type="number">
/// <item>파이프를 먼저 만든다(<see cref="ElevationPipe"/>: 난수 이름, 첫 인스턴스, 관리자 · SYSTEM만).</item>
/// <item>시험용 실행 함수에 파이프 이름과 프로세스 PID를 전달한다.</item>
/// <item>연결한 상대가 방금 띄운 그 PID인지 확인한다. 아니면 끊는다.</item>
/// <item>도우미 인사(세션 값)를 받고, 그 세션 값 + 앱 정보 + 고른 관리자 항목 ID만 보낸다.</item>
/// </list>
/// </summary>
public sealed class ElevationClient
{
    private readonly Func<string, LaunchedProcess> _launch;
    private readonly string _sddl;

    internal ElevationClient(Func<string, LaunchedProcess> launch, string sddl)
    {
        _launch = launch;
        _sddl = sddl;
    }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromMinutes(30);

    public async Task<AdminCleanResult> CleanAsync(LeftoverScanResult result, IReadOnlySet<string> adminIds, CancellationToken cancel = default)
    {
        var ids = adminIds.Where(id => result.Item(id) is { RequiresAdmin: true }).Order(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return new AdminCleanResult(AdminCleanStatus.Done, new LeftoverCleanReport { Outcomes = [] }, null);

        string name = ElevationWire.NewPipeName();
        using var server = ElevationPipe.CreateServer(name, _sddl);
        LaunchedProcess helper;
        try
        {
            string args = $"--pipe {name} --parent {Environment.ProcessId}";
            helper = await Task.Run(() => _launch(args), cancel).ConfigureAwait(false);
        }
        catch (LaunchDeclinedException)
        {
            return new AdminCleanResult(AdminCleanStatus.Declined, null, "권한 요청을 거절해서 관리자 항목은 건너뛰었어요");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException or ArgumentException)
        {
            return new AdminCleanResult(AdminCleanStatus.Failed, null, $"관리자 도우미를 실행하지 못함: {e.Message}");
        }
        using (helper)
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            connectCts.CancelAfter(ConnectTimeout);
            try
            {
                var wait = server.WaitForConnectionAsync(connectCts.Token);
                while (!wait.IsCompleted)
                {
                    if (helper.HasExited) return Fail("관리자 도우미가 연결하기 전에 끝났어요");
                    await Task.WhenAny(wait, Task.Delay(200, connectCts.Token)).ConfigureAwait(false);
                }
                await wait.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Fail("관리자 도우미가 연결하지 않았어요");
            }
            int client = ElevationPipe.ClientProcessId(server);
            if (client != helper.ProcessId)
                return Fail($"파이프에 붙은 프로세스(PID {client})가 띄운 도우미(PID {helper.ProcessId})가 아니라 끊었어요");

            using var replyCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            replyCts.CancelAfter(ReplyTimeout);
            try
            {
                var hello = await ElevationWire.ReadHelloAsync(server, replyCts.Token).ConfigureAwait(false);
                if (hello is null || hello.Version != ElevationWire.Version || hello.HelperPid != helper.ProcessId)
                    return Fail("도우미 인사가 맞지 않아 끊었어요");
                var request = new ElevationRequest { Session = hello.Session, App = result.App, ItemIds = ids };
                await ElevationWire.WriteAsync(server, request, replyCts.Token).ConfigureAwait(false);
                var reply = await ElevationWire.ReadReplyAsync(server, replyCts.Token).ConfigureAwait(false);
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

    private static AdminCleanResult Fail(string why) => new(AdminCleanStatus.Failed, null, why);
}

/// <summary>
/// 도우미 쪽(<c>sweeply-elevate.exe</c>가 부른다): 파이프에 붙고, 서버가 명령 줄의 부모 PID인지 확인하고, 인사 → 요청 하나 → 답 하나 → 끝.
/// </summary>
public static class ElevatedHost
{
    /// <summary>프로세스 종료 코드: 0 처리함, 2 인자 오류, 3 연결 · 확인 실패, 4 요청 거부</summary>
    public static async Task<int> RunAsync(string[] args, ElevatedService service, CancellationToken cancel = default)
    {
        if (args.Length != 4 || args[0] != "--pipe" || args[2] != "--parent"
            || !ElevationWire.IsValidPipeName(args[1]) || !int.TryParse(args[3], out int parent) || parent <= 4)
            return 2;
        using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.Asynchronous);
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
        string session = ElevationWire.NewSession();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            await ElevationWire.WriteAsync(pipe, new ElevationHello(ElevationWire.Version, Environment.ProcessId, session), cts.Token).ConfigureAwait(false);
            var request = await ElevationWire.ReadRequestAsync(pipe, cts.Token).ConfigureAwait(false);
            var reply = service.Handle(request, session);
            await ElevationWire.WriteAsync(pipe, reply, cancel).ConfigureAwait(false);
            return reply.Accepted ? 0 : 4;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            return 3;
        }
    }
}
