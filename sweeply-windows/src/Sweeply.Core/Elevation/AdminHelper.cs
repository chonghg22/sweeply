namespace Sweeply.Core.Elevation;

/// <summary>관리자 도우미에게 맡기는 두 가지 일. 실제는 <see cref="ElevationClient"/>(UAC 1번), 시험 · 미리보기는 <see cref="InProcessAdminHelper"/>.</summary>
public interface IAdminHelper
{
    Task<AdminUninstallResult> UninstallAsync(AppIdentity app, Action<AdminUninstallStarted>? started = null, CancellationToken stopWaiting = default);
    Task<AdminCleanResult> CleanAsync(LeftoverScanResult result, IReadOnlySet<string> adminIds, CancellationToken cancel = default);
}

public sealed partial class ElevationClient : IAdminHelper;

/// <summary>
/// 시험 · 미리보기용: UAC · 파이프 없이 같은 <see cref="ElevatedService"/>(같은 요청 검사 · 다시 읽기 · 명령 재구성)를 이 프로세스에서 부른다.
/// 앱이 보내는 요청 모양(세션 · 할 일 · 앱 정보 · 항목 ID)은 실제 클라이언트와 같다.
/// </summary>
internal sealed class InProcessAdminHelper(ElevatedService service) : IAdminHelper
{
    public bool Declines { get; init; }

    public Task<AdminUninstallResult> UninstallAsync(AppIdentity app, Action<AdminUninstallStarted>? started = null, CancellationToken stopWaiting = default)
    {
        if (Declines) return Task.FromResult(new AdminUninstallResult(AdminUninstallStatus.Declined, "권한 요청에서 '아니요'를 눌러 아무것도 바뀌지 않았어요"));
        return Task.Run(() =>
        {
            string session = ElevationWire.NewSession();
            var reply = service.Uninstall(new ElevationRequest { Session = session, Op = ElevationOps.Uninstall, App = app }, session,
                s => started?.Invoke(new AdminUninstallStarted(s.Pid ?? 0, s.Display ?? "", s.Quiet)), stopWaiting);
            if (!reply.Accepted) return new AdminUninstallResult(AdminUninstallStatus.Failed, $"관리자 도우미가 실행하지 않았어요: {reply.Error}");
            if (stopWaiting.IsCancellationRequested) return new AdminUninstallResult(AdminUninstallStatus.StoppedWaiting, "기다리기를 그만뒀어요", Display: reply.Display);
            return new AdminUninstallResult(AdminUninstallStatus.Finished, null, reply.ExitCode, reply.Display);
        }, CancellationToken.None);
    }

    public Task<AdminCleanResult> CleanAsync(LeftoverScanResult result, IReadOnlySet<string> adminIds, CancellationToken cancel = default)
    {
        if (Declines) return Task.FromResult(new AdminCleanResult(AdminCleanStatus.Declined, null, "권한 요청을 거절해서 관리자 항목은 건너뛰었어요"));
        var ids = adminIds.Where(id => result.Item(id) is { RequiresAdmin: true, Blocked: null }).Order(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return Task.FromResult(new AdminCleanResult(AdminCleanStatus.Done, new LeftoverCleanReport { Outcomes = [] }, null));
        return Task.Run(() =>
        {
            string session = ElevationWire.NewSession();
            var reply = service.Handle(new ElevationRequest
            {
                Session = session, Op = ElevationOps.Clean, App = result.App, ItemIds = ids, Seen = SeenItem.From(result, ids), BrokenApp = result.CleanableAsBroken,
            }, session);
            if (!reply.Accepted) return new AdminCleanResult(AdminCleanStatus.Failed, null, $"도우미가 요청을 거부했어요: {reply.Error}");
            return new AdminCleanResult(AdminCleanStatus.Done, new LeftoverCleanReport
            {
                Outcomes = reply.Outcomes, BackupPath = reply.BackupPath, PermanentlyDeleted = reply.PermanentlyDeleted,
            }, null);
        }, cancel);
    }
}
