using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>
/// 서버가 쓰는 바깥 세계: 사용자 위치, 정리기(<see cref="Cleaner"/>), 확인 창, 시계, 앱 목록, 시간 한도.
/// 실제는 <see cref="Real"/>. 시험은 가짜 프로필 · 가짜 휴지통 · 가짜 확인자로 만든다(시험 프로젝트 안에서만).
/// </summary>
public sealed class McpEnvironment
{
    /// <summary>공통 약속(<c>shared/contract/mcp.json</c> limits)과 같다 — 시험이 비교한다.</summary>
    public static readonly TimeSpan DefaultScanLifetime = TimeSpan.FromSeconds(1800);
    public static readonly TimeSpan DefaultTokenLifetime = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan DefaultConfirmationTimeout = TimeSpan.FromSeconds(40);
    public static readonly TimeSpan DefaultCancelCooldown = TimeSpan.FromSeconds(10);

    public required UserLocations Locations { get; init; }
    public required Cleaner Cleaner { get; init; }
    public required IConfirmer Confirmer { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    /// <summary>앱 목록(실제는 레지스트리 + MSIX)</summary>
    public Func<AppInventoryResult> Apps { get; init; } = () => AppInventory.Scan(includeMsix: true);
    public TimeSpan ScanLifetime { get; init; } = DefaultScanLifetime;
    public TimeSpan TokenLifetime { get; init; } = DefaultTokenLifetime;
    public TimeSpan ConfirmationTimeout { get; init; } = DefaultConfirmationTimeout;
    public TimeSpan CancelCooldown { get; init; } = DefaultCancelCooldown;

    /// <summary>
    /// 실제 환경. 확인자는 <see cref="TaskDialogConfirmer"/> 하나뿐이다(자동 승인하는 확인자는 실행 파일에 없다 — 시험이 확인한다).
    /// </summary>
    public static McpEnvironment Real() => new()
    {
        Locations = UserLocations.Current,
        Cleaner = new Cleaner(UserLocations.Current),
        Confirmer = new TaskDialogConfirmer(),
    };
}
