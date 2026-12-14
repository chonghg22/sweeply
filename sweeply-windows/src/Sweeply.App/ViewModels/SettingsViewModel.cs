using System.Net.Http;
using System.Text.Json;
using Sweeply.App.Services;

namespace Sweeply.App.ViewModels;

/// <summary>
/// 설정: 새 버전 알림(기본 꺼짐 · GitHub Releases 확인만 · 자동 설치 없음), 버전 · 라이선스.
/// 알림을 켜 두면 앱을 열 때 마지막 확인에서 하루가 지났을 때만 한 번 확인한다.
/// </summary>
public sealed class SettingsViewModel : Observable, INavBadge
{
    private readonly ISettingsStore _store;
    private readonly IUpdateSource _updates;
    private readonly Func<DateTimeOffset> _now;
    private AppSettings _settings;
    private ReleaseInfo? _latest;
    private string? _status;
    private bool _checking;

    public SettingsViewModel(ISettingsStore store, IUpdateSource updates, Func<DateTimeOffset>? now = null, string? currentVersion = null)
    {
        _store = store;
        _updates = updates;
        _now = now ?? (() => DateTimeOffset.Now);
        _settings = store.Load();
        Version = currentVersion ?? AppInfo.Version;
    }

    public string Version { get; }
    public string License => "MIT 라이선스 · © 2026 chonghg22";
    public static Uri LicenseUri => new($"https://github.com/{GitHubReleases.Repository}/blob/main/LICENSE");
    public static Uri ReleasesUri => GitHubReleases.ReleasesPage;

    public bool UpdateCheckEnabled
    {
        get => _settings.UpdateCheckEnabled;
        set
        {
            if (_settings.UpdateCheckEnabled == value) return;
            _settings = _settings with { UpdateCheckEnabled = value };
            _store.Save(_settings);
            if (!value)
            {
                _latest = null;
                _status = null;
            }
            RaiseAll();
        }
    }

    /// <summary>테마(바꾸면 settings.json에 바로 저장한다. 화면 적용은 창이 이 속성의 변경을 받아서 한다)</summary>
    public ThemeChoice Theme
    {
        get => _settings.Theme;
        set
        {
            if (_settings.Theme == value) return;
            _settings = _settings with { Theme = value };
            _store.Save(_settings);
            Raise(nameof(Theme));
        }
    }

    public ReleaseInfo? Latest => _latest;
    public bool UpdateAvailable => _latest is not null && AppInfo.IsNewer(_latest.Version, Version);
    public bool IsChecking => _checking;
    public string? Status => _status;
    public DateTimeOffset? LastCheck => _settings.LastUpdateCheck;
    public string? Badge => UpdateCheckEnabled && UpdateAvailable ? "새 버전" : null;

    /// <summary>앱 시작 때: 켜져 있고 마지막 확인에서 하루가 지났을 때만 확인한다.</summary>
    public Task CheckIfDueAsync()
    {
        if (!UpdateCheckEnabled) return Task.CompletedTask;
        if (_settings.LastUpdateCheck is { } last && _now() - last < TimeSpan.FromDays(1)) return Task.CompletedTask;
        return CheckNowAsync();
    }

    public async Task CheckNowAsync()
    {
        if (!UpdateCheckEnabled || _checking) return;
        _checking = true;
        _status = "확인하는 중…";
        RaiseAll();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            _latest = await _updates.LatestAsync(cts.Token);
            _settings = _settings with { LastUpdateCheck = _now() };
            _store.Save(_settings);
            _status = _latest is null ? "릴리스 정보를 받지 못했어요."
                : UpdateAvailable ? $"새 버전 {_latest.Version.TrimStart('v')}이(가) 나왔어요."
                : "최신 버전을 쓰고 있어요.";
        }
        catch (Exception)
        {
            // 네트워크 · 응답 모양 · 무엇이든: 앱을 죽이지 않고 '확인하지 못했어요'로
            _status = "확인하지 못했어요. 인터넷 연결을 확인하세요.";
        }
        finally
        {
            _checking = false;
            RaiseAll();
        }
    }
}
